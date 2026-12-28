using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

public readonly record struct SyncWork(int? Mark, double? Rating);
public enum SyncField { Mark, Rating, Attitude, ExcludeFromLearning, Completion, LikeFrom, DislikeThrough }
public sealed record SyncDifference(int AnimeId, SyncField Field, double? Local, double? Remote,
    double? Proposed, bool Conflict)
{
    // 全库习惯只在差异列表中用 0 区别于作品，不写入作品字典或查资料。
    public bool IsHabit => Field is SyncField.Completion or SyncField.LikeFrom or SyncField.DislikeThrough;

    internal double? SelectedValue(Dictionary<(int, SyncField), bool> choices)
    {
        if (!Conflict) return Proposed;
        if (!choices.TryGetValue((AnimeId, Field), out var remote))
            throw new InvalidOperationException("请先选择每项冲突要保留的值。");
        return remote ? Remote : Local;
    }
}

internal sealed record SyncLibrary(Dictionary<int, SyncWork> Works, PreferenceSnapshot Profile)
{
    internal void CheckUnchanged(SyncLibrary current)
    {
        if (!Same(Works, current.Works) || Profile.Habits != current.Profile.Habits ||
            !Same(Profile.Works, current.Profile.Works))
            throw new InvalidOperationException("本机数据已变化，请重新预览。");
    }

    private static bool Same<T>(IReadOnlyDictionary<int, T> a, IReadOnlyDictionary<int, T> b) where T : struct, IEquatable<T>
        => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v.Equals(p.Value));
}

// 预览和确认必须使用同一份本机快照。选择只作用于本次差异，不改写任一输入。
internal sealed class SyncMergePlan
{
    private SyncMergePlan(SyncLibrary local, IReadOnlyList<SyncDifference> rows)
    {
        Local = local;
        Rows = rows;
    }

    internal SyncLibrary Local { get; }
    internal IReadOnlyList<SyncDifference> Rows { get; }

    internal static SyncMergePlan Preview(SyncLibrary baseline, SyncLibrary local, SyncLibrary remote)
    {
        List<SyncDifference> rows = [];
        var original = baseline.Profile.Habits;
        var here = local.Profile.Habits;
        var there = remote.Profile.Habits;
        Compare(0, SyncField.Completion, (int)original.Completion, (int)here.Completion, (int)there.Completion);
        // 两端各自的区间都有效。只有跨端取值且两值都改过，才可能合并出重叠区间。
        bool CanOverlap(PreferenceHabits like, PreferenceHabits dislike) =>
            like.LikeFrom != original.LikeFrom && dislike.DislikeThrough != original.DislikeThrough
            && like.LikeFrom <= dislike.DislikeThrough;
        bool thresholdsConflict = CanOverlap(here, there) || CanOverlap(there, here);
        Compare(0, SyncField.LikeFrom, original.LikeFrom, here.LikeFrom, there.LikeFrom, thresholdsConflict);
        Compare(0, SyncField.DislikeThrough, original.DislikeThrough, here.DislikeThrough, there.DislikeThrough, thresholdsConflict);

        var ids = local.Works.Keys.Concat(remote.Works.Keys)
            .Concat(local.Profile.Works.Keys).Concat(remote.Profile.Works.Keys).Distinct().Order();
        foreach (var id in ids)
        {
            var before = baseline.Works.GetValueOrDefault(id);
            var left = local.Works.GetValueOrDefault(id);
            var right = remote.Works.GetValueOrDefault(id);
            Compare(id, SyncField.Mark, before.Mark, left.Mark, right.Mark);
            Compare(id, SyncField.Rating, before.Rating, left.Rating, right.Rating);

            var oldPreference = baseline.Profile.Works.GetValueOrDefault(id);
            var localPreference = local.Profile.Works.GetValueOrDefault(id);
            var remotePreference = remote.Profile.Works.GetValueOrDefault(id);
            Compare(id, SyncField.Attitude, (int?)oldPreference.Attitude,
                (int?)localPreference.Attitude, (int?)remotePreference.Attitude);
            Compare(id, SyncField.ExcludeFromLearning, oldPreference.ExcludeFromLearning ? 1 : 0,
                localPreference.ExcludeFromLearning ? 1 : 0, remotePreference.ExcludeFromLearning ? 1 : 0);
        }
        return new SyncMergePlan(local, rows);

        void Compare(int id, SyncField field, double? before, double? left, double? right, bool forceChoice = false)
        {
            if (left == right) return;
            bool conflict = forceChoice || (left != before && right != before);
            var proposed = left == before ? right : left;
            rows.Add(new(id, field, left, right, conflict ? null : proposed, conflict));
        }
    }

    internal SyncLibrary Resolve(Dictionary<(int, SyncField), bool> choices)
    {
        var habits = ResolveHabits(choices);
        var preferences = new Dictionary<int, WorkPreference>(Local.Profile.Works);
        foreach (var row in Rows.Where(r => r.Field is SyncField.Attitude or SyncField.ExcludeFromLearning))
        {
            var value = row.SelectedValue(choices);
            var work = preferences.GetValueOrDefault(row.AnimeId);
            work = row.Field == SyncField.Attitude ? work with { Attitude = (WorkAttitude?)(int?)value }
                : work with { ExcludeFromLearning = value == 1 };
            if (work == default) preferences.Remove(row.AnimeId);
            else preferences[row.AnimeId] = work;
        }
        return new(ResolveWorks(Local.Works, Rows, choices), new(habits, preferences));
    }

    internal PreferenceHabits ResolveHabits(Dictionary<(int, SyncField), bool> choices)
    {
        var habits = Local.Profile.Habits;
        foreach (var row in Rows.Where(row => row.IsHabit))
        {
            var value = row.SelectedValue(choices);
            habits = row.Field switch
            {
                SyncField.Completion => habits with { Completion = (CompletionHabit)(int)value!.Value },
                SyncField.LikeFrom => habits with { LikeFrom = value },
                SyncField.DislikeThrough => habits with { DislikeThrough = value },
                _ => throw new System.Diagnostics.UnreachableException(),
            };
        }
        if (habits.LikeFrom <= habits.DislikeThrough)
            throw new InvalidOperationException("喜欢的最低分要高于不喜欢的最高分，请重新选择这两个分值。");
        habits.Validate();
        return habits;
    }

    internal static Dictionary<int, SyncWork> ResolveWorks(Dictionary<int, SyncWork> local,
        IReadOnlyList<SyncDifference> rows, Dictionary<(int AnimeId, SyncField Field), bool> useRemote)
    {
        var result = new Dictionary<int, SyncWork>(local);
        foreach (var row in rows)
        {
            if (row.Field is not (SyncField.Mark or SyncField.Rating)) continue;
            var value = row.SelectedValue(useRemote);
            var work = result.GetValueOrDefault(row.AnimeId);
            work = row.Field == SyncField.Mark ? work with { Mark = (int?)value } : work with { Rating = value };
            if (work == default) result.Remove(row.AnimeId);
            else result[row.AnimeId] = work;
        }
        return result;
    }
}

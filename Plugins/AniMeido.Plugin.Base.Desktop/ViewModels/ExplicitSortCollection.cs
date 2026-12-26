using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace AniMeido.Plugin.Base.ViewModels;

internal sealed class ExplicitSortCollection<T> : ObservableCollection<T>
{
    public void ApplyOrder(IReadOnlyList<T> ordered)
    {
        if (this.SequenceEqual(ordered)) return;

        // 逐项 Move 会让每个绑定的列表反复重排同一批作品。滚动位置由页面决定。
        CheckReentrancy();
        var oldCount = Count;
        Items.Clear();
        foreach (var item in ordered) Items.Add(item);
        if (Count != oldCount) OnPropertyChanged(new(nameof(Count)));
        OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}

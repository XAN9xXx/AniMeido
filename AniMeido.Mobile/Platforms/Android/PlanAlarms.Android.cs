using Android.App;
using Android.Content;
using AndroidX.Core.App;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Mobile;

internal static class PlanAlarms
{
    internal const string Channel = "animeido_plans";
    internal static bool Enabled(Context context)
    {
        var manager = (NotificationManager)context.GetSystemService(Context.NotificationService)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            manager.CreateNotificationChannel(new NotificationChannel(Channel, "补番计划", NotificationImportance.Default));
            if (manager.GetNotificationChannel(Channel)?.Importance == NotificationImportance.None) return false;
        }
        return manager.AreNotificationsEnabled();
    }

    private static PendingIntent Alarm(Context context, int animeId, string id)
    {
        using var intent = new Intent(context, typeof(PlanAlarmReceiver));
        intent.SetData(Android.Net.Uri.Parse($"animeido://local-plan/{animeId}/{id}"));
        return PendingIntent.GetBroadcast(context, 0, intent, PendingIntentFlags.Immutable)!;
    }

    internal static void Schedule(Context context, PlanReminder reminder)
    {
        var alarms = (AlarmManager)context.GetSystemService(Context.AlarmService)!;
        using var operation = Alarm(context, reminder.AnimeId, reminder.ReminderId);
        alarms.SetAndAllowWhileIdle(AlarmType.RtcWakeup, reminder.ScheduledFor.ToUnixTimeMilliseconds(), operation);
    }

    internal static void Cancel(Context context, PlanReminder reminder)
    {
        using var operation = Alarm(context, reminder.AnimeId, reminder.ReminderId);
        ((AlarmManager)context.GetSystemService(Context.AlarmService)!).Cancel(operation);
        operation.Cancel();
        ((NotificationManager)context.GetSystemService(Context.NotificationService)!).Cancel(reminder.ReminderId, 1);
    }

    internal static async Task RestoreAsync(Context context, MobileLibrary library)
    {
        var pending = await library.Plans.GetRemindersAsync(state: PlanReminderState.Pending);
        if (pending.Count == 0 || !Enabled(context)) return;
        foreach (var item in pending.Where(r => r.ScheduledFor >= DateTimeOffset.Now.AddHours(-24)))
            Schedule(context, item);
    }
}

[BroadcastReceiver(Enabled = true, Exported = false)]
[IntentFilter([Intent.ActionBootCompleted])]
public sealed class PlanAlarmReceiver : BroadcastReceiver
{
    public override async void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) return;
        var pending = GoAsync();
        try
        {
            var library = await MobileLibrary.OpenAsync(new MobilePaths(context.FilesDir!.AbsolutePath));
            if (intent.Action == Intent.ActionBootCompleted) { await PlanAlarms.RestoreAsync(context, library); return; }
            var parts = intent.Data?.PathSegments;
            if (parts is not { Count: 2 } || !int.TryParse(parts[0], out int id) || !Guid.TryParseExact(parts[1], "N", out _)) return;
            var reminder = (await library.Plans.GetRemindersAsync(id, PlanReminderState.Pending))
                .FirstOrDefault(r => r.ReminderId == parts[1]);
            if (reminder == null || await library.Plans.GetPlanAsync(id) is not { ArchivedAt: null } plan ||
                !PlanAlarms.Enabled(context)) return;
            var open = context.PackageManager!.GetLaunchIntentForPackage(context.PackageName!);
            if (open == null) return;
            using var onTap = PendingIntent.GetActivity(context, 0, open, PendingIntentFlags.Immutable);
            using var builder = new NotificationCompat.Builder(context, PlanAlarms.Channel);
            builder.SetSmallIcon(Android.Resource.Drawable.IcMenuToday);
            builder.SetContentTitle("补番计划提醒");
            builder.SetContentText(plan.TitleSnapshot);
            builder.SetContentIntent(onTap);
            builder.SetAutoCancel(true);
            using var notification = builder.Build();
            if (await library.Plans.TryMarkReminderHandledAsync(reminder.ReminderId))
                ((NotificationManager)context.GetSystemService(Context.NotificationService)!).Notify(reminder.ReminderId, 1, notification);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Android.Util.Log.Warn("AniMeido", $"PlanAlarm: {ex.GetType().Name}"); }
        finally { pending?.Finish(); }
    }
}

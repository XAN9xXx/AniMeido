using AniMeido.Contracts.Notifications;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace AniMeido.App.Services;

internal interface IWindowsToastDelivery
{
    bool Enabled { get; }
    void Publish(AppNotificationRequest request);
    Task RemoveAsync(ToastTarget target, CancellationToken cancellationToken);
}

internal readonly record struct ToastTarget(string Group, string Tag)
{
    // 空标识仍然是一条通知，不能据此撤销整组。
    internal ToastTarget(string group) : this(group, string.Empty) => IsGroup = true;
    internal bool IsGroup { get; }
    internal bool Matches(string group, string tag) => Group == group && (IsGroup || Tag == tag);
}

internal sealed class WindowsToastDelivery : IWindowsToastDelivery
{
    public bool Enabled => AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled;

    public void Publish(AppNotificationRequest request)
    {
        var notification = BuildNotification(request);
        if (IsImmediate(request.DeliveryTime, DateTimeOffset.Now))
        {
            notification.Tag = request.Tag;
            notification.Group = request.Group;
            AppNotificationManager.Default.Show(notification);
            return;
        }

        var document = new XmlDocument();
        document.LoadXml(notification.Payload);
        var scheduled = new ScheduledToastNotification(document, request.DeliveryTime)
        {
            Tag = request.Tag,
            Group = request.Group,
        };
        var notifier = ToastNotificationManager.CreateToastNotifier();
        RemoveScheduled(notifier, new ToastTarget(request.Group, request.Tag));
        notifier.AddToSchedule(scheduled);
    }

    public Task RemoveAsync(ToastTarget target, CancellationToken cancellationToken)
    {
        RemoveScheduled(ToastNotificationManager.CreateToastNotifier(), target);
        var manager = AppNotificationManager.Default;
        var removal = target.IsGroup
            ? manager.RemoveByGroupAsync(target.Group)
            : manager.RemoveByTagAndGroupAsync(target.Tag, target.Group);
        return removal.AsTask(cancellationToken);
    }

    private static void RemoveScheduled(ToastNotifier notifier, ToastTarget target)
    {
        var matches = notifier.GetScheduledToastNotifications()
            .Where(item => target.Matches(item.Group, item.Tag))
            .ToList();
        foreach (var item in matches)
            notifier.RemoveFromSchedule(item);
    }

    internal static bool IsImmediate(DateTimeOffset deliveryTime, DateTimeOffset now) =>
        deliveryTime <= now.AddSeconds(1);

    private static AppNotification BuildNotification(AppNotificationRequest request)
    {
        var builder = new AppNotificationBuilder();
        foreach (var argument in Arguments(request))
            builder.AddArgument(argument.Key, argument.Value);
        builder.AddText(request.Title).AddText(request.Body);

        foreach (var action in request.Actions)
        {
            var button = new AppNotificationButton(action.Label);
            foreach (var argument in Arguments(request, action))
                button.AddArgument(argument.Key, argument.Value);
            builder.AddButton(button);
        }

        return builder.BuildNotification();
    }

    internal static IEnumerable<KeyValuePair<string, string>> Arguments(
        AppNotificationRequest request, AppNotificationAction? button = null)
    {
        yield return new("category", request.Category);
        yield return new("action", button is null ? "open" : button.Action);
        yield return new("group", request.Group);
        yield return new("tag", request.Tag);
        foreach (var argument in request.Arguments)
            yield return argument;
        if (button?.Arguments is not null)
        {
            foreach (var argument in button.Arguments)
                yield return argument;
        }
    }
}

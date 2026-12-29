namespace AniMeido.App.Services;

// 外观和提醒独立生效，但一次保存必须捕获同一时刻的两项选择。
internal sealed record DesktopPreferences(DesktopAppearance Appearance, bool ShowPlanReminders = false)
{
    internal DesktopPreferences() : this(new DesktopAppearance()) { }

    internal static DesktopPreferences From(DesktopSettings settings) => new(
        new DesktopAppearance(
            Parse(settings.VisualStyle, DesktopVisualStyle.Fluent11),
            Parse(settings.FontStyle, DesktopFontStyle.System),
            Parse(settings.CatalogCardStyle, DesktopCatalogCardStyle.Cover)),
        settings.ShowPlanReminders);

    internal DesktopSettings ApplyTo(DesktopSettings settings) => settings with
    {
        VisualStyle = Appearance.VisualStyle.ToString(),
        FontStyle = Appearance.FontStyle.ToString(),
        CatalogCardStyle = Appearance.CatalogCards.ToString(),
        ShowPlanReminders = ShowPlanReminders,
    };

    private static T Parse<T>(string value, T fallback) where T : struct, Enum
        => Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) ? parsed : fallback;
}

internal sealed class DesktopPreferenceEditor(
    DesktopPreferences initial,
    Func<DesktopPreferences, CancellationToken, Task> save)
{
    private Task _tail = Task.CompletedTask;
    private bool _stopping;
    private DesktopPreferences _lastSaved = initial;

    internal DesktopPreferences Current { get; private set; } = initial;

    internal bool HasUnsavedChanges => Current != _lastSaved;

    internal event EventHandler<DesktopPreferences>? Changed;

    internal Task UpdateAppearanceAsync(
        Func<DesktopAppearance, DesktopAppearance> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return UpdateAsync(value => value with { Appearance = update(value.Appearance) }, cancellationToken);
    }

    internal Task SetPlanRemindersAsync(bool enabled, CancellationToken cancellationToken = default)
        => UpdateAsync(value => value with { ShowPlanReminders = enabled }, cancellationToken);

    private Task UpdateAsync(
        Func<DesktopPreferences, DesktopPreferences> update,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        var next = update(Current);
        if (next == Current)
            return Task.CompletedTask;
        return QueueSaveAsync(next, publish: true, cancellationToken);
    }

    internal Task RetrySaveAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        return QueueSaveAsync(Current, publish: false, cancellationToken);
    }

    private Task QueueSaveAsync(
        DesktopPreferences snapshot,
        bool publish,
        CancellationToken cancellationToken)
    {
        var previous = _tail;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tail = completion.Task;
        return SaveCoreAsync(previous, completion, snapshot, publish, cancellationToken);
    }

    internal Task StopAsync()
    {
        _stopping = true;
        return _tail;
    }

    private async Task SaveCoreAsync(
        Task previous,
        TaskCompletionSource completion,
        DesktopPreferences snapshot,
        bool publish,
        CancellationToken cancellationToken)
    {
        try
        {
            if (publish)
            {
                Current = snapshot;
                Changed?.Invoke(this, snapshot);
            }
            await previous;
            cancellationToken.ThrowIfCancellationRequested();
            await save(snapshot, cancellationToken);
            _lastSaved = snapshot;
        }
        finally
        {
            completion.TrySetResult();
        }
    }
}

using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class AnimeDetailPage
{
    private bool _editingPreference;

    private void OnWorkPreferenceClick(object sender, RoutedEventArgs args)
    {
        if (_visit is null || _editor.IsEditing || _editingPreference || _dialog is not null
            || ViewModel.AnimeDetail is not { } anime || anime.ID != _currentAnimeId) return;
        var version = _navigationVersion;
        var anchor = DesktopDialogAnchor.Capture(sender);
        _editingPreference = true;
        WorkPreferenceButton.IsEnabled = PersonalArchiveButton.IsEnabled = false;
        _ = Write(async token =>
        {
            bool IsCurrent() => !token.IsCancellationRequested && IsCurrentNavigation(version, anime.ID);
            try
            {
                var current = await _archive.Preferences.GetWorkAsync(anime.ID, token);
                if (!IsCurrent() || _dialog is not null || XamlRoot is not { } root) return;
                var dialog = new WorkPreferenceDialog(root, anime.Title, current)
                {
                    Style = (Style)Application.Current.Resources[typeof(ContentDialog)],
                };
                anchor?.Bind(dialog);
                _dialog = dialog;
                try
                {
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsCurrent()) return;
                    await _archive.Preferences.SetWorkAsync(anime.ID, dialog.Value);
                    if (IsCurrent()) DesktopFeedback.TryShow("作品偏好已保存，刷新推荐后生效。", error: false);
                }
                finally { if (ReferenceEquals(_dialog, dialog)) _dialog = null; }
            }
            finally
            {
                _editingPreference = false;
                if (IsCurrent()) UpdateState();
            }
        });
    }

    private void OnPersonalArchiveClick(object sender, RoutedEventArgs args)
    {
        if (_visit is null || _editor.IsEditing || _editingPreference || ViewModel.AnimeDetail is not { } anime) return;
        var id = _currentAnimeId;
        var version = _navigationVersion;
        var anchor = DesktopDialogAnchor.Capture(sender);
        WorkPreferenceButton.IsEnabled = PersonalArchiveButton.IsEnabled = false;
        _ = Write(async token =>
        {
            bool IsCurrent() => !token.IsCancellationRequested && IsCurrentNavigation(version, id);
            try
            {
                await _editor.EditAsync(id, (existing, tags) => EditArchiveAsync(anime, existing, tags, version, token, anchor), IsCurrent, token);
            }
            finally { if (IsCurrent()) UpdateState(); }
        });
    }

    private async Task EditArchiveAsync(Anime anime, AnimeArchive? existing, IReadOnlyList<string> existingTags,
        int version, CancellationToken token, DesktopDialogAnchor? anchor)
    {
        if (token.IsCancellationRequested || !IsCurrentNavigation(version, anime.ID) || _dialog is not null) return;
        var rating = new NumberBox
        {
            Header = "个人评分（0.5–10，可留空）", Minimum = 0.5, Maximum = 10, SmallChange = 0.5,
            Value = existing?.PersonalRating ?? double.NaN, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        var tags = new TextBox { Header = "个人标签", PlaceholderText = "使用逗号分隔", Text = string.Join(", ", existingTags) };
        var note = new TextBox { Header = "概要笔记", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, Text = existing?.SummaryNote ?? "" };
        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(warning); panel.Children.Add(rating); panel.Children.Add(tags); panel.Children.Add(note);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"《{anime.Title}》个人档案", Content = panel,
            PrimaryButtonText = "保存", SecondaryButtonText = "打开档案馆", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
        };
        anchor?.Bind(dialog);
        bool IsCurrent() => !token.IsCancellationRequested && IsCurrentNavigation(version, anime.ID);
        Task<bool>? saving = null;
        ArchiveEditor.SaveOnPrimary(dialog, IsCurrent, () => saving = SaveAsync());
        _dialog = dialog;
        try
        {
            var result = await dialog.ShowAsync();
            if (saving is not null) await saving;
            if (!IsCurrent()) return;
            if (result == ContentDialogResult.Secondary)
            {
                if (existing is null) await _archive.UpsertArchiveAsync(anime.ID, anime.Title, null, "");
                if (!token.IsCancellationRequested && IsCurrentNavigation(version, anime.ID)) _navigator.Navigate(typeof(ArchivePage), anime.ID);
            }
            else if (result == ContentDialogResult.Primary)
                await RefreshDesktopArchiveSummaryAsync(anime.ID, version, token);
        }
        finally { if (ReferenceEquals(_dialog, dialog)) _dialog = null; }

        async Task<bool> SaveAsync()
        {
            warning.Visibility = Visibility.Collapsed;
            rating.IsEnabled = tags.IsEnabled = note.IsEnabled = dialog.IsSecondaryButtonEnabled = false;
            try
            {
                await _archive.SaveArchiveWithTagsAsync(anime.ID, anime.Title, double.IsNaN(rating.Value) ? null : rating.Value,
                    note.Text, tags.Text.Split([',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                warning.Text = "请按半分填写评分，例如 8 或 8.5。";
            }
            catch (PersonalDataBusyException error) { warning.Text = error.Message; }
#pragma warning disable CA1031 // 保存失败时保留本次编辑，不能让异常从对话框点击事件逸出。
            catch (Exception error)
            {
                _logger.LogError(error, "个人档案保存失败 {AnimeId}。", anime.ID);
                warning.Text = "保存未完成，输入已保留。请重试。";
            }
#pragma warning restore CA1031
            finally
            {
                rating.IsEnabled = tags.IsEnabled = note.IsEnabled = dialog.IsSecondaryButtonEnabled = true;
            }
            warning.Visibility = Visibility.Visible;
            return false;
        }
    }
}

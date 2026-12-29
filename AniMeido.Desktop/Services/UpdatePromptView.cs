using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.App.Services;

internal static class UpdatePromptView
{
    internal static ContentDialog Create(UpdatePrompt prompt, XamlRoot root, ScrollViewer content)
        => new()
        {
            Title = prompt.Title,
            Content = content,
            PrimaryButtonText = prompt.PrimaryText,
            SecondaryButtonText = prompt.SecondaryText,
            CloseButtonText = prompt.CloseText,
            DefaultButton = prompt.PreferPrimary ? ContentDialogButton.Primary : ContentDialogButton.Close,
            XamlRoot = root,
        };
}

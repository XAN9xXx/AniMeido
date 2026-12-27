using AniMeido.Contracts.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed partial class DesktopCatalogFormatChip(AnimeMediaFormat? format, string label) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private PastSeasonFormatChip _chip = new(format, label, 0, format is null);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private bool _hasCount;

    public string CountText => HasCount ? Chip.Count.ToString(System.Globalization.CultureInfo.CurrentCulture) : "";
    public bool CanSelect => Chip.Format is null || Chip.Count > 0 || Chip.IsSelected;
}

namespace AniMeido.App.Services;

public enum DesktopVisualStyle { Fluent10, Fluent11, Paper }

public enum DesktopFontStyle { System = 0, Serif = 1, Classic = 2 }

public enum DesktopCatalogCardStyle { Cover, Detailed }

public sealed record DesktopAppearance(
    DesktopVisualStyle VisualStyle = DesktopVisualStyle.Fluent11,
    DesktopFontStyle FontStyle = DesktopFontStyle.System,
    DesktopCatalogCardStyle CatalogCards = DesktopCatalogCardStyle.Cover);

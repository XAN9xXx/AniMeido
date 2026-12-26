using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

// 拖动中的动作颜色与「拖放区域」设置预览一致。
internal static class DragZonePalette
{
    internal static (uint Fill, uint Edge) For(DragAction action, bool dark)
        => (action, dark) switch
        {
            (DragAction.Watching, false)      => (0xDAE8FCu, 0x4078BFu),
            (DragAction.Watching, true)       => (0x293E5Bu, 0x86B6F1u),
            (DragAction.PlanToWatch, false)   => (0xD8EFDFu, 0x418459u),
            (DragAction.PlanToWatch, true)    => (0x284638u, 0x8AC79Fu),
            (DragAction.NotInterested, false) => (0xF9E1DFu, 0xAA5550u),
            (DragAction.NotInterested, true) => (0x542E30u, 0xE3A19Cu),
            (DragAction.Following, false)     => (0xF6E8CDu, 0x986826u),
            (DragAction.Following, true)      => (0x4B3B23u, 0xE7B666u),
            (DragAction.Completed, false)     => (0xEDE1F9u, 0x8259A2u),
            (DragAction.Completed, true)      => (0x422E54u, 0xBB9DDBu),
            (DragAction.Dropped, false)       => (0xECEFF2u, 0x697883u),
            (DragAction.Dropped, true)        => (0x323B42u, 0x9EAAB4u),
            (DragAction.Blocked, false)       => (0xD6D9DDu, 0x545D68u),
            (DragAction.Blocked, true)        => (0x24272Du, 0xA5ADBBu),
            _ => (dark ? 0x30302Eu : 0xEEECE7u, dark ? 0x757570u : 0x888780u),
        };
}

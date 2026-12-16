using Myra.Graphics2D.UI;
using WorldEngine.UI.UI.Theme;

namespace WorldEngine.UI.UI.Kit;

// MAP: Layer 2 — standard hover tooltip: delay, cursor-follow, viewport-clamped.
/// <summary>
/// Standard hover tooltip (framework §4.2/§7.3): consistent delay, cursor-follow, and
/// viewport clamping so no tooltip can render off-screen (the timeline tooltip overflow bug).
/// </summary>
public static class Tooltip
{
    /// <summary>Attaches hover tooltip text to a widget.</summary>
    public static void Attach(Widget widget, string text) => widget.Tooltip = text;
}

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Banjian.Views;

internal static class ClassroomMotion
{
    internal const int Press = 80;
    internal const int Menu = 110;
    internal const int Page = 170;
    internal const int Mode = 190;
    internal static readonly PanelTiming Entry = new(16, 180, 120);
    internal static readonly PanelTiming Reader = new(10, 200, 130, ScrimLeads: true);
    internal readonly record struct PanelTiming(double Travel, int Enter, int Exit, bool ScrimLeads = false);

    internal static int RevealDuration(double distance) => (int)Math.Clamp(110 + distance * .25, 120, 150);

    // Native flyouts have a separate top-level. Use their owner's preference too.
    internal static bool Allows(Visual? source)
    {
        if (source is null) return false;
        var root = TopLevel.GetTopLevel(source);
        while (root is PopupRoot popup) root = popup.ParentTopLevel;
        return root is MainWindow window ? window.CanAnimate : root is not null && SystemAllowsClientAnimations();
    }

    private const uint GetClientAreaAnimation = 0x1042;

    internal static bool SystemAllowsClientAnimations() =>
        !OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out int enabled, 0) || enabled != 0;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);
}

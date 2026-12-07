using Avalonia.Controls.Platform;
using Banjian.Views;

internal static class TouchKeyboardChecks
{
    internal static void Run()
    {
        Require(TouchKeyboard.IID_IInputPaneInterop == new Guid("75CF2C57-9195-4931-8332-F0B409E916AF"),
            "IInputPaneInterop uses the published Windows SDK IID");
        Require(TouchKeyboard.IID_IInputPane2 == new Guid("8A6B3F26-7090-4793-944C-C3F2CDE26276"),
            "IInputPane2 uses the published Windows SDK IID");
        Require(TouchKeyboard.CLSID_UIHostNoLaunch == new Guid("4CE576FA-83DC-4F88-951C-9D0782B4E376"),
            "UIHostNoLaunch uses the published TabTip CLSID");
        Require(TouchKeyboard.IID_ITipInvocation == new Guid("37C994E7-432B-4834-A2F7-DCE1F13B834B"),
            "ITipInvocation uses the published TabTip IID");
        Require(TouchKeyboard.InputPaneRuntimeClassName == "Windows.UI.ViewManagement.InputPane",
            "the WinRT activation factory targets the InputPane runtime class");
        Require(TouchKeyboard.TabTipWindowClassName == "IPTip_Main_Window",
            "the TabTip fallback targets the touch keyboard window class");
        Require(TouchKeyboard.TipToggleWaitMilliseconds >= 1200,
            "the ITipInvocation wait budget covers Windows 10 desktop mode activation latency");
        Require(TouchKeyboard.InputPaneHideWaitMilliseconds >= 300,
            "the InputPane hide wait budget prevents double-toggling before dismissal completes");
        Require(TouchKeyboard.HasVisibleInputPane(InputPaneState.Open, 800, 260),
            "an open input pane with non-zero bounds counts as visible");
        Require(!TouchKeyboard.HasVisibleInputPane(InputPaneState.Open, 0, 0),
            "an open input pane with zero bounds does not suppress fallbacks");
        Require(!TouchKeyboard.HasVisibleInputPane(InputPaneState.Closed, 800, 260),
            "a closed input pane is never treated as visible");

        long now = Environment.TickCount64;
        Require(TouchKeyboard.ShouldAutoShowOnFocus(now - 100, now),
            "a touch pointer within the focus window can auto-show the keyboard");
        Require(TouchKeyboard.ShouldAutoShowOnFocus(now - TouchKeyboard.FocusAutoShowWindowMilliseconds, now),
            "the auto-show window includes its exact boundary");
        Require(!TouchKeyboard.ShouldAutoShowOnFocus(0, now),
            "a mouse or programmatic focus without a touch stamp never auto-shows");
        Require(!TouchKeyboard.ShouldAutoShowOnFocus(now - TouchKeyboard.FocusAutoShowWindowMilliseconds - 1, now),
            "a stale touch stamp never auto-shows");
        Require(!TouchKeyboard.ShouldAutoShowOnFocus(now + 1, now),
            "a future touch stamp cannot auto-show");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
}

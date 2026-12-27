using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class SchoolAccessFields : UserControl
{
    public SchoolAccessFields()
    {
        InitializeComponent();
        Startup = false;
        AddHandler(KeyDownEvent, SubmitFromEditor, RoutingStrategies.Tunnel);
    }

    public bool Startup
    {
        get;
        set
        {
            field = value;
            string prefix = value ? "Startup" : "Notice";
            AutomationProperties.SetAutomationId(Server, prefix + "Server");
            AutomationProperties.SetAutomationId(SchoolCode, prefix + "SchoolCode");
            AutomationProperties.SetAutomationId(Account, prefix + "LoginCode");
            AutomationProperties.SetAutomationId(Pin, prefix + "Pin");
            AutomationProperties.SetAutomationId(KeyboardHelp, prefix + "KeyboardHelp");
            AutomationProperties.SetAutomationId(ChangeServer, prefix + "ChangeServer");
            AutomationProperties.SetAutomationId(UsePreset, value ? "UseDetectedPresetButton" : "NoticeUsePreset");
        }
    }

    private TextBox FirstEditor()
    {
        if (Server.IsEffectivelyVisible && !SchoolNoticeClient.TryOrigin(Server.Text ?? "", out _)) return Server;
        if (string.IsNullOrWhiteSpace(SchoolCode.Text)) return SchoolCode;
        if (string.IsNullOrWhiteSpace(Account.Text)) return Account;
        return Pin;
    }

    internal void FocusInitial()
    {
        var field = FirstEditor();
        if (!field.Focus(NavigationMethod.Tab)) return;
        field.SelectAll();
        field.BringIntoView();
    }

    private void SubmitFromEditor(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None || args.Source is not TextBox editor ||
            DataContext is not BoardViewModel model || !model.ConnectNoticesCommand.CanExecute(null)) return;
        if (editor.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 })) return;
        model.ConnectNoticesCommand.Execute(null);
        args.Handled = true;
    }

    internal void ResetKeyboardHelp() => KeyboardHelp.IsVisible = false;

    internal async void ToggleKeyboard()
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window || !IsEffectivelyEnabled) return;
        bool shown = await window.RequestTouchKeyboardToggleForEditor(FirstEditor());
        if (!IsEffectivelyVisible) return;
        KeyboardHelp.IsVisible = !shown;
        if (!shown) Dispatcher.UIThread.Post(() => KeyboardHelp.BringIntoView(), DispatcherPriority.Loaded);
    }

    // Keep the editor and the action row together on the larger free side of a floating keyboard.
    internal Thickness KeyboardInsets(Rect overlap, bool docked, Size client)
    {
        if (!IsEffectivelyVisible) ResetKeyboardHelp();
        if (!IsEffectivelyVisible || overlap.Width <= 0 || overlap.Height <= 0) return default;
        if (!docked && TopLevel.GetTopLevel(this) is { } root && this.TranslatePoint(default, root) is { } p)
        {
            if (overlap.Right <= p.X || overlap.Left >= p.X + Bounds.Width) return default;
            var host = (Control?)this.FindAncestorOfType<StartupLoginView>() ?? this.FindAncestorOfType<NoticeWorkspace>();
            double top = host?.TranslatePoint(default, root)?.Y ?? 0;
            if (client.Height - overlap.Bottom > overlap.Top - top)
                return new Thickness(0, Math.Max(0, overlap.Bottom - top), 0, 0);
        }
        return new Thickness(0, 0, 0, Math.Min(client.Height - overlap.Top, client.Height * .72));
    }

    internal void RevealEditor()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox box &&
                this.IsVisualAncestorOf(box)) box.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}

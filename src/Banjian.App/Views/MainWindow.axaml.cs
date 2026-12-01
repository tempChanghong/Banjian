using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Path = Avalonia.Controls.Shapes.Path;

namespace Banjian.Views;

internal enum BoardPresentation { Spread, Ledger }

internal sealed partial class MainWindow : Window
{
    private IInputPane? _inputPane;
    private BoardViewModel Model => (BoardViewModel)DataContext!;
    private WindowState _beforeFullScreen;

    public MainWindow() : this(BoardPresentation.Spread) { }

    internal MainWindow(BoardPresentation presentation)
    {
        InitializeComponent();
        this.FindControl<ContentControl>("BoardSurface")!.Content =
            presentation == BoardPresentation.Ledger ? new BoardLedger() : new BoardSpread();
        Opened += (_, _) =>
        {
            _inputPane = InputPane;
            if (_inputPane is not null) _inputPane.StateChanged += InputPaneChanged;
            Model.EditFocusRequested += FocusEditor;
            Model.LiveSelectionChangedByUser += LiveComposer.QueueBodyReveal;
            Model.PropertyChanged += RestoreEntryFocus;
            Model.FullScreenRequested += ToggleFullScreen;
            ResizeContent();
            Model.StartNotices();
        };
        SizeChanged += (_, _) => ResizeContent();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty) RefreshWindowButtons();
        };
        Closing += (_, args) =>
        {
            if (DataContext is BoardViewModel model && !model.FlushDrafts()) args.Cancel = true;
        };
        Closed += (_, _) =>
        {
            if (_inputPane is not null) _inputPane.StateChanged -= InputPaneChanged;
            LiveComposer.CancelBodyReveal();
            if (DataContext is BoardViewModel model)
            {
                model.EditFocusRequested -= FocusEditor;
                model.LiveSelectionChangedByUser -= LiveComposer.QueueBodyReveal;
                model.PropertyChanged -= RestoreEntryFocus;
                model.FullScreenRequested -= ToggleFullScreen;
                model.StopNotices();
            }
        };
    }

    private void InputPaneChanged(object? sender, InputPaneStateEventArgs args)
    {
        if (args.NewState == InputPaneState.Open && Model.ShowLiveComposer &&
            FocusManager?.GetFocusedElement() is Control focused)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Model.ShowLiveComposer && focused.IsEffectivelyVisible) focused.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
        ResizeContent(args);
    }

    private void ResizeContent(InputPaneStateEventArgs? change = null)
    {
        if (DataContext is not BoardViewModel model) return;
        bool open = (change?.NewState ?? _inputPane?.State) == InputPaneState.Open;
        Rect area = change?.EndRect ?? _inputPane?.OccludedRect ?? default;
        Rect overlap = area.Intersect(new Rect(ClientSize));
        double coveredHeight = open && overlap.Bottom >= ClientSize.Height - 1 ? overlap.Height : 0;
        model.Resize(ClientSize.Width, ClientSize.Height, open, coveredHeight);
    }

    private void RestoreEntryFocus(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(BoardViewModel.EntryOpen)) return;
        if (Model.EntryOpen)
        {
            if (Model.ShowLiveComposer) LiveComposer.ResetScroll();
            return;
        }
        LiveComposer.CancelBodyReveal();
        Dispatcher.UIThread.Post(() =>
        {
            if (!Model.EntryOpen && !Model.NoticeCenterOpen && IsVisible)
                this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "OpenEntry")?.Focus();
        }, DispatcherPriority.Loaded);
    }
    private void FocusEditor() => Dispatcher.UIThread.Post(() =>
    {
        if (Model.Editing && Model.ShowDemoEntry) AssignmentEditor.Focus();
    }, DispatcherPriority.Loaded);

    private void CloseLiveComposerFromScrim(object? sender, PointerReleasedEventArgs args)
    {
        if (!Model.ShowLiveComposer || args.InitialPressMouseButton != MouseButton.Left) return;
        Model.CloseEntryCommand.Execute(null);
        args.Handled = true;
    }

    private void TitleBarPressed(object? sender, PointerPressedEventArgs args)
    {
        if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (args.ClickCount == 2) ToggleMaximize();
        else BeginMoveDrag(args);
    }

    private void MinimizeClicked(object? sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;

    private void ToggleMaximizeClicked(object? sender, RoutedEventArgs args) => ToggleMaximize();

    private void CloseClicked(object? sender, RoutedEventArgs args) => Close();

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.FullScreen) ToggleFullScreen();
        else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void RefreshWindowButtons()
    {
        bool expanded = WindowState is WindowState.Maximized or WindowState.FullScreen;
        this.FindControl<Path>("MaximizeIcon")!.Data = Geometry.Parse(expanded
            ? "M3.5,1.1 H10.1 V7.6 M1,3.4 H7.6 V10 H1 Z"
            : "M0.7,0.7 H10.3 V10.3 H0.7 Z");
        if (DataContext is BoardViewModel model) model.SetFullScreen(WindowState == WindowState.FullScreen);
    }

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = _beforeFullScreen;
        else { _beforeFullScreen = WindowState; WindowState = WindowState.FullScreen; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not BoardViewModel model) return;
        if (e.Key == Key.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && model.Back()) e.Handled = true;
        else if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
    }
}

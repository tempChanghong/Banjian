using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Path = Avalonia.Controls.Shapes.Path;

namespace Banjian.Views;

internal sealed partial class MainWindow : Window
{
    private IInputPane? _inputPane;
    private BoardViewModel Model => (BoardViewModel)DataContext!;
    private WindowState _beforeFullScreen;

    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            _inputPane = InputPane;
            if (_inputPane is not null) _inputPane.StateChanged += InputPaneChanged;
            Model.EditFocusRequested += FocusEditor;
            ResizeContent();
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
            if (DataContext is BoardViewModel model) model.EditFocusRequested -= FocusEditor;
        };
    }

    private void InputPaneChanged(object? sender, InputPaneStateEventArgs args) => ResizeContent(args);

    private void ResizeContent(InputPaneStateEventArgs? change = null)
    {
        if (DataContext is not BoardViewModel model) return;
        bool open = (change?.NewState ?? _inputPane?.State) == InputPaneState.Open;
        Rect area = change?.EndRect ?? _inputPane?.OccludedRect ?? default;
        Rect overlap = area.Intersect(new Rect(ClientSize));
        double coveredHeight = open && overlap.Bottom >= ClientSize.Height - 1 ? overlap.Height : 0;
        model.Resize(ClientSize.Width, ClientSize.Height, open, coveredHeight);
    }

    private void FocusEditor() => Dispatcher.UIThread.Post(() =>
    {
        if (Model.Editing) this.FindControl<TextBox>("AssignmentEditor")?.Focus();
    }, DispatcherPriority.Loaded);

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
        this.FindControl<Button>("FullScreenToggle")!.Content =
            WindowState == WindowState.FullScreen ? "退出全屏" : "全屏";
    }

    private void BoardFullScreenClicked(object? sender, RoutedEventArgs args) => ToggleFullScreen();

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

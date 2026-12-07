using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class StartupLoginView : UserControl
{
    private BoardViewModel? _model;

    public StartupLoginView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            _model = DataContext as BoardViewModel;
            UpdateDensity();
        };
        SizeChanged += (_, _) => UpdateDensity();
        AttachedToVisualTree += (_, _) => UpdateDensity();
    }

    internal void FocusInitial()
    {
        if (_model is not { StartupLoginOpen: true } model) return;
        if (string.IsNullOrWhiteSpace(model.NoticeServer) ||
            !SchoolNoticeClient.TryOrigin(model.NoticeServer, out _))
        {
            FocusAndSelect(StartupServerBox);
            return;
        }
        if (string.IsNullOrWhiteSpace(model.NoticeSchoolCode))
        {
            FocusAndSelect(StartupSchoolCodeBox);
            return;
        }
        if (string.IsNullOrWhiteSpace(model.NoticeLoginCode))
        {
            FocusAndSelect(StartupLoginCodeBox);
            return;
        }
        FocusAndSelect(StartupPinBox);
    }

    internal void ResetKeyboardInset() => LoginScroll.Padding = default;

    internal void AvoidKeyboard(Rect overlap, bool docked, Size client)
    {
        if (!IsEffectivelyVisible) return;
        double inset = docked ? Math.Max(0, overlap.Height) : 0;
        inset = Math.Min(inset, client.Height * 0.72);
        if (Math.Abs(LoginScroll.Padding.Bottom - inset) < 0.5) return;
        LoginScroll.Padding = new Thickness(0, 0, 0, inset);
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focused)
                focused.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateDensity()
    {
        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            Size fallback = TopLevel.GetTopLevel(this)?.ClientSize ?? default;
            width = fallback.Width;
            height = fallback.Height;
        }

        bool compact = width < 1120 || height < 620;
        bool compactHeight = height < 760;
        bool shortViewport = height <= 580;
        SetClass("compact", compact);
        SetClass("compact-height", compactHeight);
        SetClass("short-viewport", shortViewport);

        BrandColumn.IsVisible = !compact;
        CompactBrand.IsVisible = compact && !shortViewport;
        LoginLayout.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "1.05*,1*");
        LoginLayout.ColumnSpacing = compact ? 0 : 44;
        LoginLayout.Margin = shortViewport ? new Thickness(10, 8) :
            compactHeight ? new Thickness(12, 10) :
            compact ? new Thickness(20, 18) : new Thickness(48, 36);
        LoginCard.Padding = shortViewport ? new Thickness(12) :
            compactHeight ? new Thickness(16) :
            compact ? new Thickness(22, 24) : new Thickness(30);
        Grid.SetColumn(LoginCard, compact ? 0 : 1);

        LoginCardStack.Spacing = shortViewport ? 6 : compactHeight ? 8 : 16;
        StartupHeaderStack.Spacing = shortViewport ? 3 : compactHeight ? 3 : 6;
        StartupEyebrow.FontSize = shortViewport ? 10 : compactHeight ? 11 : 12;
        StartupTitle.FontSize = shortViewport ? 24 : compactHeight ? 26 : 30;
        StartupTitle.LineHeight = shortViewport ? 28 : compactHeight ? 31 : double.NaN;
        StartupSubtitle.FontSize = shortViewport ? 12 : compactHeight ? 12.5 : 13;
        StartupSubtitle.LineHeight = shortViewport ? 17 : compactHeight ? 18 : 21;
        StartupServerBlock.Spacing = shortViewport ? 2 : compactHeight ? 3 : 5;
        StartupPinBlock.Spacing = shortViewport ? 2 : compactHeight ? 3 : 5;
        StartupSecondaryActions.Spacing = shortViewport ? 4 : compactHeight ? 6 : 8;
        StartupSecondaryActions.Margin = shortViewport ? default :
            compactHeight ? new Thickness(0, 1, 0, 0) : new Thickness(0, 2, 0, 0);
        StartupFootnote.FontSize = compactHeight ? 10.5 : 11;
        StartupFootnote.LineHeight = compactHeight ? 15 : 17;
        StartupFootnote.IsVisible = !shortViewport;
        StartupPinHint.IsVisible = !shortViewport;
        StartupPresetHint.IsVisible = !compactHeight;
        StartupPresetCard.Padding = compactHeight ? new Thickness(12) : new Thickness(14);
        StartupFeedback.Padding = compactHeight ? new Thickness(10, 7) : new Thickness(12, 9);
        StartupFeedbackText.FontSize = compactHeight ? 12.5 : 13;
        StartupFeedbackText.LineHeight = compactHeight ? 18 : 20;
        StartupConnectButton.Height = shortViewport ? 44 : compactHeight ? 46 : 48;
        StartupConnectButton.MinHeight = 44;

        double inputHeight = compactHeight ? 44 : 48;
        StartupServerBox.MinHeight = inputHeight;
        StartupSchoolCodeBox.MinHeight = inputHeight;
        StartupLoginCodeBox.MinHeight = inputHeight;
        StartupPinBox.MinHeight = inputHeight;
    }

    private void SetClass(string name, bool active)
    {
        if (active)
        {
            if (!LoginRoot.Classes.Contains(name)) LoginRoot.Classes.Add(name);
        }
        else LoginRoot.Classes.Remove(name);
    }

    private static void FocusAndSelect(TextBox box)
    {
        if (box.Focus(NavigationMethod.Tab))
        {
            box.SelectAll();
            box.BringIntoView();
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (!IsEffectivelyVisible || _model is not { StartupLoginOpen: true } model) return;
        if (args.Key == Key.Escape)
        {
            if (model.Back()) args.Handled = true;
            return;
        }
        if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None) return;
        if (args.Source is Button) return;
        if (args.Source is TextBox editor && IsComposing(editor)) return;
        if (!model.ConnectNoticesCommand.CanExecute(null)) return;
        model.ConnectNoticesCommand.Execute(null);
        args.Handled = true;
    }

    private static bool IsComposing(TextBox editor) =>
        editor.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => presenter.PreeditText is { Length: > 0 });

    private void ToggleTouchKeyboard(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window) return;
        TextBox[] fields = [StartupServerBox, StartupSchoolCodeBox, StartupLoginCodeBox, StartupPinBox];
        TextBox? fallback = fields.FirstOrDefault(box => box.IsEffectivelyVisible && box.IsEffectivelyEnabled &&
            !box.IsReadOnly && string.IsNullOrEmpty(box.Text)) ??
            fields.FirstOrDefault(box => box.IsEffectivelyVisible && box.IsEffectivelyEnabled && !box.IsReadOnly);
        window.RequestTouchKeyboardToggleForEditor(fallback ?? StartupPinBox);
    }

    private async void ImportPresetClicked(object? sender, RoutedEventArgs args)
    {
        if (_model is not { StartupLoginOpen: true } model) return;
        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            model.SetStartupImportFailure("当前窗口无法打开文件选择器。");
            return;
        }
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入学校配置文件",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("学校配置文件")
                    {
                        Patterns = ["*.np-school.json", "*.json"]
                    }
                ]
            });
            if (files.Count == 0) return;
            Uri? path = files[0].Path;
            if (path is null || !path.IsFile)
            {
                model.SetStartupImportFailure("请选择本机上的学校配置文件。");
                return;
            }
            model.TryImportStartupPreset(path.LocalPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or OperationCanceledException or
            NotSupportedException)
        {
            model.SetStartupImportFailure("无法读取学校配置文件，请检查文件权限和路径。");
        }
    }
}

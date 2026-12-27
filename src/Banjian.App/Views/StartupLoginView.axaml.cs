using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Banjian.Views;

internal sealed partial class StartupLoginView : UserControl
{
    private Thickness _accessInset;

    public StartupLoginView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateDensity();
    }

    internal void FocusInitial() => Fields.FocusInitial();

    internal void AvoidKeyboard(Rect overlap, bool docked, Size client)
    {
        var inset = Fields.KeyboardInsets(overlap, docked, client);
        if (_accessInset == inset) return;
        _accessInset = inset;
        UpdateDensity();
        Fields.RevealEditor();
    }

    private void UpdateDensity()
    {
        bool keyboard = _accessInset != default;
        bool wide = Bounds.Width >= 1050 && Bounds.Height >= 590;
        bool tight = Bounds.Height < 570 || keyboard;
        if (BrandColumn.IsVisible != wide)
        {
            BrandColumn.IsVisible = wide;
            LoginLayout.ColumnDefinitions = new ColumnDefinitions(wide ? "0.82*,1*" : "*");
            Grid.SetColumn(LoginCard, wide ? 1 : 0);
        }
        LoginLayout.MaxHeight = keyboard ? double.PositiveInfinity : 630;
        // Keep horizontal geometry stable while a floating keyboard moves.
        double x = Bounds.Height < 570 ? 8 : 24;
        double y = tight ? 8 : 24;
        LoginLayout.Margin = new Thickness(x, y + _accessInset.Top, x, y + _accessInset.Bottom);
        LoginCard.Padding = new Thickness(Bounds.Height < 570 ? 12 : 24, tight ? 12 : 24);
        TitleText.FontSize = tight ? 22 : 26;
        SessionNote.IsVisible = !tight;
    }

    private void ToggleTouchKeyboard(object? sender, RoutedEventArgs args) => Fields.ToggleKeyboard();

    private async void ImportPresetClicked(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel { StartupLoginOpen: true } model) return;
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

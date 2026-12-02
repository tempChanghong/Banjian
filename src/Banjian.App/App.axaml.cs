using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Banjian.Views;

namespace Banjian;

internal sealed partial class App : Application
{
    public required string Profile { get; init; }
    public BoardPresentation Presentation { get; init; }
    public bool EntryPreview { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(Presentation)
            {
                DataContext = EntryPreview ? SchoolEntryPreview.CreateBoard(Profile) : new BoardViewModel(Profile)
            };
        base.OnFrameworkInitializationCompleted();
    }
}

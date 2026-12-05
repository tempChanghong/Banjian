using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Banjian.Views;

namespace Banjian;

internal sealed partial class App : Application
{
    public required string Profile { get; init; }
    public BoardPresentation Presentation { get; init; }
    public bool EntryPreview { get; init; }
    internal StudyCompanionSession? StudyCompanion { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (StudyCompanion is { } study)
            {
                var window = new StudyCompanionWindow(study);
                if (window.TryPlace())
                    desktop.MainWindow = window;
                else
                    Dispatcher.UIThread.Post(() => desktop.Shutdown(2));
            }
            else
            {
                desktop.MainWindow = new MainWindow(Presentation)
                {
                    DataContext = EntryPreview ? SchoolEntryPreview.CreateBoard(Profile) : new BoardViewModel(Profile)
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

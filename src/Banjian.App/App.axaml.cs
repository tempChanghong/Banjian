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
    internal bool IsAlternateProfile { get; init; }
    public bool EntryPreview { get; init; }
    public StartupLoginPolicy StartupPolicy { get; init; } = StartupLoginPolicy.Auto;
    internal StudyCompanionSession? StudyCompanion { get; init; }
    internal StudyEditSession? StudyEdit { get; init; }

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
            else if (StudyEdit is { } editSession)
            {
                var window = new MainWindow(Presentation)
                {
                    DataContext = new BoardViewModel(Profile, null, null, TimeProvider.System,
                        startup: new StartupSchoolContext(StartupPolicy), studyDate: editSession.Frame.Date)
                };
                if (window.ConfigureForStudyEdit(editSession))
                    desktop.MainWindow = window;
                else
                    Dispatcher.UIThread.Post(() => desktop.Shutdown(2));
            }
            else if (EntryPreview)
            {
                var window = new MainWindow(Presentation)
                {
                    Title = "班笺 · 离线预览",
                    DataContext = Presentation == BoardPresentation.Preview
                        ? SchoolEntryPreview.CreateDesignBoard(Profile)
                        : SchoolEntryPreview.CreateBoard(Profile)
                };
                window.FitToWorkArea();
                desktop.MainWindow = window;
            }
            else
            {
                var window = new MainWindow(Presentation)
                {
                    // Only the default, independent desktop is eligible for borrowing by NPEduTools.
                    Title = IsAlternateProfile ? "班笺 · 独立配置" : "班笺",
                    DataContext = new BoardViewModel(Profile, null, null, TimeProvider.System,
                        startup: new StartupSchoolContext(StartupPolicy))
                };
                window.FitToWorkArea();
                desktop.MainWindow = window;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

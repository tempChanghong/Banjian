using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Banjian.Views;

internal sealed partial class ReaderSteps : UserControl
{
    public ReaderSteps() => InitializeComponent();

    private void Move(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel model) return;
        bool forward = sender == Next;
        model.MoveReader(forward ? 1 : -1);
        if (sender is Button { IsEffectivelyEnabled: false })
            (forward ? Previous : Next).Focus(NavigationMethod.Tab);
    }
}

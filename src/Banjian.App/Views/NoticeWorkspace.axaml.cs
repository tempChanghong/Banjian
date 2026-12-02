using Avalonia.Controls;

namespace Banjian.Views;

internal sealed partial class NoticeWorkspace : UserControl
{
    public NoticeWorkspace() => InitializeComponent();

    internal void FocusNotices(bool returningFromConnection)
    {
        if (returningFromConnection) OpenConnection.Focus();
        else ReturnToBoard.Focus();
    }

    internal void FocusConnection() => ConnectionHeading.Focus();
}

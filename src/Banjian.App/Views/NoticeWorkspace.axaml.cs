using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Banjian.Views;

internal sealed partial class NoticeWorkspace : UserControl
{
    public static readonly FuncMultiValueConverter<object, bool> SameNoticeId = new(
        (IReadOnlyList<object?> values) => values.Count == 2 &&
            values[0] is string id && string.Equals(id, values[1] as string, StringComparison.Ordinal));

    public NoticeWorkspace() => InitializeComponent();

    internal Grid MotionPanel => NoticeMotionPanel;
    internal Border Frame => NoticeFrame;

    internal void FocusNotices(bool returningFromConnection)
    {
        if (returningFromConnection) OpenConnection.Focus();
        else ReturnToBoard.Focus();
    }

    internal void FocusConnection() => ConnectionHeading.Focus();
}

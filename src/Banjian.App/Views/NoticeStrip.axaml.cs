using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Banjian.Views;

internal sealed partial class NoticeStrip : UserControl
{
    public static FuncValueConverter<string, string> SingleLineTitle { get; } =
        new(title => title?.ReplaceLineEndings(" ") ?? string.Empty);

    public NoticeStrip()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            bool wide = Bounds.Width >= 1040;
            Classes.Set("wide", wide);
            Heading.FontSize = wide ? 19 : 13;
            NoticeSymbol.IsVisible = wide;
        };
    }
}

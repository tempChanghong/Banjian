namespace Banjian.Core;

public readonly record struct BoardLayout(int Columns, double EntryWidth, double KeyboardInset)
{
    public bool Split => EntryWidth > 0;

    public static BoardLayout Calculate(double width, double height, bool editing, double keyboardInset, bool keyboardOpen)
    {
        const double pane = 430;
        keyboardInset = Math.Clamp(keyboardInset, 0, Math.Max(0, height - 200));
        bool split = editing && !keyboardOpen && width >= 1440 && height >= 680;
        double usableBoardWidth = Math.Max(0, width - (split ? pane + 16 : 0) - 56);
        // Port the existing screen's minimum readable card width approach to DIPs.
        const int gap = 16;
        const int minimumCardWidth = 370;
        int columns = Math.Clamp((int)Math.Floor((usableBoardWidth + gap) / (minimumCardWidth + gap)), 1, 3);
        return new(columns, split ? pane : 0, keyboardInset);
    }
}

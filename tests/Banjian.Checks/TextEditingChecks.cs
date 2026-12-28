using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Views;

internal static class TextEditingChecks
{
    // Synthetic input and a private clipboard. Never touch the teacher's clipboard or pointer.
    public static void Run(string profile)
    {
        AppBuilder.Configure(() => new Banjian.App { Profile = profile }).UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        const string body = "完成练习册第3题，82–83 页\nT14,16,17 Reading B";
        var box = new ClassroomTextBox
        {
            Classes = { "classroom-field" }, AcceptsReturn = true, FontSize = 23, Text = body,
            VerticalAlignment = VerticalAlignment.Top, Height = 150
        };
        var window = new Window { Width = 650, Height = 340, Content = box };
        window.Show();
        Pump();
        var text = box.GetVisualDescendants().OfType<TextPresenter>().Single();
        var menu = (Flyout)box.ContextFlyout!;
        var strip = (StackPanel)menu.Content!;
        var actions = strip.Children.Cast<Button>().ToDictionary(b => (string)b.Content!);
        var clipboard = window.Clipboard!;
        Point At(string token)
        {
            int index = body.IndexOf(token, StringComparison.Ordinal);
            var hit = text.TextLayout.HitTestTextPosition(index);
            return text.TranslatePoint(new(hit.Left + 2, hit.Center.Y), window)!.Value;
        }
        void Click(Point point, MouseButton button = MouseButton.Left)
        {
            window.MouseDown(point, button);
            window.MouseUp(point, button);
            Pump();
        }
        void Press(string label)
        {
            var button = actions[label];
            Click(button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, window)!.Value);
        }
        void Ctrl(Key key)
        {
            window.KeyPress(key, RawInputModifiers.Control, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.Control, PhysicalKey.None, null);
            Pump();
        }
        try
        {
            Check(!ClassroomTextBox.HasClipboardText(() => throw new System.Runtime.InteropServices.ExternalException())
                .GetAwaiter().GetResult(), "A locked clipboard leaves paste unavailable");
            foreach (var (hit, word) in new[] { ("习", "练习册"), ("3题", "第3题"), ("82", "82–83 页"),
                ("14", "T14"), ("16", "16"), ("17", "17"), ("ead", "Reading"), ("B", "B") })
            {
                var p = At(hit);
                Click(p);
                Click(p);
                Check(box.SelectedText == word, $"Double-click selects {word} alone");
            }
            Click(At("完"));
            Check(box.SelectedText == "", "Single click outside the range restores a caret");
            window.MouseDown(At("练"), MouseButton.Left);
            window.MouseMove(At("Reading"), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At("Reading"), MouseButton.Left);
            Pump();
            string selection = box.SelectedText;
            Check(selection.Contains('\n') && selection.Contains("16"), "Mouse drag selects across lines");
            Click(At("3题"), MouseButton.Right);
            Check(menu.IsOpen && !actions["粘贴"].IsEnabled && actions["剪切"].IsEnabled &&
                actions.Values.All(b => b.Bounds.Width >= 44 && b.Bounds.Height >= 44),
                "Chinese menu has touch sized actions and disables empty paste");
            Press("复制");
            Check(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == selection && box.Text == body, "Copy keeps the draft");
            Click(At("3题"), MouseButton.Right);
            Press("剪切");
            Check(!box.Text!.Contains("练习册"), "Cut removes only the selected text");
            Click(At("完"), MouseButton.Right);
            Press("撤销");
            Check(box.Text == body, "Undo restores the full draft");
            Ctrl(Key.A);
            Ctrl(Key.C);
            Ctrl(Key.X);
            Check(string.IsNullOrEmpty(box.Text), "Ctrl+A/C/X selects, copies and cuts");
            Ctrl(Key.V);
            Check(box.Text == body, "Ctrl+V pastes all copied lines");
            Ctrl(Key.Z);
            Check(string.IsNullOrEmpty(box.Text), "Ctrl+Z undoes paste");
            Ctrl(Key.Y);
            Check(box.Text == body, "Ctrl+Y redoes paste");
            box.SelectAll();
            Click(At("练"), MouseButton.Right);
            Press("粘贴");
            Check(box.Text == body && box.SelectedText.Length == 0, "Menu paste replaces the current selection");
            box.IsReadOnly = true;
            box.SelectAll();
            Click(At("练"), MouseButton.Right);
            Check(actions["复制"].IsEnabled && !actions["剪切"].IsEnabled && !actions["粘贴"].IsEnabled &&
                !actions["全选"].IsEnabled, "Read-only drafts allow copying only");
            menu.Hide();
            box.IsReadOnly = false;
            clipboard.SetTextAsync("keep").GetAwaiter().GetResult();
            box.PasswordChar = '●';
            box.SelectAll();
            Click(At("练"), MouseButton.Right);
            box.Copy();
            box.Cut();
            Check(!actions["复制"].IsEnabled && !actions["剪切"].IsEnabled && box.Text == body &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "keep", "PIN cannot be cut or copied");
            menu.Hide();
            box.PasswordChar = default;
            box.ClearSelection();
            Pump();
            var from = At("习");
            var touch = window.TouchBegin(from);
            window.TouchEnd(touch, from);
            touch = window.TouchBegin(from);
            window.TouchEnd(touch, from);
            Pump();
            Check(box.SelectedText == "练习册" && menu.IsOpen, "Touch double tap selects one classroom word");
            var outside = At("页");
            touch = window.TouchBegin(outside);
            window.TouchEnd(touch, outside);
            Pump();
            Check(box.SelectedText.Length == 0 && !menu.IsOpen && box.CaretIndex == body.IndexOf('页'),
                $"One tap outside dismisses the menu and places the caret ({box.CaretIndex}, {box.SelectedText.Length}, {menu.IsOpen})");
            var finger = window.TouchBegin(from);
            using (var timeout = new CancellationTokenSource(1200)) Dispatcher.UIThread.MainLoop(timeout.Token);
            window.TouchEnd(finger, from);
            Pump();
            var handles = window.GetVisualDescendants().OfType<TextSelectionHandle>().Where(h => h.IsEffectivelyVisible).ToArray();
            Check(menu.IsOpen && box.SelectedText == "练习册" && handles.Length == 2 &&
                handles.All(h => h.Bounds.Width >= 44 && h.Bounds.Height >= 44), "Touch hold exposes word handles and the menu");
            var end = handles.MaxBy(h => h.Bounds.X)!;
            var grip = end.TranslatePoint(new Point(9, 12), window)!.Value;
            finger = window.TouchBegin(grip);
            window.TouchMove(finger, grip.WithX(grip.X + 12));
            window.TouchMove(finger, grip.WithX(grip.X + 55));
            window.TouchEnd(finger, grip.WithX(grip.X + 55));
            Pump();
            Check(box.SelectedText.StartsWith("练习册", StringComparison.Ordinal) && box.SelectedText.Length > 3,
                "Dragging the selection handle extends the range");
            menu.Hide();
            box.Text = string.Join("\n", Enumerable.Repeat(body, 10));
            box.ClearSelection();
            box.CaretIndex = 0;
            var scroll = box.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.ScrollToHome();
            Pump();
            finger = window.TouchBegin(new Point(70, 110));
            for (int y = 100; y >= 40; y -= 10) { window.TouchMove(finger, new Point(70, y)); Pump(); }
            window.TouchEnd(finger, new Point(70, 40));
            Pump();
            Check(scroll.Offset.Y > 0 && box.SelectedText.Length == 0, $"Single finger scrolls without selection (offset {scroll.Offset.Y}, range {box.SelectionStart}..{box.SelectionEnd})");
        }
        finally { window.Close(); }
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
}

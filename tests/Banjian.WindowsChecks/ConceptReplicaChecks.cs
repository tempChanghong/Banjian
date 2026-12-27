using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static async Task CheckConceptControls(MainWindow window, BoardViewModel model, List<string> checks)
    {
        var clock = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BoardClock");
        var dock = Named<Control>(window, "BoardDock");
        double Midpoint(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, 0), window)!.Value.X;
        Require(Midpoint(clock) > window.ClientSize.Width * .85 && BoundsIn(clock, window).Right <= window.ClientSize.Width &&
                Math.Abs(Midpoint(dock) - window.ClientSize.Width / 2) < 1,
            "Clock stays on the right and the dock spans the board", checks);

        await Invoke(Named<Button>(window, "BoardPreviousDate"));
        Require(model.BoardDockDate == "11/29" && !CardButtons(window).Any() &&
                !Named<Button>(window, "OpenEntry").IsEffectivelyEnabled,
            "Previous day shows its own empty board and cannot write into the demonstration date", checks);
        await Invoke(Named<Button>(window, "BoardToday"));
        Require(model.BoardDockDate == "11/30" && CardButtons(window).Count() == 6,
            "Today returns to the original six assignments", checks);
        await Invoke(Named<Button>(window, "BoardNextDate"));
        Require(model.BoardDockDate == "12/1" && !CardButtons(window).Any(),
            "Next day navigates without paging through assignments", checks);
        await Invoke(Named<Button>(window, "BoardToday"));
        var onePage = Named<Button>(window, "BoardModeOnePage");
        var distance = Named<Button>(window, "BoardModeDistance");
        Require(model.BoardOnePageActive && CurrentMode(onePage) && !CurrentMode(distance),
            "The board starts in one-page mode and highlights its dock tab", checks);
        await Invoke(distance);
        Require(model.BoardDistanceActive && CurrentMode(distance) && !CurrentMode(onePage),
            "Distance mode moves the underline and accessible status to the active touch-sized tab", checks);
        await Invoke(onePage);
        Require(model.BoardOnePageActive && CardButtons(window).Count() == 6 && CurrentMode(onePage) && !CurrentMode(distance),
            "One page restores the full board and carries the current mode marker", checks);

        static bool CurrentMode(Button tab) =>
            tab.Bounds is { Width: >= 48, Height: >= 48 } &&
            AutomationProperties.GetItemStatus(tab) == "当前模式" &&
            tab.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("mode-indicator") &&
                border.Bounds.Height > 1 && border.Background is ISolidColorBrush { Color.A: > 0 });
    }

    private static async Task ToggleFullScreen(MainWindow window, BoardViewModel model, BoardPresentation presentation)
    {
        if (presentation == BoardPresentation.Ledger)
        {
            await Invoke(Named<Button>(window, "FullScreenToggle"));
            return;
        }
        var display = Named<Button>(window, "DockDisplay");
        await Invoke(display);
        if (display.Flyout is not Flyout { IsOpen: true, Content: Control content } flyout)
            throw new InvalidOperationException("The display control did not open its in-window menu.");
        var toggle = content.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetAutomationId(button) == "FullScreenToggle");
        if (!ReferenceEquals(toggle.Command, model.ToggleBoardFullScreenCommand))
            throw new InvalidOperationException("The full-screen menu item has no real command.");
        await Invoke(toggle);
        flyout.Hide();
        await WaitForLayout();
    }

    private static async Task CaptureConceptView(string profile, string output, List<string> checks)
    {
        var sample = await Open(Path.Combine(profile, "concept"), 1282, 766, BoardPresentation.Spread);
        try
        {
            var view = (Control)Named<ContentControl>(sample.Window, "BoardSurface").Content!;
            sample.Window.Width += 1280 - view.Bounds.Width;
            sample.Window.Height += 720 - view.Bounds.Height;
            await WaitForLayout();
            var clock = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BoardClock");
            var brand = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BoardBrand");
            var subjectName = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "历史");
            bool clockFont = Font(clock, "Century Gothic", "Segoe UI", FontWeight.Bold);
            bool brandFont = Font(brand, "Century Gothic", "Segoe UI", FontWeight.Bold);
            var body = VisibleText(view).First(t => t.Classes.Contains("homework-paragraph"));
            bool bodyFont = Font(body, "MiSans", "Microsoft YaHei", Banjian.Views.BoardTypography.Reading);
            bool subjectFont = Font(subjectName, "MiSans", "Microsoft YaHei", Banjian.Views.BoardTypography.Heading);
            Require(clockFont && clock.FontStyle == FontStyle.Normal && brandFont && brand.FontStyle == FontStyle.Normal && subjectFont && bodyFont,
                "Reference typography selects the available primary faces or readable Windows fallbacks", checks);
            var fallback = new TextBlock
            {
                Text = "完成练习册", FontFamily = new FontFamily("Banjian Missing Face, Microsoft YaHei UI"),
                FontWeight = FontWeight.Normal, FontSize = body.FontSize
            };
            fallback.Measure(Size.Infinity);
            var fallbackRuns = fallback.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToArray();
            Require(fallbackRuns.Length > 0 && fallbackRuns.All(run => run.GlyphRun.GlyphTypeface.FamilyName
                    .StartsWith("Microsoft YaHei", StringComparison.OrdinalIgnoreCase)),
                "An unavailable primary face falls back to legible Windows Chinese text", checks);
            var canvas = Named<Canvas>(sample.Window, "HomeworkCanvas");
            var canvasStart = canvas.TranslatePoint(new Point(), view)!.Value;
            Require(Math.Abs(canvasStart.X - 32) <= 2 && Math.Abs(canvasStart.Y - 122) <= 6 && CoversCanvas(sample.Window),
                "At reference size the shared board starts on the concept inset and below its joined banner", checks);
            var math = CardButtons(sample.Window).Single(button => button.CommandParameter is BoardCard { IsFeatured: true });
            var title = VisibleText(math).Single(text => text.Text == "数学");
            Require(title.TextLayout.TextLines.Count == 1 && WholeTextFits(title, math, sample.Window),
                "The local board shares the horizontal subject heading with the classroom board", checks);
            CheckPolishedDockAndBulletins(sample.Window, checks, "At reference size");

            var previousTime = clock.Text;
            clock.Text = "16:42";
            double scale = sample.Window.RenderScaling;
            var pixels = new PixelSize((int)Math.Round(view.Bounds.Width * scale), (int)Math.Round(view.Bounds.Height * scale));
            using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, "concept-native-board.png"), new PngBitmapEncoderOptions());
            clock.Text = previousTime;
        }
        finally { sample.Window.Close(); }

        var narrow = await Open(Path.Combine(profile, "concept-narrow"), 840, 600, BoardPresentation.Spread);
        try
        {
            CheckPolishedDockAndBulletins(narrow.Window, checks, "At 840×600 DIP");
            await Snapshot(narrow.Window, output, "polished-board-840x600.png");
            await CheckDockMenus(narrow.Window, narrow.Model, output, checks);
            await ResizeTestViewport(narrow.Window, 820, 540, CloakWindows);
            CheckPolishedDockAndBulletins(narrow.Window, checks, "At minimum desktop width with window borders");
        }
        finally { narrow.Window.Close(); }
    }

    private static void CheckPolishedDockAndBulletins(Window window, List<string> checks, string viewport)
    {
        var dock = Named<Control>(window, "BoardDock");
        var dockRect = new Rect(dock.TranslatePoint(new Point(), window)!.Value, dock.Bounds.Size);
        var buttons = dock.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
            .Select(b => new Rect(b.TranslatePoint(new Point(), window)!.Value, b.Bounds.Size))
            .OrderBy(rect => rect.X).ToArray();
        Require(buttons.Length == 11 && buttons.All(rect => rect.Width >= 48 && rect.Height >= 48 &&
                Math.Abs(rect.Center.Y - dockRect.Center.Y) <= 1) &&
                buttons.Zip(buttons.Skip(1)).All(pair => pair.Second.X - pair.First.Right >= 3) &&
                buttons[0].Left >= dockRect.Left - 1 && buttons[^1].Right <= dockRect.Right + 1 &&
                Math.Abs(dockRect.Center.X - window.ClientSize.Width / 2) < 1 &&
                dockRect.Y >= CanvasBounds(window).Bottom,
            $"{viewport} side recall, modes, dates, notices, tools, display, connection and entry fit one row", checks);

        foreach (string id in new[] { "BoardPreviousDate", "BoardNextDate" })
        {
            var button = Named<Button>(window, id);
            var icon = button.GetVisualDescendants().OfType<ClassroomIcon>().Single();
            Require(AutomationProperties.GetName(button) == (id == "BoardPreviousDate" ? "前一天" : "后一天") &&
                icon is { IsEffectivelyVisible: true, IsHitTestVisible: false, Focusable: false,
                    Data.Bounds: { Width: > 0, Height: > 0 } } &&
                Math.Abs(BoundsIn(icon, button).Center.X - button.Bounds.Width / 2) <= 1,
                $"{viewport} {id} has a centered icon and accessible name", checks);
        }
        foreach (string id in new[] { "DockNotices", "DockTools", "DockDisplay" })
        {
            var button = Named<Button>(window, id);
            var icon = button.GetVisualDescendants().OfType<ClassroomIcon>().Single();
            Require(!string.IsNullOrEmpty(AutomationProperties.GetName(button)) &&
                ToolTip.GetTip(button) is string tip && tip == AutomationProperties.GetName(button) &&
                button.Bounds is { Width: >= 44, Height: >= 44 } &&
                icon is { IsEffectivelyVisible: true, IsHitTestVisible: false, Focusable: false, Data: not null } &&
                Math.Abs(BoundsIn(icon, button).Center.X - button.Bounds.Width / 2) <= 1,
                $"{viewport} {id} has a centered icon, readable tooltip and accessible name", checks);
        }

        var headers = window.GetVisualDescendants().OfType<TextBlock>().Where(t =>
            t.IsEffectivelyVisible && t.Classes.Contains("board-front-title")).ToArray();
        var grounds = headers.Select(t => t.GetVisualAncestors().OfType<Border>()
            .Select(border => border.Background).OfType<ISolidColorBrush>()
            .First(brush => brush.Color.A == 255).Color).ToArray();
        bool highContrast = headers.Length == 2 && grounds[0] != grounds[1] &&
            headers.Select((text, index) => (text.Foreground as ISolidColorBrush, Background: grounds[index]))
                .All(pair => pair.Item1 is { } ink && Contrast(ink.Color, pair.Background) >= 7);
        Require(highContrast, $"{viewport} correction and notice use distinct fills and high-contrast headings", checks);

        static double Contrast(Color foreground, Color background)
        {
            double a = Luminance(foreground), b = Luminance(background);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }
    }

    private static async Task CheckDockMenus(MainWindow window, BoardViewModel model, string output, List<string> checks)
    {
        async Task<(Flyout Flyout, Control Panel)> Open(string id, string imageName)
        {
            var button = Named<Button>(window, id);
            var flyout = (Flyout)button.Flyout!;
            flyout.ShowAt(button);
            await WaitForLayout();
            var content = (Control)flyout.Content!;
            var presenter = content.GetVisualAncestors().OfType<FlyoutPresenter>().First();
            var rows = content.GetVisualDescendants().OfType<Button>().Where(row => row.IsEffectivelyVisible).ToArray();
            Require(flyout.IsOpen && presenter.Background is ISolidColorBrush { Color.R: < 70 } &&
                    presenter.CornerRadius.TopLeft == 14 && rows.Length > 0 &&
                    rows.All(row => row.Bounds.Width >= 48 && row.Bounds.Height >= 48),
                $"{id} opens the actual shared dark presenter with touch-sized menu rows", checks);
            double scale = TopLevel.GetTopLevel(presenter)!.RenderScaling;
            var pixels = new PixelSize((int)Math.Ceiling(presenter.Bounds.Width * scale),
                (int)Math.Ceiling(presenter.Bounds.Height * scale));
            using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
            bitmap.Render(presenter);
            bitmap.Save(Path.Combine(output, imageName), new PngBitmapEncoderOptions());
            return (flyout, content);
        }

        var tools = await Open("DockTools", "classroom-tools-840x600.png");
        tools.Flyout.Hide();

        var display = await Open("DockDisplay", "display-text-standard-840x600.png");
        Button Item(Control panel, string id) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == id);
        bool IsMarked(Button row) => row.Classes.Contains("selected") &&
            row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(mark => mark.IsEffectivelyVisible);
        const string standardId = "DockDistanceTextStandard";
        const string largeId = "DockDistanceTextLarge";
        var standard = Item(display.Panel, standardId);
        var large = Item(display.Panel, largeId);
        Require(display.Panel.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible)
                    .All(row => AutomationProperties.GetAutomationId(row) is standardId or largeId or "FullScreenToggle" or "DockSideLeft" or "DockSideRight") &&
                IsMarked(Item(display.Panel, "DockSideRight")) && !IsMarked(Item(display.Panel, "DockSideLeft")) &&
                IsMarked(standard) && !IsMarked(large),
            "Display offers text size, dock side and fullscreen, initially marking standard and right", checks);
        Require(large.Focus(), "The larger distance text option accepts keyboard focus", checks);
        await Invoke(large);
        Require(model.BoardOnePageActive && model.BoardDistanceLargeActive && display.Flyout.IsOpen && large.IsFocused &&
                IsMarked(large) && !IsMarked(standard),
            "Choosing larger distance text leaves one-page mode active and keeps the flyout and focus in place", checks);
        display.Flyout.Hide();
        display = await Open("DockDisplay", "display-text-large-840x600.png");
        Require(IsMarked(Item(display.Panel, largeId)) && !IsMarked(Item(display.Panel, standardId)),
            "Reopening the display menu marks the chosen distance text size", checks);
        await Invoke(Item(display.Panel, standardId));
        foreach (bool left in new[] { true, false })
        {
            await Invoke(Item(display.Panel, left ? "DockSideLeft" : "DockSideRight"));
            var entry = Named<Button>(window, "OpenEntry");
            var dock = Named<Control>(window, "BoardDock");
            var edge = BoundsIn(entry, dock);
            var previous = BoundsIn(Named<Button>(window, "BoardPreviousDate"), dock);
            var today = BoundsIn(Named<Button>(window, "BoardToday"), dock);
            var next = BoundsIn(Named<Button>(window, "BoardNextDate"), dock);
            Require(model.DockLeft == left && !display.Flyout.IsOpen && Named<Button>(window, "DockDisplay").IsFocused &&
                    (left ? Math.Abs(edge.Left) < 1 : Math.Abs(edge.Right - dock.Bounds.Width) < 1) &&
                    previous.Right < today.Left && today.Right < next.Left,
                $"Dock left={left} anchors entry at the edge, restores focus and preserves chronological dates", checks);
            CheckPolishedDockAndBulletins(window, checks, $"Dock left={left}");
            if (!left) break;
            await Invoke(entry);
            await WaitForNotice(() => model.EntryOpen && !window.IsQuickEntryAnimating);
            var composer = window.GetVisualDescendants().OfType<LiveHomeworkComposer>().Single();
            Require(BoundsIn(composer, window).Left < 4, "Entry opens against the same left edge", checks);
            var save = BoundsIn(Named<Button>(window, "LivePublish"), composer);
            var close = BoundsIn(Named<Button>(window, "LiveCloseEditor"), composer);
            var keyboard = BoundsIn(Named<Button>(window, "LiveToggleKeyboard"), composer);
            Require(save.Left is >= 0 and <= 24 && save.Right + 4 <= close.Left && close.Right + 4 <= keyboard.Left &&
                    new[] { save, close, keyboard }.All(rect => rect.Width >= 48 && rect.Height >= 48),
                "On the left, save stays in the corner, separated from close and keyboard", checks);
            await Snapshot(window, output, "entry-left-840x600.png");
            await Invoke(SubjectButton(window, "数学"));
            var change = Named<Button>(window, "LiveSwitchDestination");
            var words = Named<ItemsControl>(window, "LiveQuickInput");
            words.BringIntoView();
            await WaitForLayout();
            var visibleForm = BoundsIn(Named<ScrollViewer>(window, "LiveFormScroll"), window).Inflate(1);
            Require(BoundsIn(change, window).Right <= BoundsIn(words, window).Left &&
                    visibleForm.Contains(BoundsIn(words, window)) && visibleForm.Contains(BoundsIn(change, window)) &&
                    words.GetVisualDescendants().OfType<Button>().Count(b => b.Bounds is { Width: >= 48, Height: >= 48 }) == 12,
                "Both rows of quick words fit together with the switch on the left in the narrow form", checks);
            await Snapshot(window, output, "quick-words-left.png");
            model.Back();
            await WaitForNotice(() => !model.EntryOpen && !window.IsQuickEntryAnimating);
            display = await Open("DockDisplay", "display-left-840x600.png");
            Require(IsMarked(Item(display.Panel, "DockSideLeft")) && !IsMarked(Item(display.Panel, "DockSideRight")),
                "Display marks only the selected left side", checks);
        }
    }

    private static double Luminance(Color color)
    {
        static double Linear(double channel) => channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
        return .2126 * Linear(color.R / 255.0) + .7152 * Linear(color.G / 255.0) + .0722 * Linear(color.B / 255.0);
    }

    private static bool Font(TextBlock text, string family, string fallback, FontWeight weight)
    {
        var runs = text.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToArray();
        if (text.FontWeight != weight || runs.Length == 0) return false;
        var faces = runs.Select(run => run.GlyphRun.GlyphTypeface).ToArray();
        Console.WriteLine($"{text.Name ?? text.Text}: {string.Join(", ", faces.Select(face => $"{face.FamilyName} {face.Weight}"))}");
        // Validate the family list used for this script, then check the actual Windows glyphs.
        // Some Century Gothic installations expose the bold face as DemiBold.
        bool primaryAvailable = FontManager.Current.SystemFonts.Any(font =>
            string.Equals(font.Name, family, StringComparison.OrdinalIgnoreCase));
        return text.FontFamily.Name.StartsWith(family, StringComparison.OrdinalIgnoreCase) &&
            faces.All(face => (face.FamilyName.StartsWith(family, StringComparison.OrdinalIgnoreCase) ||
                !primaryAvailable && face.FamilyName.StartsWith(fallback, StringComparison.OrdinalIgnoreCase)) &&
                (weight == Banjian.Views.BoardTypography.Reading ? (int)face.Weight is >= 305 and <= 450 : (int)face.Weight >= 500));
    }
}

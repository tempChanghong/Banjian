using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckBoardLayoutRoundOne(string output)
    {
        if (!CloakWindows)
            throw new InvalidOperationException("Set BANJIAN_WINDOWS_CHECKS_CLOAK=1 before running this non-activating check.");

        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var frames = new Dictionary<string, BoardTypography>();
        string? error = null;
        Dispatcher.UIThread.Post(async () =>
        {
            var model = SchoolEntryPreview.CreateBoard(profile);
            var window = new MainWindow(BoardPresentation.Spread) { DataContext = model, Width = 1280, Height = 720 };
            try
            {
                nint handle = CloakBeforeShow(window);
                window.Show();
                await WaitForLayout();
                Require(model.SyncLabel == "录入预览", "Opened the production recording preview with disposable samples", checks);
                await CheckCardActions(window, model);
                var compact = await Capture(window, "preview-1280x720");
                await CheckReference(model, compact, 1280, 720);

                window.Width = 840;
                window.Height = 600;
                await WaitForLayout();
                var narrow = await Capture(window, "preview-840x600");
                await CheckReference(model, narrow, 840, 600);
                await CheckBrandFallback(window, "brand-fallback-840x600");

                await CheckRoomyViewports(window, model);
                window.Width = 1280;
                window.Height = 720;
                await WaitForLayout();

                await Invoke(Named<Button>(window, "BoardModeOnePage"));
                await WaitForNotice(() => !window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().IsBoardAnimating);
                var occupied = CanvasBounds(window);
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                await WaitForNotice(() => !window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().IsBoardAnimating);
                var empty = CanvasBounds(window);
                var headline = VisibleNamedText(window, "BoardEmptyHeadline");
                var center = headline.TranslatePoint(new Point(headline.Bounds.Width / 2, headline.Bounds.Height / 2), window);
                Require(headline.Text == model.BoardEmptyText && !CardButtons(window).Any() &&
                        Math.Abs(occupied.Width - empty.Width) < 1 && Math.Abs(occupied.Bottom - empty.Bottom) < 1 &&
                        center is { } point && Math.Abs(point.X - empty.Center.X) < 2 &&
                        point.Y >= empty.Y + empty.Height * .25 && point.Y <= empty.Y + empty.Height * .6,
                    "A confirmed empty day uses the same board width and lower edge, with its status in the visual center", checks);
                await Snapshot(window, output, "preview-empty.png");
                Require(IsCloaked(window, handle), "No test window was brought to the foreground", checks);
            }
            catch (Exception exception)
            {
                error = exception.ToString();
                Console.Error.WriteLine(error);
                if (window.IsVisible) await Snapshot(window, output, "failure.png");
            }
            finally
            {
                window.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "passed" : "failed", checks, frames, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task CheckCardActions(MainWindow window, BoardViewModel model)
        {
            // Keep the six-subject fixture's full texts and type sizes when reserving the touch targets.
            foreach (var (width, height, minimumFull, minimumSize) in new[]
            {
                (840, 600, 5, 18), (900, 600, 5, 20), (960, 600, 5, 20), (1024, 600, 4, 20),
                (1080, 610, 6, 18), (1152, 648, 6, 20), (1366, 768, 6, 22), (1440, 900, 6, 28),
                (1706, 1018, 6, 33), (1280, 720, 6, 22)
            })
            {
                await ResizeTestViewport(window, width, height, CloakWindows);
                await WaitForLayout();
                var layout = ReadTypography(window);
                int full = layout.Slots.Count(slot => !slot.Preview);
                Require(layout.InkFits && layout.Pages == 1 && layout.Slots.Length == 6 && full >= minimumFull &&
                    layout.BodySizes.Min() >= minimumSize,
                    $"{width}×{height}: one page, {full} complete assignments, {layout.BodySizes.Min()} DIP", checks);
                CheckActionClearance(window, checks, expected: 12);
                if (width >= 1440)
                {
                    foreach (var card in CardButtons(window))
                    {
                        var item = (BoardCard)card.CommandParameter!;
                        var title = VisibleText(card).First(t => Text(t) == item.Subject);
                        double center = BoundsIn(title, window).Center.Y;
                        var actions = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                            b.Classes.Contains("homework-card-action") && Equals(b.CommandParameter, item)).ToArray();
                        var deadline = card.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(p => p.Classes.Contains("board-deadline"));
                        Require(actions.Length == 2 && actions.All(a => Math.Abs(BoundsIn(a, window).Center.Y - center) <= 1) &&
                            (!item.HasDeadline || deadline != null && Math.Abs(BoundsIn(deadline, window).Center.Y - center) <= 1),
                            $"{width}: {item.Subject} actions align with the title and inline deadline", checks);
                    }
                }
                if (width == 1706)
                {
                    var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                    var tails = CardButtons(window).Select(card => card.Bounds.Height -
                        ((Control)card.Content!).DesiredSize.Height - card.Padding.Top - card.Padding.Bottom).ToArray();
                    Require(board.CaptureLayoutReplay().Pages[0].Template == "reference-spread" &&
                            layout.BodySizes.Length == 1 && tails.Min() >= -1 && tails.Max() <= layout.BodySizes[0] * 3.5,
                        $"Six full subjects share a body size with at most {tails.Max():F1} DIP unused below the content", checks);
                    window.Width += 1 / window.RenderScaling;
                    await WaitForLayout();
                    var wider = ReadTypography(window);
                    Require(wider.NativeClient.Width > layout.NativeClient.Width && wider.InkFits &&
                            wider.Pages == 1 && wider.Slots.All(s => !s.Preview) && wider.BodySizes.SequenceEqual(layout.BodySizes) &&
                            wider.Slots.Select(s => s.Subject).SequenceEqual(layout.Slots.Select(s => s.Subject)) &&
                            wider.Slots.Zip(layout.Slots).All(pair => Math.Abs(pair.First.Bounds.X - pair.Second.Bounds.X) <= 2 &&
                                Math.Abs(pair.First.Bounds.Y - pair.Second.Bounds.Y) <= 2),
                        "One extra physical pixel keeps the same type and cuts", checks);
                    await ResizeTestViewport(window, width, height, CloakWindows);
                    await WaitForLayout();
                    model.BoardDistanceCommand.Execute(null);
                    await WaitForLayout();
                    await WaitForNotice(() => !board.IsBoardAnimating);
                    var far = ReadTypography(window);
                    Require(far.InkFits && far.Pages == 1 && far.Slots.Length == 6 && far.Slots.All(s => !s.Preview) &&
                            far.BodySizes.Min() >= layout.BodySizes[0],
                        $"Distance mode keeps six full assignments at {far.BodySizes.Min()} DIP", checks);
                    CheckActionClearance(window, checks, expected: 12);
                    model.BoardOnePageCommand.Execute(null);
                    await WaitForLayout();
                    await WaitForNotice(() => !board.IsBoardAnimating);
                }
                if (width == 840)
                {
                    var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                    int restored = board.RestoredPlans;
                    foreach (bool far in new[] { true, false, true, false })
                    {
                        (far ? model.BoardSecondaryTabCommand : model.BoardPrimaryTabCommand).Execute(null);
                        await WaitForLayout();
                        await WaitForNotice(() => !board.IsBoardAnimating);
                    }
                    var returned = ReadTypography(window);
                    Require(board.RestoredPlans == restored + 3 && returned.InkFits &&
                            layout.Slots.SequenceEqual(returned.Slots) && layout.BodySizes.SequenceEqual(returned.BodySizes),
                        "Repeated mode switches preserve the narrow preview geometry and type sizes", checks);
                    CheckActionClearance(window, checks, expected: 12);
                    model.SetDockLeft(true);
                    await WaitForLayout();
                    CheckActionClearance(window, checks, expected: 12);
                    model.SetDockLeft(false);
                    await WaitForLayout();
                }
            }
        }

        async Task CheckRoomyViewports(MainWindow window, BoardViewModel model)
        {
            var surface = Named<ContentControl>(window, "BoardSurface");
            var spread = (BoardSpread)surface.Content!;
            var compactSize = new Size(1280, 720);
            var roomySize = new Size(1920, 1050);
            var client = window.ClientSize;
            var chrome = new Size(client.Width - spread.Bounds.Width, client.Height - spread.Bounds.Height);

            // A Canvas arranges its child at its desired size even when Win32 caps the enclosing HWND.
            var viewport = new Canvas();
            try
            {
                surface.Content = viewport;
                viewport.Children.Add(spread);
                var compact = await CaptureViewport(compactSize, "viewport-1280x720");
                var shallow = await CaptureViewport(new Size(1920, 600), "viewport-1920x600");
                var wide = await CaptureViewport(roomySize, "preview-roomy");
                Require(wide.Canvas.Width >= compact.Canvas.Width + 500 && wide.Canvas.Height >= compact.Canvas.Height + 250,
                    $"Roomy typography uses a genuinely larger board ({compact.Canvas.Width:g4}×{compact.Canvas.Height:g4} → " +
                    $"{wide.Canvas.Width:g4}×{wide.Canvas.Height:g4} DIP) inside the same cloaked native window", checks);
                Require(wide.OnePageOutcome == "full" && wide.Slots.Length == 6 && wide.Slots.All(slot => !slot.Preview) &&
                        wide.BodySizes.Min() > compact.BodySizes.Min(),
                    $"Six assignments remain complete and the roomy board grows its minimum body type ({compact.BodySizes.Min():g} → {wide.BodySizes.Min():g} DIP)", checks);
                Require(shallow.Canvas.Width == wide.Canvas.Width && shallow.Canvas.Height <= wide.Canvas.Height - 300 &&
                        shallow.Slots.Select(slot => slot.Subject).SequenceEqual(wide.Slots.Select(slot => slot.Subject)) &&
                        shallow.BodySizes.Min() >= 18 && shallow.BodySizes.Min() <= wide.BodySizes.Min(),
                    $"The wide but shallow board keeps all six subjects in order with readable body type ({shallow.BodySizes.Min():g} DIP)", checks);

                var math = CardButtons(window).Single(button => button.CommandParameter is BoardCard { IsFeatured: true });
                var firstParagraph = math.GetVisualDescendants().OfType<TextBlock>()
                    .First(text => text.IsEffectivelyVisible && text.Classes.Contains("homework-paragraph"));
                Require(firstParagraph.TranslatePoint(default, math) is { } first && first.Y < math.Bounds.Height * .28,
                    "The featured assignment starts near its header as the board grows", checks);
                await CheckBrandFallback(window, "brand-fallback-roomy", spread);

                await Invoke(Named<Button>(window, "BoardModeDistance"));
                var wideDistance = await CaptureViewport(roomySize, "preview-roomy-distance");
                Require(wideDistance.Pages == 1 && wideDistance.Slots.Length == 6 && wideDistance.Slots.All(slot => !slot.Preview) &&
                        wideDistance.BoardSurface == wide.BoardSurface,
                    "Roomy distance mode keeps all six complete assignments on the same measured surface", checks);
                var compactDistance = await CaptureViewport(compactSize, "preview-1280x720-distance");
                Require(wideDistance.BodySizes.Min() > compactDistance.BodySizes.Min(),
                    $"Distance also grows when there is more space ({compactDistance.BodySizes.Min():g} → {wideDistance.BodySizes.Min():g} DIP)", checks);
            }
            finally
            {
                viewport.Children.Remove(spread);
                spread.ClearValue(Control.WidthProperty);
                spread.ClearValue(Control.HeightProperty);
                surface.Content = spread;
                model.Resize(client.Width, client.Height, keyboardOpen: false, keyboardInset: 0);
            }

            async Task<BoardTypography> CaptureViewport(Size target, string name)
            {
                spread.Width = target.Width - chrome.Width;
                spread.Height = target.Height - chrome.Height;
                model.Resize(target.Width, target.Height, keyboardOpen: false, keyboardInset: 0);
                await WaitForLayout();
                Require(TopLevel.GetTopLevel(spread) == window && window.ClientSize == client &&
                        Math.Abs(spread.Bounds.Width - spread.Width) <= 1 && Math.Abs(spread.Bounds.Height - spread.Height) <= 1,
                    $"{name}: the board was arranged for {target.Width:g}×{target.Height:g} DIP without resizing the native window", checks);
                return await Capture(window, name, spread);
            }
        }

        async Task CheckReference(BoardViewModel model, BoardTypography preview, int width, int height)
        {
            var reference = await Open(Path.Combine(profile, $"explicit-replay-{width}"), width, height, BoardPresentation.Spread,
                trialCards: model.AllCards, startReplay: true, layoutModes: true);
            try
            {
                var replay = ReadTypography(reference.Window);
                Require(replay.InkFits && preview.OnePageOutcome == replay.OnePageOutcome && preview.Canvas == replay.Canvas &&
                        preview.Slots.SequenceEqual(replay.Slots) && preview.BodySizes.SequenceEqual(replay.BodySizes),
                    $"{width}×{height}: recording preview and explicit replay use the same measured sheet for the same six assignments", checks);
            }
            finally { reference.Window.Close(); }
        }

        async Task<BoardTypography> Capture(Window window, string name, BoardSpread? spread = null)
        {
            await WaitForNotice(() => !window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().IsBoardAnimating);
            await CaptureFrame(window, name, spread);
            var typography = ReadTypography(window);
            Require(typography.InkFits, $"{name}: real paragraph glyph bounds fit without clipping", checks);
            CheckBrandInk(window);
            frames.Add(name, typography);
            return typography;
        }

        async Task CheckBrandFallback(Window window, string name, BoardSpread? spread = null)
        {
            var brand = VisibleNamedText(window, "BoardBrand");
            var family = brand.FontFamily;
            try
            {
                brand.FontFamily = new FontFamily("Segoe UI");
                await WaitForLayout();
                CheckBrandInk(window);
                await CaptureFrame(window, name, spread);
            }
            finally { brand.FontFamily = family; }
        }

        async Task CaptureFrame(Window window, string name, BoardSpread? spread)
        {
            if (spread is null)
            {
                await Snapshot(window, output, name + ".png");
                return;
            }

            double scale = window.RenderScaling;
            var pixels = new PixelSize((int)Math.Ceiling(spread.Bounds.Width * scale),
                (int)Math.Ceiling(spread.Bounds.Height * scale));
            using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
            bitmap.Render(spread);
            bitmap.Save(Path.Combine(output, name + ".png"), new PngBitmapEncoderOptions());
        }

        void CheckBrandInk(Window window)
        {
            var brand = VisibleNamedText(window, "BoardBrand");
            var header = brand.GetVisualAncestors().OfType<Grid>().First(grid =>
                grid.GetVisualChildren().OfType<TextBlock>().Any(text => text.Name == "BoardClass"));
            var line = brand.TextLayout.TextLines.Single();
            var origin = brand.TranslatePoint(new Point(brand.Padding.Left, 0), header)!.Value;
            double trailingInk = origin.X + line.Start + line.Width - line.OverhangTrailing;
            double separator = header.GetVisualChildren().OfType<TextBlock>().Single(text => text.Name == "BoardClass").Bounds.Left;
            Require(brand.Text == "Banjian" && line.Length >= brand.Text.Length && !line.HasCollapsed &&
                    !line.HasOverflowed && line.Extent > 0 && trailingInk <= separator - 1,
                $"The Banjian name has seven complete glyphs and clears the class name ({brand.FontFamily.Name}; " +
                $"ink {trailingInk:g4} of {separator:g4} DIP, line length {line.Length}, collapsed {line.HasCollapsed}, overflowed {line.HasOverflowed})", checks);
        }
    }

    private static void CheckActionClearance(Window window, List<string> checks, int? expected = null)
    {
        var actions = window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("homework-card-action")).ToArray();
        bool Hits(Button button, Point point) => window.InputHitTest(point) is Visual hit &&
            (hit == button || hit.GetVisualAncestors().Contains(button));

        var cards = CardButtons(window).ToArray();
        var lines = cards.SelectMany(VisibleText).SelectMany(t => Ink(t, window)).ToArray();
        foreach (var action in actions)
        {
            var target = BoundsIn(action, window);
            if (target.Width < 44 || target.Height < 44 || !Hits(action, target.Center) ||
                !Hits(action, new Point(target.Center.X, target.Bottom - 2)))
                throw new InvalidOperationException($"{window.ClientSize}: unreachable or undersized card action at {target}");
            foreach (var line in lines)
                if (line.Intersect(target) is { Width: > .1, Height: > .1 })
                    throw new InvalidOperationException($"{window.ClientSize}: card action {target} overlaps text line {line}");
        }
        foreach (var card in cards)
        {
            var body = VisibleText(card).FirstOrDefault(t => t.Classes.Contains("homework-paragraph"));
            if (body is null || Ink(body, window).FirstOrDefault() is not { Width: > 0 } first) continue;
            if (!Hits(card, new Point(first.Right - 2, first.Top + 2)))
                throw new InvalidOperationException($"{window.ClientSize}: first line does not open its assignment at {first}");
        }
        Require(actions.Length > 0 && (expected is null || actions.Length == expected),
            $"{window.ClientSize}: {actions.Length} edit/history targets clear all assignment text", checks);
    }

    private static TextBlock VisibleNamedText(Window window, string name) => window.GetVisualDescendants().OfType<TextBlock>()
        .Single(text => text.Name == name && text.IsEffectivelyVisible);

    private static bool IsCloaked(Window window, nint handle) =>
        window.TryGetPlatformHandle()?.Handle == handle && GetForegroundWindow() != handle &&
        DwmGetWindowAttribute(handle, DwmCloaked, out uint cloak, sizeof(uint)) >= 0 && cloak != 0;

    private static BoardTypography ReadTypography(Window window)
    {
        var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
        var replay = board.CaptureLayoutReplay();
        var cards = CardButtons(window).ToArray();
        var paragraphs = cards.SelectMany(card => card.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("homework-paragraph"))
                .Select(text => (Card: card, Text: text))).ToArray();
        bool Fits((Button Card, TextBlock Text) item) => item.Text.TranslatePoint(default, item.Card) is { } origin &&
            origin.Y >= -1 && origin.Y + item.Text.TextLayout.Height <= item.Card.Bounds.Height + 1 &&
            item.Text.TextLayout.Height <= item.Text.Bounds.Height + 1 && item.Text.TextLayout.TextLines.All(line =>
                !line.HasCollapsed && !line.HasOverflowed && line.Width <= item.Text.Bounds.Width + 2);
        var surface = window.GetVisualDescendants().OfType<BoardSpread>().Single();
        return new(CanvasBounds(window), window.RenderScaling, replay.OnePageOutcome, replay.Pages[replay.CurrentPage].Slots,
            paragraphs.Select(item => item.Text.FontSize).Distinct().Order().ToArray(), paragraphs.Length > 0 && paragraphs.All(Fits),
            surface.Bounds.Size, window.ClientSize, replay.Pages.Length);
    }

    private sealed record BoardTypography(Rect Canvas, double Scale, string? OnePageOutcome, ReplaySlot[] Slots,
        double[] BodySizes, bool InkFits, Size BoardSurface, Size NativeClient, int Pages);
}

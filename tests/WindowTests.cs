using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;

namespace Hajimi;

internal static class WindowTests
{
    private static readonly List<string> errors = new();

    private static void Require(bool condition, string error)
    {
        if (!condition) errors.Add(error);
    }

    private static void Layout(PetWindow w)
    {
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    // Measure the outer bottom corner of the character, independent of the bubble.
    private static PixelPoint Anchor(PetWindow w, Preferences p) => new(
        w.Position.X + (p.Mirrored ? 0 : (int)Math.Round(w.ClientSize.Width * w.RenderScaling)),
        w.Position.Y + (int)Math.Round(w.ClientSize.Height * w.RenderScaling));

    private static void Resize(string folder)
    {
        foreach (bool mirrored in new[] { false, true })
        foreach (var (cat, bubble) in new[] { (100, 100), (150, 60), (60, 160) })
        {
            var p = new Preferences { Sound = 0, CharacterPercent = cat, BubblePercent = bubble };
            p.Place(mirrored ? 0 : 1, .7);
            var w = new PetWindow(folder, p, true);
            w.Show();
            Layout(w);
            var anchor = Anchor(w, p);
            for (int i = 0; i < 2; i++)
            {
                // Model a configure event reporting the PREVIOUS position and
                // the newly negotiated client size. No X11 server required.
                var previous = w.Position;
                if (i == 0) { p.DesktopOnly = !p.DesktopOnly; w.Command("changed"); }
                else w.Receive("refresh");
                w.Position = previous;
                Layout(w);
                var result = Anchor(w, p);
                Require(Math.Abs(result.X - anchor.X) <= 1 && Math.Abs(result.Y - anchor.Y) <= 1,
                    $"late resize {cat}/{bubble} left={mirrored} step={i}: {anchor} -> {result}");
            }
            w.Close();
        }
    }

    private static void Drag(string folder)
    {
        var p = new Preferences { FollowHost = false, Sound = 0 };
        var w = new PetWindow(folder, p, false);
        w.Show();
        Layout(w);
        var art = (Portrait)w.Content;
        var original = w.Position;
        w.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.LeftMouseButton);
        w.MouseMove(new Point(38, 42), RawInputModifiers.LeftMouseButton);
        var dragged = w.Position;
        var target = Anchor(w, p);
        Require(art.Pressed && dragged != original, "drag fixture");
        w.Receive("ask:0123abcd");
        w.Receive("done");
        Layout(w);
        Require(w.Position == dragged && !art.Expanded, "reminder interrupted drag");
        // The window manager may not have acknowledged the final move yet.
        w.Position = original;
        w.MouseUp(new Point(38, 42), MouseButton.Left, RawInputModifiers.None);
        Layout(w);
        Require(Anchor(w, p) == target && p.X < 1 && p.Y < 1,
            $"lost last drag target {target} -> {Anchor(w, p)} (x={p.X}, y={p.Y})");
        Require(art.Message?.Contains("0123abcd") == true, "lost pending question");
        // The question reaches its timeout during a second drag.
        w.MouseDown(new Point(259, 250), MouseButton.Left, RawInputModifiers.LeftMouseButton);
        w.MouseMove(new Point(217, 214), RawInputModifiers.LeftMouseButton);
        target = Anchor(w, p);
        w.ExpireBubble(long.MaxValue);
        Require(art.Pressed && art.Expanded && Anchor(w, p) == target, "collapsed during drag");
        w.MouseUp(new Point(217, 214), MouseButton.Left, RawInputModifiers.None);
        w.ExpireBubble(long.MaxValue);
        Layout(w);
        Require(!art.Expanded && Anchor(w, p) == target, "shifted on delayed collapse");
        w.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.LeftMouseButton);
        w.Receive("done");
        w.MouseUp(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
        Require(art.Message?.Contains("新的回答") == true, "click replaced a pending reminder");
        w.Close();
    }

    private static void Screens()
    {
        var area = new PixelRect(-2560, -144, 2560, 1440);
        var grip = new Vector(77, 94);
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        foreach (bool left in new[] { true, false })
        {
            var p = new Preferences { Mirrored = left };
            var frame = new PetFrame(area, scale, new Size(307.8, 307.8));
            var drop = new PixelPoint(-1488, 680);
            frame.SaveDrop(p, drop, grip, 183);
            int side = (int)Math.Round(183 * scale);
            var expected = new PixelPoint(drop.X - (int)Math.Round(grip.X * scale) + (left ? 0 : side),
                drop.Y - (int)Math.Round(grip.Y * scale) + side);
            // Old monitor still at 1x, followed by actual collapsed and expanded sizes.
            foreach (int px in new[] { 183, side, (int)Math.Ceiling(307.8 * scale) })
            {
                var origin = frame.Origin(p, new PixelSize(px, px));
                var actual = new PixelPoint(origin.X + (left ? 0 : px), origin.Y + px);
                Require(actual == expected && p.Mirrored == left, $"drop at {scale}x left={left} size={px}");
            }
        }
        var screen = new PetFrame(new PixelRect(0, 0, 1920, 1080), 1, new Size(307.8, 307.8));
        foreach (int x in new[] { 8, 44, 130, 1607, 1693, 1729 })
        {
            var p = new Preferences { Mirrored = x > 960 };
            screen.SaveDrop(p, new PixelPoint(x + 77, 600), grip, 183);
            int expected = x == 8 ? 0 : x == 1729 ? 1737 : x;
            Require(screen.Origin(p, new PixelSize(183, 183)).X == expected, $"mirror/snap at {x}");
        }
    }

    private static void Restore(string folder)
    {
        var p = new Preferences { FollowHost = true, Sound = 0 };
        var w = new PetWindow(folder, p, false);
        w.Show();
        w.ApplyHostState(true, 0);
        w.Receive("done");
        Require(!((Portrait)w.Content).Expanded, "foreground reminder");
        w.ApplyHostState(false, 0);
        Require(!w.IsVisible, "failed to follow host into background");
        w.Topmost = false;
        w.ApplyHostState(true, 0);
        Require(w.IsVisible && w.Topmost && !w.ShowActivated, "automatic restore");
        w.ApplyHostState(false, 0);
        foreach (string signal in new[] { "show", "done", "ask:0123abcd" })
        {
            w.Hide();
            w.Topmost = false; // Simulated state loss. Actual stacking is tested separately on X11.
            w.Receive(signal);
            w.ApplyHostState(false, Environment.TickCount64);
            Require(w.IsVisible && w.Topmost && !w.ShowActivated, "restore after " + signal);
        }
        int changes = 0;
        w.PropertyChanged += (_, e) => { if (e.Property == WindowBase.TopmostProperty) changes++; };
        w.Receive("ask:0123abcd");
        w.Receive("ask:0123abcd");
        w.ApplyHostState(false, Environment.TickCount64);
        Require(changes == 0, "visible reminders changed window stacking");
        w.ApplyHostState(false, long.MaxValue);
        Require(!w.IsVisible, "reveal did not time out");
        p.Reminders = false;
        w.Receive("ask:0123abcd");
        Require(!w.IsVisible, "disabled reminder revealed window");
        w.Close();
    }

    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("hajimi-window-");
        try
        {
            errors.Clear();
            Screens();
            Drag(temp.FullName);
            Restore(temp.FullName);
            Resize(temp.FullName);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
        finally { temp.Delete(true); }
    }
}

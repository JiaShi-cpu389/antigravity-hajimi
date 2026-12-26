using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Hajimi;

internal static class StarTests
{
    private static void Check(bool value, string test)
    {
        if (!value) throw new Exception("Stars: " + test);
    }

    private static void Frame(StarWindow window, string phase)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        using var frame = window.CaptureRenderedFrame();
        Check(frame != null && frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0, phase);
    }

    private static void Click(StarWindow window, double x, double y)
    {
        var point = new Point(x * window.Width / StarSky.W, y * window.Height / StarSky.H);
        window.MouseMove(point, RawInputModifiers.None);
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        if (window.IsVisible) window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    }

    private static void Space(StarWindow window)
    {
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }

    internal static void Run()
    {
        using var avatar = new Bitmap(Path.Combine(AppInfo.Assets, "hajimi.png"));
        var records = new List<int>();
        var cues = new List<StarCue>();
        var window = new StarWindow(avatar, 0, records.Add, cues.Add);
        try
        {
            window.Show();
            Frame(window, "ready frame");
            var board = (StarBoard)((Viewbox)window.Content).Child;
            Check(!board.Playing && board.Round == null, "ready");
            Click(window, 216, 462);
            Check(board.Playing, "start button");
            var round = board.Round;
            board.Advance(.1, 340);
            Check(round.PlayerX > StarRound.Width / 2, "move toward target");
            Frame(window, "playing frame");
            Space(window);
            Check(!board.Playing, "keyboard pause");
            double elapsed = round.Elapsed;
            board.Advance(2, 216);
            Check(round.Elapsed == elapsed, "pause freezes the round");
            Frame(window, "paused frame");
            Space(window);
            Check(board.Playing && board.Round == round, "keyboard resume");
            Click(window, 354, 31);
            Check(!board.Playing, "pause button");
            Click(window, 216, 462);
            Check(board.Playing && board.Round == round, "resume button");

            // Follow each falling star using game time, independent of the random lanes.
            for (int i = 0; i < 210 && board.Playing; ++i)
                board.Advance(.1, round.Drops.Count == 0 ? round.PlayerX : round.Drops[0].X);
            Check(!board.Playing && round.Finished && round.Caught == 30 && round.BestCombo == 30 &&
                round.Score == 50 && round.Score == StarRound.MaxScore, "perfect round and combo bonus");
            Check(cues.Count == 31 && cues.Count(c => c == StarCue.Sparkle) == 26 &&
                cues.Count(c => c == StarCue.Gold) == 4 && cues[^1] == StarCue.Finish, "sound cues");
            Check(records.SequenceEqual(new[] { 50 }), "save high score");
            Frame(window, "results frame");
            Click(window, 216, 462);
            Check(board.Playing && board.Round != round, "restart");
            board.Advance(StarRound.Duration, 216);
            Check(!board.Playing && board.Round.Missed > 0 && records.Count == 1 &&
                cues.Count(c => c == StarCue.Finish) == 2, "retain best score after misses");
            Click(window, 400, 31);
            Check(!window.IsVisible, "close button");
        }
        finally { if (window.IsVisible) window.Close(); }

        // The widget owns its avatar and can open another window with the same bitmap.
        var reopened = new StarWindow(avatar, 50, records.Add, cues.Add);
        try
        {
            reopened.Show();
            Frame(reopened, "shared avatar after closing");
            Click(reopened, 216, 462);
            var board = (StarBoard)((Viewbox)reopened.Content).Child;
            Check(board.Playing, "reopen");
            // The headless backend does not synthesize OS-level focus changes.
            reopened.LostActivation();
            Check(!board.Playing && !board.Round.Finished, "pause on focus loss");
        }
        finally { reopened.Close(); }
    }
}

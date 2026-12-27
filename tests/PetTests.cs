using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;

namespace Hajimi;

internal static class PetTests
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException("Pet: " + reason);
    }

    private static void Click(PetWindow pet, double x, double y)
    {
        Dispatcher.UIThread.RunJobs();
        var point = new Point(x, y);
        pet.MouseMove(point, RawInputModifiers.None);
        pet.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        pet.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void CheckMenu(PetWindow pet, Portrait portrait, bool mirrored)
    {
        Dispatcher.UIThread.RunJobs();
        var bounds = portrait.MenuBounds;
        double side = portrait.Side;
        double inset = mirrored ? bounds.Left : portrait.Width - bounds.Right;
        double top = bounds.Top - (portrait.Height - side);
        Check(inset >= 0 && inset + bounds.Width < side / 3 && top >= 0 && top + bounds.Height < side / 3,
            mirrored ? "upper left menu" : "upper right menu");

        var cat = new Point(mirrored ? side / 2 : portrait.Width - side / 2, portrait.Height - side / 2);
        pet.MouseMove(cat, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(portrait.MenuVisible && portrait.OnMenu(bounds.Center) && !portrait.OnMenu(cat), "hover reveals menu");
        pet.MouseMove(bounds.Center, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(portrait.HotMenu, "menu hover");
        OpenAndClose(bounds.Center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        OpenAndClose(cat, MouseButton.Right, RawInputModifiers.RightMouseButton);
        pet.MouseMove(new Point(portrait.Width / 2, 30), RawInputModifiers.None);
        Check(portrait.MenuVisible, "allow time to cross the gap beside the ear");
        using (var wait = new CancellationTokenSource(300))
            Dispatcher.UIThread.MainLoop(wait.Token);
        Check(!portrait.MenuVisible && !portrait.OnMenu(bounds.Center), "hide after pointer leaves character");

        void OpenAndClose(Point point, MouseButton button, RawInputModifiers modifiers)
        {
            var position = pet.Position;
            var message = portrait.Message;
            pet.MouseMove(point, RawInputModifiers.None);
            pet.MouseDown(point, button, modifiers);
            Check(!portrait.Pressed, $"{button} menu press must not start dragging");
            pet.MouseUp(point, button, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var menu = pet.OwnedWindows.OfType<PetMenu>().SingleOrDefault();
            Check(menu?.IsVisible == true, $"{button} opens settings");
            Check(menu.FromButton == (button == MouseButton.Left), "preserve separate right-click placement");
            if (menu.FromButton)
            {
                int bottom = menu.Position.Y + (int)Math.Round(menu.Bounds.Height * menu.RenderScaling);
                int ears = position.Y + (int)Math.Round((portrait.Height - portrait.Side) * pet.RenderScaling);
                Check(ears - bottom is >= 5 and <= 7, "shortcut menu clears both ears");
            }
            menu.Close();
            Dispatcher.UIThread.RunJobs();
            Check(!pet.OwnedWindows.OfType<PetMenu>().Any(), "settings closed");
            Check(pet.Position == position && portrait.Value == null && portrait.Message == message,
                $"{button} menu must not move the pet, fetch quota or change the bubble");
        }
    }

    private static void CheckGameClose(PetWindow pet, Point cat)
    {
        void RightClick()
        {
            pet.MouseMove(cat, RawInputModifiers.None);
            pet.MouseDown(cat, MouseButton.Right, RawInputModifiers.RightMouseButton);
            pet.MouseUp(cat, MouseButton.Right, RawInputModifiers.None);
        }

        pet.Command("game");
        Dispatcher.UIThread.RunJobs();
        var game = pet.OwnedWindows.OfType<StarWindow>().Single();
        // Inject the click after the game disappears, before its Closed callback.
        game.PropertyChanged += (_, e) =>
        {
            if (e.Property == StarWindow.IsVisibleProperty && !game.IsVisible) RightClick();
        };
        game.Close();
        Dispatcher.UIThread.RunJobs();
        var menu = pet.OwnedWindows.OfType<PetMenu>().SingleOrDefault();
        Check(menu?.IsVisible == true, "first right click during game close");
        RightClick();
        Dispatcher.UIThread.RunJobs();
        Check(pet.OwnedWindows.OfType<PetMenu>().SequenceEqual([menu]), "game close retained the new menu");
        menu.Close();
        Dispatcher.UIThread.RunJobs();
    }

    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("hajimi-pet-");
        try
        {
            var quotes = new QuoteBook();
            var deck = Enumerable.Range(0, 39).Select(i => quotes.Next()).ToArray();
            Check(deck.Distinct().Count() == 39, "shuffle without repeats");
            Check(!deck.TakeLast(5).Contains(quotes.Next()), "deck rollover");
            var prefs = new Preferences { Sound = 0, FollowHost = false, CharacterPercent = 999, Skin = 55 };
            prefs.Place(-2, 3);
            Check(prefs.Write(temp.FullName), "write");
            prefs = Preferences.Read(temp.FullName);
            Check(prefs.Mirrored && prefs.Y == 1 && prefs.CharacterPercent == 160 && prefs.Skin == 0, "sanitization");
            prefs.CharacterPercent = 100;
            var pet = new PetWindow(temp.FullName, prefs, true);
            pet.Show();
            var portrait = (Portrait)pet.Content;
            Check(portrait.Expanded && portrait.OnStar(new Point(pet.Width - 79, 157)), "mirror hit");
            var initial = portrait.MenuBounds;
            Check(!portrait.MenuVisible && !portrait.OnMenu(initial.Center), "hidden menu ignores input");
            CheckMenu(pet, portrait, mirrored: true);
            pet.Command("reset");
            Check(!prefs.Mirrored && prefs.X == 1 && prefs.Y == 1, "reset");
            Check(Math.Abs(portrait.Width - portrait.MenuBounds.Right - initial.Left) < .01, "mirror menu inset");
            prefs.CharacterPercent = 135;
            pet.Command("changed");
            Check(portrait.MenuBounds.Width > initial.Width, "menu scales with character");
            CheckMenu(pet, portrait, mirrored: false);
            prefs.CharacterPercent = 100;
            pet.Command("changed");
            CheckGameClose(pet, new Point(244, 240));
            Click(pet, 244, 240);
            Check(portrait.Value?.Limits.Count == 2, "demo dual quota");
            Click(pet, 100, 70);
            Check(portrait.Value == null && deck.Contains(portrait.Message), "bubble quote");
            Click(pet, 79, 157);
            Check(portrait.Message.Contains("星星"), "star shortcut");
            pet.Command("clear");
            Check(portrait.Value == null && portrait.Message.Contains("清除"), "clear");
            prefs.Skin = 1;
            prefs.BubblePercent = 135;
            pet.Command("changed");
            Check(portrait.MenuBounds.Size == initial.Size, "bubble scale independent of menu size");
            Check(Preferences.Read(temp.FullName).Skin == 1, "persist skin");
            pet.Receive("refresh");
            Check(portrait.Value?.Limits.Count == 2, "refresh");
            pet.Receive("exit");
            Check(!pet.IsVisible, "exit");
            // No query, OS foreground polling, audio or calls to the real host.
            prefs.Reminders = false;
            pet = new PetWindow(temp.FullName, prefs, false);
            pet.Show();
            portrait = (Portrait)pet.Content;
            Check(pet.Width == portrait.Side, "collapsed input area");
            pet.Receive("done");
            Check(!portrait.Expanded, "disabled");
            prefs.Reminders = true;
            pet.Receive("done");
            Check(portrait.Message.Contains("新的回答"), "reply");
            pet.Receive("ask:0123abcd");
            pet.Receive("done");
            Check(portrait.Message.Contains("0123abcd"), "question priority");
            pet.Close();
        }
        finally { temp.Delete(true); }
    }
}

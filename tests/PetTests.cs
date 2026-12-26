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
            pet.Command("reset");
            Check(!prefs.Mirrored && prefs.X == 1 && prefs.Y == 1, "reset");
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

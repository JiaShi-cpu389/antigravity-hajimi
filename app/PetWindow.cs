using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Hajimi;

internal sealed class PetWindow : Window
{
    private readonly string folder;
    private readonly Preferences prefs;
    private readonly Personal personal;
    private readonly QuoteBook quotes = new();
    private readonly Portrait art;
    private readonly bool demo;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer frames = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer hideButton = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private QuotaService service;
    private bool desktopOnly, closed, readingHost, seenHost, moved, asking;
    private int pending = -1;
    private bool forcing;
    private bool? foreground;
    private long expire, reveal, flightStart;
    private int sequence, wishes, bubbleSize;
    private string avatarPath;
    private PixelPoint press, lastPointer;
    private Point grab;
    private Point? hoverPoint;
    private (PixelRect Area, double Scale) display;
    private (string Line, int Ms, Quota Value, bool Reminder)? deferred;
    private Window child;

    internal PetWindow(string data, Preferences prefs, bool demo)
    {
        folder = data;
        this.prefs = prefs;
        this.demo = demo;
        personal = new Personal(data);
        quotes.SetCustom(personal.Lines());
        service = new QuotaService(desktopOnly = prefs.DesktopOnly, null);
        bubbleSize = prefs.BubblePercent;
        Title = "哈基米额度挂件";
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        ShowInTaskbar = ShowActivated = CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        art = new Portrait(prefs);
        RenderOptions.SetBitmapInterpolationMode(art, BitmapInterpolationMode.HighQuality);
        Content = art;
        LoadAvatar();
        art.PointerEntered += (_, e) => Hover(e.GetPosition(art));
        art.PointerPressed += Down;
        art.PointerMoved += Move;
        art.PointerReleased += Up;
        art.PointerExited += (_, _) => Hover(null);
        art.PointerCaptureLost += (_, _) => { if (art.Pressed) EndPress(); };
        hideButton.Tick += (_, _) =>
        {
            hideButton.Stop();
            art.MenuVisible = false;
            art.InvalidateVisual();
        };
        clock.Tick += Tick;
        frames.Tick += (_, _) =>
        {
            art.Flight = Math.Min(1, (Environment.TickCount64 - flightStart) / 740d);
            if (art.Flight >= 1) frames.Stop();
            art.InvalidateVisual();
        };
        if (demo) art.Message = "离线试玩\n点我看模拟额度";
        display = Display();
        LayoutPet();
        Opened += (_, _) => { LayoutPet(); clock.Start(); };
        // X11 can acknowledge a resize with the old position. Correct just the
        // origin using the actual client pixels, never request a resize here.
        Resized += (_, e) =>
        {
            if (!closed && !art.Pressed && IsVisible)
                Align(PetFrame.Pixels(e.ClientSize, RenderScaling));
        };
        Screens.Changed += ScreenChanged;
        Closed += (_, _) =>
        {
            closed = true;
            Screens.Changed -= ScreenChanged;
            clock.Stop();
            frames.Stop();
            hideButton.Stop();
            service.Clear();
            art.Avatar.Dispose();
        };
    }

    private void LoadAvatar()
    {
        var custom = personal.SkinPath(prefs.CustomSkin);
        if (custom == null) prefs.CustomSkin = null;
        string stock = Path.Combine(AppInfo.Assets, prefs.Skin == 1 ? "gemini.png" : "hajimi.png");
        string path = custom ?? stock;
        if (avatarPath == path) return;
        Bitmap next;
        try { next = new Bitmap(path); }
        catch (Exception e) when (custom != null && e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            prefs.CustomSkin = null;
            next = new Bitmap(path = stock);
        }
        avatarPath = path;
        var old = art.Avatar;
        art.Avatar = next;
        if (child is PetMenu menu) menu.SetAvatar(next);
        old?.Dispose();
    }

    private void ScreenChanged(object sender, EventArgs args)
    {
        display = Display();
        LayoutPet();
    }

    private (PixelRect Area, double Scale) Display(PixelPoint? drop = null)
    {
        var screen = (drop.HasValue ? Screens.ScreenFromPoint(drop.Value) : null)
            ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null || screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0)
            return (new PixelRect(0, 0, 1366, 768), 1);
        return (screen.WorkingArea, screen.Scaling);
    }

    private PetFrame Frame => new(display.Area, display.Scale, new Size(art.FullWidth, art.FullHeight));

    private void Align(PixelSize client)
    {
        var target = Frame.Origin(prefs, client);
        if (Position != target) Position = target;
    }

    private void LayoutPet()
    {
        if (closed || art.Pressed) return;
        art.Resize();
        Width = art.Width;
        Height = art.Height;
        // Commit the final move even if the last reported position happens
        // to match. A drag move may still be in the window manager's queue.
        var origin = Frame.Origin(prefs, PetFrame.Pixels(new Size(Width, Height), display.Scale));
        Position = origin;
        if (child is PetMenu { FromButton: true } menu)
            menu.AboveButton(display.Area, display.Scale, origin, Width, art.MenuAnchor);
    }

    private void Down(object sender, PointerPressedEventArgs e)
    {
        if (child is { IsVisible: true }) { child.Activate(); return; }
        if (art.Pressed) return;
        var point = e.GetCurrentPoint(art);
        bool shortcut = point.Properties.IsLeftButtonPressed && art.OnMenu(point.Position);
        if (point.Properties.IsRightButtonPressed || shortcut)
        {
            var hint = NativePlatform.SoundHint ?? (demo ? "试玩初始静音，选择音效即可试听。云桌面还需开启声音转发。" : null);
            var menu = new PetMenu(prefs, art.Avatar, Command, hint);
            if (shortcut)
            {
                menu.AboveButton(display.Area, display.Scale, Position, Width, art.MenuAnchor);
            }
            else
            {
                var cursor = art.PointToScreen(point.Position);
                menu.Position = new PixelPoint(cursor.X - (int)(menu.Width * RenderScaling / 2), cursor.Y);
            }
            Open(menu);
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        if (art.OnBubble(point.Position))
        {
            if (art.OnStar(point.Position)) Wish();
            else Say(quotes.Next());
            return;
        }
        if (!art.OnCat(point.Position)) return;
        grab = point.Position;
        press = Position + Offset(grab);
        moved = false;
        e.Pointer.Capture(art);
        art.Pressed = true;
        art.InvalidateVisual();
        ClickSound(true);
    }

    private void Hover(Point? point)
    {
        hoverPoint = point;
        bool star = point is Point s && art.OnStar(s);
        bool hot = point is Point b && art.MenuBounds.Contains(b);
        bool show = child is PetMenu || (point is Point p && art.OnCat(p) && !art.OnBubble(p));
        if (show) hideButton.Stop();
        else if (art.MenuVisible && !hideButton.IsEnabled) hideButton.Start();
        if (star == art.HotStar && hot == art.HotMenu && (!show || art.MenuVisible)) return;
        art.HotStar = star;
        art.HotMenu = hot;
        art.MenuVisible |= show;
        art.Cursor = hot ? Hand : null;
        art.InvalidateVisual();
    }

    // Portrait fills the undecorated client. Keep the grab offset in DIPs
    // when a drag crosses monitors with different scaling.
    private PixelVector Offset(Point point) => new(
        (int)Math.Round(point.X * RenderScaling), (int)Math.Round(point.Y * RenderScaling));

    private void Move(object sender, PointerEventArgs e)
    {
        var p = e.GetPosition(art);
        if (!art.Pressed) { Hover(p); return; }
        lastPointer = Position + Offset(p);
        var d = lastPointer - press;
        if (!moved && Math.Abs(d.X) + Math.Abs(d.Y) < 5) return;
        if (!moved) Hover(null);
        moved = true;
        Position = lastPointer - Offset(grab);
    }

    private bool EndPress()
    {
        art.Pressed = false;
        art.InvalidateVisual();
        if (closed) return false;
        if (moved)
        {
            display = Display(lastPointer);
            var grip = grab - new Point(prefs.Mirrored ? 0 : art.Width - art.Side, art.Height - art.Side);
            Frame.SaveDrop(prefs, lastPointer, grip, art.Side);
        }
        var pendingCard = deferred;
        deferred = null;
        if (pendingCard is { } card) DisplayCard(card.Line, card.Ms, card.Value, card.Reminder);
        else LayoutPet();
        if (moved) Save();
        return !moved && pendingCard?.Reminder != true;
    }

    private void Up(object sender, PointerReleasedEventArgs e)
    {
        if (!art.Pressed || e.InitialPressMouseButton != MouseButton.Left) return;
        bool click = EndPress();
        e.Pointer.Capture(null);
        Hover(e.GetPosition(art));
        ClickSound(false);
        if (click) Query(false);
    }

    private void ClickSound(bool down)
    {
        var file = personal.SoundPath(prefs.CustomSound);
        if (file == null) Sounds.Play(prefs.Sound, down);
        else if (down) NativePlatform.Play(file);
    }

    private void Cue(StarCue cue)
    {
        if (prefs.Sound != 0 || prefs.CustomSound != null) Sounds.Play((int)cue, true);
    }

    private void Wish()
    {
        Say(wishes switch {
            0 => prefs.StarBest == StarRound.MaxScore ? "一颗都没漏！\n金星归你喵！" : "咦？你找到\n我的小星星啦！",
            1 => "送你一颗，\n不扣额度喵！",
            _ => "右键打开菜单，\n再戳戳我的头像！"
        });
        wishes = (wishes + 1) % 3;
        Cue(StarCue.Sparkle);
        flightStart = Environment.TickCount64;
        art.Flight = 0;
        frames.Start();
    }

    private void Say(string line, int ms = 7000, Quota value = null, bool reminder = false)
    {
        sequence++;
        asking = false;
        if (art.Pressed)
        {
            deferred = (line, ms, value, reminder);
            return;
        }
        DisplayCard(line, ms, value, reminder);
    }

    private void DisplayCard(string line, int ms, Quota value, bool reminder)
    {
        art.Message = line;
        art.Value = value;
        art.Flight = 1;
        frames.Stop();
        expire = Environment.TickCount64 + ms;
        LayoutPet();
        if (reminder)
        {
            reveal = expire;
            EnsureVisible();
        }
    }

    private async void Query(bool force)
    {
        if (pending == sequence && (!force || forcing)) return;
        if (demo)
        {
            var mock = new Quota();
            mock.Limits.Add(new Limit { Name = "5 小时", Fraction = .83, Reset = DateTimeOffset.Now.AddHours(2) });
            mock.Limits.Add(new Limit { Name = "周额度", Fraction = .56, Reset = DateTimeOffset.Now.AddDays(4) });
            Say(null, 9000, mock);
            return;
        }
        Say("正在查看额度…", 30000);
        int request = sequence;
        pending = request;
        forcing = force;
        try
        {
            var result = await service.QueryAsync(force, CancellationToken.None);
            if (!closed && sequence == request) Say(result.Error, 9000, result.Error == null ? result : null);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!closed && sequence == request) Say("暂时无法查询\n请稍后再试喵"); }
        finally { if (pending == request) pending = -1; }
    }

    private void Save()
    {
        if (!prefs.Write(folder)) Say("设置暂未保存\n请检查目录权限");
    }

    private void Changed()
    {
        if (desktopOnly != prefs.DesktopOnly)
        {
            service.Clear();
            service = new QuotaService(desktopOnly = prefs.DesktopOnly, null);
            Say(null);
        }
        if (child is PersonalWindow) quotes.SetCustom(personal.Lines());
        LoadAvatar();
        if (bubbleSize != prefs.BubblePercent && !art.Expanded) Say("气泡大小预览");
        bubbleSize = prefs.BubblePercent;
        LayoutPet();
        Save();
    }

    private void Open(Window window)
    {
        child = window;
        if (window is PetMenu) Hover(hoverPoint);
        window.Closed += (_, _) =>
        {
            if (child != window) return;
            child = null;
            if (!closed && window is PetMenu) Hover(hoverPoint);
        };
        window.Show(this);
    }

    internal void Command(string action)
    {
        switch (action)
        {
            case "sound": Changed(); ClickSound(true); ClickSound(false); break;
            case "changed": Changed(); break;
            case "refresh": Receive("refresh"); break;
            case "clear": service.Clear(); Say("额度缓存已清除"); break;
            case "reset": prefs.Place(1, 1); LayoutPet(); Save(); break;
            case "custom":
                Open(new PersonalWindow(personal, prefs, Changed, text => Say(text), NativePlatform.Play));
                break;
            case "game":
                Open(new StarWindow(art.Avatar, prefs.StarBest, best =>
                {
                    prefs.StarBest = best;
                    art.InvalidateVisual();
                    Save();
                }, Cue));
                break;
            case "exit": Close(); break;
        }
    }

    private void EnsureVisible(bool explicitShow = false)
    {
        if (IsVisible && (!explicitShow || art.Pressed || child != null)) return;
        // Send ABOVE after the map request, even on a rapid hide/show.
        // Only a deliberate --show may raise an already visible pet.
        if (!IsVisible) Show();
        Topmost = false;
        Topmost = true;
    }

    internal void Receive(string message)
    {
        if (closed) return;
        if (message == "exit") { Close(); return; }
        if (message is "show" or "refresh")
        {
            reveal = Environment.TickCount64 + 12000;
            EnsureVisible(message == "show");
            if (message == "refresh") Query(true);
            return;
        }
        if (demo || !prefs.Reminders || foreground == true) return;
        if (message.StartsWith("ask:", StringComparison.Ordinal))
        {
            Say("「" + message[4..] + "」会话\n向你提问了一个问题", 10000, reminder: true);
            asking = true;
        }
        else if (message == "done" && !asking) Say("Antigravity\n有新的回答", reminder: true);
    }

    internal void ExpireBubble(long now)
    {
        if (!art.Pressed && art.Expanded && ((expire > 0 && now >= expire) ||
            art.Value?.ResetPassed(DateTimeOffset.Now) == true)) Say(null);
    }

    private async void Tick(object sender, EventArgs args)
    {
        ExpireBubble(Environment.TickCount64);
        if (demo || readingHost || closed || (!prefs.FollowHost && !prefs.Reminders)) return;
        readingHost = true;
        bool? active;
        try
        {
            active = OperatingSystem.IsLinux() ? await Task.Run(NativePlatform.IsHostForeground)
                : NativePlatform.IsHostForeground();
        }
        finally { readingHost = false; }
        ApplyHostState(active, Environment.TickCount64);
    }

    internal void ApplyHostState(bool? active, long now)
    {
        foreground = active;
        if (closed || child != null || art.Pressed) return;
        if (foreground == true) seenHost = true;
        bool hide = prefs.FollowHost && seenHost && foreground == false && now >= reveal;
        if (hide && IsVisible) { service.Clear(); Say(null); Hide(); }
        if (!hide && !IsVisible) EnsureVisible();
    }
}

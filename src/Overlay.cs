using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hajimi
{
    internal sealed class Overlay : Window
    {
        private readonly EventWaitHandle exit, show, refresh;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly QuotaCache quota = new QuotaCache();
        private readonly Queue<Task<string>> notices = new Queue<Task<string>>();
        private readonly ReminderReceiver receiver;
        private readonly string file, directory, cli;
        private readonly Host host;
        private readonly Portrait portrait;
        private readonly Preferences prefs;
        private readonly QuoteBook quotes;
        private readonly VoiceBank voice;
        private readonly Options options;
        private readonly Personal personal;
        private readonly Updates updates;
        private long nextUpdate = 15000;
        private bool updateBubble, confirming;
        private string updateMessage;
        private PersonalWindow manager;
        private StarWindow game;
        private Bounds frame;
        private int widthPx, heightPx;
        private long nextCheck, dismissAt, lastSeen, saveAt, hideMenuAt;
        private bool started, seenApp, forceCard, showingQuota, pressed, moved, notifying, background;
        private Quota pendingCard;
        private Host.XY origin;
        private double dragX, dragY;

        internal Overlay(string root, string data, string executable, EventWaitHandle exit,
            EventWaitHandle show, EventWaitHandle refresh)
        {
            this.exit = exit;
            this.show = show;
            this.refresh = refresh;
            cli = executable;
            directory = data;
            file = Path.Combine(data, "settings.json");
            prefs = Preferences.Read(file);
            updates = new Updates(root, data, prefs);
            string assets = Path.Combine(root, "assets");
            personal = new Personal(data);
            quotes = new QuoteBook(Path.Combine(assets, "quotes.json"), personal);
            portrait = new Portrait(assets, Portrait.DarkTheme(), prefs.Skin);
            portrait.AwardStar(prefs.StarBest);
            portrait.Resize(prefs.CharacterPercent, prefs.BubblePercent);
            prefs.Skin = portrait.Skin;
            if (!string.IsNullOrEmpty(prefs.CustomSkin))
            {
                try { portrait.SetCustomSkin(personal.ReadSkin(prefs.CustomSkin, 1024)); }
                catch (InvalidDataException) { prefs.CustomSkin = null; prefs.Write(file); }
            }
            voice = new VoiceBank(assets, CustomSoundFailed);
            options = new Options(portrait, portrait.Dark);
            Title = "哈基米额度挂件";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = Height = 308;
            Content = new Viewbox { Child = portrait, Stretch = Stretch.Uniform };
            host = new Host(this);

            portrait.Cat.MouseLeftButtonDown += Press;
            portrait.Cat.MouseMove += Move;
            portrait.Cat.MouseLeftButtonUp += Release;
            portrait.Cat.LostMouseCapture += delegate { if (pressed) CancelPress(); };
            portrait.Cat.MouseEnter += delegate { MenuHover(); };
            portrait.MenuButton.MouseEnter += delegate { MenuHover(); };
            portrait.Cat.MouseLeave += delegate { DelayMenuHide(); };
            portrait.MenuButton.MouseLeave += delegate { DelayMenuHide(); };
            portrait.MenuButton.Click += delegate { Menu(true); };
            LocationChanged += delegate {
                if (!options.IsOpen || options.PlacementTarget != this) return;
                // Moving the owner alone does not invalidate WPF popup placement.
                options.PlacementRectangle = Rect.Empty;
                AlignShortcut(null, EventArgs.Empty);
            };
            options.Closed += delegate {
                portrait.LayoutUpdated -= AlignShortcut;
                DelayMenuHide();
            };
            portrait.Bubble.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                e.Handled = true;
                if (updateBubble) { Dismiss(); StartUpdate(true); return; }
                if (notifying) { Dismiss(); return; }
                if (portrait.TryCatchStar(e.OriginalSource))
                {
                    LeaveQuota();
                    voice.PlayStar(StarCue.Sparkle);
                    dismissAt = clock.ElapsedMilliseconds + 6000;
                    return;
                }
                Say(quotes.Next());
            };
            MouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                e.Handled = true;
                Menu(false);
            };
            Closed += delegate {
                timer.Stop();
                options.IsOpen = false;
                if (game != null) game.Close();
                if (manager != null) manager.Close();
                if (receiver != null) receiver.Dispose();
                updates.Dispose();
                if (saveAt != 0) prefs.Write(file);
                quota.Clear();
                voice.Dispose();
            };
            try
            {
                receiver = new ReminderReceiver(data, item =>
                    Dispatcher.BeginInvoke(new Action(() => Enqueue(item))));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            timer.Tick += Tick;
            timer.Interval = TimeSpan.FromMilliseconds(70);
            timer.Start();
        }

        private void MenuHover()
        {
            if (pressed || background) return;
            hideMenuAt = 0;
            portrait.MenuButton.Visibility = Visibility.Visible;
        }

        private void DelayMenuHide()
        {
            // Allow the pointer to cross the transparent gap above the ear.
            hideMenuAt = clock.ElapsedMilliseconds + 180;
        }

        private void AlignShortcut(object sender, EventArgs args)
        {
            if (!IsVisible || options.PlacementTarget != this) return;
            // A WPF popup is a separate window. Keep its placement rectangle
            // in overlay DIPs so it follows the button during live resizing.
            var area = host.WorkArea();
            if (area.Dpi <= 0) return;
            double above = (portrait.Cat.PointToScreen(new Point()).Y - area.Y) / area.Scale;
            bool onTop = above >= 220;
            var rect = portrait.Cat.TransformToAncestor(this).TransformBounds(new Rect(portrait.Cat.RenderSize));
            if (onTop)
            {
                var button = portrait.MenuButton.TransformToAncestor(this).TransformBounds(new Rect(portrait.MenuButton.RenderSize));
                rect = new Rect(button.X, rect.Y, button.Width, button.Height);
            }
            options.Placement = onTop ? PlacementMode.Top :
                portrait.IsLeft ? PlacementMode.Right : PlacementMode.Left;
            options.VerticalOffset = onTop ? -6 : 0;
            options.PlacementRectangle = rect;
            double room = onTop ? above : area.H / area.Scale;
            ((FrameworkElement)options.Child).MaxHeight = Math.Max(150, room - 20);
        }

        private void Menu(bool fromButton)
        {
            if (pressed || background || options.IsOpen) return;
            options.PlacementTarget = fromButton ? (UIElement)this : portrait;
            options.Placement = fromButton ? PlacementMode.Top : PlacementMode.MousePoint;
            options.PlacementRectangle = Rect.Empty;
            options.VerticalOffset = fromButton ? -6 : 0;
            var area = host.WorkArea();
            options.Build(prefs, () => Request(true, true),
                index => { prefs.Skin = index; SelectSkin(null); },
                percent => { prefs.CharacterPercent = percent; ResizeView(false); },
                percent => { prefs.BubblePercent = percent; ResizeView(true); },
                index => {
                    if (prefs.Sound == index && string.IsNullOrEmpty(prefs.CustomSound)) voice.Play(true);
                    else { prefs.Sound = index; SelectSound(null); }
                },
                enabled => {
                    prefs.Reminders = enabled;
                    if (!enabled) { notices.Clear(); if (notifying) Dismiss(); }
                    prefs.Write(file);
                },
                Manage,
                () => { prefs.SetPosition(1, 1); prefs.Write(file); Position(true); },
                Close,
                () => { forceCard = false; quota.Clear(); Say("额度缓存已清除"); },
                () => {
                    prefs.Write(file);
                    updates.SettingsChanged();
                    if (updateBubble) Dismiss();
                    nextUpdate = clock.ElapsedMilliseconds + 2000;
                },
                updates.Button, updates.CanStart ? (Action)(() => StartUpdate(true)) : null,
                area.Dpi > 0 ? area.H / area.Scale : 0, PlayStars);
            if (fromButton)
            {
                AlignShortcut(null, EventArgs.Empty);
                portrait.LayoutUpdated += AlignShortcut;
            }
            options.IsOpen = true;
        }

        private bool ConfirmUpdate(ReleaseInfo offer)
        {
            if (!IsVisible || background) return false;
            confirming = true;
            try
            {
                string message = string.Format("当前版本 v{0}，发现新版本 {1}。\n\n从 GitHub 下载约 {2:F1} MB，" +
                    "验证作者签名后安装。保留你的设置和自定义内容。\n\n现在下载并安装吗？",
                    ReleaseInfo.Current, offer.Tag, offer.Bytes / 1048576.0);
                return MessageBox.Show(this, message, "哈基米额度挂件 · 手动更新",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
            }
            finally { confirming = false; }
        }

        private async void StartUpdate(bool manual)
        {
            if (!updates.CanStart) return;
            if (manual)
            {
                if (updateBubble) Dismiss();
                updateMessage = null;
                Say("正在检查更新…");
            }
            await updates.Run(manual, item => {
                Dismiss();
                if (!ConfirmUpdate(item)) return false;
                Say("正在下载并校验…");
                return true;
            });
            if (manual) updateMessage = updates.Message;
        }

        private void CheckUpdates(long now)
        {
            if (confirming || pressed || options.IsOpen || manager != null || game != null || notifying || notices.Count != 0 ||
                quota.InFlight || saveAt != 0) return;
            if (updateMessage != null)
            {
                Say(updateMessage);
                updateMessage = null;
                return;
            }
            if (!prefs.AutoCheckUpdates || !updates.CanStart || portrait.Bubble.Visibility == Visibility.Visible) return;
            if (now >= nextUpdate)
            {
                nextUpdate = now + 60000;
                StartUpdate(false);
            }
            string tag = updates.TakeBubble();
            if (tag == null) return;
            updateBubble = true;
            portrait.ShowUpdate(tag, true);
            dismissAt = now + 12000;
        }

        private void ResizeView(bool bubble)
        {
            portrait.Resize(prefs.CharacterPercent, prefs.BubblePercent);
            Position(true);
            if (bubble && portrait.Bubble.Visibility != Visibility.Visible) Say("气泡大小预览");
            if (dismissAt > 0) dismissAt = clock.ElapsedMilliseconds + 5000;
            saveAt = clock.ElapsedMilliseconds + 300;
        }

        private void Enqueue(Reminder item)
        {
            if (!prefs.Reminders) return;
            if (notices.Count == 8) notices.Dequeue();
            notices.Enqueue(item.Question
                ? Task.Run(() => item.Message(ConversationTitle.Find(item.Conversation.ToString("D"))))
                : Task.FromResult(item.Message(null)));
        }

        private void Notify(string message)
        {
            updateBubble = false;
            LeaveQuota();
            portrait.ShowReminder(message, true);
            notifying = true;
            dismissAt = clock.ElapsedMilliseconds + (message.EndsWith(Reminder.QuestionText, StringComparison.Ordinal) ? 9000 : 6500);
        }

        private void PlayStars()
        {
            if (game == null)
            {
                if (updates.Busy) { Say("更新结束后\n再来接星星喵"); return; }
                game = new StarWindow(portrait.Cat.Source, prefs.StarBest, score => {
                    prefs.RecordStars(score, file);
                    portrait.AwardStar(prefs.StarBest);
                }, voice.PlayStar);
                game.Closed += delegate { game = null; voice.ReleaseStars(); };
                game.Show();
            }
            if (game.WindowState == WindowState.Minimized) game.WindowState = WindowState.Normal;
            game.Activate();
        }

        private void Manage(int page)
        {
            if (manager == null)
            {
                manager = new PersonalWindow(personal, portrait.Dark, prefs.CustomSkin, prefs.CustomSound,
                    SelectSkin, SelectSound, Say);
                manager.Closed += delegate { manager = null; };
                manager.Show();
            }
            if (page == 2) manager.OpenSounds();
            if (manager.WindowState == WindowState.Minimized) manager.WindowState = WindowState.Normal;
            manager.Activate();
        }

        private void Say(string text)
        {
            updateBubble = false;
            LeaveQuota();
            notifying = false;
            portrait.ShowText(text, true);
            dismissAt = clock.ElapsedMilliseconds + 6000;
        }

        private void SaveSelection()
        {
            prefs.Write(file);
            if (manager != null) manager.SetActive(prefs.CustomSkin, prefs.CustomSound);
        }

        private void SelectSkin(string name)
        {
            if (name == null)
            {
                portrait.SetSkin(prefs.Skin);
                prefs.Skin = portrait.Skin;
            }
            else portrait.SetCustomSkin(personal.ReadSkin(name, 1024));
            prefs.CustomSkin = name;
            SaveSelection();
        }

        private void SelectSound(string name)
        {
            string path = personal.SoundPath(name);
            if (name != null && path == null) throw new InvalidDataException("找不到这份音效，请重新导入。");
            prefs.CustomSound = name;
            voice.Select(prefs.Sound, path);
            SaveSelection();
            voice.Play(true);
        }

        private void CustomSoundFailed(string message)
        {
            prefs.CustomSound = null;
            voice.Select(prefs.Sound);
            SaveSelection();
            if (manager != null) MessageBox.Show(manager, message, "自定义音效", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void Tick(object sender, EventArgs args)
        {
            if (exit.WaitOne(0)) { Close(); return; }
            if (confirming) return;
            bool summon = show.WaitOne(0);
            if (summon && started) voice.ReloadBuiltIn();
            if (refresh.WaitOne(0))
            {
                forceCard = true;
                Request(true, false);
            }
            long now = clock.ElapsedMilliseconds;
            if (saveAt > 0 && now >= saveAt) { saveAt = 0; prefs.Write(file); }
            if (notifying && now >= dismissAt) Dismiss();
            if (!notifying && notices.Count > 0 && !pressed && !options.IsOpen && notices.Peek().IsCompleted)
            {
                var next = notices.Dequeue();
                if (next.Status == TaskStatus.RanToCompletion) Notify(next.Result);
            }
            Bounds current;
            bool wasBackground = background;
            background = !host.TryGetFrame(out current);
            // The game shares our process. Hide the topmost pet while playing.
            if (game != null && game.IsActive) background = true;
            if (background)
            {
                portrait.MenuButton.Visibility = Visibility.Hidden;
                if (notifying)
                {
                    frame = host.WorkArea();
                    if (frame.W > 0 && frame.H > 0)
                    {
                        Position(!wasBackground || !IsVisible);
                        if (!IsVisible) Show();
                    }
                }
                else if (IsVisible)
                {
                    CancelPress();
                    options.IsOpen = false;
                    Hide();
                    Dismiss();
                }
                if (timer.Interval.TotalMilliseconds != 250) timer.Interval = TimeSpan.FromMilliseconds(250);
                if (now >= nextCheck)
                {
                    nextCheck = now + 4000;
                    if (host.IsAppOpen()) { seenApp = true; lastSeen = now; }
                    else if (now - lastSeen > (seenApp ? 5000 : 75000)) Close();
                }
                return;
            }
            seenApp = true;
            lastSeen = now;
            if (timer.Interval.TotalMilliseconds != 70) timer.Interval = TimeSpan.FromMilliseconds(70);
            frame = current;
            bool appearing = !IsVisible;
            if (appearing)
            {
                Position(true);
                Show();
            }
            Position(appearing || summon || wasBackground);
            if (hideMenuAt > 0 && now >= hideMenuAt && !options.IsOpen)
            {
                hideMenuAt = 0;
                if (!portrait.Cat.IsMouseOver && !portrait.MenuButton.IsMouseOver)
                    portrait.MenuButton.Visibility = Visibility.Hidden;
            }
            if (!started)
            {
                started = true;
                string sound = personal.SoundPath(prefs.CustomSound);
                if (sound == null && prefs.CustomSound != null)
                {
                    prefs.CustomSound = null;
                    SaveSelection();
                }
                voice.Select(prefs.Sound, sound);
            }
            if (forceCard)
            {
                forceCard = false;
                Request(false, true);
            }
            if (pendingCard != null && quota.WhileReading(DateTimeOffset.UtcNow) == null) PendingCard();
            // Hover and an open menu may extend the normal dismissal timer,
            // but a final card must not outlive either quota window.
            if (showingQuota && quota.FinalCardReset(DateTimeOffset.UtcNow)) Dismiss();
            if (dismissAt > 0 && now >= dismissAt && !options.IsOpen && !portrait.Bubble.IsMouseOver) Dismiss();
            CheckUpdates(now);
        }

        private void Position(bool force)
        {
            double factor = frame.Fit(portrait.Width, portrait.Height);
            if (factor <= 0) return;
            widthPx = (int)Math.Round(portrait.Width * factor);
            heightPx = (int)Math.Round(portrait.Height * factor);
            bool left = !background && prefs.Mirrored;
            if (!pressed && portrait.IsLeft != left) portrait.Mirror(left);
            // WPF sizes are device independent. Win32 window coordinates are in
            // physical pixels. Reconcile them again after crossing displays.
            var source = PresentationSource.FromVisual(this);
            double scale = source == null ? frame.Scale : source.CompositionTarget.TransformToDevice.M11;
            if (Math.Abs(widthPx / scale - Width) > 0.1 || Math.Abs(heightPx / scale - Height) > 0.1)
            {
                Width = widthPx / scale;
                Height = heightPx / scale;
                force = true;
            }
            double x = background ? 1 : pressed ? dragX : prefs.X;
            double y = background ? 1 : pressed ? dragY : prefs.Y;
            host.Place(frame.X + (int)Math.Round(x * (frame.W - widthPx)),
                frame.Y + (int)Math.Round(y * (frame.H - heightPx)), force);
        }

        private void Press(object sender, MouseButtonEventArgs args)
        {
            args.Handled = true;
            if (background) { Dismiss(); return; }
            if (pressed || !host.TakePressPoint(out origin) || !portrait.Cat.CaptureMouse()) return;
            dragX = prefs.X;
            dragY = prefs.Y;
            pressed = true;
            moved = false;
            portrait.MenuButton.Visibility = Visibility.Hidden;
            portrait.Press(true);
            voice.Play(true);
        }

        private void Move(object sender, MouseEventArgs args)
        {
            Host.XY cursor;
            if (!pressed || !Host.GetCursorPos(out cursor)) return;
            double dx = cursor.X - origin.X, dy = cursor.Y - origin.Y;
            if (!moved && dx * dx + dy * dy < 9 * frame.Scale * frame.Scale) return;
            if (!moved) Dismiss();
            moved = true;
            dragX = frame.W > widthPx ? Bounds.Clamp(prefs.X + dx / (frame.W - widthPx)) : prefs.X;
            dragY = frame.H > heightPx ? Bounds.Clamp(prefs.Y + dy / (frame.H - heightPx)) : prefs.Y;
            Position(false);
        }

        private void Release(object sender, MouseButtonEventArgs args)
        {
            if (!pressed) return;
            args.Handled = true;
            Move(sender, args);
            pressed = false;
            portrait.Cat.ReleaseMouseCapture();
            portrait.Press(false);
            if (portrait.Cat.IsMouseOver) MenuHover();
            voice.Play(false);
            if (!moved) { Request(false, true); return; }
            prefs.SetPosition(Bounds.Snap(dragX, frame.W, widthPx), Bounds.Snap(dragY, frame.H, heightPx));
            prefs.Write(file);
            Position(true);
        }

        private void CancelPress()
        {
            if (!pressed) return;
            pressed = false;
            portrait.Cat.ReleaseMouseCapture();
            portrait.Press(false);
        }

        private void LeaveQuota()
        {
            forceCard = false;
            pendingCard = null;
            showingQuota = false;
            quota.CancelQueuedRefresh();
        }

        private void Dismiss()
        {
            updateBubble = false;
            LeaveQuota();
            notifying = false;
            dismissAt = 0;
            portrait.Dismiss();
        }

        private void PendingCard()
        {
            Card(quota.WhileReading(DateTimeOffset.UtcNow), true);
        }

        private void Card(Quota value, bool updating = false)
        {
            updateBubble = false;
            notifying = false;
            bool animate = !showingQuota || portrait.Bubble.Visibility != Visibility.Visible;
            showingQuota = true;
            pendingCard = updating ? value : null;
            portrait.ShowQuota(value, animate, updating);
            dismissAt = updating ? 0 : clock.ElapsedMilliseconds + 6000;
        }

        // Read only on demand. A normal click can reuse the App's quota. A
        // manual refresh or a passed reset boundary asks the App to update it.
        private async void Request(bool force, bool display)
        {
            if (quota.Merge(force)) { if (display) PendingCard(); return; }
            var cached = quota.Value;
            var now = DateTimeOffset.UtcNow;
            if (quota.Reuse(force, clock.ElapsedMilliseconds, now))
            {
                if (display) Card(cached);
                return;
            }
            using (var request = quota.Start())
            {
                if (display || showingQuota) PendingCard();
                bool refresh = force || (cached != null && cached.ResetPassed(now));
                var result = await Task.Run(() => Quota.Query(cli, directory, request.Token, value =>
                    Dispatcher.BeginInvoke(new Action(() => {
                        if (quota.Preview(request, value) && showingQuota && IsVisible) PendingCard();
                    })), refresh, cached));
                if (!quota.Finish(request, result, clock.ElapsedMilliseconds, refresh) ||
                    !showingQuota || !IsVisible || background) return;
                if (!quota.RefreshQueued) { Card(quota.Value); return; }
                // Focus may have changed since the last timer tick.
                Bounds current;
                if (host.TryGetFrame(out current)) Request(true, true);
                else Dismiss();
            }
        }
    }
}

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace Hajimi
{
    // Kept separate from the overlay so it can accept keyboard and file input.
    internal sealed class PersonalWindow : Window
    {
        private readonly Personal personal;
        private readonly Action<string> selectSkin, selectSound, say;
        private readonly Brush panel, muted, line, lavender, primary, primaryText, danger;
        private readonly Button[] tabs = new Button[3];
        private readonly TextBlock hint = new TextBlock(), empty = new TextBlock(), count = new TextBlock();
        private readonly ListBox list = new ListBox();
        private readonly Image preview = new Image { Stretch = Stretch.Uniform };
        private readonly TextBox editor = new TextBox();
        private readonly StackPanel editArea = new StackPanel();
        private readonly Border picture = new Border();
        private readonly Button add, remove, reset, test, apply;
        private readonly Dictionary<string, string> drafts = new Dictionary<string, string>();
        private int page;
        private string skin, sound, editing;
        private bool loading;
        private MediaPlayer player;

        private readonly ControlTemplate buttonStyle = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
                <Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' CornerRadius='7'>
                  <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsMouseOver' Value='True'><Setter Property='Opacity' Value='0.78'/></Trigger>
                  <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.44'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");
        private readonly ControlTemplate itemStyle = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListBoxItem'>
                <Border Name='Row' Background='Transparent' Margin='2,1' Padding='10,7' CornerRadius='6'>
                  <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
                  <Trigger Property='IsSelected' Value='True'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Chosen}'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");

        internal PersonalWindow(Personal personal, bool dark, string activeSkin, string activeSound,
            Action<string> selectSkin, Action<string> selectSound, Action<string> say)
        {
            this.personal = personal;
            this.selectSkin = selectSkin;
            this.selectSound = selectSound;
            this.say = say;
            skin = activeSkin;
            sound = activeSound;
            Title = "哈基米 · 自定义";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            MinWidth = 360;
            MinHeight = Math.Min(396, SystemParameters.WorkArea.Height);
            Width = Math.Min(454, SystemParameters.WorkArea.Width);
            Height = Math.Min(478, SystemParameters.WorkArea.Height);
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;
            Background = Portrait.ColorBrush(dark ? "#1c1d2d" : "#faf9ff");
            Foreground = Portrait.ColorBrush(dark ? "#f0ecff" : "#302d4f");
            panel = Portrait.ColorBrush(dark ? "#27283c" : "#ffffff");
            muted = Portrait.ColorBrush(dark ? "#c6c2db" : "#665f81");
            line = Portrait.ColorBrush(dark ? "#46455f" : "#dedaf1");
            lavender = Portrait.ColorBrush(dark ? "#373651" : "#eeebff");
            primary = Portrait.ColorBrush(dark ? "#c5b5fc" : "#6656c7");
            primaryText = dark ? Background : Brushes.White;
            danger = Portrait.ColorBrush(dark ? "#ffb2c3" : "#ad3459");
            Resources["Chosen"] = Portrait.ColorBrush(dark ? "#484368" : "#e7e2ff");
            Resources["Hover"] = lavender;

            var body = new DockPanel { Margin = new Thickness(16) };
            Content = body;
            var strip = new UniformGrid { Rows = 1, Columns = 3 };
            var titles = new[] { "台词", "形象", "音效" };
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                tabs[i] = ButtonFor(titles[i], () => Switch(index));
                strip.Children.Add(tabs[i]);
            }
            Place(body, new Border { Background = lavender, CornerRadius = new CornerRadius(10),
                Padding = new Thickness(3), Child = strip }, Dock.Top);

            var tools = new DockPanel { Margin = new Thickness(0, 10, 0, 10) };
            add = ButtonFor("", Add);
            Place(tools, add, Dock.Right);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Foreground = muted;
            hint.FontSize = 12;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(2, 0, 6, 0);
            tools.Children.Add(hint);
            Place(body, tools, Dock.Top);

            var commands = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
            remove = ButtonFor("删除", Remove);
            remove.Foreground = danger;
            remove.Background = Brushes.Transparent;
            reset = ButtonFor("恢复内置", () => ActivateFile(null));
            test = ButtonFor("", TryItem);
            apply = ButtonFor("", Apply);
            apply.Background = primary;
            apply.Foreground = primaryText;
            Place(commands, remove, Dock.Left);
            Place(commands, apply, Dock.Right);
            Place(commands, test, Dock.Right);
            Place(commands, reset, Dock.Right);
            Place(body, commands, Dock.Bottom);

            editArea.Margin = new Thickness(1, 10, 1, 0);
            count.Foreground = muted;
            count.FontSize = 12;
            count.Margin = new Thickness(1, 0, 1, 5);
            editor.AcceptsReturn = true;
            editor.TextWrapping = TextWrapping.Wrap;
            editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            editor.Background = panel;
            editor.Foreground = editor.CaretBrush = Foreground;
            editor.BorderThickness = new Thickness(0);
            editor.Height = 76;
            editor.TextChanged += delegate { UpdateActions(); };
            System.Windows.Automation.AutomationProperties.SetName(editor, "自定义台词");
            editArea.Children.Add(count);
            editArea.Children.Add(Box(editor));
            Place(body, editArea, Dock.Bottom);

            picture.Width = 124;
            picture.Margin = new Thickness(10, 0, 0, 0);
            picture.Background = lavender;
            picture.CornerRadius = new CornerRadius(9);
            picture.Padding = new Thickness(8);
            picture.Child = preview;
            RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
            Place(body, picture, Dock.Right);
            list.BorderThickness = new Thickness(0);
            list.Background = Brushes.Transparent;
            list.Foreground = Foreground;
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.SelectionChanged += delegate { if (!loading) Run(Selected); };
            empty.Foreground = muted;
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.IsHitTestVisible = false;
            body.Children.Add(Box(new Grid { Children = { list, empty } }));
            PreviewKeyDown += OnKey;
            Closed += delegate { StopPreview(); };
            Switch(0);
        }

        private static void Place(DockPanel parent, UIElement item, Dock side)
        {
            DockPanel.SetDock(item, side);
            parent.Children.Add(item);
        }

        private Border Box(UIElement child)
        {
            return new Border { CornerRadius = new CornerRadius(9), BorderBrush = line,
                BorderThickness = new Thickness(1), Padding = new Thickness(5), Background = panel, Child = child };
        }

        private Button ButtonFor(string text, Action click)
        {
            var button = new Button { Template = buttonStyle, Content = text, Height = 32,
                Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(2, 0, 2, 0),
                Background = lavender, Foreground = Foreground, Cursor = Cursors.Hand };
            button.Click += delegate { Run(click); };
            return button;
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (InvalidDataException e) { MessageBox.Show(this, e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            catch (Exception) { MessageBox.Show(this, "操作未完成，请检查文件格式和目录权限。", Title,
                MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                Switch((page + ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 ? 1 : 2)) % 3);
            else if (e.Key == Key.Delete && list.IsKeyboardFocusWithin && remove.IsEnabled) Run(Remove);
            else if (e.Key == Key.Enter && apply.IsEnabled &&
                ((editor.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.Control) ||
                 (list.IsKeyboardFocusWithin && page != 0))) Run(Apply);
            else return;
            e.Handled = true;
        }

        private string Current { get { return list.SelectedItem == null ? null : (string)((ListBoxItem)list.SelectedItem).Tag; } }
        private string Active { get { return page == 1 ? skin : sound; } }
        private string TextValue { get { return editor.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim(); } }

        internal void SetActive(string activeSkin, string activeSound)
        {
            skin = activeSkin;
            sound = activeSound;
            UpdateActions();
        }

        internal void OpenSounds()
        {
            if (page != 2) Switch(2);
        }

        private void Switch(int index)
        {
            StopPreview();
            page = index;
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].Background = i == page ? panel : Brushes.Transparent;
                tabs[i].Foreground = i == page ? primary : muted;
                tabs[i].FontWeight = i == page ? FontWeights.SemiBold : FontWeights.Normal;
            }
            editArea.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = page == 0 ? "和内置台词一起随机出现" : page == 1 ? SkinHint : "WAV、MP3，按下播放，限 5 MB";
            add.Content = page == 0 ? "＋ 新台词" : "导入并使用…";
            test.Content = page == 0 ? "试说" : "试听";
            empty.Text = "还没有自定义" + tabs[page].Content;
            Run(() => Reload(page == 0 ? editing : Active));
        }

        private void Reload(string select)
        {
            loading = true;
            try
            {
                list.Items.Clear();
                string[] items = page == 0 ? personal.Quotes : page == 1 ? personal.Skins : personal.Sounds;
                foreach (string text in items)
                {
                    var label = new TextBlock { Text = text.Replace('\n', ' '), TextTrimming = TextTrimming.CharacterEllipsis };
                    var row = new DockPanel();
                    Place(row, new TextBlock { Text = "使用中", Foreground = primary, FontSize = 12,
                        Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed }, Dock.Right);
                    row.Children.Add(label);
                    var item = new ListBoxItem { Template = itemStyle, Content = row, Tag = text, ToolTip = text,
                        Foreground = Foreground, Background = Brushes.Transparent };
                    if (page != 0) item.MouseDoubleClick += delegate { if (item.IsSelected) Run(Apply); };
                    list.Items.Add(item);
                    if (text == select) list.SelectedItem = item;
                }
                if (page != 0 && Current == null && items.Length > 0) list.SelectedIndex = 0;
                if (Current != null)
                {
                    list.UpdateLayout();
                    list.ScrollIntoView(list.SelectedItem);
                }
            }
            finally
            {
                loading = false;
                empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (page == 0) UpdateActions(); else Selected();
            }
        }

        private const string SkinHint = "PNG、JPG，限 12 MB，推荐透明 PNG";

        private void Selected()
        {
            StopPreview();
            if (page == 0)
            {
                // Switching between lines must not discard a draft.
                string key = editing ?? "";
                if (TextValue == key) drafts.Remove(key);
                else drafts[key] = editor.Text;
                editing = Current;
                string draft;
                editor.Text = drafts.TryGetValue(editing ?? "", out draft) ? draft : editing ?? "";
            }
            preview.Source = null;
            if (page == 1 && Current != null)
            {
                hint.Text = SkinHint;
                try { preview.Source = personal.ReadSkin(Current, 248); }
                catch (Exception) { hint.Text = "图片无法读取，可删除后重新导入"; }
            }
            UpdateActions();
        }

        private void UpdateActions()
        {
            if (loading) return;
            bool chosen = Current != null;
            remove.IsEnabled = chosen;
            picture.Visibility = page == 1 && chosen ? Visibility.Visible : Visibility.Collapsed;
            reset.Visibility = page != 0 && !string.IsNullOrEmpty(Active) ? Visibility.Visible : Visibility.Collapsed;
            test.Visibility = page == 1 ? Visibility.Collapsed : Visibility.Visible;
            if (page == 0)
            {
                string quote = TextValue;
                count.Text = (editing == null ? "新台词" : "编辑台词") + "   ·   " + quote.Length + " / 60 字，最多 4 行";
                test.IsEnabled = quote.Length > 0 && quote.Length <= 60 && quote.Split('\n').Length <= 4;
                count.Foreground = quote.Length == 0 || test.IsEnabled ? muted : danger;
                apply.IsEnabled = test.IsEnabled && quote != editing;
                apply.Content = editing == null ? "添加" : "保存";
                return;
            }
            foreach (ListBoxItem item in list.Items)
                ((DockPanel)item.Content).Children[0].Visibility = Active == (string)item.Tag ? Visibility.Visible : Visibility.Collapsed;
            test.IsEnabled = chosen;
            apply.IsEnabled = chosen && (page == 2 || (Active != Current && preview.Source != null));
            apply.Content = page == 2 ? "使用并试听" : chosen && Active == Current ? "使用中" : "使用形象";
        }

        private void Add()
        {
            if (page == 0)
            {
                list.UnselectAll();
                editor.Focus();
                return;
            }
            StopPreview();
            var dialog = new OpenFileDialog { Title = page == 1 ? "导入形象" : "导入音效", Multiselect = false, CheckFileExists = true,
                Filter = page == 1 ? "形象图片|*.png;*.jpg;*.jpeg" : "音效文件|*.wav;*.mp3" };
            if (dialog.ShowDialog(this) != true) return;
            string name = page == 1 ? personal.ImportSkin(dialog.FileName) : personal.ImportSound(dialog.FileName);
            Reload(name);
            if (Current == name) Apply();
        }

        private void Apply()
        {
            if (page == 0)
            {
                string text = TextValue;
                if (editing == null) personal.AddQuote(text);
                else personal.EditQuote(editing, text);
                drafts.Remove(editing ?? "");
                editing = text;
                Reload(text);
            }
            else if (Current != null && apply.IsEnabled) ActivateFile(Current);
        }

        private void ActivateFile(string name)
        {
            StopPreview();
            if (page == 1) selectSkin(name); else selectSound(name);
            SetActive(page == 1 ? name : skin, page == 2 ? name : sound);
        }

        private void Remove()
        {
            string text = Current;
            if (text == null) return;
            StopPreview();
            string message = page == 0 ? "删除这句自定义台词？" : "删除「" + text + "」的导入副本？原文件会保留。";
            if (MessageBox.Show(this, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (page == 0)
            {
                personal.RemoveQuote(text);
                drafts.Remove(text);
                editing = null;
                string draft;
                editor.Text = drafts.TryGetValue("", out draft) ? draft : "";
            }
            else
            {
                if (text == Active) ActivateFile(null);
                if (page == 1) personal.RemoveSkin(text); else personal.RemoveSound(text);
            }
            Reload(null);
        }

        private void TryItem()
        {
            if (page == 0) { say(TextValue); return; }
            if (player != null) { StopPreview(); return; }
            string path = personal.SoundPath(Current);
            if (path == null) throw new InvalidDataException("找不到这份音效，请重新导入。");
            var clip = player = new MediaPlayer { Volume = 0.38 };
            clip.MediaEnded += delegate { if (clip == player) StopPreview(); };
            clip.MediaFailed += delegate {
                if (clip != player) return;
                StopPreview();
                MessageBox.Show(this, "无法播放该音频，请换用其他 WAV 或 MP3 文件。", Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            try
            {
                clip.Open(new Uri(path, UriKind.Absolute));
                clip.Play();
                test.Content = "停止";
            }
            catch { StopPreview(); throw; }
        }

        private void StopPreview()
        {
            if (player == null) return;
            var clip = player;
            player = null;
            test.Content = "试听";
            clip.Close();
        }
    }
}

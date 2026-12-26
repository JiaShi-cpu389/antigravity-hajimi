using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Hajimi
{
    // Keep the current values visible, with at most one section open.
    internal sealed class Options : Popup
    {
        private readonly Brush foreground, muted, hover, selected, accent, rail, purple, surface, inset;
        private readonly StackPanel rows = new StackPanel();
        private readonly ScrollViewer scroll = new ScrollViewer {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false, PanningMode = PanningMode.VerticalOnly
        };
        private readonly Portrait portrait;
        private Ellipse avatar;
        private ToggleButton expanded;
        private Action finishEdit;
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);

        private readonly ControlTemplate template = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                  xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ButtonBase'>
                <Border x:Name='Box'
                        CornerRadius='8' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
                  <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
                  <Trigger Property='IsPressed' Value='True'><Setter TargetName='Box' Property='Opacity' Value='0.76'/></Trigger>
                  <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Box' Property='Opacity' Value='0.55'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");

        private readonly Style scrollStyle = (Style)XamlReader.Parse(
            @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ScrollBar'>
                <Setter Property='Width' Value='10'/>
                <Setter Property='Template'>
                  <Setter.Value>
                    <ControlTemplate TargetType='ScrollBar'>
                      <Track Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'>
                        <Track.Resources>
                          <Style TargetType='RepeatButton'>
                            <Setter Property='Focusable' Value='False'/>
                            <Setter Property='Template'><Setter.Value>
                              <ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>
                            </Setter.Value></Setter>
                          </Style>
                        </Track.Resources>
                        <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
                        <Track.Thumb>
                          <Thumb>
                            <Thumb.Template><ControlTemplate TargetType='Thumb'>
                              <Border Background='Transparent'><Border CornerRadius='3' Margin='4,2,1,2' Background='{DynamicResource Rail}'/></Border>
                            </ControlTemplate></Thumb.Template>
                          </Thumb>
                        </Track.Thumb>
                        <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
                      </Track>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>");

        private readonly ControlTemplate choiceTemplate = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                  xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='RadioButton'>
                <Border x:Name='Tile' Background='{TemplateBinding Background}' CornerRadius='7'>
                  <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center'>
                    <Path x:Name='Mark' Visibility='Collapsed' Margin='0,0,4,0' VerticalAlignment='Center'
                          Data='M1 5 L4 8 L10 1' Stroke='{DynamicResource OnChoice}' StrokeThickness='1.7'
                          StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>
                    <ContentPresenter/>
                  </StackPanel>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Tile' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
                  <Trigger Property='IsChecked' Value='False'><Setter Property='Foreground' Value='{DynamicResource Ink}'/></Trigger>
                  <Trigger Property='IsChecked' Value='True'>
                    <Setter TargetName='Tile' Property='Background' Value='{DynamicResource Purple}'/>
                    <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
                    <Setter Property='Foreground' Value='{DynamicResource OnChoice}'/>
                    <Setter Property='FontWeight' Value='SemiBold'/>
                  </Trigger>
                  <Trigger Property='IsPressed' Value='True'><Setter TargetName='Tile' Property='Opacity' Value='.75'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");

        private readonly ControlTemplate sliderTemplate = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                  xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>
                <ControlTemplate.Resources>
                  <ControlTemplate x:Key='Rail' TargetType='RepeatButton'>
                    <Grid Background='Transparent'>
                      <Border Height='4' CornerRadius='2' Background='{TemplateBinding Background}'/>
                    </Grid>
                  </ControlTemplate>
                </ControlTemplate.Resources>
                <Track Name='PART_Track'>
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Template='{StaticResource Rail}' Background='{TemplateBinding Foreground}' Focusable='False'/>
                  </Track.DecreaseRepeatButton>
                  <Track.Thumb>
                    <Thumb Width='14' Background='{TemplateBinding Foreground}'>
                      <Thumb.Template>
                        <ControlTemplate TargetType='Thumb'>
                          <Grid Background='Transparent'><Ellipse Height='14' Fill='{TemplateBinding Background}'/></Grid>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                  <Track.IncreaseRepeatButton>
                    <RepeatButton Template='{StaticResource Rail}' Background='{TemplateBinding Background}' Focusable='False'/>
                  </Track.IncreaseRepeatButton>
                </Track>
              </ControlTemplate>");

        private readonly ControlTemplate checkTemplate = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='CheckBox'>
                <Border x:Name='Row' Background='Transparent' CornerRadius='8' Padding='9,0'>
                  <DockPanel>
                    <Border x:Name='Track' DockPanel.Dock='Right' Width='32' Height='18' CornerRadius='9'
                            Background='{TemplateBinding BorderBrush}'>
                      <Ellipse x:Name='Knob' Width='12' Height='12' HorizontalAlignment='Left' Margin='3' Fill='White'/>
                    </Border>
                    <ContentPresenter VerticalAlignment='Center'/>
                  </DockPanel>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsChecked' Value='True'>
                    <Setter TargetName='Knob' Property='HorizontalAlignment' Value='Right'/>
                    <Setter TargetName='Track' Property='Background' Value='{DynamicResource Purple}'/>
                    <Setter TargetName='Knob' Property='Fill' Value='{DynamicResource OnChoice}'/>
                  </Trigger>
                  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
                  <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Row' Property='Opacity' Value='.5'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");

        private const string CatIcon = "M3 9 L3 3 Q4 2 7 5 Q10 4 13 5 Q16 2 17 3 L17 9 C20 17 13 18 10 18 C7 18 0 17 3 9 M7 10 v1 M13 10 v1 M9 13 q1 2 2 0";
        private const string WaveIcon = "M2 9 v2 M6 5 v10 M10 2 v16 M14 6 v8 M18 8 v4";
        private const string BellIcon = "M8 17 Q10 20 12 17 M10 2 V3 M3 14 H17 C13 10 18 3 10 3 C2 3 7 10 3 14 Z";
        private const string EditIcon = "M3 13 L13 3 Q14 2 15 3 L17 5 Q18 6 17 7 L7 17 L2 18 Z M12 5 L15 8 M11 17 H18";
        private const string SlidersIcon = "M2 6 H5 M10 6 H18 M2 14 H10 M15 14 H18 M5 6 a2.5 2.5 0 1 0 5 0 a2.5 2.5 0 1 0 -5 0 M10 14 a2.5 2.5 0 1 0 5 0 a2.5 2.5 0 1 0 -5 0";
        private const string RefreshIcon = "M17 8 A7 7 0 1 0 16 14 M17 3 V8 H12";
        private const string Down = "M5 8 L10 13 15 8";
        private const string Next = "M8 5 L13 10 8 15";

        internal Options(Portrait owner, bool dark)
        {
            portrait = owner;
            AllowsTransparency = true;
            StaysOpen = false;
            Placement = PlacementMode.MousePoint;
            PlacementTarget = owner;
            PopupAnimation = PopupAnimation.Fade;
            foreground = Portrait.ColorBrush(dark ? "#f1efff" : "#302c48");
            muted = Portrait.ColorBrush(dark ? "#b9b6d2" : "#696780");
            hover = Portrait.ColorBrush(dark ? "#3e3b57" : "#eae6fc");
            selected = Portrait.ColorBrush(dark ? "#423b60" : "#eeeaff");
            accent = Portrait.ColorBrush(dark ? "#d3c5ff" : "#6045b8");
            rail = Portrait.ColorBrush(dark ? "#5b5873" : "#c8c6db");
            purple = Portrait.ColorBrush(dark ? "#c4b2ff" : "#7054c9");
            inset = Portrait.ColorBrush(dark ? "#1c1c2d" : "#f3f1fc");
            surface = Portrait.ColorBrush(dark ? "#27273b" : "#ffffff");
            TextElement.SetFontFamily(rows, new FontFamily("Microsoft YaHei UI, Segoe UI"));
            TextElement.SetFontSize(rows, 13);
            TextElement.SetForeground(rows, foreground);
            rows.Resources["Hover"] = hover;
            rows.Resources["Ink"] = foreground;
            rows.Resources["Purple"] = purple;
            rows.Resources["OnChoice"] = dark ? Portrait.ColorBrush("#241d43") : Brushes.White;
            scroll.Resources["Rail"] = rail;
            scroll.Resources[typeof(ScrollBar)] = scrollStyle;
            scroll.Content = rows;
            Child = new Border {
                Background = surface, BorderBrush = Portrait.ColorBrush(dark ? "#514c6b" : "#dcd7f0"),
                BorderThickness = new Thickness(1), Width = 320, UseLayoutRounding = true,
                CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 9, 10, 8), Child = scroll
            };
            Child.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape) { finishEdit = null; IsOpen = false; }
            };
            Closed += delegate { CommitEdit(); };
        }

        private void CommitEdit()
        {
            Action pending = finishEdit;
            finishEdit = null;
            if (pending != null) pending();
        }

        private static Path Icon(string data, Brush stroke)
        {
            return new Path { Data = Geometry.Parse(data), Width = 20, Height = 20, Stroke = stroke,
                StrokeThickness = 1.65, VerticalAlignment = VerticalAlignment.Center,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
        }

        private TextBlock Text(string label, Brush ink, double size = 13)
        {
            return new TextBlock { Text = label, Foreground = ink, FontSize = size,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        }

        private static void Right(DockPanel row, FrameworkElement item)
        {
            DockPanel.SetDock(item, Dock.Right);
            row.Children.Add(item);
        }

        private StackPanel Label(string name, string symbol, Brush ink)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            if (symbol != null) {
                var icon = Icon(symbol, ink);
                icon.Margin = new Thickness(0, 0, 9, 0);
                line.Children.Add(icon);
            }
            line.Children.Add(Text(name, foreground));
            return line;
        }

        private Button Command(string name, Action click, bool highlight = false)
        {
            var button = new Button { Content = name, Template = template, FontSize = 13,
                Height = 32, Cursor = Cursors.Hand, Background = highlight ? selected : Brushes.Transparent,
                Foreground = highlight ? accent : foreground, Padding = new Thickness(6, 0, 6, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = click != null };
            AutomationProperties.SetName(button, name);
            button.Click += delegate { IsOpen = false; click(); };
            return button;
        }

        private void Header(Action refresh, Action playStars)
        {
            var row = new DockPanel { Margin = new Thickness(6, 3, 3, 5) };
            var badge = new Grid { Width = 40, Height = 40 };
            badge.Children.Add(new Ellipse { Fill = selected });
            avatar = new Ellipse { Fill = new ImageBrush(portrait.Cat.Source) };
            RenderOptions.SetBitmapScalingMode(avatar, BitmapScalingMode.HighQuality);
            badge.Children.Add(avatar);
            badge.Children.Add(new Path {
                Data = Geometry.Parse("M7 0 Q8 6 14 7 Q8 8 7 14 Q6 8 0 7 Q6 6 7 0 Z"),
                Fill = Portrait.ColorBrush("#ffda83"), Stroke = accent, StrokeThickness = 1.3,
                StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false
            });
            var game = Command("和哈基米接星星 · 20 秒", playStars);
            game.Name = "StarGame";
            game.ToolTip = game.Content;
            game.Content = badge;
            game.Width = game.Height = 40;
            game.Padding = new Thickness(0);
            game.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(game);
            var action = Command("刷新 Gemini 额度", refresh, true);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 0, 5, 0) };
            content.Children.Add(Icon(RefreshIcon, accent));
            content.Children.Add(Text(" 刷新额度", accent));
            action.Content = content;
            action.ToolTip = "刷新 Gemini 额度";
            Right(row, action);
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var heading = Text("哈基米", foreground, 16);
            heading.FontWeight = FontWeights.SemiBold;
            title.Children.Add(heading);
            title.Children.Add(Text("v" + ReleaseInfo.Current, muted, 11));
            row.Children.Add(title);
            rows.Children.Add(row);
            Divider();
        }

        private void Divider()
        {
            rows.Children.Add(new Border { Background = hover, Height = 1, Margin = new Thickness(5, 4, 5, 4) });
        }

        private DockPanel Summary(string title, string symbol, TextBlock current, Path arrow)
        {
            var row = new DockPanel();
            Right(row, arrow);
            current.Margin = new Thickness(5, 0, 4, 0);
            current.MaxWidth = 129;
            current.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = current });
            Right(row, current);
            row.Children.Add(Label(title, symbol, purple));
            return row;
        }

        private StackPanel Section(string name, string title, string symbol, TextBlock current)
        {
            var arrow = Icon(Down, muted);
            var toggle = new ToggleButton { Template = template, Height = 35, Name = name, Background = Brushes.Transparent,
                Content = Summary(title, symbol, current, arrow), Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 0, 6, 0) };
            AutomationProperties.SetName(toggle, title);
            var body = new StackPanel();
            var panel = new Border { Child = body, Background = inset, Padding = new Thickness(6),
                CornerRadius = new CornerRadius(11), Margin = new Thickness(1, 1, 1, 4), Visibility = Visibility.Collapsed };
            toggle.Checked += delegate {
                CommitEdit();
                if (expanded != null) expanded.IsChecked = false;
                expanded = toggle;
                panel.Visibility = Visibility.Visible;
                arrow.Data = Geometry.Parse("M5 12 L10 7 15 12");
                current.Foreground = accent;
                if (IsOpen) Dispatcher.BeginInvoke(new Action(() => {
                    if (expanded == toggle && scroll.ScrollableHeight > 0) panel.BringIntoView();
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            };
            toggle.Unchecked += delegate {
                CommitEdit();
                expanded = null;
                panel.Visibility = Visibility.Collapsed;
                arrow.Data = Geometry.Parse(Down);
                current.Foreground = muted;
            };
            rows.Children.Add(toggle);
            rows.Children.Add(panel);
            return body;
        }

        private RadioButton Choice(string name, string label, bool chosen, Action click)
        {
            var tile = new RadioButton { Name = name, Content = label, Template = choiceTemplate, Height = 30,
                IsChecked = chosen, Margin = new Thickness(2), FontSize = 13,
                Cursor = Cursors.Hand, Background = surface };
            tile.Click += delegate { click(); };
            return tile;
        }

        private void ScaleRow(StackPanel parent, string title, int current, Action<int> change)
        {
            var row = new DockPanel { Margin = new Thickness(6, 4, 4, 4) };
            row.Children.Add(new TextBlock { Text = title, Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center });
            var slider = new Slider { Minimum = 60, Maximum = 160, TickFrequency = 5,
                SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                Value = current, Template = sliderTemplate, Foreground = purple, Background = rail,
                Cursor = Cursors.Hand, Margin = new Thickness(10, 0, 10, 0) };
            var input = new TextBox { Text = current.ToString(), MaxLength = 3, BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                Foreground = foreground, CaretBrush = foreground, Background = Brushes.Transparent };
            var group = new DockPanel();
            var unit = new TextBlock { Text = "%", Foreground = muted, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            DockPanel.SetDock(unit, Dock.Right);
            group.Children.Add(unit);
            group.Children.Add(input);
            var box = new Border { Width = 56, Height = 27, Child = group, Background = Brushes.Transparent, BorderBrush = rail,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) };
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(box);
            row.Children.Add(slider);
            parent.Children.Add(row);
            System.Windows.Automation.AutomationProperties.SetName(slider, title);
            System.Windows.Automation.AutomationProperties.SetName(input, title + "百分比");
            slider.ValueChanged += delegate {
                int value = (int)slider.Value;
                input.Text = value.ToString();
                change(value);
            };
            Action apply = delegate {
                int value;
                if (int.TryParse(input.Text, out value))
                    slider.Value = Math.Max(60, Math.Min(160, (value + 2) / 5 * 5));
                input.Text = ((int)slider.Value).ToString();
            };
            // The overlay and WPF popups do not activate on click. Request keyboard
            // input only when editing a number, never when the menu first appears.
            box.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (input.IsKeyboardFocused) return;
                var source = PresentationSource.FromVisual(input) as HwndSource;
                if (source != null) { SetForegroundWindow(source.Handle); SetFocus(source.Handle); }
                input.Focus();
                input.SelectAll();
                e.Handled = true;
            };
            input.GotKeyboardFocus += delegate { box.BorderBrush = purple; finishEdit = apply; input.SelectAll(); };
            input.LostKeyboardFocus += delegate {
                box.BorderBrush = rail;
                if (finishEdit == apply) { finishEdit = null; apply(); }
            };
            input.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { apply(); input.SelectAll(); e.Handled = true; }
            };
        }

        private CheckBox Toggle(string label, bool enabled, string symbol = null)
        {
            var toggle = new CheckBox { Content = Label(label, symbol, purple), IsChecked = enabled,
                Template = checkTemplate, Height = symbol == null ? 32 : 35, Cursor = Cursors.Hand, BorderBrush = rail };
            AutomationProperties.SetName(toggle, label);
            return toggle;
        }

        private void Appearance(Preferences p, Action<int> skin, Action<int> size, Action<int> bubbleSize)
        {
            string[] labels = { "哈基米", "炫彩哈基米" };
            bool custom = !string.IsNullOrEmpty(p.CustomSkin);
            var value = Text(custom ? "自定义" : labels[p.Skin], muted, 12);
            var panel = Section("Appearance", "形象与大小", CatIcon, value);
            var grid = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(0, 0, 0, 5) };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                grid.Children.Add(Choice("Skin" + i, labels[i], !custom && p.Skin == i, delegate {
                    skin(index);
                    value.Text = labels[p.Skin];
                    avatar.Fill = new ImageBrush(portrait.Cat.Source);
                }));
            }
            panel.Children.Add(grid);
            ScaleRow(panel, "角色大小", p.CharacterPercent, size);
            ScaleRow(panel, "气泡大小", p.BubblePercent, bubbleSize);
        }

        private void SoundPicker(Preferences p, Action<int> sound, Action<int> customize)
        {
            bool custom = !string.IsNullOrEmpty(p.CustomSound);
            var value = Text(custom ? "自定义 · " + p.CustomSound : Sounds.Name(p.Sound), muted, 12);
            var panel = Section("Sounds", "点击音效", WaveIcon, value);
            var grid = new UniformGrid { Columns = 3 };
            var more = Command("自定义音效", () => customize(2), custom);
            foreach (int id in Sounds.Ids)
            {
                string label = Sounds.Name(id);
                var tile = Choice("Sound" + id, label, !custom && p.Sound == id, delegate {
                    sound(id);
                    value.Text = label;
                    more.Background = Brushes.Transparent;
                });
                tile.ToolTip = id == 0 ? "关闭点击音效" : "试听并使用「" + label + "」";
                grid.Children.Add(tile);
            }
            more.Content = "＋ 自定义";
            more.Foreground = accent;
            more.Margin = new Thickness(2);
            more.Height = 30;
            more.ToolTip = "导入或管理个人音效";
            grid.Children.Add(more);
            panel.Children.Add(grid);
        }

        private static string UpdateMode(Preferences p, string label)
        {
            if (label != "手动更新") return label;
            if (!p.AutoCheckUpdates) return "手动更新";
            return p.SilentUpdates ? "静默更新" : "仅提醒";
        }

        private void UpdateControls(Preferences p, Action clearCache, Action updateOptions, string label, Action update)
        {
            var value = Text(UpdateMode(p, label), muted, 12);
            var panel = Section("Maintenance", "更新与缓存", SlidersIcon, value);
            var check = Toggle("自动检查更新", p.AutoCheckUpdates);
            check.Name = "AutoCheck";
            check.ToolTip = "每 24 小时最多检查一次，关闭后仅手动更新。";
            var silent = Toggle("静默自动更新", p.AutoCheckUpdates && p.SilentUpdates);
            silent.Name = "Silent";
            silent.ToolTip = "关闭后，有新版本时只用气泡提醒。";
            silent.IsEnabled = p.AutoCheckUpdates;
            check.Click += delegate {
                p.AutoCheckUpdates = check.IsChecked == true;
                silent.IsEnabled = p.AutoCheckUpdates;
                silent.IsChecked = p.AutoCheckUpdates && p.SilentUpdates;
                updateOptions();
                value.Text = UpdateMode(p, label);
            };
            silent.Click += delegate {
                p.SilentUpdates = silent.IsChecked == true;
                updateOptions();
                value.Text = UpdateMode(p, label);
            };
            panel.Children.Add(check);
            panel.Children.Add(silent);
            var tools = new UniformGrid { Columns = 2, Margin = new Thickness(1, 4, 1, 1) };
            var command = Command(label, update, true);
            command.Name = "ManualUpdate";
            tools.Children.Add(command);
            tools.Children.Add(Command("清除额度缓存", clearCache));
            panel.Children.Add(tools);
        }

        internal void Build(Preferences p, Action refresh, Action<int> skin, Action<int> size, Action<int> bubbleSize,
            Action<int> sound, Action<bool> reminders, Action<int> customize, Action reset, Action exit, Action clearCache,
            Action updateOptions, string updateLabel, Action update, double workHeight = 0, Action playStars = null)
        {
            expanded = null;
            rows.Children.Clear();
            scroll.ScrollToTop();
            // Use the host monitor's work area in logical pixels, including at high DPI.
            ((FrameworkElement)Child).MaxHeight = workHeight > 0 ? Math.Max(150, workHeight - 20) : SystemParameters.WorkArea.Height;
            Header(refresh, playStars);
            Appearance(p, skin, size, bubbleSize);
            SoundPicker(p, sound, customize);
            var notify = Toggle("回复与提问提醒", p.Reminders, BellIcon);
            notify.Name = "Reminders";
            notify.Click += delegate { reminders(notify.IsChecked == true); };
            rows.Children.Add(notify);
            var personal = Command("自定义台词、形象和音效…", () => customize(0));
            personal.Content = Summary("自定义内容", EditIcon, Text("台词 · 形象 · 音效", muted, 12), Icon(Next, muted));
            personal.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            personal.Height = 35;
            personal.Padding = new Thickness(9, 0, 6, 0);
            rows.Children.Add(personal);
            UpdateControls(p, clearCache, updateOptions, updateLabel, update);
            Divider();
            var footer = new UniformGrid { Rows = 1, Columns = 2 };
            var home = Command("回到右下角", reset);
            home.Foreground = muted;
            var quit = Command("退出挂件", exit);
            quit.Foreground = muted;
            footer.Children.Add(home);
            footer.Children.Add(quit);
            rows.Children.Add(footer);
        }
    }
}

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace Hajimi
{
    // One small pop-up keeps all controls available without opening a dashboard.
    internal sealed class Options : Popup
    {
        private readonly Brush foreground, muted, hover, selected, accent, rail, purple;
        private readonly StackPanel rows = new StackPanel();
        private Action finishEdit;
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);

        private readonly ControlTemplate template = (ControlTemplate)XamlReader.Parse(
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                  TargetType='Button'>
                <Border CornerRadius='6' Background='{TemplateBinding Background}' Padding='3,4'>
                  <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                </Border>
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
            @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='CheckBox'>
                <DockPanel Background='Transparent'>
                  <Border Width='15' Height='15' CornerRadius='4' BorderThickness='1' BorderBrush='{TemplateBinding BorderBrush}'>
                    <Path Name='Tick' Data='M 2,6 L 5,9 L 11,3' StrokeThickness='2' StrokeLineJoin='Round'
                          Stroke='{TemplateBinding BorderBrush}' Visibility='Hidden'/>
                  </Border>
                  <ContentPresenter VerticalAlignment='Center' Margin='7,0,0,0'/>
                </DockPanel>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsChecked' Value='True'><Setter TargetName='Tick' Property='Visibility' Value='Visible'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>");

        internal Options(UIElement owner, bool dark)
        {
            AllowsTransparency = true;
            StaysOpen = false;
            Placement = PlacementMode.MousePoint;
            PlacementTarget = owner;
            PopupAnimation = PopupAnimation.Fade;
            foreground = Portrait.ColorBrush(dark ? "#edf4ff" : "#293651");
            muted = Portrait.ColorBrush(dark ? "#b6bfda" : "#657491");
            hover = Portrait.ColorBrush(dark ? "#3a435a" : "#eff3fb");
            selected = Portrait.ColorBrush(dark ? "#484264" : "#eeeaff");
            accent = Portrait.ColorBrush(dark ? "#ddd1ff" : "#5d52bd");
            rail = Portrait.ColorBrush(dark ? "#535974" : "#d6d8ed");
            purple = Portrait.ColorBrush(dark ? "#bcabff" : "#715ad0");
            TextElement.SetFontFamily(rows, new FontFamily("Microsoft YaHei UI"));
            TextElement.SetFontSize(rows, 13);
            Child = new Border {
                Background = Portrait.ColorBrush(dark ? "#242839" : "#ffffff"),
                BorderBrush = Portrait.ColorBrush(dark ? "#4c5875" : "#c6d4eb"),
                BorderThickness = new Thickness(1), Width = 284, UseLayoutRounding = true,
                CornerRadius = new CornerRadius(12), Padding = new Thickness(9), Child = rows
            };
            Child.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape) { finishEdit = null; IsOpen = false; }
            };
            Closed += delegate {
                Action pending = finishEdit;
                finishEdit = null;
                if (pending != null) pending();
            };
        }

        private Button ButtonFor(string text, bool chosen, Action click)
        {
            var normal = chosen ? selected : Brushes.Transparent;
            var button = new Button { Content = text, Template = template, FontSize = 13,
                FontFamily = new FontFamily("Microsoft YaHei UI"), Height = 31, Cursor = Cursors.Hand,
                Background = normal, Foreground = chosen ? accent : foreground,
                FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(1) };
            button.MouseEnter += delegate { if (!chosen) button.Background = hover; };
            button.MouseLeave += delegate { button.Background = normal; };
            button.Click += delegate { IsOpen = false; click(); };
            return button;
        }

        private void Choices(string title, string[] labels, int current, Action<int> choose)
        {
            rows.Children.Add(new TextBlock { Text = title, Foreground = muted, FontSize = 12,
                FontFamily = new FontFamily("Microsoft YaHei UI"), Margin = new Thickness(6, 5, 0, 3) });
            var grid = new UniformGrid { Rows = 1, Columns = labels.Length };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                grid.Children.Add(ButtonFor(labels[i], i == current, () => choose(index)));
            }
            rows.Children.Add(grid);
        }

        private void ScaleRow(string title, int current, Action<int> change)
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
            rows.Children.Add(row);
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

        private CheckBox Toggle(string label, bool enabled)
        {
            return new CheckBox { Content = label, IsChecked = enabled, Template = checkTemplate,
                Cursor = Cursors.Hand, Foreground = foreground, BorderBrush = purple,
                Margin = new Thickness(6, 7, 3, 4) };
        }

        internal void Build(Preferences p, Action refresh, Action<int> skin, Action<int> size, Action<int> bubbleSize,
            Action<int> sound, Action<bool> reminders, Action customize, Action reset, Action exit, Action clearCache,
            Action updateOptions, string updateLabel, Action update)
        {
            rows.Children.Clear();
            var quota = new UniformGrid { Rows = 1, Columns = 2 };
            quota.Children.Add(ButtonFor("刷新 Gemini 额度", true, refresh));
            quota.Children.Add(ButtonFor("清除额度缓存", false, clearCache));
            rows.Children.Add(quota);
            bool customSkin = !string.IsNullOrEmpty(p.CustomSkin);
            bool customSound = !string.IsNullOrEmpty(p.CustomSound);
            Choices(customSkin ? "形象 · 自定义" : "形象", new[] { "哈基米", "炫彩哈基米" },
                customSkin ? -1 : p.Skin, skin);
            ScaleRow("角色大小", p.CharacterPercent, size);
            ScaleRow("气泡大小", p.BubblePercent, bubbleSize);
            int[] soundIds = { 0, 2, 3 };
            Choices(customSound ? "音效 · 自定义" : "音效", new[] { "静音", "嘀嘟", "鸭鸭" },
                customSound ? -1 : Array.IndexOf(soundIds, p.Sound), index => sound(soundIds[index]));
            rows.Children.Add(ButtonFor("自定义台词、形象和音效…", false, customize));
            var notify = Toggle("回复与提问提醒", p.Reminders);
            notify.Click += delegate { reminders(notify.IsChecked == true); };
            rows.Children.Add(notify);
            var toggles = new UniformGrid { Rows = 1, Columns = 2 };
            var check = Toggle("自动检查更新", p.AutoCheckUpdates);
            check.ToolTip = "每 24 小时最多检查一次，关闭后仅手动更新。";
            var silent = Toggle("静默自动更新", p.AutoCheckUpdates && p.SilentUpdates);
            silent.ToolTip = "关闭后，有新版本时只用气泡提醒。";
            silent.IsEnabled = p.AutoCheckUpdates;
            silent.Opacity = silent.IsEnabled ? 1 : .45;
            check.Click += delegate {
                p.AutoCheckUpdates = check.IsChecked == true;
                silent.IsEnabled = p.AutoCheckUpdates;
                silent.Opacity = silent.IsEnabled ? 1 : .45;
                silent.IsChecked = p.AutoCheckUpdates && p.SilentUpdates;
                updateOptions();
            };
            silent.Click += delegate {
                p.SilentUpdates = silent.IsChecked == true;
                updateOptions();
            };
            toggles.Children.Add(check);
            toggles.Children.Add(silent);
            rows.Children.Add(toggles);
            var version = new UniformGrid { Rows = 1, Columns = 2, Margin = new Thickness(0, 3, 0, 0) };
            version.Children.Add(new TextBlock { Text = "当前 v" + ReleaseInfo.Current, Foreground = muted,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), FontSize = 12 });
            var command = ButtonFor(updateLabel, true, update);
            command.IsEnabled = update != null;
            version.Children.Add(command);
            rows.Children.Add(version);
            rows.Children.Add(new Border { Background = hover, Height = 1, Margin = new Thickness(2, 7, 2, 5) });
            var footer = new UniformGrid { Rows = 1, Columns = 2 };
            footer.Children.Add(ButtonFor("回到右下角", false, reset));
            footer.Children.Add(ButtonFor("退出挂件", false, exit));
            rows.Children.Add(footer);
        }
    }
}

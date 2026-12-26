using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace Hajimi;

internal sealed class PersonalWindow : Window
{
    private readonly Personal library;
    private readonly Preferences prefs;
    private readonly Action changed;
    private readonly Action<string> say, previewSound;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 24 };
    private readonly Image image = new() { Height = 122, Stretch = Stretch.Uniform };
    private Bitmap thumbnail;
    private bool closed;

    internal PersonalWindow(Personal library, Preferences p, Action changed, Action<string> say, Action<string> previewSound)
    {
        this.library = library;
        prefs = p;
        this.changed = changed;
        this.say = say;
        this.previewSound = previewSound;
        Title = "哈基米 · 自定义内容";
        Width = 464;
        Height = 512;
        MinWidth = 360;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var tabs = new TabControl
        {
            Items =
            {
                new TabItem { Header = "台词", Content = Quotes() },
                new TabItem { Header = "形象", Content = Media(true) },
                new TabItem { Header = "音效", Content = Media(false) }
            }
        };
        var panel = new DockPanel { Margin = new Thickness(18, 12) };
        DockPanel.SetDock(status, Dock.Bottom);
        panel.Children.Add(status);
        panel.Children.Add(tabs);
        Content = panel;
        Closed += (_, _) =>
        {
            closed = true;
            image.Source = null;
            thumbnail?.Dispose();
        };
    }

    private void Run(Action work)
    {
        try
        {
            status.Text = "";
            work();
        }
        catch (InvalidDataException ex) { status.Text = ex.Message; }
        catch (Exception) { status.Text = "操作失败，请检查文件格式和目录权限。"; }
    }

    private Button ActionButton(string label, Action action = null)
    {
        var button = new Button { Content = label, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 6, 6) };
        if (action != null) button.Click += (_, _) => Run(action);
        return button;
    }

    private Button RemoveButton(ComboBox select, Action<string> remove)
    {
        const string label = "删除";
        string pending = null;
        var button = ActionButton(label);
        void Reset()
        {
            pending = null;
            button.Content = label;
        }
        select.SelectionChanged += (_, _) => Reset();
        button.LostFocus += (_, _) => Reset();
        button.Click += (_, _) => Run(() =>
        {
            var item = Selected(select);
            if (pending == item)
            {
                Reset();
                remove(item);
            }
            else
            {
                pending = item;
                button.Content = "确认删除";
                status.Text = "再点一次，将从个人库移除此项。";
            }
        });
        return button;
    }

    private static string Selected(ComboBox box) =>
        box.SelectedItem as string ?? throw new InvalidDataException("请先从列表选择一项。");

    private static ComboBox Choices() => new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        PlaceholderText = "请选择已添加的内容",
        MaxDropDownHeight = 210
    };

    private static ScrollViewer Page(string description, params Control[] children)
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(2, 12) };
        panel.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        foreach (var child in children) panel.Children.Add(child);
        return new ScrollViewer { Content = panel };
    }

    private Control Quotes()
    {
        var select = Choices();
        var edit = new TextBox { Watermark = "写一句给哈基米的台词…", MinHeight = 106, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap };
        select.SelectionChanged += (_, _) => edit.Text = select.SelectedItem as string ?? "";
        void Reload(string active)
        {
            select.ItemsSource = library.Lines();
            select.SelectedItem = active;
            edit.Text = active ?? "";
        }
        void Write(string previous, string next)
        {
            var value = next == null ? null : Personal.Normalize(next);
            library.Edit(previous, value);
            Reload(value);
            changed();
            status.Text = next == null ? "台词已移除。" : "台词已保存。";
        }
        Reload(null);
        return Page("每句最多 60 个字符、4 行。选择已有台词可修改。", select, edit,
            new WrapPanel
            {
                Children =
                {
                    ActionButton("试说", () => say(Personal.Normalize(edit.Text))),
                    ActionButton("添加", () => Write(null, edit.Text ?? "")),
                    ActionButton("保存修改", () => Write(Selected(select), edit.Text ?? "")),
                    RemoveButton(select, line => Write(line, null)),
                    ActionButton("清空输入", () => { select.SelectedItem = null; edit.Text = ""; })
                }
            });
    }

    private Control Media(bool skin)
    {
        var select = Choices();
        var active = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        string Current() => skin ? prefs.CustomSkin : prefs.CustomSound;
        string GetPath(string name) => (skin ? library.SkinPath(name) : library.SoundPath(name))
            ?? throw new InvalidDataException("找不到这份素材，请重新导入。");
        void Reload()
        {
            select.ItemsSource = library.Files(skin);
            select.SelectedItem = Current();
            active.Text = "当前使用  " + (Current() ?? (skin ? "内置形象" : "内置音效"));
        }
        void Use(string name)
        {
            if (name != null) GetPath(name);
            if (skin) prefs.CustomSkin = name;
            else prefs.CustomSound = name;
            changed();
            Reload();
            status.Text = name == null ? "已恢复内置。" : "已应用。";
        }
        if (skin)
        {
            select.SelectionChanged += (_, _) => Run(() =>
            {
                image.Source = null;
                thumbnail?.Dispose();
                thumbnail = null;
                if (select.SelectedItem is not string name) return;
                image.Source = thumbnail = new Bitmap(GetPath(name));
            });
        }
        Run(Reload);
        var import = ActionButton("导入并使用…");
        import.Click += async (_, _) =>
        {
            import.IsEnabled = false;
            try
            {
                var kind = new FilePickerFileType(skin ? "PNG / JPEG" : "WAV")
                {
                    Patterns = skin ? ["*.png", "*.jpg", "*.jpeg"] : ["*.wav"],
                    AppleUniformTypeIdentifiers = skin ? ["public.png", "public.jpeg"] : ["com.microsoft.waveform-audio"],
                    MimeTypes = skin ? ["image/png", "image/jpeg"] : ["audio/wav", "audio/x-wav"]
                };
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = skin ? "选择形象" : "选择音效", FileTypeFilter = [kind]
                });
                if (files.Count == 0) return;
                using var file = files[0];
                using var input = await file.OpenReadAsync();
                string name = file.Name;
                string added = await Task.Run(() => library.Import(skin, name, input));
                if (!closed) Run(() => Use(added));
            }
            catch (InvalidDataException ex) { if (!closed) status.Text = ex.Message; }
            catch (Exception) { if (!closed) status.Text = "无法导入文件，请检查格式和目录权限。"; }
            finally { import.IsEnabled = true; }
        };
        var actions = new WrapPanel { Children = { import } };
        if (!skin) actions.Children.Add(ActionButton("试听", () => previewSound(GetPath(Selected(select)))));
        actions.Children.Add(ActionButton("使用", () => Use(Selected(select))));
        actions.Children.Add(ActionButton("恢复内置", () => Use(null)));
        actions.Children.Add(RemoveButton(select, name =>
        {
            library.Remove(skin, name);
            if (Current() == name) Use(null);
            else Reload();
            status.Text = "已删除个人库中的副本。";
        }));
        var hint = skin ? "PNG 或 JPEG，最多 12 MB、1600 万像素。推荐透明 PNG。" : "WAV，最多 5 MB。推荐较短的点击音效。";
        return Page(hint, active, select, skin ? image : new TextBlock { Text = "导入时复制到个人库，删除副本会保留原文件。", TextWrapping = TextWrapping.Wrap }, actions);
    }
}

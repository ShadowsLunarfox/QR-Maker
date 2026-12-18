using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace QRStudio;

public partial class MainWindow : Window
{
    private readonly Settings settings;
    private Snapshot current;
    private readonly EditHistory history;
    private readonly Dictionary<string, Control> editors = [];
    private readonly Dictionary<string, StackPanel> contentPanels = [];
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly DispatcherTimer historyTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer themeTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ComboBox templates = null!;
    private TextBox templateName = null!;
    private TextBlock logoName = null!;
    private bool updating, rendering, working, closed;
    private int revision;
    private string? appliedTheme;

    private sealed record Choice(string Key, string Label) { public override string ToString() => Label; }
    private static Choice C(string key, string label) => new(key, label);

    public MainWindow()
    {
        settings = Settings.Load(); current = settings.Last;
        history = new(current);
        InitializeComponent();
        SourceInitialized += (_, _) => NativeColorPicker.SetTitleTheme(this, appliedTheme == "Dark");
        BuildEditors();
        SetChoices(ThemeBox, [C("System", "跟随系统"), C("Light", "浅色"), C("Dark", "深色")]);
        Select(ThemeBox, settings.Theme);
        ThemeBox.SelectionChanged += (_, _) => { settings.Theme = Key(ThemeBox); ApplyTheme(); };
        SetChoices(SurfaceBox, [C("Checkerboard", "棋盘格"), C("White", "白色底板"), C("Charcoal", "深色底板")]);
        SetChoices(FormatBox, [C("PNG", "PNG"), C("SVG", "SVG"), C("WebP", "WebP"), C("JPG", "JPG")]);
        SurfaceBox.SelectionChanged += (_, _) => { if (!updating) ChangeSnapshot(current with { Surface = Key(SurfaceBox) }); PaintSurface(); };
        FormatBox.SelectionChanged += (_, _) => { if (!updating) ChangeSnapshot(current with { Format = Key(FormatBox) }); };
        SizeBox.TextChanged += (_, _) => Edit(nameof(Options.Size), SizeBox.Text);
        previewTimer.Tick += async (_, _) => { previewTimer.Stop(); await PreviewAsync(); };
        historyTimer.Tick += (_, _) => FlushHistory();
        themeTimer.Tick += (_, _) => ApplyTheme(); themeTimer.Start();
        PreviewKeyDown += OnKey;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) ChooseLogo(paths[0]); };
        Closing += OnClosing;
        ApplyTheme(); Refresh(); Schedule();
    }

    private void BuildEditors()
    {
        Heading(ContentFields, "从内容开始", "选择类型，再填写要分享的信息。");
        AddCombo(ContentFields, "内容类型", nameof(Options.ContentType), [C("URL", "网址"), C("Text", "文本"), C("Wi-Fi", "Wi-Fi"), C("Contact", "联系人"), C("Phone", "电话"), C("Email", "邮件")]);
        foreach (var type in new[] { "URL", "Text", "Wi-Fi", "Contact", "Phone", "Email" })
        {
            var panel = new StackPanel(); contentPanels[type] = panel; ContentFields.Children.Add(panel);
        }
        AddText(contentPanels["URL"], "网址", nameof(Options.Url));
        Note(contentPanels["URL"], "可以输入 example.com，自动补充 https://。");
        AddText(contentPanels["Text"], "文本内容", nameof(Options.Text), multiline: true);
        AddText(contentPanels["Wi-Fi"], "网络名称（SSID）", nameof(Options.WifiSsid));
        AddCombo(contentPanels["Wi-Fi"], "加密类型", nameof(Options.WifiSecurity), [C("WPA", "WPA / WPA2 / WPA3"), C("WEP", "WEP"), C("nopass", "开放网络")]);
        Label(contentPanels["Wi-Fi"], "密码");
        var password = new PasswordBox(); editors[nameof(Options.WifiPassword)] = password;
        password.PasswordChanged += (_, _) => Edit(nameof(Options.WifiPassword), password.Password);
        contentPanels["Wi-Fi"].Children.Add(password);
        AddCheck(contentPanels["Wi-Fi"], "隐藏网络", nameof(Options.WifiHidden));
        Note(contentPanels["Wi-Fi"], "密码仅在当前会话中保留，不会写入设置或模板。");
        foreach (var (label, name) in new[] { ("姓名", nameof(Options.ContactName)), ("电话", nameof(Options.ContactPhone)),
            ("邮箱", nameof(Options.ContactEmail)), ("公司 / 组织", nameof(Options.ContactOrganization)),
            ("地址", nameof(Options.ContactAddress)), ("网站", nameof(Options.ContactUrl)) }) AddText(contentPanels["Contact"], label, name);
        AddText(contentPanels["Phone"], "电话号码", nameof(Options.Phone));
        Note(contentPanels["Phone"], "建议包含国家区号，例如 +60 12 345 6789。");
        AddText(contentPanels["Email"], "收件人邮箱", nameof(Options.EmailTo));
        AddText(contentPanels["Email"], "主题", nameof(Options.EmailSubject));
        AddText(contentPanels["Email"], "正文", nameof(Options.EmailBody), multiline: true);

        Heading(DesignFields, "打造你的风格", "颜色、形状与细节，随改随预览。");
        Label(DesignFields, "配色预设");
        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (key, p) in QrRenderer.Presets)
        {
            var button = new Button { Content = key, Margin = new Thickness(0, 0, 5, 6), Padding = new Thickness(10, 8, 10, 8),
                Foreground = Brushes.White, Background = Brush(p.A), ToolTip = "应用 " + key + " 风格" };
            button.Click += (_, _) => ApplyEdit(current with { Options = current.Options with
                { Foreground = p.A, Secondary = p.B, Background = p.Bg, Gradient = p.Gradient, Shape = p.Shape, FinderColor = p.A, FinderStyle = "Rounded" } });
            presets.Children.Add(button);
        }
        DesignFields.Children.Add(presets);
        AddText(DesignFields, "前景颜色", nameof(Options.Foreground), color: true);
        AddText(DesignFields, "渐变终点颜色", nameof(Options.Secondary), color: true);
        AddText(DesignFields, "背景颜色", nameof(Options.Background), color: true);
        AddCombo(DesignFields, "渐变", nameof(Options.Gradient), [C("Solid", "纯色"), C("Horizontal", "水平"), C("Vertical", "垂直"), C("Diagonal", "对角"), C("Radial", "径向")]);
        AddCombo(DesignFields, "码点形状", nameof(Options.Shape), [C("Square", "方形"), C("Rounded", "圆角"), C("Dots", "圆点"), C("Diamond", "菱形")]);
        AddText(DesignFields, "定位点颜色", nameof(Options.FinderColor), color: true);
        AddCombo(DesignFields, "定位点样式", nameof(Options.FinderStyle), [C("Square", "方形"), C("Rounded", "圆角")]);
        AddSlider(DesignFields, "前景不透明度", nameof(Options.ForegroundOpacity), 10, 100, "%");
        AddSlider(DesignFields, "背景不透明度", nameof(Options.BackgroundOpacity), 0, 100, "%");
        AddCheck(DesignFields, "透明背景", nameof(Options.Transparent));
        AddSlider(DesignFields, "四周留白", nameof(Options.Border), 4, 12, " 格");
        AddCombo(DesignFields, "旋转", nameof(Options.Rotation), [C("0", "0°"), C("90", "90°"), C("180", "180°"), C("270", "270°")]);
        Heading(DesignFields, "你的模板", "保存样式，套用时保留当前内容。");
        templates = new ComboBox(); DesignFields.Children.Add(templates);
        var templateButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        AddButton(templateButtons, "应用", (_, _) =>
        {
            if (templates.SelectedItem is string name && settings.Templates.TryGetValue(name, out var saved))
                ApplyEdit(saved with { Options = saved.Options.KeepContent(current.Options) });
        });
        AddButton(templateButtons, "删除", (_, _) =>
        {
            if (templates.SelectedItem is string name) { settings.Templates.Remove(name); RefreshTemplates(); Persist(); }
        });
        DesignFields.Children.Add(templateButtons);
        templateName = new TextBox { ToolTip = "输入模板名称", MaxLength = 80 };
        DesignFields.Children.Add(templateName);
        var save = new Button { Content = "保存当前样式", Margin = new Thickness(0, 8, 0, 8) };
        save.Click += (_, _) =>
        {
            var name = templateName.Text.Trim();
            if (name.Length == 0) { StatusText.Text = "请先输入模板名称。"; templateName.Focus(); return; }
            if (settings.Templates.ContainsKey(name) && MessageBox.Show(this, $"覆盖模板“{name}”？", "保存模板", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            settings.Templates[name] = current with { Options = current.Options with { WifiPassword = "" } };
            RefreshTemplates(); templates.SelectedItem = name; Persist(); StatusText.Text = "模板已保存。";
        };
        DesignFields.Children.Add(save);
        var reset = new Button { Content = "重置设计", Margin = new Thickness(0, 14, 0, 8) };
        reset.Click += (_, _) => ApplyEdit(new(new Options().KeepContent(current.Options), current.Format, current.Surface));
        DesignFields.Children.Add(reset);
        RefreshTemplates();

        Heading(LogoFields, "加入品牌标记", "拖入一张图片，或从本机选择。");
        var logoButtons = new WrapPanel();
        AddButton(logoButtons, "选择 Logo", (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|所有文件|*.*" };
            if (dialog.ShowDialog(this) == true) ChooseLogo(dialog.FileName);
        });
        AddButton(logoButtons, "移除", (_, _) => ApplyEdit(current with { Options = current.Options with { LogoPath = "" } }));
        LogoFields.Children.Add(logoButtons);
        logoName = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8) };
        logoName.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); LogoFields.Children.Add(logoName);
        AddCombo(LogoFields, "裁切方式", nameof(Options.LogoCrop), [C("Fit", "完整适应"), C("Center crop", "居中裁切"), C("Circle", "圆形裁切")]);
        AddSlider(LogoFields, "内边距", nameof(Options.LogoPadding), 0, 30, "%");
        AddSlider(LogoFields, "Logo 大小", nameof(Options.LogoSize), 8, 24, "%");
        AddSlider(LogoFields, "Logo 不透明度", nameof(Options.LogoOpacity), 0, 100, "%");
        AddCheck(LogoFields, "显示 Logo 底板", nameof(Options.LogoPlate));
        AddText(LogoFields, "底板颜色", nameof(Options.PlateColor), color: true);
        AddCombo(LogoFields, "底板形状", nameof(Options.PlateStyle), [C("Square", "方形"), C("Rounded", "圆角"), C("Circle", "圆形")]);
        Note(LogoFields, "使用高纠错级别 H。导出前会检查可扫描性，也建议用手机实际测试。");
    }

    private void Heading(Panel parent, string title, string description)
    {
        parent.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 6) });
        Note(parent, description);
    }
    private void Note(Panel parent, string text)
    {
        var note = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16), LineHeight = 20 };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); parent.Children.Add(note);
    }
    private void Label(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 7) });
    private void AddText(Panel parent, string label, string name, bool multiline = false, bool color = false)
    {
        Label(parent, label);
        var box = new TextBox { AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 150 : 36, VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden };
        editors[name] = box; box.TextChanged += (_, _) => Edit(name, box.Text);
        if (!color) { parent.Children.Add(box); return; }
        var grid = new Grid(); grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new() { Width = new GridLength(44) });
        var button = new Button { Content = "◉", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(0), ToolTip = "选择颜色" };
        button.Click += (_, _) =>
        {
            var picked = NativeColorPicker.Pick(this, box.Text);
            if (picked is not null) { box.Text = picked; FlushHistory(); }
        };
        Grid.SetColumn(button, 1); grid.Children.Add(box); grid.Children.Add(button); parent.Children.Add(grid);
    }
    private static void SetChoices(ComboBox box, Choice[] choices) => box.ItemsSource = choices;
    private static string Key(ComboBox box) => (box.SelectedItem as Choice)?.Key ?? "";
    private static void Select(ComboBox box, string value) => box.SelectedItem = box.Items.Cast<Choice>().FirstOrDefault(c => c.Key == value) ?? box.Items.Cast<Choice>().FirstOrDefault();
    private void AddCombo(Panel parent, string label, string name, Choice[] choices)
    {
        Label(parent, label); var box = new ComboBox(); SetChoices(box, choices); editors[name] = box;
        box.SelectionChanged += (_, _) => { Edit(name, Key(box)); if (name is nameof(Options.ContentType) or nameof(Options.WifiSecurity)) ShowContent(); };
        parent.Children.Add(box);
    }
    private void AddSlider(Panel parent, string label, string name, int min, int max, string unit)
    {
        var text = new TextBlock { Margin = new Thickness(0, 14, 0, 7) }; parent.Children.Add(text);
        var slider = new Slider { Minimum = min, Maximum = max, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(0, 4, 0, 8) };
        editors[name] = slider;
        slider.ValueChanged += (_, _) => { text.Text = $"{label}  ·  {(int)slider.Value}{unit}"; Edit(name, ((int)slider.Value).ToString()); };
        text.Text = $"{label}  ·  {min}{unit}";
        parent.Children.Add(slider);
    }
    private void AddCheck(Panel parent, string label, string name)
    {
        var check = new CheckBox { Content = label }; editors[name] = check;
        check.Checked += (_, _) => Edit(name, "true"); check.Unchecked += (_, _) => Edit(name, "false"); parent.Children.Add(check);
    }
    private static void AddButton(Panel parent, string label, RoutedEventHandler action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 0) }; button.Click += action; parent.Children.Add(button);
    }
    private void Edit(string name, string value)
    {
        if (updating) return;
        var property = typeof(Options).GetProperty(name)!;
        object parsed = value;
        if (property.PropertyType == typeof(int))
        {
            if (!int.TryParse(value, out var number)) { StatusText.Text = "请输入有效整数。"; return; }
            parsed = number;
        }
        if (property.PropertyType == typeof(bool)) parsed = value == "true";
        var next = current.Options with { }; property.SetValue(next, parsed);
        ChangeSnapshot(current with { Options = next });
    }
    private void ChangeSnapshot(Snapshot next)
    {
        if (current == next) return;
        current = next; historyTimer.Stop(); historyTimer.Start(); Schedule();
    }
    private void ApplyEdit(Snapshot next)
    {
        FlushHistory(); current = next; history.Push(next); Refresh(); Schedule();
    }
    private void Refresh()
    {
        updating = true;
        try
        {
            foreach (var (name, control) in editors)
            {
                var value = typeof(Options).GetProperty(name)!.GetValue(current.Options)!;
                switch (control)
                {
                    case TextBox box: box.Text = value.ToString()!; break;
                    case PasswordBox box: box.Password = (string)value; break;
                    case ComboBox box: Select(box, value.ToString()!); break;
                    case Slider slider: slider.Value = (int)value; break;
                    case CheckBox check: check.IsChecked = (bool)value; break;
                }
            }
            SizeBox.Text = current.Options.Size.ToString(); Select(FormatBox, current.Format); Select(SurfaceBox, current.Surface);
            logoName.Text = current.Options.LogoPath.Length > 0 ? Path.GetFileName(current.Options.LogoPath) : "未选择 Logo";
            ShowContent(); PaintSurface(); HistoryButtons();
        }
        finally { updating = false; }
    }
    private void ShowContent()
    {
        foreach (var (name, panel) in contentPanels) panel.Visibility = name == current.Options.ContentType ? Visibility.Visible : Visibility.Collapsed;
        if (editors.TryGetValue(nameof(Options.WifiPassword), out var password)) password.IsEnabled = current.Options.WifiSecurity != "nopass";
    }
    private void RefreshTemplates() => templates.ItemsSource = settings.Templates.Keys.Order(StringComparer.CurrentCulture).ToArray();
    private void FlushHistory() { historyTimer.Stop(); history.Push(current); HistoryButtons(); }
    private void HistoryButtons() { UndoButton.IsEnabled = history.CanUndo; RedoButton.IsEnabled = history.CanRedo; }
    private void UndoClick(object? sender, RoutedEventArgs? e) { FlushHistory(); current = history.Undo(); Refresh(); Schedule(); }
    private void RedoClick(object? sender, RoutedEventArgs? e) { FlushHistory(); current = history.Redo(); Refresh(); Schedule(); }
    private void Schedule()
    {
        revision++; ScanText.Text = "尚未检查当前设计"; StatusText.Text = "正在更新预览…";
        previewTimer.Stop(); previewTimer.Start();
    }
    private async Task PreviewAsync()
    {
        if (rendering || closed) return;
        rendering = true; var id = revision; var options = current.Options;
        try
        {
            var result = await Task.Run(() =>
            {
                var design = QrRenderer.Build(options);
                return (Design: design, Image: Bitmap(QrRenderer.Export(design, "PNG", 720)));
            });
            if (closed || id != revision) return;
            PreviewImage.Source = result.Image; EmptyNote.Visibility = Visibility.Collapsed;
            DetailsText.Text = $"{options.Size} × {options.Size} px  ·  QR {result.Design.Version}  ·  {result.Design.Modules} × {result.Design.Modules} 格  ·  纠错 H";
            AdviceText.Text = string.Join("\n", result.Design.Warnings);
            StatusText.Text = "预览已更新";
        }
        catch (Exception ex)
        {
            if (!closed && id == revision)
            {
                PreviewImage.Source = null; EmptyNote.Text = "填写有效内容后显示预览"; EmptyNote.Visibility = Visibility.Visible;
                DetailsText.Text = ""; AdviceText.Text = ""; StatusText.Text = Friendly(ex);
            }
        }
        finally
        {
            rendering = false;
            if (!closed && id != revision) { previewTimer.Stop(); previewTimer.Start(); }
        }
    }
    private static BitmapImage Bitmap(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
    }
    private async void CheckClick(object? sender, RoutedEventArgs? e)
    {
        if (working || !ValidSize()) return;
        var snapshot = current; var id = revision; SetWorking(true);
        try
        {
            ScanText.Text = "正在检查导出文件…";
            var result = await Task.Run(() =>
            {
                var design = QrRenderer.Build(snapshot.Options); var data = QrRenderer.Export(design, snapshot.Format);
                return QrRenderer.Check(data, snapshot.Format, design.Payload, snapshot.Options.Size);
            });
            if (!closed) { ScanText.Text = id == revision ? result.Message : "设计已更改，请重新检查。"; StatusText.Text = "检查完成"; }
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorking(false); }
    }
    private async void ExportClick(object? sender, RoutedEventArgs? e)
    {
        if (working) return;
        if (!ValidSize()) return;
        var snapshot = current;
        var formats = new[] { "PNG", "SVG", "WebP", "JPG" };
        var dialog = new SaveFileDialog { Filter = "PNG 图片|*.png|SVG 矢量图|*.svg|WebP 图片|*.webp|JPEG 图片|*.jpg",
            FilterIndex = Array.IndexOf(formats, snapshot.Format) + 1, FileName = "my-qr", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        var format = Path.GetExtension(dialog.FileName).TrimStart('.'); var id = revision;
        SetWorking(true); StatusText.Text = "正在生成并检查导出文件…";
        try
        {
            var result = await Task.Run(() =>
            {
                var design = QrRenderer.Build(snapshot.Options); var data = QrRenderer.Export(design, format);
                return (Data: data, Scan: QrRenderer.Check(data, format, design.Payload, snapshot.Options.Size));
            });
            if (closed) return;
            if (id == revision) ScanText.Text = result.Scan.Message;
            if (!result.Scan.Ok && MessageBox.Show(this, result.Scan.Message + "\n\n仍要保存这份设计吗？", "扫码检查", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await Task.Run(() => File.WriteAllBytes(dialog.FileName, result.Data));
            if (!closed) StatusText.Text = "已导出：" + dialog.FileName;
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorking(false); }
    }
    private async void CopyClick(object? sender, RoutedEventArgs? e)
    {
        if (working || !ValidSize()) return;
        var snapshot = current; SetWorking(true); StatusText.Text = "正在准备剪贴板图片…";
        try
        {
            var result = await Task.Run(() =>
            {
                var design = QrRenderer.Build(snapshot.Options);
                return (Png: QrRenderer.Export(design, "PNG"), Jpg: QrRenderer.Export(design, "JPG"));
            });
            if (closed) return;
            var data = new DataObject();
            // Retain the PNG stream while the clipboard renders it; WPF persists a copy.
            using var png = new MemoryStream(result.Png);
            data.SetData("PNG", png); data.SetImage(Bitmap(result.Jpg));
            for (var attempt = 0; ; attempt++)
            {
                try { Clipboard.SetDataObject(data, true); break; }
                catch (ExternalException) when (attempt < 4) { await Task.Delay(100); }
            }
            StatusText.Text = "已复制原始尺寸图片，PNG 保留透明背景。";
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorking(false); }
    }
    private void SetWorking(bool value)
    {
        working = value; CheckButton.IsEnabled = CopyButton.IsEnabled = ExportButton.IsEnabled = !value;
    }
    private bool ValidSize()
    {
        if (int.TryParse(SizeBox.Text, out var size) && size == current.Options.Size && size is >= 256 and <= 4096) return true;
        Report(new ArgumentException("请输入 256–4096 之间的整数图片尺寸。")); SizeBox.Focus(); return false;
    }
    private void ChooseLogo(string path)
    {
        if (!File.Exists(path)) { Report(new ArgumentException("找不到 Logo 文件。")); return; }
        ApplyEdit(current with { Options = current.Options with { LogoPath = Path.GetFullPath(path) } });
    }
    private void Report(Exception ex) { if (!closed) { StatusText.Text = Friendly(ex); MessageBox.Show(this, Friendly(ex), "QR Studio", MessageBoxButton.OK, MessageBoxImage.Information); } }
    private static string Friendly(Exception ex) => ex is QRCoder.Exceptions.DataTooLongException ? "内容过长，请减少文字或缩短链接。" : ex.Message;
    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
    private void PaintSurface()
    {
        if (current.Surface != "Checkerboard") { PreviewStage.Background = Brush(current.Surface == "White" ? "#FFFFFF" : "#26313E"); return; }
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brush("#F3F5F6"), null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        group.Children.Add(new GeometryDrawing(Brush("#E3E8EB"), null, new RectangleGeometry(new Rect(0, 0, 10, 10))));
        group.Children.Add(new GeometryDrawing(Brush("#E3E8EB"), null, new RectangleGeometry(new Rect(10, 10, 10, 10))));
        PreviewStage.Background = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 20, 20), ViewportUnits = BrushMappingMode.Absolute };
    }
    private void ApplyTheme()
    {
        var dark = settings.Theme == "Dark";
        if (settings.Theme == "System")
        {
            try { dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value == 0; }
            catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        }
        var name = dark ? "Dark" : "Light"; if (appliedTheme == name) return; appliedTheme = name;
        var palette = dark ? new[] { "#101A21", "#19252E", "#20313C", "#30424E", "#E9F1F4", "#9AAEB9" }
            : new[] { "#EFF4F5", "#FFFFFF", "#F6F9FA", "#DCE6E9", "#172E3A", "#6B808D" };
        var keys = new[] { "Shell", "Card", "Input", "Line", "Ink", "Muted" };
        for (var i = 0; i < keys.Length; i++) Resources[keys[i]] = Brush(palette[i]);
        NativeColorPicker.SetTitleTheme(this, dark);
    }
    private void OnKey(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        switch (e.Key)
        {
            case System.Windows.Input.Key.Z: UndoClick(null, null); break;
            case System.Windows.Input.Key.Y: RedoClick(null, null); break;
            case System.Windows.Input.Key.S: ExportClick(null, null); break;
            case System.Windows.Input.Key.C when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): CopyClick(null, null); break;
            default: return;
        }
        e.Handled = true;
    }
    private bool Persist()
    {
        try { settings.Last = current; settings.Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = "设置未能保存：" + ex.Message; return false; }
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (working) { e.Cancel = true; StatusText.Text = "请等待当前导出、复制或检查完成后再关闭。"; return; }
        if (!Persist() && MessageBox.Show(this, "无法保存设置，仍要退出吗？", "QR Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        closed = true; previewTimer.Stop(); historyTimer.Stop(); themeTimer.Stop();
    }
}

internal static class NativeColorPicker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ChooseColorData
    {
        public int Size; public IntPtr Owner, Instance; public uint Result; public IntPtr Custom;
        public uint Flags; public IntPtr Data, Hook, Template;
    }
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ChooseColorW(ref ChooseColorData data);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    public static void SetTitleTheme(Window window, bool dark)
    {
        var value = dark ? 1 : 0;
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero) DwmSetWindowAttribute(handle, 20, ref value, 4);
    }
    public static string? Pick(Window window, string initial)
    {
        var color = Colors.Black;
        try { color = (Color)ColorConverter.ConvertFromString(initial); } catch (FormatException) { }
        var custom = Marshal.AllocHGlobal(16 * 4);
        try
        {
            Marshal.Copy(new int[16], 0, custom, 16);
            var data = new ChooseColorData { Size = Marshal.SizeOf<ChooseColorData>(),
                Owner = new System.Windows.Interop.WindowInteropHelper(window).Handle,
                Result = (uint)(color.R | color.G << 8 | color.B << 16), Custom = custom, Flags = 3 };
            if (!ChooseColorW(ref data)) return null;
            return $"#{data.Result & 255:X2}{data.Result >> 8 & 255:X2}{data.Result >> 16 & 255:X2}";
        }
        finally { Marshal.FreeHGlobal(custom); }
    }
}

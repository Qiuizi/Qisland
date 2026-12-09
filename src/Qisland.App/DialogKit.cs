using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Qisland.App.Design;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 小窗（待办提醒、本机日程、设置）共用的外观：无边框圆角卡片、跟随深浅主题、可拖动、Esc 关闭。
/// 开关、分段按钮、按钮都在这里，保证几个窗口长得一样。
/// </summary>
public static class DialogKit
{
    private const double CardInset = DesignMetrics.Space.Xxl;
    // 小窗外壳比内部卡片（R1=10）大一档，同心：10 + 2 = 12（texture-redesign §4.1）。
    private const double CardCorner = DesignMetrics.Radius.Card + 2;

    public static bool Dark =>
        Theme.Pack is { } p ? p.DarkBase :
        Theme.Current == Theme.Look.Dark ||
        (Theme.Current == Theme.Look.Liquid && Theme.LiquidDark) ||
        (Theme.Current == Theme.Look.Glass && !SystemLook.AppsLight);

    // ───────────── 文字：全部带透明度（texture-redesign §4.4） ─────────────
    public static Brush Fg => Dark ? FgDark : FgLight;
    public static Brush Sub => Dark ? SubDark : SubLight;
    public static Brush Tertiary => Dark ? TertiaryDark : TertiaryLight;
    public static Brush Disabled => Dark ? DisabledDark : DisabledLight;

    /// <summary>当前是否有窗口成功套上了 DWM 系统背景；设置页用它决定卡片材质。</summary>
    internal static bool GlassMode { get; private set; }

    /// <summary>旧令牌，逐步替换为 SubtleHover / Divider。</summary>
    public static Brush Faint => Dark ? FaintDark : FaintLight;
    /// <summary>旧令牌，逐步替换为 SubtleHover / Divider。</summary>
    public static Brush Line => Dark ? LineDark : LineLight;

    // ───────────── 表面（texture-redesign §4.2） ─────────────
    /// <summary>窗口底，Mica 回落色。</summary>
    public static Brush Surface => Dark ? SurfaceDark : SurfaceLight;
    public static Brush CardFill => Dark ? CardFillDark : CardFillLight;
    public static Brush CardStroke => Dark ? CardStrokeDark : CardStrokeLight;
    public static Brush Divider => Dark ? DividerDark : DividerLight;

    public static Brush ControlFill => Dark ? ControlFillDark : ControlFillLight;
    public static Brush ControlFillHover => Dark ? ControlFillHoverDark : ControlFillHoverLight;
    public static Brush ControlStroke => Dark ? ControlStrokeDark : ControlStrokeLight;
    public static Brush ControlStrokeBottom => Dark ? ControlStrokeBottomDark : ControlStrokeBottomLight;
    /// <summary>普通控件的 1px 描边：上 90% 是 ControlStroke，最底下过渡到 ControlStrokeBottom，做出 Fluent 控件的「厚度」。</summary>
    public static Brush ControlEdge => Dark ? ControlEdgeDark : ControlEdgeLight;

    public static Brush SubtleHover => Dark ? SubtleHoverDark : SubtleHoverLight;
    public static Brush SubtlePressed => Dark ? SubtlePressedDark : SubtlePressedLight;
    public static Brush SubtleSelected => Dark ? SubtleSelectedDark : SubtleSelectedLight;

    public static Brush SwitchOffStroke => Dark ? SwitchOffStrokeDark : SwitchOffStrokeLight;
    public static Brush SwitchOffKnob => Dark ? SwitchOffKnobDark : SwitchOffKnobLight;

    public static Brush SegmentTrack => Dark ? SegmentTrackDark : SegmentTrackLight;
    public static Brush SegmentThumb => Dark ? SegmentThumbDark : SegmentThumbLight;

    // ───────────── 强调色（texture-redesign §4.3） ─────────────
    public static Brush Accent => Dark ? AccentDark : AccentLight;
    public static Brush AccentHover => Dark ? AccentHoverDark : AccentHoverLight;
    /// <summary>强调色实底上的文字。</summary>
    public static Brush OnAccent => Dark ? OnAccentDark : OnAccentLight;
    /// <summary>选中 chip 底：强调色 12% 透明度。</summary>
    public static Brush AccentSoft => Dark ? AccentSoftDark : AccentSoftLight;

    public static readonly Brush Danger = Theme.Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)));
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // 新令牌用冻结缓存，避免属性每次 get 都分配；浅 / 深各一个实例。
    private static readonly Brush FgLight = BA(0xE4, 0, 0, 0);
    private static readonly Brush FgDark = BA(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SubLight = BA(0x9E, 0, 0, 0);
    private static readonly Brush SubDark = BA(0xC5, 0xFF, 0xFF, 0xFF);
    private static readonly Brush FaintLight = BA(0x0C, 0, 0, 0);
    private static readonly Brush FaintDark = BA(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush LineLight = BA(0x14, 0, 0, 0);
    private static readonly Brush LineDark = BA(0x22, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SurfaceLight = B(0xF3, 0xF3, 0xF3);
    private static readonly Brush SurfaceDark = B(0x20, 0x20, 0x20);
    private static readonly Brush TertiaryLight = BA(0x72, 0, 0, 0);
    private static readonly Brush TertiaryDark = BA(0x87, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DisabledLight = BA(0x5C, 0, 0, 0);
    private static readonly Brush DisabledDark = BA(0x5C, 0xFF, 0xFF, 0xFF);

    private static readonly Brush CardFillLight = BA(0xB3, 0xFF, 0xFF, 0xFF);
    private static readonly Brush CardFillDark = BA(0x0D, 0xFF, 0xFF, 0xFF);
    private static readonly Brush CardStrokeLight = BA(0x0F, 0, 0, 0);
    private static readonly Brush CardStrokeDark = BA(0x19, 0, 0, 0);
    private static readonly Brush DividerLight = BA(0x0F, 0, 0, 0);
    private static readonly Brush DividerDark = BA(0x15, 0xFF, 0xFF, 0xFF);

    private static readonly Brush ControlFillLight = BA(0xB3, 0xFF, 0xFF, 0xFF);
    private static readonly Brush ControlFillDark = BA(0x0F, 0xFF, 0xFF, 0xFF);
    private static readonly Brush ControlFillHoverLight = BA(0x80, 0xF9, 0xF9, 0xF9);
    private static readonly Brush ControlFillHoverDark = BA(0x15, 0xFF, 0xFF, 0xFF);
    private static readonly Brush ControlStrokeLight = BA(0x0F, 0, 0, 0);
    private static readonly Brush ControlStrokeDark = BA(0x12, 0xFF, 0xFF, 0xFF);
    private static readonly Brush ControlStrokeBottomLight = BA(0x29, 0, 0, 0);
    private static readonly Brush ControlStrokeBottomDark = BA(0x18, 0xFF, 0xFF, 0xFF);
    private static readonly Brush ControlEdgeLight = Edge(Color.FromArgb(0x0F, 0, 0, 0), Color.FromArgb(0x29, 0, 0, 0));
    private static readonly Brush ControlEdgeDark = Edge(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));

    private static readonly Brush SubtleHoverLight = BA(0x09, 0, 0, 0);
    private static readonly Brush SubtleHoverDark = BA(0x0F, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SubtlePressedLight = BA(0x06, 0, 0, 0);
    private static readonly Brush SubtlePressedDark = BA(0x0A, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SubtleSelectedLight = BA(0x0D, 0, 0, 0);
    private static readonly Brush SubtleSelectedDark = BA(0x14, 0xFF, 0xFF, 0xFF);

    private static readonly Brush SwitchOffStrokeLight = BA(0x72, 0, 0, 0);
    private static readonly Brush SwitchOffStrokeDark = BA(0x8B, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SwitchOffKnobLight = BA(0x9E, 0, 0, 0);
    private static readonly Brush SwitchOffKnobDark = BA(0xC5, 0xFF, 0xFF, 0xFF);

    private static readonly Brush SegmentTrackLight = BA(0x0F, 0, 0, 0);
    private static readonly Brush SegmentTrackDark = BA(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SegmentThumbLight = BA(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SegmentThumbDark = BA(0x26, 0xFF, 0xFF, 0xFF);

    private static readonly Brush AccentLight = BA(0xFF, 0x3A, 0x72, 0xD9);
    private static readonly Brush AccentDark = BA(0xFF, 0x78, 0xA6, 0xF5);
    private static readonly Brush AccentHoverLight = BA(0xFF, 0x33, 0x66, 0xC4);
    private static readonly Brush AccentHoverDark = BA(0xFF, 0x8D, 0xB4, 0xF7);
    private static readonly Brush OnAccentLight = BA(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Brush OnAccentDark = BA(0xFF, 0x0B, 0x15, 0x30);
    private static readonly Brush AccentSoftLight = BA(0x1F, 0x3A, 0x72, 0xD9);
    private static readonly Brush AccentSoftDark = BA(0x1F, 0x78, 0xA6, 0xF5);

    private static Brush B(byte r, byte g, byte b) => Theme.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
    private static Brush BA(byte a, byte r, byte g, byte b) => Theme.Freeze(new SolidColorBrush(Color.FromArgb(a, r, g, b)));

    /// <summary>垂直描边渐变：0 与 0.9 处是主描边，1 处过渡到底边色（缓存并冻结，浅深各一个）。</summary>
    private static Brush Edge(Color top, Color bottom)
    {
        var g = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        g.GradientStops.Insert(1, new GradientStop(top, 0.9));
        return Theme.Freeze(g);
    }

    /// <summary>
    /// 把窗口做成圆角卡片：标题 + 关闭叉 + 内容。默认不强制置顶，避免设置与创作窗口挡住其他程序；随外观实时刷新底色。
    /// <paramref name="glass"/> 只在 <paramref name="opaque"/> 为 true 时生效：尝试套 DWM Mica（长驻窗口），失败自动落回不透明 Surface。
    /// </summary>
    public static void Shell(Window w, string title, UIElement body, double width, bool topmost = false, bool opaque = false, bool glass = false)
    {
        var wantsGlass = glass && opaque;
        var glassActive = false;
        var sourceReady = false;
        w.Title = title;
        w.WindowStyle = WindowStyle.None; w.AllowsTransparency = !opaque; w.Background = opaque ? Surface : Brushes.Transparent;
        w.ResizeMode = ResizeMode.NoResize; w.SizeToContent = SizeToContent.WidthAndHeight;
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.Topmost = topmost; w.ShowInTaskbar = true;
        // 和岛体一样让布局与物理像素对齐：200% 下边框、1 px 分隔线、小字号不会停在半像素上发糊
        w.UseLayoutRounding = true;
        w.SnapsToDevicePixels = true;
        var sp = new DockPanel { Margin = new Thickness(22, 18, 22, 20), Width = width, LastChildFill = true };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var titleText = Text(title, 17, FontWeights.Bold, Fg);
        head.Children.Add(titleText);
        var closeGlyph = FluentIcons.Create(FluentIcon.Dismiss, 12, Sub);
        closeGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        closeGlyph.VerticalAlignment = VerticalAlignment.Center;
        var close = new Border { Child = closeGlyph, Width = 28, Height = 28, CornerRadius = new CornerRadius(DesignMetrics.Radius.Control), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "关闭" };
        Motion.Hover(close, Brushes.Transparent, SubtleHover);
        close.MouseLeftButtonDown += (_, e) => e.Handled = true;
        close.MouseLeftButtonUp += (_, _) => w.Close();
        head.Children.Add(close);
        DockPanel.SetDock(head, Dock.Top);
        sp.Children.Add(head);
        sp.Children.Add(body);
        var card = new Border
        {
            Margin = new Thickness(CardInset), CornerRadius = new CornerRadius(CardCorner), Child = sp, Background = Surface,
            BorderBrush = Dark ? BA(0x30, 0xFF, 0xFF, 0xFF) : BA(0x18, 0, 0, 0), BorderThickness = new Thickness(1),
        };
        // 阴影不用 DropShadowEffect：它会把整棵设置内容当成一张位图先模糊再合成，200% 下文字跟着糊。
        // 改为和岛体同思路的叠层圆角矩形，做成卡片后面的独立兄弟元素，不包住内容；
        // 卡片底色不透明，阴影只会从圆角边缘露出来，不会透进设置内容里。
        Grid? shadow = null;
        Grid? stage = null;
        if (opaque)
        {
            card.Margin = new Thickness(0);
            card.CornerRadius = new CornerRadius(0);
            w.Content = card;
            w.SourceInitialized += (_, _) =>
            {
                sourceReady = true;
                ApplyNativeCorners(w);
                if (wantsGlass) ApplyChrome();   // HWND 就绪后才能套 DWM 背景
            };
        }
        else
        {
            shadow = BuildShadow(Dark);
            stage = new Grid();
            stage.Children.Add(shadow);
            stage.Children.Add(card);
            w.Content = stage;
        }

        void ApplyChrome()
        {
            // 每次主题切换都重试：DWM 会记住新窗口的深浅色和背景类型。没有 HWND 时先不碰 DWM。
            // 走 Shell 的 glass 窗口都是长驻窗口（当前只有设置窗），用 Mica；托盘不经过 Shell，继续 Acrylic。
            if (wantsGlass && sourceReady) glassActive = Glass.TryApply(w, Dark, GlassKind.Mica);
            // 只有真正拿到 HWND 才知道玻璃是否可用；设置页据此重建内容卡片、Sub 浓度也据此切换。
            if (wantsGlass && sourceReady) GlassMode = glassActive;
            // Mica 本身已带系统着色，整窗 card 不再叠 Glass.Tint；失败时回落到不透明 Surface。
            card.Background = glassActive ? Brushes.Transparent : Surface;
            card.BorderBrush = glassActive ? Glass.Hairline(Dark) : Dark ? BA(0x30, 0xFF, 0xFF, 0xFF) : BA(0x18, 0, 0, 0);
            titleText.Foreground = Fg;
            FluentIcons.SetFill(closeGlyph, Sub);
            ApplyWindowResources(w);
            // 深浅主题的阴影浓度不同：主题切换时重建阴影层，替换 stage 里的旧层（卡片仍是最后一个子元素）
            if (stage != null && shadow != null)
            {
                var old = shadow;
                var index = stage.Children.IndexOf(old);
                shadow = BuildShadow(Dark);
                stage.Children.Remove(old);
                stage.Children.Insert(index < 0 ? 0 : index, shadow);
            }
            if (opaque)
            {
                w.Background = glassActive ? Brushes.Transparent : Surface;
                // 透明背景上不能用 ClearType：玻璃生效时统一 Ideal + Grayscale；还没拿到 HWND 时先按待定处理。
                // 玻璃最终失败则回到当前不透明窗口的 Display + Auto。
                if (glassActive || (wantsGlass && !sourceReady))
                {
                    TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal);
                    TextOptions.SetTextRenderingMode(w, TextRenderingMode.Grayscale);
                }
                else
                {
                    TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
                    TextOptions.SetTextRenderingMode(w, TextRenderingMode.Auto);
                }
            }
        }
        ApplyChrome();
        Action onTheme = () => { try { w.Dispatcher.BeginInvoke(ApplyChrome); } catch { } };
        Theme.ThemeChanged += onTheme;
        w.Closed += (_, _) =>
        {
            Theme.ThemeChanged -= onTheme;
            if (wantsGlass && glassActive) GlassMode = false;
        };

        // 只在标题栏拖动：内容里的开关、按钮是 Border，按下时整窗拖动会吞掉它们的 MouseUp
        head.Background = Brushes.Transparent;
        head.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == close) return; try { w.DragMove(); } catch { } };
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        // 打开时轻轻浮起（精简动效时直接出现）；卡片和阴影一起动，参数统一走 Motion.Sheet token。
        if (shadow != null) w.Loaded += (_, _) => Motion.Sheet(card, shadow);
    }

    internal static void ApplyNativeCorners(Window window)
    {
        int rounded = 2; // DWMWCP_ROUND，旧系统保留矩形窗口。
        Native.DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle,
            Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref rounded, sizeof(int));
    }

    /// <summary>
    /// 卡片投影：E3（6 层、扩展 14、下移 4；浅色边缘浓度 0.14，深色按主题取更浓的一档）。
    /// 返回独立兄弟层，不包住设置内容。
    /// </summary>
    private static Grid BuildShadow(bool dark) =>
        Qisland.App.Design.Elevation.Build(Qisland.Core.Elevation.E3, new CornerRadius(CardCorner), new Thickness(CardInset), dark, dpiScale: 1.0);

    internal static void ApplyWindowResources(Window w)
    {
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(w, TextRenderingMode.Grayscale);

        var tt = new Style(typeof(ToolTip));
        tt.Setters.Add(new Setter(Control.BackgroundProperty, Surface));
        tt.Setters.Add(new Setter(Control.ForegroundProperty, Fg));
        tt.Setters.Add(new Setter(Control.BorderBrushProperty, Line));
        tt.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        tt.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        w.Resources[typeof(ToolTip)] = tt;

        var cb = new Style(typeof(CheckBox));
        cb.Setters.Add(new Setter(Control.ForegroundProperty, Fg));
        w.Resources[typeof(CheckBox)] = cb;

        var rb = new Style(typeof(RadioButton));
        rb.Setters.Add(new Setter(Control.ForegroundProperty, Fg));
        w.Resources[typeof(RadioButton)] = rb;
    }

    /// <summary>
    /// 整窗可拖，但只在空白处按下才拖。DragMove 进的是系统移动循环，会把这次的 MouseUp 吞掉，
    /// 按在列表行、关闭叉、按钮、输入框这些可点的东西上时整窗一拖，它们就永远收不到点击。
    /// </summary>
    public static void DragFromBlank(Window w) => w.MouseLeftButtonDown += (_, e) =>
    {
        if (Clickable(e.OriginalSource as DependencyObject, w)) return;
        try { w.DragMove(); } catch { }
    };

    private static bool Clickable(DependencyObject? d, Window w)
    {
        while (d != null && d != w)
        {
            if (d is ButtonBase or TextBoxBase or PasswordBox or ComboBox) return true;
            if (d is FrameworkElement { Cursor: { } c } && c == Cursors.Hand) return true;   // 手形光标 = 这块能点
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    public static TextBlock Text(string s, double size, FontWeight weight, Brush fg) =>
        new() { Text = s, FontFamily = Theme.Text, FontSize = size, FontWeight = weight, Foreground = fg, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Label(string s) { var t = Text(s, 12.5, FontWeights.Normal, Sub); t.Margin = new Thickness(0, 10, 0, 4); return t; }

    private static TextBox Focusable(TextBox box)
    {
        box.GotKeyboardFocus += (_, _) => box.BorderBrush = Accent;
        box.LostKeyboardFocus += (_, _) => box.BorderBrush = ControlStroke;
        return box;
    }

    public static TextBox Box(string text = "", double width = double.NaN)
    {
        var box = new TextBox
        {
            Text = text, Width = width, FontFamily = Theme.Text, FontSize = 13, Padding = new Thickness(6, 4, 6, 4), Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center, Background = ControlFill, Foreground = Fg, BorderBrush = ControlStroke, BorderThickness = new Thickness(1),
            CaretBrush = Fg, SelectionBrush = Accent,
        };
        return Focusable(box);
    }

    public static PasswordBox Password(double width = double.NaN)
    {
        var box = new PasswordBox
        {
            Width = width, FontFamily = Theme.Text, FontSize = 13, Padding = new Thickness(6, 4, 6, 4), Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center, Background = ControlFill, Foreground = Fg, BorderBrush = ControlStroke, BorderThickness = new Thickness(1),
            CaretBrush = Fg, SelectionBrush = Accent,
        };
        box.GotKeyboardFocus += (_, _) => box.BorderBrush = Accent;
        box.LostKeyboardFocus += (_, _) => box.BorderBrush = ControlStroke;
        return box;
    }

    /// <summary>自定义深浅色一致的下拉框：彻底避免暗色模式下系统 Aero2 控件出现黑字或黑块弹窗。</summary>
    public static ComboBox Combo(IEnumerable<string> items, string? selected, Action<string> onChanged, double width = 200)
    {
        var list = items.ToList();
        var c = new ComboBox
        {
            Width = width, Height = 30, FontFamily = Theme.Text, FontSize = 12.5,
            Foreground = Fg, Background = ControlFill, BorderBrush = ControlStroke, BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center,
            Style = BuildComboStyle(), ItemContainerStyle = BuildComboItemStyle(),
        };
        foreach (var it in list) c.Items.Add(it);
        c.SelectedItem = selected != null && list.Contains(selected) ? selected : list.FirstOrDefault();
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is string s) onChanged(s); };
        return c;
    }

    /// <summary>自定义键-标签下拉框（供 AI 引擎等选择）。</summary>
    public static ComboBox ComboPairs(IEnumerable<(string Key, string Label)> items, string? selectedKey, double width = 220)
    {
        var c = new ComboBox
        {
            Width = width, Height = 28, FontFamily = Theme.Text, FontSize = 12.5,
            Foreground = Fg, Background = ControlFill, BorderBrush = ControlStroke, BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3), VerticalContentAlignment = VerticalAlignment.Center,
            Style = BuildComboStyle(), ItemContainerStyle = BuildComboItemStyle(),
        };
        foreach (var (k, lbl) in items)
        {
            var it = new ComboBoxItem { Content = lbl, Tag = k, Foreground = Fg };
            c.Items.Add(it);
            if (string.Equals(k, selectedKey, StringComparison.Ordinal)) c.SelectedItem = it;
        }
        if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0;
        return c;
    }

    private static Style BuildComboStyle()
    {
        var s = new Style(typeof(ComboBox));
        var tpl = new ControlTemplate(typeof(ComboBox));

        var root = new FrameworkElementFactory(typeof(Grid));
        var toggle = new FrameworkElementFactory(typeof(ToggleButton), "ToggleButton");
        toggle.SetValue(FrameworkElement.FocusVisualStyleProperty, null);
        toggle.SetValue(Control.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        toggle.SetValue(Control.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        toggle.SetValue(Control.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        toggle.SetValue(Control.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding("IsDropDownOpen") { Mode = System.Windows.Data.BindingMode.TwoWay, RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

        var toggleTpl = new ControlTemplate(typeof(ToggleButton));
        var box = new FrameworkElementFactory(typeof(Border));
        box.SetValue(Border.CornerRadiusProperty, new CornerRadius(DesignMetrics.Radius.Control));
        box.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        box.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        box.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        // 模板里没有 FluentIcons.Create，按同样的 20×20 viewBox 搭 Viewbox + Canvas + Path（Geometry 已冻结）。
        var arrowBox = new FrameworkElementFactory(typeof(Viewbox));
        arrowBox.SetValue(Viewbox.StretchProperty, Stretch.Uniform);
        arrowBox.SetValue(FrameworkElement.WidthProperty, 12.0);
        arrowBox.SetValue(FrameworkElement.HeightProperty, 12.0);
        arrowBox.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        arrowBox.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrowBox.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
        var arrowCanvas = new FrameworkElementFactory(typeof(Canvas));
        arrowCanvas.SetValue(FrameworkElement.WidthProperty, 20.0);
        arrowCanvas.SetValue(FrameworkElement.HeightProperty, 20.0);
        var arrow = new FrameworkElementFactory(typeof(Path));
        arrow.SetValue(Path.DataProperty, FluentIcons.GeometryOf(FluentIcon.ChevronDown));
        arrow.SetValue(Shape.FillProperty, Sub);
        arrow.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        arrowCanvas.AppendChild(arrow);
        arrowBox.AppendChild(arrowCanvas);
        box.AppendChild(arrowBox);
        toggleTpl.VisualTree = box;
        toggle.SetValue(Control.TemplateProperty, toggleTpl);
        root.AppendChild(toggle);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.IsHitTestVisibleProperty, false);
        presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
        presenter.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
        presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 0, 26, 0));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(TextBlock.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        root.AppendChild(presenter);

        var popup = new FrameworkElementFactory(typeof(Popup), "PART_Popup");
        popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
        popup.SetValue(Popup.AllowsTransparencyProperty, false);
        popup.SetValue(Popup.FocusableProperty, false);
        popup.SetValue(Popup.PopupAnimationProperty, PopupAnimation.Slide);
        popup.SetBinding(Popup.IsOpenProperty, new System.Windows.Data.Binding("IsDropDownOpen") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

        var dropBorder = new FrameworkElementFactory(typeof(Border));
        dropBorder.SetValue(Border.BackgroundProperty, Surface);
        dropBorder.SetValue(Border.BorderBrushProperty, ControlStroke);
        dropBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        dropBorder.SetValue(Border.PaddingProperty, new Thickness(3));
        dropBorder.SetBinding(FrameworkElement.MinWidthProperty, new System.Windows.Data.Binding("ActualWidth") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(FrameworkElement.MaxHeightProperty, 220.0);
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        var itemsHost = new FrameworkElementFactory(typeof(ItemsPresenter));
        scroll.AppendChild(itemsHost);
        dropBorder.AppendChild(scroll);
        popup.AppendChild(dropBorder);
        root.AppendChild(popup);

        tpl.VisualTree = root;
        s.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        return s;
    }

    private static Style BuildComboItemStyle()
    {
        var s = new Style(typeof(ComboBoxItem));
        s.Setters.Add(new Setter(Control.ForegroundProperty, Fg));
        s.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        s.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        s.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

        var itemTpl = new ControlTemplate(typeof(ComboBoxItem));
        var itemBorder = new FrameworkElementFactory(typeof(Border));
        itemBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(DesignMetrics.Radius.Inner(DesignMetrics.Radius.Control, 2)));
        itemBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        itemBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(TextBlock.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        itemBorder.AppendChild(cp);
        itemTpl.VisualTree = itemBorder;
        s.Setters.Add(new Setter(Control.TemplateProperty, itemTpl));

        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Control.BackgroundProperty, SubtleHover));
        s.Triggers.Add(over);
        var sel = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
        sel.Setters.Add(new Setter(Control.BackgroundProperty, AccentSoft));
        s.Triggers.Add(sel);
        return s;
    }

    /// <summary>控件按钮（R2=6，不再是胶囊）：普通 = 控件填充 + 底边加重的 1px 描边；primary = 强调色实底；danger 只把文字变红。</summary>
    public static Border Button(string text, Action click, bool primary = false, bool danger = false)
    {
        var t = Text(text, 12.5, FontWeights.Normal, primary ? OnAccent : danger ? Danger : Fg);
        t.TextWrapping = TextWrapping.NoWrap;
        t.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(t);
        var b = new Border { Child = t, Cursor = Cursors.Hand, Margin = new Thickness(8, 0, 0, 0), BorderThickness = new Thickness(1) };
        Capsule.Rect(b, DesignMetrics.ControlHeight.S);
        if (primary)
        {
            b.Background = Accent;
            b.BorderBrush = Accent;   // 同色描边：尺寸不跳，也看不到边框
            Motion.Hover(b, Accent, AccentHover);
        }
        else
        {
            b.Background = ControlFill;
            b.BorderBrush = ControlEdge;
            Motion.Hover(b, ControlFill, ControlFillHover);
        }
        Motion.Press(b);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (b.IsEnabled) click(); };
        b.IsEnabledChanged += (_, _) => b.Opacity = b.IsEnabled ? 1 : 0.4;
        return b;
    }

    /// <summary>设置行里的次级动作：强调色文字、透明底、无描边，hover 才出 Subtle 底。</summary>
    public static Border TextButton(string text, Action click)
    {
        var t = Text(text, 12.5, FontWeights.Normal, Accent);
        t.TextWrapping = TextWrapping.NoWrap;
        t.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(t);
        var b = new Border { Child = t, Cursor = Cursors.Hand };
        Capsule.Rect(b, DesignMetrics.ControlHeight.S);
        b.Padding = new Thickness(8, 0, 8, 0);
        Motion.Hover(b, Brushes.Transparent, SubtleHover);
        Motion.Press(b);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (b.IsEnabled) click(); };
        b.IsEnabledChanged += (_, _) => t.Foreground = b.IsEnabled ? Accent : Disabled;
        return b;
    }

    /// <summary>
    /// Fluent 开关 40×20：开 = 强调色轨道 + 14×14 白色滑块（E1 阴影）；关 = 透明轨道 + 45% 描边 + 12×12 灰滑块。
    /// 几何：轨道 40 宽、1px 描边后内容区 38；滑块宿主左起 4。
    /// 关态 12 滑块左留白 4；开态 14 滑块要左右留白对称，右留白也 4，即距内容区左 38−4−14=20，
    /// 扣掉宿主本身的 4，TranslateTransform 位移 = 16。
    /// 滑块位移用 Toggle 弹簧；SyncSwitch 和点击都走同一套 Paint。
    /// </summary>
    public static Border Switch(bool on, Action<bool> changed)
    {
        var knob = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var knobShadow = Qisland.App.Design.Elevation.Build(Qisland.Core.Elevation.E1, new CornerRadius(7), new Thickness(0), Dark, 1.0);
        var knobHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0), RenderTransform = new TranslateTransform(),
        };
        knobHost.Children.Add(knobShadow);
        knobHost.Children.Add(knob);
        var track = new Border
        {
            Width = 40, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Child = knobHost, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
        };
        PaintSwitch(track, on, animate: false);
        Motion.Press(track);
        // 悬停只改轨道底色，不改变开关状态；读 Tag 是为了切换后悬停色跟着变。
        track.MouseEnter += (_, _) => HoverSwitch(track, true);
        track.MouseLeave += (_, _) => HoverSwitch(track, false);
        track.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var v = !(bool)track.Tag;
            SyncSwitch(track, v);
            changed(v);
        };
        return track;
    }

    internal static void SyncSwitch(Border track, bool value)
    {
        if (Equals(track.Tag, value)) return;
        PaintSwitch(track, value, animate: true);
    }

    private static void PaintSwitch(Border track, bool value, bool animate)
    {
        track.Tag = value;
        var host = (Grid)track.Child;
        var shadow = host.Children[0];
        var knob = (Border)host.Children[1];
        var size = value ? 14.0 : 12.0;
        host.Width = size;
        host.Height = size;
        knob.Width = size;
        knob.Height = size;
        knob.CornerRadius = new CornerRadius(size / 2);
        knob.Background = value ? Brushes.White : SwitchOffKnob;
        shadow.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        track.BorderBrush = value ? Accent : SwitchOffStroke;
        var bg = HoverSwitchBrush(value, track.IsMouseOver);
        if (animate) Motion.Toggle(track, bg); else track.Background = bg;
        var tt = (TranslateTransform)host.RenderTransform;
        var x = value ? 16.0 : 0.0;
        if (animate) Motion.Toggle(tt, x); else tt.X = x;
    }

    private static void HoverSwitch(Border track, bool over)
    {
        var value = (bool)track.Tag;
        Motion.Tint(track, HoverSwitchBrush(value, over));
    }

    /// <summary>开：强调色（hover 更亮）；关：透明（hover 用 SubtleHover 让无底轨道也能看出可点）。</summary>
    private static Brush HoverSwitchBrush(bool value, bool over) =>
        value ? (over ? AccentHover : Accent) : (over ? SubtleHover : Brushes.Transparent);

    /// <summary>分段选择（单选）：灰轨道 + 白色滑块（1px 控制描边），胶囊保持同心（28/14 → 24/12）。</summary>
    public static Border Segmented(string[] items, int selected, Action<int> changed)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var host = new Border
        {
            Background = SegmentTrack, Padding = new Thickness(2), Child = sp, HorizontalAlignment = HorizontalAlignment.Left,
            Height = DesignMetrics.ControlHeight.S, CornerRadius = new CornerRadius(DesignMetrics.Radius.Capsule(DesignMetrics.ControlHeight.S)),
        };
        var cells = new List<Border>();
        var painted = false;
        void Paint(int sel)
        {
            for (var i = 0; i < cells.Count; i++)
            {
                var on = i == sel;
                cells[i].Tag = on;
                Motion.Toggle(cells[i], on ? SegmentThumb : Brushes.Transparent, animate: painted);
                cells[i].BorderBrush = on ? ControlStroke : Brushes.Transparent;
                ((TextBlock)cells[i].Child).Foreground = on ? Fg : Sub;
            }
            painted = true;
        }
        for (var i = 0; i < items.Length; i++)
        {
            var idx = i;
            var t = Text(items[i], 12.5, FontWeights.Normal, Sub); t.TextWrapping = TextWrapping.NoWrap;
            t.VerticalAlignment = VerticalAlignment.Center;
            Align.Text(t);
            var c = new Border
            {
                Child = t, CornerRadius = new CornerRadius(DesignMetrics.Radius.Capsule(DesignMetrics.ControlHeight.XS)),
                Height = DesignMetrics.ControlHeight.XS, Padding = new Thickness(10, 0, 10, 0), Cursor = Cursors.Hand,
                Background = Brushes.Transparent, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            };
            c.MouseEnter += (_, _) => { if (c.Tag is not true) Motion.Tint(c, SubtleHover); };
            c.MouseLeave += (_, _) => { if (c.Tag is not true) Motion.Tint(c, Brushes.Transparent); };
            c.MouseLeftButtonUp += (_, e) => { e.Handled = true; Paint(idx); changed(idx); };
            Motion.Press(c);
            cells.Add(c);
            sp.Children.Add(c);
        }
        Paint(selected);
        return host;
    }

    /// <summary>一排“点一下就开始”的动作（无选中态）：与 Segmented 同一副外框，hover 用 SubtleHover。</summary>
    public static Border Actions(string[] items, Action<int> click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var host = new Border
        {
            Background = SegmentTrack, Padding = new Thickness(2), Child = sp, HorizontalAlignment = HorizontalAlignment.Left,
            Height = DesignMetrics.ControlHeight.S, CornerRadius = new CornerRadius(DesignMetrics.Radius.Capsule(DesignMetrics.ControlHeight.S)),
        };
        for (var i = 0; i < items.Length; i++)
        {
            var idx = i;
            var t = Text(items[i], 12.5, FontWeights.Normal, Fg); t.TextWrapping = TextWrapping.NoWrap;
            t.VerticalAlignment = VerticalAlignment.Center;
            Align.Text(t);
            var c = new Border
            {
                Child = t, CornerRadius = new CornerRadius(DesignMetrics.Radius.Capsule(DesignMetrics.ControlHeight.XS)),
                Height = DesignMetrics.ControlHeight.XS, Padding = new Thickness(10, 0, 10, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent,
            };
            c.MouseEnter += (_, _) => Motion.Tint(c, SubtleHover);
            c.MouseLeave += (_, _) => Motion.Tint(c, Brushes.Transparent);
            c.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(idx); };
            Motion.Press(c);
            sp.Children.Add(c);
        }
        return host;
    }

    /// <summary>一行小号分组跳转胶囊：没有选中态，悬停只变浅底；点了由调用方滚到对应分组。</summary>
    public static Border JumpBar(string[] items, Action<int> jump)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < items.Length; i++)
        {
            var idx = i;
            var t = Text(items[i], 11.5, FontWeights.Normal, Sub); t.TextWrapping = TextWrapping.NoWrap;
            t.VerticalAlignment = VerticalAlignment.Center;
            Align.Text(t);
            var c = new Border { Child = t, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 6, 0) };
            Capsule.Apply(c, DesignMetrics.ControlHeight.XS, leadingIcon: false);
            c.MouseEnter += (_, _) => { c.Background = Faint; t.Foreground = Fg; };
            c.MouseLeave += (_, _) => { c.Background = Brushes.Transparent; t.Foreground = Sub; };
            c.MouseLeftButtonUp += (_, e) => { e.Handled = true; jump(idx); };
            sp.Children.Add(c);
        }
        return new Border { Child = sp, HorizontalAlignment = HorizontalAlignment.Left };
    }

    /// <summary>可多选的小圆片（星期选择用），真胶囊 H=28；选中 = 强调色 12% 底 + 强调色文字。</summary>
    public static Border Chip(string text, bool on, Action<bool> changed)
    {
        var t = Text(text, 12.5, FontWeights.Normal, on ? Accent : Fg);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        var b = new Border
        {
            Width = 32, Height = DesignMetrics.ControlHeight.S, CornerRadius = new CornerRadius(14), Child = t, Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 6, 0), Tag = on, BorderThickness = new Thickness(1),
            Background = on ? AccentSoft : ControlFill, BorderBrush = on ? AccentSoft : ControlStroke,
        };
        t.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(t);
        void Paint(bool v)
        {
            b.Tag = v;
            Motion.Toggle(b, v ? AccentSoft : ControlFill);
            b.BorderBrush = v ? AccentSoft : ControlStroke;
            t.Foreground = v ? Accent : Fg;
        }
        b.MouseEnter += (_, _) => { if (!(bool)b.Tag) Motion.Tint(b, ControlFillHover); };
        b.MouseLeave += (_, _) => { if (!(bool)b.Tag) Motion.Tint(b, ControlFill); };
        Motion.Press(b);
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var v = !(bool)b.Tag;
            Paint(v);
            changed(v);
        };
        return b;
    }

    /// <summary>设置行返回的 Grid 标记：卡片据此在相邻行之间插分隔线。</summary>
    internal static readonly object RowTag = new();

    /// <summary>一行设置：左边标题 + 单行副标题，右边控件；最小高 48（单行）/ 56（双行）。</summary>
    public static Grid Row(string title, string? desc, UIElement control)
    {
        var hasDesc = !string.IsNullOrWhiteSpace(desc);
        var g = new Grid { Tag = RowTag, MinHeight = hasDesc ? 56 : 48 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 16, 8) };
        left.Children.Add(Text(title, 13, FontWeights.Normal, Fg));
        if (hasDesc)
        {
            var d = Text(desc!, 12, FontWeights.Normal, Sub);
            d.Margin = new Thickness(0, 2, 0, 0);
            d.TextWrapping = TextWrapping.NoWrap;
            d.TextTrimming = TextTrimming.CharacterEllipsis;
            d.ToolTip = desc;
            left.Children.Add(d);
        }
        g.Children.Add(left);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    public static bool TryTime(string s, out TimeSpan t)
    {
        t = default;
        s = s.Trim().Replace('：', ':');
        if (!TimeSpan.TryParseExact(s, ["h\\:mm", "hh\\:mm"], System.Globalization.CultureInfo.InvariantCulture, out t)) return false;
        return t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
    }

    public static DatePicker Date(DateTime d) => new() { SelectedDate = d, Width = 150, FontFamily = Theme.Text, FontSize = 13, Height = 30, VerticalContentAlignment = VerticalAlignment.Center };
}

/// <summary>
/// 把 Core 的解析弹簧（SpringMotion.Solve）包成 WPF 缓动：动画时长 = 弹簧停稳所需时间，
/// 曲线就是同一条弹簧轨迹，所以小窗、开关和岛体的手感一致；动画结束就停，不留渲染循环。
/// </summary>
public sealed class SpringEase : EasingFunctionBase
{
    public double Response { get; init; } = 0.35;
    public double Zeta { get; init; } = 0.75;
    public double Seconds { get; init; } = 0.5;

    protected override double EaseInCore(double t)
    {
        var (x, _) = Qisland.Core.SpringMotion.Solve(-1, 0, Response, Zeta, t * Seconds);
        return t >= 1 ? 1 : 1 + x;
    }

    protected override Freezable CreateInstanceCore() => new SpringEase { Response = Response, Zeta = Zeta, Seconds = Seconds };

    public static DoubleAnimation Animation(double to, double response, double zeta, double? from = null)
    {
        var secs = Math.Clamp(Qisland.Core.SpringMotion.SettleTime(response, zeta, 1, 0.002), 0.15, 1.2);
        var a = new DoubleAnimation(to, TimeSpan.FromSeconds(secs)) { EasingFunction = new SpringEase { Response = response, Zeta = zeta, Seconds = secs, EasingMode = EasingMode.EaseIn } };
        if (from != null) a.From = from;
        return a;
    }
}

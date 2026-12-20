using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.App.Design;
using Qisland.Core;
using Forms = System.Windows.Forms;

namespace Qisland.App;

/// <summary>
/// 统一设置窗：左边分类，右边设置项。
/// 托盘里的开关 / 入口在这里原样出现（直接调用同一个托盘菜单项，所以同意弹窗、备份、改动账本这些流程和托盘完全一样），
/// 同时管理停靠、健康数值、本机日程和快捷键。
/// 思路参考小糖岛仔（MIT）的设置窗，WPF 重写。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly Forms.ContextMenuStrip _tray;
    private readonly StackPanel _nav = new() { Width = 150 };
    private readonly StackPanel _body = new();
    private readonly ScrollViewer _scroll;
    private readonly List<(string Name, FluentIcon Icon, Action<StackPanel> Build)> _cats;
    private readonly List<(Border Box, FrameworkElement Icon, Border Bar, TextBlock Text)> _navItems = [];
    private readonly Dictionary<string, FrameworkElement> _groupAnchors = new(StringComparer.Ordinal);
    private bool _navBuilt;
    private bool _navPainted;
    private int _cat;
    private string? _pendingGroup;
    private Border? _captureSwitch;
    private string? _autoHideError;
    private string? _portableAutoError;
    internal const int LayoutCategoryIndex = 1;
    internal const int PluginsCategoryIndex = 2;
    internal const int WorkBuddyCategoryIndex = 13;
    private static readonly object SeparatorTag = new();
    private static readonly object CardTag = new();
    private static readonly object CardBorderTag = new();

    /// <summary>每个新页包含哪些旧分组（和分组标题同名），用来判断「当前页是否包含某个分组」。</summary>
    private static readonly string[][] PageGroups =
    [
        ["岛上提示", "隐藏与穿透", "设备与状态", "布局与 DIY"],
        ["日历与待办", "课程与作业", "天气", "健康"],
        ["翻译、AI 与快捷键", "AI 额度", "邮箱验证码"],
        ["插件"],
        ["接入其他软件"],
        ["常用", "更新与数据", AboutGroup],
    ];

    /// <summary>旧导航 0–14 → 新页 index + 分组锚点；对外接口继续接受旧 index。</summary>
    private static readonly (int Old, int Page, string Group)[] OldCategoryMap =
    [
        (0, 0, "布局与 DIY"),
        (1, 0, "布局与 DIY"),
        (2, 3, "插件"),
        (3, 0, "隐藏与穿透"),
        (4, 0, "岛上提示"),
        (5, 1, "天气"),
        (6, 1, "健康"),
        (7, 1, "日历与待办"),
        (8, 1, "课程与作业"),
        (9, 2, "翻译、AI 与快捷键"),
        (10, 2, "AI 额度"),
        (11, 2, "邮箱验证码"),
        (12, 0, "设备与状态"),
        (13, 4, "接入其他软件"),
        (14, 5, "常用"),
    ];

    internal static int PageCount => PageGroups.Length;

    internal static int OldIndexForPage(int page)
    {
        for (var i = 0; i < OldCategoryMap.Length; i++)
            if (OldCategoryMap[i].Page == page) return OldCategoryMap[i].Old;
        return 0;
    }

    private static bool PageHasGroup(int page, string group) =>
        page >= 0 && page < PageGroups.Length && PageGroups[page].Contains(group, StringComparer.Ordinal);

    private static (int Page, string Group) OldCategory(int oldIndex)
    {
        var i = Math.Clamp(oldIndex, 0, OldCategoryMap.Length - 1);
        return (OldCategoryMap[i].Page, OldCategoryMap[i].Group);
    }

    public SettingsWindow(App app, Forms.ContextMenuStrip tray, int? category = null)
    {
        _app = app; _tray = tray;
        _cats =
        [
            ("提示与显示", FluentIcon.Alert, p => { Group(p, "岛上提示", q => Mirror(q, "岛上提示", header: false)); Group(p, "隐藏与穿透", HideAndThrough); Group(p, "设备与状态", DevicesStatus); Group(p, "布局与 DIY", Diy); }),
            ("日程与生活", FluentIcon.Calendar, p => { Group(p, "日历与待办", CalendarTodo); Group(p, "课程与作业", q => { Mirror(q, "导入课表"); Mirror(q, "作业 DDL"); }); Group(p, "天气", q => Weather(q, mirrorHeader: false)); Group(p, "健康", Health); }),
            ("AI 与效率", FluentIcon.Sparkle, p => { Group(p, "翻译、AI 与快捷键", Ai); Group(p, "AI 额度", AiQuota); Group(p, "邮箱验证码", MailOtpPage); }),
            ("插件", FluentIcon.PuzzlePiece, p => Group(p, "插件", PluginsPage, header: false)),
            ("接入其他软件", FluentIcon.PlugConnected, p => Group(p, "接入其他软件", q => { Mirror(q, "Codex"); WorkBuddyCheckinSection(q); Mirror(q, "接入其他 AI 工具"); Mirror(q, "对其他软件的改动"); }, header: false)),
            ("通用", FluentIcon.Settings, p => { Group(p, "常用", Common); Group(p, "更新与数据", UpdateData); Group(p, AboutGroup, About); }),
        ];
        SelectCategory(category);
        var grid = new Grid { Height = 500 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(_nav);
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false, IsDeferredScrollingEnabled = false, Content = _body, Margin = new Thickness(24, 0, 0, 0), Padding = new Thickness(0, 0, 8, 0), FocusVisualStyle = null };
        DialogKit.ApplyOpaqueTextSurface(_body);
        Grid.SetColumn(_scroll, 1);
        grid.Children.Add(_scroll);
        DialogKit.Shell(this, "Qisland 设置", grid, 700, opaque: true, glass: true);
        RenderNav();
        Render();
        Loaded += (_, _) =>
        {
            Activate();
            ScrollToPendingGroup();
        };
        void SyncFeatures(string key)
        {
            if (key == Features.HideFromCapture)
                Dispatcher.BeginInvoke(() => { if (IsLoaded && _captureSwitch != null) DialogKit.SyncSwitch(_captureSwitch, Features.On(key)); });
        }
        Features.Changed += SyncFeatures;
        Closed += (_, _) => Features.Changed -= SyncFeatures;
        // 快捷键 / 托盘改了穿透锁定：正开着包含「隐藏与穿透」分组的页就跟着刷新开关
        if (_app.Island is { } island)
        {
            Action sync = () => Dispatcher.BeginInvoke(() => { if (IsLoaded && PageHasGroup(_cat, "隐藏与穿透")) Render(); });
            island.ClickLockChanged += sync;
            Closed += (_, _) => island.ClickLockChanged -= sync;
        }
        if (App.PortableAutostart is { } pa)
        {
            Action<PortableAutostartSnapshot> syncAuto = _ => Dispatcher.BeginInvoke(() => { if (IsLoaded && PageHasGroup(_cat, "常用")) Render(); });
            pa.Changed += syncAuto;
            Closed += (_, _) => pa.Changed -= syncAuto;
        }
        Action syncTheme = () => Dispatcher.BeginInvoke(() => { if (IsLoaded) { RenderNav(); Render(); } });
        Theme.ThemeChanged += syncTheme;
        Closed += (_, _) => Theme.ThemeChanged -= syncTheme;
        Closed += (_, _) => StopAboutCopyFeedback();
    }

    private void SelectCategory(int? category)
    {
        if (category is int old) (_cat, _pendingGroup) = OldCategory(old);
        else (_cat, _pendingGroup) = (0, null);
    }

    public void Show(int? category)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        SelectCategory(category);
        PaintNav();
        Render();
        _scroll.ScrollToTop();
        ScrollToPendingGroup();
        Activate();
    }

    /// <summary>导航只建一次；选中态变化只改样式，不整体重建，方便以后做动效。</summary>
    private void RenderNav()
    {
        if (!_navBuilt)
        {
            _nav.Children.Clear();
            _navItems.Clear();
            for (var i = 0; i < _cats.Count; i++)
            {
                var idx = i;
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                // 图标固定 16：Fluent 路径自带 20×20 的留白，缩到 16 后与文字同一视觉高度；间距按字形公式。
                var icon = FluentIcons.Create(_cats[i].Icon, 16, DialogKit.Sub);
                icon.VerticalAlignment = VerticalAlignment.Center;
                icon.Margin = new Thickness(0, 0, DesignMetrics.IconTextGap(13, tile: false), 0);
                sp.Children.Add(icon);
                var t = DialogKit.Text(_cats[i].Name, 13, FontWeights.Normal, DialogKit.Fg); t.TextWrapping = TextWrapping.NoWrap;
                // Capsule.Rect 固定了 32 高；横向 StackPanel 里的文字默认 Stretch 会从顶部开始画，必须显式居中。
                t.VerticalAlignment = VerticalAlignment.Center;
                Align.Text(t);
                sp.Children.Add(t);
                // 选中指示条：3×16 胶囊，叠在项的左内缘（负 Margin 抵掉 Padding），不占文字位置。
                var bar = new Border
                {
                    Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = DialogKit.Accent,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(-DesignMetrics.CapsulePadding(DesignMetrics.ControlHeight.M, true), 0, 0, 0),
                    IsHitTestVisible = false, Opacity = 0,
                };
                var g = new Grid();
                g.Children.Add(sp);
                g.Children.Add(bar);
                var b = new Border { Child = g, Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                Capsule.Rect(b, DesignMetrics.ControlHeight.M, leadingIcon: true);
                b.MouseEnter += (_, _) => { if (idx != _cat) Motion.Tint(b, DialogKit.SubtleHover); };
                b.MouseLeave += (_, _) => { if (idx != _cat) Motion.Tint(b, Brushes.Transparent); };
                b.MouseLeftButtonUp += (_, _) => { if (_cat == idx) return; _cat = idx; _pendingGroup = null; PaintNav(animate: true); Render(); _scroll.ScrollToTop(); };
                _navItems.Add((b, icon, bar, t));
                _nav.Children.Add(b);
            }
            _navBuilt = true;
        }
        PaintNav();
    }

    private void PaintNav(bool animate = false)
    {
        for (var i = 0; i < _navItems.Count; i++)
        {
            var sel = i == _cat;
            var (box, icon, bar, text) = _navItems[i];
            // 选中底色只做中性底过渡（220 ms Toggle 弹簧），不整体重建导航，避免切页时整窗重新测量。
            Motion.Toggle(box, sel ? DialogKit.SubtleSelected : Brushes.Transparent, animate && _navPainted);
            bar.Background = DialogKit.Accent;
            bar.Opacity = sel ? 1 : 0;
            FluentIcons.SetIcon(icon, _cats[i].Icon, sel);
            FluentIcons.SetFill(icon, sel ? DialogKit.Fg : DialogKit.Sub);
            text.Foreground = DialogKit.Fg;
            text.FontWeight = FontWeights.Normal;
        }
        _navPainted = true;
    }

    private void Render()
    {
        StopAboutCopyFeedback();
        _body.Children.Clear();
        _groupAnchors.Clear();
        _captureSwitch = null;
        _body.Background = DialogKit.Surface;
        var h = DialogKit.Text(_cats[_cat].Name, 20, FontWeights.Bold, DialogKit.Fg); h.Margin = new Thickness(0, 0, 0, 16);
        _body.Children.Add(h);
        var content = new StackPanel();
        try { _cats[_cat].Build(content); }
        catch (Exception ex) { content.Children.Add(DialogKit.Text("这一页没显示出来：" + ex.Message, 12, FontWeights.Normal, DialogKit.Danger)); App.Log("设置页: " + ex); }
        // 一张卡 = 一个分组（texture-redesign §7 第 1 条）：相邻的单行卡片在建完之后合成一张。
        foreach (var anchor in _groupAnchors.Values) if (anchor is StackPanel panel) MergeAdjacentCards(panel);
        MergeAdjacentCards(content);
        _body.Children.Add(content);
        ScrollToPendingGroup();
    }

    /// <summary>加一个分组锚点：分组标题用 GroupTitle；单分组页（插件 / 接入其他软件）不重复页标题。</summary>
    private void Group(StackPanel page, string name, Action<StackPanel> build, bool header = true)
    {
        var anchor = new StackPanel();
        if (header) anchor.Children.Add(GroupTitle(name, first: page.Children.Count == 0));
        build(anchor);
        _groupAnchors[name] = anchor;
        page.Children.Add(anchor);
    }

    /// <summary>旧 index 打开时滚到对应分组；窗口还没 Loaded 时先留着，Loaded 后再滚。</summary>
    private void ScrollToPendingGroup()
    {
        if (_pendingGroup is not { } group || !IsLoaded) return;
        _pendingGroup = null;
        if (_groupAnchors.ContainsKey(group))
            Dispatcher.BeginInvoke(() => ScrollToGroup(group), DispatcherPriority.Background);
    }

    /// <summary>把分组顶到视口上方（留 8 DIP 余量）；BringIntoView 对短分组只会露个底边，这里直接按锚点相对 _body 的 Y 滚。</summary>
    private void ScrollToGroup(string group)
    {
        if (!_groupAnchors.TryGetValue(group, out var anchor)) return;
        try
        {
            var y = anchor.TransformToAncestor(_body).Transform(new Point(0, 0)).Y;
            _scroll.ScrollToVerticalOffset(Math.Max(0, y - 8));
        }
        catch (InvalidOperationException) { }   // 页面刚重建、锚点还没接进可视树
    }

    /// <summary>托盘点完之后状态可能是异步改的：稍等一下再刷新这一页。</summary>
    private void RenderSoon() => Dispatcher.BeginInvoke(async () => { await Task.Delay(350); if (IsLoaded) Render(); });

    /// <summary>分组标题（15 Bold）：本页第一个分组贴近页标题，其余分组之间留 24。</summary>
    private static TextBlock GroupTitle(string s, bool first)
    {
        var t = DialogKit.Text(s, 15, FontWeights.Bold, DialogKit.Fg);
        t.Margin = new Thickness(0, first ? 4 : 24, 0, 8);
        return t;
    }

    /// <summary>分区小标题（12.5 Regular Secondary），跟在一组卡片前面。</summary>
    private static TextBlock Section(string s)
    {
        var t = DialogKit.Text(s, 12.5, FontWeights.Normal, DialogKit.Sub);
        t.Margin = new Thickness(0, 16, 0, 8);
        return t;
    }

    /// <summary>当前强调色的 Color（随主题变化）；主题卡兜底色和分类色用它，不再写死蓝色。</summary>
    private static Color AccentColor => ((SolidColorBrush)DialogKit.Accent).Color;
    private static string AccentHex => $"#{AccentColor.R:X2}{AccentColor.G:X2}{AccentColor.B:X2}";

    private static Border Card(UIElement child)
    {
        if (child is StackPanel rows) SeparateRows(rows);
        var card = new Hairline
        {
            Background = DialogKit.OpaqueCardFill, BorderBrush = DialogKit.CardStroke,
            CornerRadius = new CornerRadius(DesignMetrics.Radius.Card),
            Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 0, 12), Child = child, Tag = CardBorderTag,
        };
        DialogKit.ApplyOpaqueTextSurface(card);
        return card;
    }

    /// <summary>一张卡 = 一个分组：设置行下面若跟着另一块内容，就补一条分隔线；首尾不留线，同卡只处理一次。</summary>
    private static void SeparateRows(StackPanel p)
    {
        if (ReferenceEquals(p.Tag, CardTag)) return;
        p.Tag = CardTag;
        var items = p.Children.Cast<UIElement>().ToList();
        p.Children.Clear();
        UIElement? prev = null;
        foreach (var e in items)
        {
            if (e.Visibility == Visibility.Collapsed) { p.Children.Add(e); continue; }
            if (prev != null && IsRow(prev) && !IsSeparator(e)) p.Children.Add(Separator());
            p.Children.Add(e);
            prev = e;
        }
        while (p.Children.Count > 0 && IsSeparator(p.Children[0])) p.Children.RemoveAt(0);
        while (p.Children.Count > 0 && IsSeparator(p.Children[p.Children.Count - 1])) p.Children.RemoveAt(p.Children.Count - 1);
    }

    /// <summary>
    /// 相邻的单行卡片合成一张：后一张的行搬进第一张，交界处补一条分隔线，空卡片移除。
    /// 只合并 Card() 生成、内容仍是 StackPanel 的卡片；中间隔着 Section / 提示 / 自定义卡片就断开。
    /// 只搬控件不重建，保留开关等控件的引用。
    /// </summary>
    private static void MergeAdjacentCards(StackPanel container)
    {
        var items = container.Children.Cast<UIElement>().ToList();
        container.Children.Clear();
        Border? prevCard = null;
        StackPanel? prevRows = null;
        foreach (var e in items)
        {
            if (e is Border card && ReferenceEquals(card.Tag, CardBorderTag) && card.Child is StackPanel rows)
            {
                if (prevCard != null && prevRows != null)
                {
                    var first = rows.Children.Count > 0 ? rows.Children[0] : null;
                    var last = prevRows.Children.Count > 0 ? prevRows.Children[prevRows.Children.Count - 1] : null;
                    // 交界处补一条分隔线；首尾不留线，已经在线上也不重复。
                    if (first != null && !IsSeparator(first) && last != null && !IsSeparator(last)) prevRows.Children.Add(Separator());
                    foreach (var child in rows.Children.Cast<UIElement>().ToList())
                    {
                        rows.Children.Remove(child);
                        prevRows.Children.Add(child);
                    }
                    continue;   // 卡片已搬空，不再放回
                }
                prevCard = card;
                prevRows = rows;
                container.Children.Add(e);
                continue;
            }
            prevCard = null;
            prevRows = null;
            container.Children.Add(e);
        }
    }

    // ───────────── 托盘镜像 ─────────────

    private Forms.ToolStripItem? Find(string prefix) =>
        _tray.Items.OfType<Forms.ToolStripItem>().FirstOrDefault(i => i.Text?.StartsWith(prefix, StringComparison.Ordinal) == true);

    private static void Refresh(Forms.ToolStripDropDownItem m)
    {
        try { App.FillMenu(m); } catch (Exception ex) { App.Log("设置页刷新菜单: " + ex.Message); }
    }

    private static Border Separator() => new Hairline { Divider = true, Background = DialogKit.Divider, Tag = SeparatorTag };

    private static bool IsSeparator(UIElement e) => e is Border b && ReferenceEquals(b.Tag, SeparatorTag);

    private static bool IsRow(UIElement e) => e is FrameworkElement f && ReferenceEquals(f.Tag, DialogKit.RowTag);

    /// <summary>卡片里有没有真正的内容（只剩分隔线也算空）。</summary>
    private static bool HasVisibleRows(StackPanel p) => p.Children.OfType<UIElement>().Any(e => !IsSeparator(e));

    /// <summary>把托盘里的一项（或一个子菜单）画成设置行：可勾选的是开关，单选组显示「当前」，其余是按钮。空组不渲染标题和卡片。</summary>
    private void Mirror(StackPanel p, string prefix, bool header = true)
    {
        if (Find(prefix) is not Forms.ToolStripMenuItem mi) return;
        Refresh(mi);
        var inner = new StackPanel();
        if (mi.DropDownItems.Count > 0)
        {
            if (MirrorItems(inner, mi.DropDownItems, App.IsRadioGroup(mi)) == 0) return;
            if (header) p.Children.Add(Section(mi.Text ?? ""));
        }
        else MirrorOne(inner, mi, false);
        if (!HasVisibleRows(inner)) return;
        p.Children.Add(Card(inner));
    }

    /// <summary>渲染子菜单，返回真正加进来的行数；首尾分隔线会被去掉，嵌套空子菜单也不出现标题。</summary>
    private int MirrorItems(StackPanel p, Forms.ToolStripItemCollection items, bool radioGroup)
    {
        var list = items.OfType<Forms.ToolStripItem>().ToList();
        // 只有父菜单显式登记为单选组时才按单选渲染：分隔线隔开的一段里正好一项打勾、都不是开关（外观、动效、天气城市）。
        var radioOf = new HashSet<Forms.ToolStripItem>();
        var seg = new List<Forms.ToolStripMenuItem>();
        void Close()
        {
            if (radioGroup && seg.Count > 0 && seg.Count(i => i.Checked) == 1 && seg.All(i => !i.CheckOnClick)) foreach (var i in seg) radioOf.Add(i);
            seg.Clear();
        }
        foreach (var it in list) { if (it is Forms.ToolStripSeparator) Close(); else if (it is Forms.ToolStripMenuItem m && m.DropDownItems.Count == 0) seg.Add(m); }
        Close();
        var start = p.Children.Count;
        foreach (var it in list)
        {
            var radio = radioOf.Contains(it);
            if (it is Forms.ToolStripSeparator) { p.Children.Add(Separator()); continue; }
            if (it is not Forms.ToolStripMenuItem mi || !mi.Available || App.IsMirrorSkipped(mi)) continue;
            if (mi.Text is "…" or "") continue;
            if (mi.DropDownItems.Count > 0)
            {
                Refresh(mi);
                var inner = new StackPanel { Margin = new Thickness(12, 6, 0, 0) };
                if (MirrorItems(inner, mi.DropDownItems, App.IsRadioGroup(mi)) == 0) continue;
                var sub = DialogKit.Text(mi.Text ?? "", 12.5, FontWeights.Normal, DialogKit.Sub);
                sub.Margin = new Thickness(0, 10, 0, 4);
                p.Children.Add(sub);
                p.Children.Add(inner);
                continue;
            }
            MirrorOne(p, mi, radio);
        }
        // 分隔线不能出现在卡片首尾
        while (p.Children.Count > start && IsSeparator(p.Children[start])) p.Children.RemoveAt(start);
        while (p.Children.Count > start && IsSeparator(p.Children[p.Children.Count - 1])) p.Children.RemoveAt(p.Children.Count - 1);
        return p.Children.Count - start;
    }

    private void MirrorOne(StackPanel p, Forms.ToolStripMenuItem mi, bool radio)
    {
        var raw = mi.Text ?? "";
        var title = App.MirrorTitleOf(mi) ?? raw;
        var desc = mi.ToolTipText;
        var opens = raw.EndsWith("…") || raw.EndsWith("...");
        var click = new Action(() => { mi.PerformClick(); RenderSoon(); });
        // 纯信息项（开关状态之外的事实）：只有标题和副标题，右侧没有控件，也不可点。
        if (App.IsInfo(mi))
        {
            p.Children.Add(DialogKit.Row(title.TrimEnd('…'), desc, new Grid()));
            return;
        }
        FrameworkElement control;
        var rowClick = false;
        var radioRow = false;
        if (mi.CheckOnClick || App.IsToggle(mi))
            control = DialogKit.Switch(mi.Checked, _ => click());
        else if (radio)
        {
            control = RadioMark(mi.Checked);
            radioRow = true;
        }
        else if (opens)
        {
            control = Chevron();
            rowClick = true;
        }
        else if (App.VerbOf(mi) is { } verb)
        {
            var b = DialogKit.TextButton(verb, click);
            b.IsEnabled = mi.Enabled;
            control = b;
        }
        else
        {
#if DEBUG
            System.Diagnostics.Debug.Fail($"设置页镜像：「{raw}」没有登记按钮动词");
#endif
            App.Log($"设置页镜像：「{raw}」没有登记按钮动词，按整行点击渲染");
            control = Chevron();
            rowClick = true;
        }
        if (!mi.Enabled && control is not Border) control.IsEnabled = false;
        var row = DialogKit.Row(title.TrimEnd('…'), desc, control);
        if (radioRow)
        {
            AutomationProperties.SetName(row, title.TrimEnd('…'));
            if (mi.Checked)
            {
                AutomationProperties.SetItemStatus(row, "当前");
            }
            else if (mi.Enabled)
            {
                var hover = RowHoverLayer(row);
                row.Cursor = Cursors.Hand;
                row.Background = Brushes.Transparent;
                row.MouseEnter += (_, _) => Motion.Tint(hover, DialogKit.SubtleHover);
                row.MouseLeave += (_, _) => Motion.Tint(hover, Brushes.Transparent);
                row.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            }
            else row.Opacity = 0.4;
        }
        else if (rowClick)
        {
            row.Cursor = Cursors.Hand;
            if (mi.Enabled)
            {
                var hover = RowHoverLayer(row);
                row.Background = Brushes.Transparent;
                row.MouseEnter += (_, _) => Motion.Tint(hover, DialogKit.SubtleHover);
                row.MouseLeave += (_, _) => Motion.Tint(hover, Brushes.Transparent);
                row.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            }
            else row.Opacity = 0.4;
        }
        p.Children.Add(row);
    }

    /// <summary>整行点击的底衬：放在 Row 内容后面、不接鼠标，只负责 hover 底色过渡。</summary>
    private static Border RowHoverLayer(Grid row)
    {
        var layer = new Border
        {
            Background = Brushes.Transparent,
            // 向卡片内边距各伸出 8、上下各收 2：底衬不再贴着文字边；卡片 Padding 16 足够容纳负 Margin，不会被裁。
            Margin = new Thickness(-8, 2, -8, 2),
            CornerRadius = new CornerRadius(DesignMetrics.Radius.Inner(DesignMetrics.Radius.Card, 8)),
            IsHitTestVisible = false,
        };
        Grid.SetColumnSpan(layer, 2);
        row.Children.Insert(0, layer);
        return layer;
    }

    /// <summary>单选行右侧固定的 16×16 勾选位：选中显示强调色对勾，未选中留空，保证各行右缘对齐。</summary>
    private static FrameworkElement RadioMark(bool on)
    {
        var slot = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        if (!on) return slot;
        var check = FluentIcons.Create(FluentIcon.Checkmark, 16, DialogKit.Accent);
        check.HorizontalAlignment = HorizontalAlignment.Center;
        check.VerticalAlignment = VerticalAlignment.Center;
        slot.Children.Add(check);
        return slot;
    }

    private static FrameworkElement Chevron()
    {
        var icon = FluentIcons.Create(FluentIcon.ChevronRight, 12, DialogKit.Tertiary);
        icon.Margin = new Thickness(8, 0, 2, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        return icon;
    }

    // ───────────── 各页 ─────────────

    // ───────────── 隐藏与穿透 ─────────────

    private void HideAndThrough(StackPanel p)
    {
        var w = _app.Island;
        p.Children.Add(Section("鼠标"));
        var mouse = new StackPanel();
        mouse.Children.Add(DialogKit.Row("锁定点击穿透", "岛暂时不接鼠标，点击会落到下面的窗口；重启后自动解除",
            DialogKit.Switch(w?.ClickLocked == true, v => w?.SetClickLock(v, "设置"))));
        var hk = Features.On(Features.ClickLockHotkey);
        var hkDesc = !hk ? "关掉后只能用上面的开关或托盘菜单"
            : w?.ClickLockHotkeyActive == true ? "随时按一下锁定，再按一下解除；岛上会提示当前状态"
            : "这个组合被别的程序占用了，暂时只能用上面的开关或托盘菜单";
        mouse.Children.Add(DialogKit.Row($"快捷键 {IslandWindow.ClickLockHotkeyText}", hkDesc,
            DialogKit.Switch(hk, v => { Features.Set(Features.ClickLockHotkey, v); RenderSoon(); })));
        p.Children.Add(Card(mouse));

        p.Children.Add(Section("接力与快捷键"));
        var handoff = new StackPanel();
        bool park = Features.On(Features.WindowPark);
        handoff.Children.Add(DialogKit.Row("窗口泊位 · Ctrl+Alt+Shift+P",
            park && w?.ParkingReady != true ? "快捷键被占用，解除冲突后关闭再开启" : "暂存前台窗口，点岛边的应用图标恢复原位",
            DialogKit.Switch(park, on => { Features.Set(Features.WindowPark, on); w?.RegisterParking(); RenderSoon(); })));
        handoff.Children.Add(DialogKit.Row("复制链接接力", "仅在本机为普通网页准备二维码，点小图标才显示。拖入文字或链接不需要开启。",
            DialogKit.Switch(Features.On(Features.CopyRelay), on =>
            {
                Features.Set(Features.CopyRelay, on);
                if (!on) w?.CancelRelay();
            })));
        p.Children.Add(Card(handoff));

        p.Children.Add(Section("截图与录屏"));
        var cap = new StackPanel();
        cap.Children.Add(DialogKit.Row("截图录屏时隐藏", "截图、录屏、共享屏幕里看不到岛，自己屏幕上照常显示",
            _captureSwitch = DialogKit.Switch(Features.On(Features.HideFromCapture), v => Features.Set(Features.HideFromCapture, v))));
        p.Children.Add(Card(cap));

        p.Children.Add(Section("自动隐藏"));
        var (show, hide) = HideRules.Read();
        var conflicts = AutoHideDecisionEngine.FindConflicts(show, hide);
        var ah = IslandWindow.AutoHide;
        TextBlock? autoHideError = null;
        void UpdateAutoHide(Func<AutoHideSettings, AutoHideSettings> mutate)
        {
            var latest = IslandWindow.AutoHide;
            var next = mutate(latest);
            if (!IslandWindow.TrySetAutoHide(next, out var err))
            {
                _autoHideError = err ?? "保存失败，已回滚";
                if (autoHideError != null)
                {
                    autoHideError.Text = _autoHideError;
                    autoHideError.Visibility = Visibility.Visible;
                }
                RenderSoon();
                return;
            }
            _autoHideError = null;
            if (autoHideError != null) autoHideError.Visibility = Visibility.Collapsed;
            RenderSoon();
        }

        var rules = new StackPanel();
        rules.Children.Add(DialogKit.Row("场景自动隐藏", "关闭后手动隐藏与程序名单仍有效",
            DialogKit.Switch(ah.Enabled, v => UpdateAutoHide(c => c with { Enabled = v }))));
        autoHideError = DialogKit.Text(_autoHideError ?? "", 12, FontWeights.SemiBold, DialogKit.Danger);
        autoHideError.Margin = new Thickness(0, 4, 0, 6);
        autoHideError.Visibility = string.IsNullOrEmpty(_autoHideError) ? Visibility.Collapsed : Visibility.Visible;
        rules.Children.Add(autoHideError);

        int modeIdx = ah.Mode switch { AutoHideMode.Smart => 1, AutoHideMode.Strict => 2, _ => 0 };
        var modeSeg = DialogKit.Segmented(["兼容", "智能避让", "严格隐藏"], modeIdx, i =>
        {
            var m = i switch { 1 => AutoHideMode.Smart, 2 => AutoHideMode.Strict, _ => AutoHideMode.Compat };
            UpdateAutoHide(c => c.WithModePreset(m));
        });
        modeSeg.HorizontalAlignment = HorizontalAlignment.Right;
        rules.Children.Add(DialogKit.Row("隐藏模式",
            ah.Mode switch
            {
                AutoHideMode.Smart => "推荐：兼容 + 最大化、近全屏、遮挡",
                AutoHideMode.Strict => "严格：隐藏时仅热键可呼出",
                _ => "兼容：全屏、演示、分屏；最大化不藏",
            }, modeSeg));

        var scopeSeg = DialogKit.Segmented(["岛所在屏", "任意屏"], ah.Scope == AutoHideScope.AnyScreen ? 1 : 0, i =>
            UpdateAutoHide(c => c with { Scope = i == 1 ? AutoHideScope.AnyScreen : AutoHideScope.IslandScreen }));
        scopeSeg.HorizontalAlignment = HorizontalAlignment.Right;
        rules.Children.Add(DialogKit.Row("检测范围",
            ah.Scope == AutoHideScope.AnyScreen ? "任一屏全屏或演示时隐藏" : "仅岛所在屏；演示需同屏全屏证据", scopeSeg));

        var placeSeg = DialogKit.Segmented(["跟随前台", "固定屏"], ah.Placement == DisplayPlacementMode.FixedMonitor ? 1 : 0, i =>
        {
            var pMode = i == 1 ? DisplayPlacementMode.FixedMonitor : DisplayPlacementMode.FollowForeground;
            UpdateAutoHide(c =>
            {
                var monName = c.FixedMonitorName;
                if (pMode == DisplayPlacementMode.FixedMonitor && string.IsNullOrWhiteSpace(monName))
                    monName = IslandWindow.EnumMonitorSamples().FirstOrDefault(m => m.IsPrimary).DeviceName;
                return c with { Placement = pMode, FixedMonitorName = monName };
            });
        });
        placeSeg.HorizontalAlignment = HorizontalAlignment.Right;
        rules.Children.Add(DialogKit.Row("显示器定位",
            ah.Placement == DisplayPlacementMode.FixedMonitor ? $"固定：{ah.FixedMonitorName ?? "主屏"}（拔出回主屏）" : "随前台窗口切屏", placeSeg));

        if (ah.Placement == DisplayPlacementMode.FixedMonitor)
        {
            var mons = IslandWindow.EnumMonitorSamples();
            if (mons.Count > 0)
            {
                var labels = mons.Select((m, idx) => m.IsPrimary ? "主屏" : $"屏{idx + 1}").ToArray();
                int selMon = Math.Max(0, mons.FindIndex(m => string.Equals(m.DeviceName, ah.FixedMonitorName, StringComparison.OrdinalIgnoreCase)));
                var monSeg = DialogKit.Segmented(labels, selMon, i =>
                {
                    if (i >= 0 && i < mons.Count) UpdateAutoHide(c => c with { FixedMonitorName = mons[i].DeviceName });
                });
                monSeg.HorizontalAlignment = HorizontalAlignment.Right;
                rules.Children.Add(DialogKit.Row("固定显示器", ah.FixedMonitorName ?? "主屏", monSeg));
            }
        }

        // 可独立调节的场景开关
        rules.Children.Add(DialogKit.Row("分屏铺满", "同屏分窗铺满时隐藏（留缝不藏）",
            DialogKit.Switch(ah.HideOnSplit, v => UpdateAutoHide(c => c with { HideOnSplit = v }))));
        rules.Children.Add(DialogKit.Row("普通最大化", "最大化窗口覆盖工作区时隐藏",
            DialogKit.Switch(ah.HideOnMaximized, v => UpdateAutoHide(c => c with { HideOnMaximized = v }))));
        rules.Children.Add(DialogKit.Row("近全屏", "覆盖工作区 ≥95% 且与岛相交",
            DialogKit.Switch(ah.HideOnNearFullscreen, v => UpdateAutoHide(c => c with { HideOnNearFullscreen = v }))));
        rules.Children.Add(DialogKit.Row("小窗遮挡", "覆盖胶囊 ≥50% 持续 200ms",
            DialogKit.Switch(ah.HideOnSmallWindowOcclusion, v => UpdateAutoHide(c => c with { HideOnSmallWindowOcclusion = v }))));

        // 隐藏期间唤醒开关：严格模式强制关闭
        bool strict = ah.Mode == AutoHideMode.Strict;
        Grid WakeRow(string title, string desc, bool value, Action<bool> set)
        {
            var sw = DialogKit.Switch(!strict && value, v => { if (!strict) set(v); });
            if (strict) { sw.IsEnabled = false; sw.Opacity = 0.45; }
            return DialogKit.Row(title, desc, sw);
        }
        if (strict)
        {
            var strictNote = DialogKit.Text("严格模式：隐藏期间以下唤醒均停用，仅明确热键允许临时呼出。", 11.5, FontWeights.Normal, DialogKit.Sub);
            strictNote.Margin = new Thickness(0, 6, 0, 2);
            rules.Children.Add(strictNote);
        }
        rules.Children.Add(WakeRow("隐藏时音量浮窗", "按音量键临时显示", ah.AllowVolumeOsdWhenHidden, v => UpdateAutoHide(c => c with { AllowVolumeOsdWhenHidden = v })));
        rules.Children.Add(WakeRow("隐藏时亮度浮窗", "调亮度临时显示", ah.AllowBrightnessOsdWhenHidden, v => UpdateAutoHide(c => c with { AllowBrightnessOsdWhenHidden = v })));
        rules.Children.Add(WakeRow("隐藏时通知唤醒", "新通知临时展开", ah.AllowNotificationWhenHidden, v => UpdateAutoHide(c => c with { AllowNotificationWhenHidden = v })));
        rules.Children.Add(WakeRow("隐藏时顶边悬停", "鼠标停顶边临时呼出", ah.AllowEdgeHoverWhenHidden, v => UpdateAutoHide(c => c with { AllowEdgeHoverWhenHidden = v })));
        rules.Children.Add(WakeRow("隐藏时工具提示", "允许悬停提示框", ah.AllowToolTipWhenHidden, v => UpdateAutoHide(c => c with { AllowToolTipWhenHidden = v })));

        rules.Children.Add(FeatureRow(Features.HideList, "按程序隐藏", "名单程序在前台时隐藏"));
        rules.Children.Add(FeatureRow(Features.HideOnlyCovering, "只在挡住岛时才藏", "窗口盖到岛位置才藏"));
        if (conflicts.Count > 0)
        {
            var warn = DialogKit.Text($"名单冲突：{string.Join("、", conflicts)} 已按隐藏优先。",
                12, FontWeights.SemiBold, DialogKit.Danger);
            warn.Margin = new Thickness(0, 6, 0, 4);
            rules.Children.Add(warn);
        }
        rules.Children.Add(NameList("隐藏名单", "在前台时藏起岛", hide, n => { var h = hide.ToList(); h.RemoveAll(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)); Save(show, h); }, n => Save(show, hide.Append(n)), suggest: true));
        rules.Children.Add(NameList("全屏也显示", "全屏时仍照常显示", show, n => { var s = show.ToList(); s.RemoveAll(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)); Save(s, hide); }, n => Save(show.Append(n), hide), suggest: false));
        var file = DialogKit.Text("名单保存在 fullscreen.txt，改动一秒内生效。", 11.5, FontWeights.Normal, DialogKit.Tertiary);
        file.Margin = new Thickness(0, 0, 0, 10);
        rules.Children.Add(file);
        p.Children.Add(Card(rules));

        void Save(IEnumerable<string> s, IEnumerable<string> h) { if (HideRules.Write(s, h)) Render(); }
    }

    /// <summary>一组进程名：已加的是带 × 的圆角标签，下面一行输入框 +「添加」，可选「正在运行」的建议（点一下加入）。</summary>
    private FrameworkElement NameList(string title, string desc, List<string> names, Action<string> remove, Action<string> add, bool suggest)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 14) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        head.Children.Add(DialogKit.Text(title, 13, FontWeights.Normal, DialogKit.Fg));
        var d = DialogKit.Text(desc, 11.5, FontWeights.Normal, DialogKit.Sub); d.Margin = new Thickness(8, 2, 0, 0); d.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(d);
        sp.Children.Add(head);

        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        if (names.Count == 0)
        {
            var empty = DialogKit.Text("还没有程序", 12, FontWeights.Normal, DialogKit.Tertiary); empty.Margin = new Thickness(0, 2, 0, 8);
            wrap.Children.Add(empty);
        }
        foreach (var n in names) wrap.Children.Add(NameTag(n, () => remove(n)));
        sp.Children.Add(wrap);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = DialogKit.Box();
        box.ToolTip = "进程名，不带 .exe，比如 notepad；也可以粘贴 exe 的完整路径";
        var hint = DialogKit.Text("输入进程名，如 notepad", 12.5, FontWeights.Normal, DialogKit.Sub);
        hint.IsHitTestVisible = false; hint.Margin = new Thickness(9, 0, 0, 0); hint.VerticalAlignment = VerticalAlignment.Center;
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var boxHost = new Grid(); boxHost.Children.Add(box); boxHost.Children.Add(hint);
        row.Children.Add(boxHost);
        void Commit()
        {
            var n = HideRules.Clean(box.Text);
            if (n.Length == 0) return;
            if (names.Contains(n, StringComparer.OrdinalIgnoreCase)) { box.Text = ""; return; }
            add(n);
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        var btn = DialogKit.Button("添加", Commit);
        Grid.SetColumn(btn, 1);
        row.Children.Add(btn);
        row.Margin = new Thickness(0, 4, 0, 0);
        sp.Children.Add(row);

        if (suggest)
        {
            var running = HideRules.RunningApps().Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            if (running.Count > 0)
            {
                var sw = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                var l = DialogKit.Text("正在运行", 11.5, FontWeights.Normal, DialogKit.Sub); l.Margin = new Thickness(0, 0, 8, 6); l.VerticalAlignment = VerticalAlignment.Center;
                sw.Children.Add(l);
                foreach (var n in running) sw.Children.Add(SuggestTag(n, () => add(n)));
                sp.Children.Add(sw);
            }
        }
        return sp;
    }

    private static Border NameTag(string name, Action remove)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var t = DialogKit.Text(name, 12.5, FontWeights.Normal, DialogKit.Fg); t.TextWrapping = TextWrapping.NoWrap; t.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(t);
        var x = FluentIcons.Create(FluentIcon.Dismiss, 10, DialogKit.Sub);
        x.VerticalAlignment = VerticalAlignment.Center;
        x.Margin = new Thickness(8, 1, 0, 0);
        var xHit = new Border { Child = x, Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(2, 4, 2, 4), ToolTip = "移出名单" };
        xHit.MouseEnter += (_, _) => FluentIcons.SetFill(x, DialogKit.Danger);
        xHit.MouseLeave += (_, _) => FluentIcons.SetFill(x, DialogKit.Sub);
        xHit.MouseLeftButtonUp += (_, e) => { e.Handled = true; remove(); };
        sp.Children.Add(xHit);
        return new Border
        {
            Child = sp, Background = DialogKit.ControlFill, BorderBrush = DialogKit.ControlStroke, BorderThickness = new Thickness(1),
            Height = 26, CornerRadius = new CornerRadius(DesignMetrics.Radius.Capsule(26)), Padding = new Thickness(11, 3, 7, 3), Margin = new Thickness(0, 0, 6, 6),
        };
    }

    private static Border SuggestTag(string name, Action add)
    {
        var t = DialogKit.Text("+ " + name, 12, FontWeights.Normal, DialogKit.Sub); t.TextWrapping = TextWrapping.NoWrap;
        var b = new Border { Child = t, BorderBrush = DialogKit.ControlStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, Background = DialogKit.ControlFill, ToolTip = $"把 {name} 加进隐藏名单" };
        b.MouseEnter += (_, _) => { Motion.Tint(b, DialogKit.ControlFillHover); t.Foreground = DialogKit.Fg; };
        b.MouseLeave += (_, _) => { Motion.Tint(b, DialogKit.ControlFill); t.Foreground = DialogKit.Sub; };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; add(); };
        return b;
    }

    // ───────────── 歌词校准（按播放器） ─────────────

    private void LyricCalibration(StackPanel p)
    {
        var lyr = _app.LyricsSvc;
        var look = new StackPanel();
        look.Children.Add(FeatureRow(Features.MusicTint, "封面取色", "音乐卡片跟着封面染一层柔和的颜色，黑白封面不上色"));
        look.Children.Add(FeatureRow(Features.LyricWords, "逐字高亮歌词", "有逐字歌词时一个字一个字亮起来，没有就整句显示"));
        p.Children.Add(Card(look));
        var inner = new StackPanel();
        var on = Features.On(Features.PlayerLyricOffset);
        inner.Children.Add(DialogKit.Row("按播放器校准歌词", "歌词偏快或偏慢时在这里调；也能按住 Ctrl 在岛上滚轮微调",
            DialogKit.Switch(on, v => { Features.Set(Features.PlayerLyricOffset, v); RenderSoon(); })));
        if (on && lyr != null)
        {
            var list = lyr.PlayerOffsets.ToDictionary(k => k.Key, k => k.Value);
            if (lyr.Player.Length > 0 && !list.ContainsKey(lyr.Player)) list[lyr.Player] = new LyricsService.PlayerOffset(lyr.PlayerName, 0);
            if (list.Count == 0)
            {
                var empty = DialogKit.Text("还没有播放器。放一首有歌词的歌，正在用的播放器会出现在这里。", 12, FontWeights.Normal, DialogKit.Tertiary);
                empty.Margin = new Thickness(0, 10, 0, 10);
                inner.Children.Add(empty);
            }
            foreach (var (key, po) in list.OrderByDescending(k => k.Key == lyr.Player).ThenBy(k => k.Value.Name, StringComparer.CurrentCulture))
                inner.Children.Add(DialogKit.Row(po.Name, key == lyr.Player ? "正在播放" : null, Stepper(lyr, key, po)));
        }
        p.Children.Add(Card(inner));
    }

    /// <summary>[−] +0.3 秒 [+]：每次 0.1 秒，就地改数字不重画整页；数字是 0 时灰掉。</summary>
    private static FrameworkElement Stepper(LyricsService lyr, string key, LyricsService.PlayerOffset po)
    {
        var v = po.Seconds;
        var val = DialogKit.Text("", 13, FontWeights.Normal, DialogKit.Fg);
        val.Width = 66; val.TextAlignment = TextAlignment.Center; val.VerticalAlignment = VerticalAlignment.Center; val.TextWrapping = TextWrapping.NoWrap;
        Align.Numeric(val);
        void Paint()
        {
            val.Text = Math.Abs(v) < 0.05 ? "0.0 秒" : $"{v:+0.0;-0.0} 秒";
            val.Foreground = Math.Abs(v) < 0.05 ? DialogKit.Sub : DialogKit.Fg;
        }
        Border Round(FluentIcon icon, string tip, double step)
        {
            var g = FluentIcons.Create(icon, 12, DialogKit.Fg);
            g.HorizontalAlignment = HorizontalAlignment.Center;
            g.VerticalAlignment = VerticalAlignment.Center;
            var b = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(DesignMetrics.Radius.Control), Child = g, Cursor = Cursors.Hand, ToolTip = tip,
                Background = DialogKit.ControlFill, BorderBrush = DialogKit.ControlStroke, BorderThickness = new Thickness(1),
            };
            Motion.Hover(b, DialogKit.ControlFill, DialogKit.ControlFillHover);
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                v = Math.Round(Math.Clamp(v + step, -5, 5), 1);
                lyr.SetPlayerOffset(key, po.Name, v);
                Paint();
            };
            return b;
        }
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(Round(FluentIcon.Subtract, "推后 0.1 秒", -0.1));
        sp.Children.Add(val);
        sp.Children.Add(Round(FluentIcon.Add, "提前 0.1 秒", 0.1));
        Paint();
        return sp;
    }

    private static Grid FeatureRow(string key, string title, string desc) =>
        DialogKit.Row(title, desc, DialogKit.Switch(Features.On(key), v => Features.Set(key, v)));

    private void Weather(StackPanel p, bool mirrorHeader = true)
    {
        var inner = new StackPanel();
        inner.Children.Add(FeatureRow(Features.WeatherAlerts, "天气提醒", "快下雨、降温、大风等天气变化前提醒；同一件事一天只说一次"));
        var list = App.WeatherCityList;
        var cities = list.Saved.Count == 0 ? "只用自动定位" : "自动定位 + " + string.Join("、", list.Saved.Select(c => c.Label));
        inner.Children.Add(DialogKit.Row("城市", cities + $"（最多 {OpenMeteo.MaxCities} 个，岛上点地名就能换）", DialogKit.TextButton("管理城市", () => _app.OpenWeatherCities())));
        inner.Children.Add(DialogKit.Row("立即刷新", "平时每 15 分钟自动刷新，点一下马上更新", DialogKit.TextButton("刷新", _app.RefreshWeatherNow)));
        p.Children.Add(Card(inner));
        Mirror(p, "天气", mirrorHeader);
    }

    private void Health(StackPanel p)
    {
        var h = App.Health;
        var inner = new StackPanel();
        inner.Children.Add(FeatureRow(Features.Water, "喝水提醒", "隔一段时间没记喝水就提醒，点提醒记一杯"));
        inner.Children.Add(FeatureRow(Features.Sit, "久坐提醒", "坐太久提醒起来活动，离开几分钟就算休息过"));
        p.Children.Add(Card(inner));

        p.Children.Add(Section("数值"));
        var form = new StackPanel();
        TextBox Num(string title, string desc, int v, string unit)
        {
            var box = DialogKit.Box(v.ToString(System.Globalization.CultureInfo.InvariantCulture), 70);
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(box);
            var u = DialogKit.Text(unit, 12, FontWeights.Normal, DialogKit.Sub); u.Margin = new Thickness(6, 6, 0, 0); u.Width = 36;
            sp.Children.Add(u);
            form.Children.Add(DialogKit.Row(title, desc, sp));
            return box;
        }
        var water = Num("喝水间隔", null!, h.WaterMinutes, "分钟");
        var serving = Num("一杯", null!, h.ServingMl, "ml");
        var goal = Num("每天目标", null!, h.GoalMl, "ml");
        var start = Num("提醒开始", "几点以后才提醒", h.StartHour, "点");
        var end = Num("提醒结束", "几点以后不再提醒", h.EndHour, "点");
        var sit = Num("久坐时长", null!, h.SitMinutes, "分钟");
        var lunch = h.LunchQuiet;
        form.Children.Add(DialogKit.Row("午休免打扰", "12:00–13:30 不提醒", DialogKit.Switch(lunch, v => lunch = v)));
        var msg = DialogKit.Text("", 12, FontWeights.Normal, DialogKit.Accent);
        msg.Margin = new Thickness(0, 2, 0, 10);
        int N(TextBox b, int fallback) => int.TryParse(b.Text.Trim(), out var n) ? n : fallback;
        var save = DialogKit.Button("保存", () =>
        {
            App.Health = h with
            {
                WaterMinutes = N(water, h.WaterMinutes), ServingMl = N(serving, h.ServingMl), GoalMl = N(goal, h.GoalMl),
                StartHour = N(start, h.StartHour), EndHour = N(end, h.EndHour), SitMinutes = N(sit, h.SitMinutes), LunchQuiet = lunch,
            };
            msg.Text = "已保存（超出范围的已自动调整）";
            RenderSoon();
        }, primary: true);
        save.HorizontalAlignment = HorizontalAlignment.Right;
        save.Margin = new Thickness(0, 10, 0, 8);
        form.Children.Add(save);
        form.Children.Add(msg);
        p.Children.Add(Card(form));
    }

    private void CalendarTodo(StackPanel p)
    {
        var cal = _app.CalendarService;
        p.Children.Add(Section("本机日程"));
        var items = cal == null ? new List<LocalEvent>() : cal.Local.Items.Where(e => e.Weekly || e.End >= DateTime.Today).Take(30).ToList();
        Border NewEvent(double top, double bottom)
        {
            var add = DialogKit.Button("新建日程", () => { var w = new CalendarEventWindow(cal!); w.Closed += (_, _) => RenderSoon(); w.Show(); }, primary: true);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(0, top, 0, bottom);
            return add;
        }
        if (items.Count == 0)
        {
            // 空态不画卡片：一行 Tertiary 说明 + 上下留白，文字不会再被卡片底边裁掉。
            var empty = DialogKit.Text(cal == null ? "日历没启动" : "还没有本机日程。也可以在岛上的月历里双击某一天添加。", 12.5, FontWeights.Normal, DialogKit.Tertiary);
            empty.Margin = new Thickness(0, 0, 0, 8);
            p.Children.Add(empty);
            if (cal != null) p.Children.Add(NewEvent(0, 12));
        }
        else
        {
            var inner = new StackPanel();
            foreach (var e in items)
            {
                var ev = e;
                var when = e.AllDay ? $"{e.Start:M/d} 全天" : $"{e.Start:M/d HH:mm}–{e.End:HH:mm}";
                if (e.Weekly) when += " · 每周" + "日一二三四五六"[(int)e.Start.DayOfWeek];
                if (e.Location.Length > 0) when += " · " + e.Location;
                inner.Children.Add(DialogKit.Row(e.Title, when, DialogKit.TextButton("编辑", () => { var w = new CalendarEventWindow(cal!, ev); w.Closed += (_, _) => RenderSoon(); w.Show(); })));
            }
            inner.Children.Add(NewEvent(10, 10));
            p.Children.Add(Card(inner));
        }
        Mirror(p, "日历");
        p.Children.Add(Section("待办"));
        var todo = new StackPanel();
        var intro = DialogKit.Text("在岛上的待办页悬停一条，点铃铛设提醒时间和每周重复；到点岛上提醒。也可以直接在 todo.md 里写：", 12.5, FontWeights.Normal, DialogKit.Fg);
        intro.Margin = new Thickness(0, 6, 0, 0);
        todo.Children.Add(intro);
        var ex = DialogKit.Text("- [ ] 交实验报告 ⏰ 2026-11-21 20:00 🔁 每周五", 12, FontWeights.Normal, DialogKit.Sub);
        ex.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        ex.TextWrapping = TextWrapping.Wrap;
        // 代码示例块（texture-redesign §5 #18）：R3=6 浅底、Cascadia Mono 12，等宽字不再直接摊在卡片上。
        todo.Children.Add(new Border
        {
            Child = ex, Background = DialogKit.SubtleHover, CornerRadius = new CornerRadius(DesignMetrics.Radius.Control),
            Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 8, 0, 10),
        });
        p.Children.Add(Card(todo));
        Mirror(p, "编辑待办", header: false);
    }

    private void Ai(StackPanel p)
    {
        var w = _app.Island;
        var inner = new StackPanel();
        inner.Children.Add(DialogKit.Row("划词翻译", "选中文字后按", DialogKit.Text(w?.ActiveTranslateHotkey ?? "未启用", 13, FontWeights.Normal, DialogKit.Fg)));
        inner.Children.Add(DialogKit.Row("问 AI", "选中文字后按", DialogKit.Text(w?.ActiveAskHotkey ?? "未启用", 13, FontWeights.Normal, DialogKit.Fg)));
        var note = DialogKit.Text("首选组合被别的程序占用时会自动换备用组合；在下面「翻译与 AI 设置」里可以换快捷键、填 API Key（Key 存在 Windows 凭据管理器里，不写日志）。", 11.5, FontWeights.Normal, DialogKit.Sub);
        note.Margin = new Thickness(0, 10, 0, 10);
        inner.Children.Add(note);
        p.Children.Add(Card(inner));
        Mirror(p, "翻译与 AI");
    }

    /// <summary>旧「其他」页里除更新与数据以外的常用入口。</summary>
    private void Common(StackPanel p)
    {
        _app.RefreshTrayStates();   // 开机自启 / 检查更新 / 跳过新版本 的文字和状态按现在的情况刷一遍
        Mirror(p, "显示歌词", header: false);
        LyricCalibration(p);
        foreach (var prefix in new[] { "通知里的验证码", "显示输入法", "接管音量键" }) Mirror(p, prefix, header: false);
        if (App.IsPortable && App.PortableAutostart is { } pa)
        {
            var snap = pa.Inspect();
            var autoCard = new StackPanel();
            var statusDesc = snap.Status switch
            {
                PortableAutostartStatus.Enabled => "已开启 · 登录 Windows 后启动当前副本",
                PortableAutostartStatus.Off => "已关闭 · 登录后不自动启动",
                PortableAutostartStatus.PathChanged => "路径或参数已变，请点击修复路径",
                PortableAutostartStatus.DisabledBySystem => "被系统禁用，请在任务管理器中启用",
                PortableAutostartStatus.UnknownOwner => "存在同名但归属不明的启动项，未接管",
                _ => "状态待核实，请检查文件权限",
            };
            var autoRow = DialogKit.Row("登录 Windows 后启动", statusDesc,
                DialogKit.Switch(snap.Enabled, v =>
                {
                    var res = pa.SetEnabled(v);
                    if (!res.Ok)
                    {
                        App.Log("便携自启切换失败: " + res.Message);
                        _portableAutoError = res.Message;
                    }
                    else
                    {
                        _portableAutoError = null;
                    }
                    RenderSoon();
                }));
            autoRow.ToolTip = _portableAutoError is { } pe ? $"操作失败：{pe}\n{snap.Message}" : snap.Message;
            autoCard.Children.Add(autoRow);
            if (snap.CanRepairPath)
            {
                autoCard.Children.Add(DialogKit.Row("修复启动项路径", "更新当前便携副本快捷方式（下次登录生效）",
                    DialogKit.TextButton("修复路径", () =>
                    {
                        var res = pa.RepairPath();
                        if (!res.Ok)
                        {
                            App.Log("便携自启修复失败: " + res.Message);
                            _portableAutoError = res.Message;
                        }
                        else
                        {
                            _portableAutoError = null;
                        }
                        RenderSoon();
                    })));
            }
            if (_portableAutoError is { Length: > 0 } err)
            {
                var autoErr = DialogKit.Text("操作失败：" + err, 12, FontWeights.SemiBold, DialogKit.Danger);
                autoErr.Margin = new Thickness(0, 2, 0, 6);
                autoCard.Children.Add(autoErr);
            }
            p.Children.Add(Card(autoCard));
        }
        else
        {
            Mirror(p, "开机自启", header: false);
        }
        p.Children.Add(Section("计时"));
        var timer = new StackPanel();
        timer.Children.Add(TimerActions());
        p.Children.Add(Card(timer));
        Mirror(p, "编辑倒计时", header: false);
        foreach (var prefix in new[] { "发送测试卡片", "清空活动" }) Mirror(p, prefix, header: false);
    }

    /// <summary>计时的四个预设合成一组「点一下就开始」的胶囊；运行中只留「取消计时」。和托盘共用 App.StartTimer / CancelTimer。</summary>
    private FrameworkElement TimerActions()
    {
        if (_app.Island?.Timer is { Active: true })
        {
            var cancel = DialogKit.Button("取消计时", () => { _app.CancelTimer(); RenderSoon(); });
            cancel.HorizontalAlignment = HorizontalAlignment.Left;
            cancel.Margin = new Thickness(0, 10, 0, 12);
            return cancel;
        }
        var group = DialogKit.Actions(["专注 25", "专注 50", "计时 5", "计时 10"], i =>
        {
            _app.StartTimer(i switch { 0 => 25, 1 => 50, 2 => 5, _ => 10 });
            RenderSoon();
        });
        group.HorizontalAlignment = HorizontalAlignment.Left;
        group.Margin = new Thickness(0, 10, 0, 12);
        return group;
    }

    /// <summary>更新与数据：检查更新 / 跳过这个新版本 / 打开数据目录。</summary>
    private void UpdateData(StackPanel p)
    {
        _app.RefreshTrayStates();
        p.Children.Add(Note($"Qisland v{Updater.Current}"));
        foreach (var prefix in new[] { "检查更新", "跳过这个新版本", "打开数据目录" }) Mirror(p, prefix, header: false);
    }
}

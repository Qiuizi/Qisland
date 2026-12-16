using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Qisland.App.Design;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    internal SessionMixer Mixer { get; init; } = new(new DefaultOutputSessions());

    // The album/app tile is the entry point. The title and transport controls
    // retain their existing actions. No enumeration until the user clicks.
    private FrameworkElement MediaSoundTarget(FrameworkElement art)
    {
        var target = new Grid { Cursor = Cursors.Hand, ToolTip = "单独调节应用音量", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(target, "单独调节应用音量");
        target.Children.Add(art);
        var glyph = Glyph("\uE995", 10, Brushes.White);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        target.Children.Add(new Border
        {
            Width = 18, Height = 18, Background = Theme.Freeze(new SolidColorBrush(Color.FromArgb(184, 30, 30, 34))),
            CornerRadius = new CornerRadius(9), Child = glyph, Margin = new Thickness(0, 0, 2, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        });
        target.MouseLeftButtonDown += (_, e) => e.Handled = true;
        target.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowMixer(); };
        return target;
    }

    private async void ShowMixer()
    {
        if (_toolsClosed || _hidden || ClickLocked || SnapshotMode || Approvals?.Pending.Count > 0 || _toolKind == ToolKind.Cue) return;
        var body = NewExpandedStack();
        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = list, MaxHeight = 252, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false
        };
        body.Children.Add(scroll);
        var status = ToolNote("正在读取应用音量…");
        status.VerticalAlignment = VerticalAlignment.Center;
        var bottom = new Grid();
        bottom.Children.Add(status);
        var refresh = ToolButton("刷新", "Refresh", ShowMixer, font: 12);
        var done = ToolButton("完成", "Done", ReturnFromTools, font: 12);
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        commands.Children.Add(refresh);
        commands.Children.Add(done);
        refresh.IsEnabled = false;
        status.Margin = new Thickness(8, 0, 98, 0);
        bottom.Children.Add(commands);
        body.Children.Add(bottom);
        PresentSheet(ToolKind.Mixer, body, width: 398);
        try
        {
            var rows = await Task.Run(Mixer.Read);
            if (_toolSheet != body) return;
            status.Text = "在应用图标上滚动，或拖动滑块";
            if (rows.Count == 0) status.Text = "未找到单独的音频会话";
            var duplicate = rows.GroupBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            int i = 0;
            foreach (var row in rows)
            {
                int index = ++i;
                string name = duplicate.Contains(row.Name) ? $"{row.Name} · {index}" : row.Name;
                var item = MixerControl(name, row, index, async (target, level) =>
                {
                    if (_toolSheet != body || !list.IsEnabled) return false;
                    refresh.IsEnabled = false;
                    bool success;
                    try { success = await Task.Run(() => Mixer.Change(target, level)); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { success = false; }
                    if (_toolSheet != body) return false;
                    refresh.IsEnabled = true;
                    status.Text = success ? $"{name} · {level}%" : "会话已变化，请刷新";
                    return success;
                });
                list.Children.Add(item);
                if (_hwnd != 0 && index <= 12) _ = LoadMixerIcon(item, row, body);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_toolSheet == body) status.Text = "无法读取音量，请刷新";
        }
        if (_toolSheet != body) return;
        refresh.IsEnabled = true;
        _expanded.Height = _expandedH = MeasureExpanded(body);
        RetargetExpandedHeight();
    }

    private async Task LoadMixerIcon(Grid row, MixerRow session, StackPanel body)
    {
        try
        {
            var source = await Task.Run(() => AppIcons.ForAudioSession(session.Key.Pid, session.Name));
            if (source == null || _toolSheet != body || row.Tag is not Border host) return;
            host.Child = new Image { Source = source, Width = 22, Height = 22 };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* Keep the local speaker glyph. */ }
    }

    internal static Grid MixerControl(string name, MixerRow initial, int index, Func<MixerRow,int,Task<bool>> commit)
    {
        var current = initial;
        var row = new Grid { Height = 42 };
        foreach (double w in new double[] { 116, 36, -1, 36, 48 })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        void Add(FrameworkElement element, int column) { Grid.SetColumn(element, column); row.Children.Add(element); }
        var title = Txt(13, FontWeights.Medium, Theme.Primary);
        title.Text = (initial.Muted ? "静音 · " : "") + name;
        title.ToolTip = $"{name} · PID {initial.Key.Pid}";
        title.VerticalAlignment = VerticalAlignment.Center;
        var identity = new Grid { Background = Brushes.Transparent, ToolTip = title.ToolTip, Cursor = Cursors.SizeNS };
        var icon = new Border { Width = 28, Height = 30, Child = Glyph("\uE995", 15, Theme.Secondary), HorizontalAlignment = HorizontalAlignment.Left };
        title.Margin = new Thickness(32, 0, 0, 0);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        identity.Children.Add(icon);
        identity.Children.Add(title);
        row.Tag = icon;
        Add(identity, 0);
        var percent = Txt(12, FontWeights.Normal, Theme.Secondary);
        percent.VerticalAlignment = VerticalAlignment.Center;
        percent.HorizontalAlignment = HorizontalAlignment.Right;
        Align.Numeric(percent);
        var bar = new Grid { Height = 32, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        bar.Children.Add(new Border { Height = 5, Background = Theme.Fill, CornerRadius = new CornerRadius(2.5) });
        var fill = new Border { Height = 5, Background = Theme.Blue, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
        bar.Children.Add(fill);
        var knob = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(5.5), Background = Theme.Primary, HorizontalAlignment = HorizontalAlignment.Left };
        bar.Children.Add(knob);
        void Preview(int level)
        {
            var x = Math.Max(0, bar.ActualWidth - 11) * level / 100;
            fill.Width = level == 0 ? 0 : x + 5.5;
            knob.Margin = new Thickness(x, 0, 0, 0);
            percent.Text = level + "%";
        }
        int Level(MouseEventArgs e) => (int)Math.Round(100 * Math.Clamp((e.GetPosition(bar).X - 5.5) / Math.Max(1, bar.ActualWidth - 11), 0, 1));
        int wanted = current.Percent;
        bool writing = false;
        async void Set(int value)
        {
            wanted = Math.Clamp(value, 0, 100);
            Preview(wanted);
            if (writing) return;
            writing = true;
            try
            {
                while (wanted != current.Percent)
                {
                    int next = wanted;
                    if (!await commit(current, next)) { wanted = current.Percent; break; }
                    current = current with { Percent = next };
                }
            }
            finally { writing = false; Preview(current.Percent); }
        }
        identity.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            Set(wanted + Math.Sign(e.Delta) * 5);
        };
        void Step(string id, string label, int step, int column)
        {
            var button = ToolButton(label, id + index, () => Set(wanted + step), font: 17);
            AutomationProperties.SetName(button, $"{name} 音量{(step < 0 ? "减" : "加")} 5%");
            Add(button, column);
        }
        Step("Lower", "−", -5, 1);
        Add(bar, 2);
        Step("Raise", "+", 5, 3);
        Add(percent, 4);
        bar.SizeChanged += (_, _) => Preview(current.Percent);
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (bar.CaptureMouse()) Preview(Level(e));
            e.Handled = true;
        };
        bar.MouseMove += (_, e) => { if (bar.IsMouseCaptured) Preview(Level(e)); };
        bar.LostMouseCapture += (_, _) => Preview(current.Percent);
        bar.MouseLeftButtonUp += (_, e) =>
        {
            if (!bar.IsMouseCaptured) return;
            var value = Level(e);
            bar.ReleaseMouseCapture();
            Set(value);
            e.Handled = true;
        };
        Preview(current.Percent);
        return row;
    }
}

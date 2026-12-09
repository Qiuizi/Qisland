using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Qisland.App.Design;

namespace Qisland.App;

/// <summary>添加日历订阅的小窗：粘贴 .ics / webcal 链接，先拉一次确认是日历再保存。</summary>
public sealed class CalendarAddWindow : Window
{
    private readonly TextBox _box;
    private readonly TextBlock _status;
    private Border _ok = null!;
    private bool _done;

    public CalendarAddWindow(CalendarWatcher cal)
    {
        Title = "添加日历订阅";
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = false; ShowInTaskbar = true;
        var dark = DialogKit.Dark;
        var fg = DialogKit.Fg;
        var sub = DialogKit.Sub;
        DialogKit.ApplyWindowResources(this);
        var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 20), Width = 420 };
        var head = new Grid();
        head.Children.Add(new TextBlock { Text = "添加日历订阅", FontFamily = Theme.Text, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = fg });
        var close = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        Align.Icon(close, 12);
        close.MouseLeftButtonUp += (_, _) => Close();
        head.Children.Add(close);
        sp.Children.Add(head);
        sp.Children.Add(new TextBlock
        {
            Text = "粘贴日历的 .ics 订阅链接（Outlook：设置 → 日历 → 共享日历 → 发布 → ICS；Google：日历设置 → 私密地址 iCal 格式；也支持 webcal://）。链接加密保存在本机，只读取日程。",
            FontFamily = Theme.Text, FontSize = 12, Foreground = sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12),
        });
        _box = DialogKit.Box();
        try
        {
            var clip = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
            if (CalendarWatcher.Normalize(clip) != null && (clip.Contains("ics", StringComparison.OrdinalIgnoreCase) || clip.StartsWith("webcal", StringComparison.OrdinalIgnoreCase) || clip.Contains("calendar", StringComparison.OrdinalIgnoreCase)))
                _box.Text = clip;
        }
        catch { }
        sp.Children.Add(_box);
        _status = new TextBlock { FontFamily = Theme.Text, FontSize = 12, Foreground = sub, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        sp.Children.Add(_status);
        _ok = DialogKit.Button("添加", async () =>
        {
            if (_done) { Close(); return; }
            _ok.IsEnabled = false;
            _status.Text = "正在读取…";
            var (ok, msg) = await cal.Add(_box.Text);
            _status.Text = msg;
            _ok.IsEnabled = true;
            if (ok) { _done = true; if (_ok.Child is TextBlock tb) { tb.Text = "完成"; Align.Text(tb); } }
        }, primary: true);
        _ok.Margin = new Thickness(0, 12, 0, 0); _ok.HorizontalAlignment = HorizontalAlignment.Right;
        sp.Children.Add(_ok);
        Content = new Border
        {
            Margin = new Thickness(20), CornerRadius = new CornerRadius(18), Child = sp,
            Background = DialogKit.Surface,
            BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0, 0, 0)), BorderThickness = new Thickness(1),
        };
        DialogKit.DragFromBlank(this);
        Loaded += (_, _) => { Activate(); _box.Focus(); _box.SelectAll(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }
}

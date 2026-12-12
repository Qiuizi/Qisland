using System.Windows.Controls;
using System.Windows.Threading;

namespace Qisland.App;

public sealed partial class SettingsWindow
{
    private const string AboutGroup = "关于与联系";
    internal const string ContactEmail = "quilian6609@gmail.com";
    internal const string ContactQq = "2122737608";
    private readonly List<DispatcherTimer> _aboutCopyTimers = [];

    private void About(StackPanel p)
    {
        var emailActions = new StackPanel { Orientation = Orientation.Horizontal };
        emailActions.Children.Add(DialogKit.TextButton("发邮件", () => Launcher.OpenUri($"mailto:{ContactEmail}")));
        emailActions.Children.Add(ContactCopyButton(ContactEmail));

        var rows = new StackPanel();
        rows.Children.Add(DialogKit.Row("邮箱", ContactEmail, emailActions));
        rows.Children.Add(DialogKit.Row("QQ", ContactQq, ContactCopyButton(ContactQq)));
        p.Children.Add(Card(rows));
    }

    private Border ContactCopyButton(string text)
    {
        const string copy = "复制";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        TextBlock label = null!;
        var button = DialogKit.TextButton(copy, () =>
        {
            label.Text = SelectionGrabber.SetPrivateText(text) ? "已复制" : "复制失败";
            timer.Stop();
            timer.Start();
        });
        label = (TextBlock)button.Child;
        timer.Tick += (_, _) => { timer.Stop(); label.Text = copy; };
        _aboutCopyTimers.Add(timer);
        return button;
    }

    // 切页、换主题或关窗时，一并停掉旧按钮的反馈计时。
    private void StopAboutCopyFeedback()
    {
        foreach (var timer in _aboutCopyTimers) timer.Stop();
        _aboutCopyTimers.Clear();
    }
}

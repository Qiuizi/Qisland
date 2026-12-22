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
        var feedback = new StackPanel();
        feedback.Children.Add(DialogKit.Row("评价与建议", "在岛上打分或提一句", DialogKit.TextButton("打开", () =>
        {
            if (_app.Island is not { } island) return;
            if (island.OpenRatingCard("manual") is { }) island.OpenFeedbackFromTray();
        })));
        feedback.Children.Add(DialogKit.Row("邮件", ContactEmail, ContactCopyButton(ContactEmail)));
        feedback.Children.Add(DialogKit.Row("QQ", ContactQq, ContactCopyButton(ContactQq)));
        feedback.Children.Add(DialogKit.Row("GitHub", "Issues / Discussions", DialogKit.TextButton("打开", () => Launcher.OpenUri("https://github.com/Qiuizi/Qisland/issues"))));
        var retryNote = new TextBlock
        {
            Text = "反馈匿名提交，不带日志、截图或设备信息。",
            Opacity = 0.7,
            Margin = new System.Windows.Thickness(0, 6, 0, 0),
        };
        feedback.Children.Add(retryNote);
        var pending = Qisland.Core.FeedbackSubmit.PendingPaths(App.DataDir);
        if (pending.Length > 0)
        {
            feedback.Children.Add(DialogKit.Row("待重发", $"{pending.Length} 条未发出的反馈", DialogKit.TextButton("重试", async () =>
            {
                var (sent, left) = await FeedbackSender.RetryPendingAsync(App.DataDir);
                retryNote.Text = sent > 0 ? $"已重发 {sent} 条" + (left > 0 ? $"，剩余 {left} 条" : "") : $"仍有 {left} 条没能发出，稍后再试";
            })));
        }
        p.Children.Add(Card(feedback));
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

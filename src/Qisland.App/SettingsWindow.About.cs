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
        var retryNote = new TextBlock
        {
            Text = "反馈匿名提交，不带日志、截图或设备信息。",
            Opacity = 0.7,
            Margin = new System.Windows.Thickness(0, 6, 0, 0),
            TextWrapping = System.Windows.TextWrapping.Wrap,
        };
        // 与托盘「意见反馈」、主动邀请共用同一张 RatingCard（星级 / 类型 / 标签 / 正文 / 草稿重试都在那张卡里）。
        feedback.Children.Add(DialogKit.Row("意见反馈", "在岛上打分或提一句，匿名提交", DialogKit.TextButton("打开", () =>
        {
            if (_app.Island is not { } island) return;
            if (island.OpenRatingCard("manual") is { } warning) retryNote.Text = warning;
        })));
        feedback.Children.Add(DialogKit.Row("邮件", ContactEmail, ContactCopyButton(ContactEmail)));
        feedback.Children.Add(DialogKit.Row("QQ", ContactQq, ContactCopyButton(ContactQq)));
        feedback.Children.Add(DialogKit.Row("GitHub", "Issues / Discussions", DialogKit.TextButton("打开", () => Launcher.OpenUri("https://github.com/Qiuizi/Qisland/issues"))));
        feedback.Children.Add(retryNote);
        var pendingHost = new StackPanel { Margin = new System.Windows.Thickness(0, 8, 0, 0) };
        feedback.Children.Add(pendingHost);
        void RefreshPending()
        {
            pendingHost.Children.Clear();
            var paths = Qisland.Core.FeedbackSubmit.PendingPaths(App.DataDir);
            if (paths.Length == 0)
            {
                pendingHost.Children.Add(new TextBlock { Text = "没有待重发的反馈草稿。", Opacity = 0.65, Margin = new System.Windows.Thickness(0, 4, 0, 0) });
                return;
            }
            pendingHost.Children.Add(new TextBlock { Text = $"待重发草稿（{paths.Length} 条）", FontWeight = System.Windows.FontWeights.SemiBold, Margin = new System.Windows.Thickness(0, 0, 0, 4) });
            foreach (var path in paths)
            {
                if (!Qisland.Core.FeedbackSubmit.TryLoadPending(path, out var draft, out var loadErr) || draft == null)
                {
                    // 读取异常不删除原件，仅提供显式删除按钮。
                    var delBad = DialogKit.TextButton("删除", () =>
                    {
                        if (Qisland.Core.FeedbackSubmit.TryDeletePending(path, App.DataDir)) { retryNote.Text = "已删除不可读的草稿。"; RefreshPending(); }
                        else retryNote.Text = "删除失败，原件已保留。";
                    });
                    pendingHost.Children.Add(DialogKit.Row("草稿不可读", loadErr == "corrupt" ? "文件损坏，已保留原件" : "读取失败：" + loadErr, delBad));
                    continue;
                }
                var text = $"{draft.Stars?.ToString() ?? "—"} 星 · {draft.Kind} · {(draft.Note ?? "（无正文）")}";
                if (text.Length > 46) text = text[..46] + "…";
                var rowHost = new StackPanel();
                var editBox = new TextBox
                {
                    Text = draft.Note ?? "",
                    MaxLength = Qisland.Core.FeedbackSubmit.MaxNoteChars,
                    AcceptsReturn = true,
                    TextWrapping = System.Windows.TextWrapping.Wrap,
                    MinHeight = 48,
                    Visibility = System.Windows.Visibility.Collapsed,
                    Margin = new System.Windows.Thickness(0, 4, 0, 4),
                };
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var retryBtn = DialogKit.TextButton("重试", async () =>
                {
                    var outcome = await FeedbackSender.RetrySingleAsync(path, App.DataDir);
                    if (outcome.Ok)
                    {
                        (System.Windows.Application.Current as App)?.MarkFeedbackSubmitted();
                        retryNote.Text = "已重发 1 条反馈。";
                    }
                    else if (outcome.Error == "missing")
                    {
                        retryNote.Text = "该草稿已不存在。";
                    }
                    else if (outcome.Error == "unconfigured")
                    {
                        retryNote.Text = "在线反馈服务尚未上线，草稿已保留。";
                    }
                    else if (outcome.Error is "corrupt" or "unreadable")
                    {
                        retryNote.Text = "草稿读取失败，已保留原件。";
                    }
                    else if (outcome.Error == "conflict")
                    {
                        retryNote.Text = outcome.Kept
                            ? "内容与此前的提交冲突，草稿保留，请编辑或删除。"
                            : "内容与此前的提交冲突，草稿已移除，请修改后重新提交。";
                    }
                    else if (outcome.Error is "invalid" or "too_large")
                    {
                        retryNote.Text = outcome.Kept
                            ? $"内容未通过服务端校验（{outcome.Error}），草稿保留，请编辑或删除。"
                            : "内容未通过服务端校验，草稿已移除，请修改后重新提交。";
                    }
                    else
                    {
                        retryNote.Text = outcome.Kept
                            ? $"未发送（{outcome.Error}），草稿已保留。"
                            : $"未发送（{outcome.Error}），草稿状态未变。";
                    }
                    RefreshPending();
                });
                var editBtn = DialogKit.TextButton("编辑", () =>
                {
                    editBox.Visibility = editBox.Visibility == System.Windows.Visibility.Visible ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                    if (editBox.Visibility == System.Windows.Visibility.Visible) editBox.Focus();
                });
                var saveBtn = DialogKit.TextButton("保存修改", () =>
                {
                    try
                    {
                        var updated = Qisland.Core.FeedbackSubmit.EditPending(path, App.DataDir, draft.Kind, draft.Stars, draft.Tags, editBox.Text, draft.AppVersion);
                        if (updated == null) { retryNote.Text = "修改未保存，原草稿保留。"; return; }
                        retryNote.Text = "草稿已更新，需重新提交。";
                        RefreshPending();
                    }
                    catch (Exception ex)
                    {
                        retryNote.Text = "修改保存失败，原草稿保留：" + ex.Message;
                    }
                });
                var delBtn = DialogKit.TextButton("删除", () =>
                {
                    retryNote.Text = Qisland.Core.FeedbackSubmit.TryDeletePending(path, App.DataDir) ? "已删除该草稿。" : "删除失败，草稿已保留。";
                    RefreshPending();
                });
                actions.Children.Add(retryBtn);
                actions.Children.Add(editBtn);
                actions.Children.Add(saveBtn);
                actions.Children.Add(delBtn);
                rowHost.Children.Add(DialogKit.Row("待重发", text, actions));
                rowHost.Children.Add(editBox);
                pendingHost.Children.Add(rowHost);
            }
        }
        RefreshPending();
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

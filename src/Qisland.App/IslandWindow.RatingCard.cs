using Qisland.App.Design;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Qisland.App;

// 灵动岛里的原生「评价与建议」卡片：星级 → 类型 → 标签 → 可选正文 → 匿名提交。
// 视觉沿用右键便签（IslandWindow.Feedback.cs）的布局与主题刷新方式；
// 提交走 FeedbackSender，服务端确认成功才显示「已收到」；失败时内容留在本地草稿，可重试。
public sealed partial class IslandWindow
{
    private Action? _refreshRatingPalette;

    /// <summary>主动邀请状态机；由 App 在启动时注入（snapshot/demo 场景为 null）。</summary>
    internal FeedbackInvites? RatingInvites { get; set; }

    private static readonly (string Key, string Label)[] RatingKinds =
    [
        ("rating", "使用评价"),
        ("suggestion", "功能建议"),
        ("bug", "遇到问题"),
        ("performance", "性能"),
        ("ui", "外观交互"),
        ("plugin", "插件"),
        ("other", "其他"),
    ];

    private static readonly (string Key, string Label)[] RatingTags =
    [
        ("内存占用", "内存占用"), ("CPU 占用", "CPU 占用"), ("动画流畅度", "动画流畅度"),
        ("全屏遮挡", "全屏遮挡"), ("多屏适配", "多屏适配"), ("自动隐藏", "自动隐藏"),
        ("开机自启", "开机自启"), ("剪贴板", "剪贴板"), ("音乐歌词", "音乐歌词"),
        ("AI 功能", "AI 功能"), ("WorkBuddy", "WorkBuddy"), ("插件市场", "插件市场"),
        ("自动更新", "自动更新"), ("功能过于复杂", "功能过于复杂"), ("其他", "其他"),
    ];

    private static readonly string[] StarLabels = ["很不满意", "不太满意", "一般", "比较满意", "非常满意"];

    private static Geometry? _starGeometry;
    private static Geometry StarGeometry => _starGeometry ??= Geometry.Parse(
        "M10 1.5 L12.6 7.1 L18.7 7.9 L14.3 12.1 L15.4 18.1 L10 15.2 L4.6 18.1 L5.7 12.1 L1.3 7.9 L7.4 7.1 Z");

    /// <summary>
    /// 打开评分卡片。source: invite=主动邀请, manual=手动入口。
    /// onDone 在卡片收起后回调（供邀请状态机记录）。
    /// </summary>
    internal string? OpenRatingCard(string source, Action? onDone = null, bool allowSnapshot = false)
    {
        if (_toolsClosed || (SnapshotMode && !allowSnapshot)) return "现在无法打开评价。";
        if (ClickLocked) return "关闭点击穿透后，才能在岛上评价。";
        if (_hidden)
        {
            // 主动打开（托盘「意见反馈」/ 设置「关于与联系」）：场景自动隐藏（含全屏、窗口遮挡）里也临时把岛唤出来，
            // 填卡期间由 UpdateVisibility 保持可见；手动隐藏与程序隐藏名单仍尊重用户的隐藏意图。
            if (source != "manual" || _manualHide || _lastHideReason == Qisland.Core.HideReason.HideList) return "先让岛显示，再评价。";
            _hidden = false;
            _show.Target = 1;
            Kick();
            App.Log("意见反馈：从自动隐藏中临时唤出");
        }
        if (Approvals?.Pending.Count > 0) return "先处理岛上待确认的操作。";

        const int transitMs = 6500;
        var inviteState = source == "invite" ? RatingInvites : null;
        var body = NewExpandedStack();
        KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);

        bool dismissed = false;
        bool submitted = false;
        string? pendingKey = null;
        string? savedPendingPath = null;
        Qisland.Core.FeedbackSubmit.Payload? savedPayload = null;
        CancellationTokenSource? sendCts = null;
        int? stars = null;
        string? kind = null;
        var chosenTags = new HashSet<string>(StringComparer.Ordinal);
        var kindChips = new List<(Border Chip, TextBlock Label, Button Btn, string Key)>();
        var tagChips = new List<(Border Chip, TextBlock Label, Button Btn, string Key)>();
        Action refreshSubmit = () => { };
        Action invalidateDraft = () => { };

        // ───── 标题行 ─────
        var title = Txt(15, FontWeights.SemiBold, Theme.Primary);
        // 托盘 / 设置 / 右键统一走这张卡；手动入口统一叫「意见反馈」，主动邀请保留问句语气。
        title.Text = source == "invite" ? "Qisland 用得怎么样？" : "意见反馈";
        title.Margin = new Thickness(6, 0, 4, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var close = IslandButton(FluentIcons.Create(FluentIcon.Dismiss, 14, Theme.Secondary), () => { if (_toolSheet == body) ReturnFromTools(); });
        close.Width = close.Height = 26;
        close.ToolTip = "关闭 (Esc)";
        AutomationProperties.SetAutomationId(close, "Qisland.Rating.Close");
        AutomationProperties.SetName(close, source == "invite" ? "关闭评价卡片" : "关闭意见反馈卡片");
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        header.Children.Add(close);
        header.Children.Add(title);
        body.Children.Add(header);

        // ───── 星级行 ─────
        var starLabel = Txt(12.5, FontWeights.Normal, Theme.Secondary);
        starLabel.Text = "星级（选填，再点一次可取消）";
        var starRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 0, 0) };
        var starPaths = new Path[5];
        var starDesc = Txt(12, FontWeights.Normal, Theme.Secondary);
        starDesc.Margin = new Thickness(6, 0, 0, 2);
        starDesc.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(starDesc, "Qisland.Rating.StarDesc");

        void PaintStars(int? hoverValue)
        {
            for (int i = 0; i < 5; i++)
            {
                int v = i + 1;
                bool on = (hoverValue ?? stars ?? 0) >= v;
                starPaths[i].Fill = on ? Theme.Blue : Theme.Secondary;
            }
            if (hoverValue is { } hv) starDesc.Text = $"{hv} 星 · {StarLabels[hv - 1]}";
            else if (stars is { } s) starDesc.Text = $"{s} 星 · {StarLabels[s - 1]}";
            else starDesc.Text = "";
            starDesc.Visibility = (hoverValue ?? stars) != null ? Visibility.Visible : Visibility.Collapsed;
        }

        for (int i = 0; i < 5; i++)
        {
            int value = i + 1;
            var path = new Path { Width = 20, Height = 20, Data = StarGeometry, Stretch = Stretch.Uniform };
            starPaths[i] = path;
            var btn = new Button
            {
                Content = path, Width = 34, Height = 30, FocusVisualStyle = null,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 2, 0),
            };
            AutomationProperties.SetAutomationId(btn, $"Qisland.Rating.Star{value}");
            AutomationProperties.SetName(btn, $"{value} 星：{StarLabels[i]}");
            AutomationProperties.SetHelpText(btn, "再点一次可取消评分");
            btn.MouseEnter += (_, _) => PaintStars(value);
            btn.MouseLeave += (_, _) => PaintStars(null);
            starRow.Children.Add(btn);
        }

        var starHost = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        starHost.Children.Add(starLabel);
        starHost.Children.Add(starRow);
        starHost.Children.Add(starDesc);
        body.Children.Add(starHost);
        PaintStars(null);

        var tagRow = new WrapPanel { Margin = new Thickness(4, 0, 0, 0), Visibility = Visibility.Collapsed };

        // ───── 类型选择 ─────
        var kindRow = new WrapPanel { Margin = new Thickness(4, 4, 0, 0) };
        foreach (var (key, label) in RatingKinds)
        {
            var chipLabel = Txt(12, FontWeights.Normal, Theme.Primary);
            chipLabel.Text = label;
            chipLabel.VerticalAlignment = VerticalAlignment.Center;
            var chip = new Border { Padding = new Thickness(10, 0, 10, 0), Height = 26, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 6, 6), Child = chipLabel };
            var btn = IslandButton(chip, () =>
            {
                if (_toolSheet != body || dismissed || submitted) return;
                kind = kind == key ? null : key;
                pendingKey = null;
                invalidateDraft();
                PaintChips();
                refreshSubmit();
                Refit();
            });
            kindChips.Add((chip, chipLabel, btn, key));
            kindRow.Children.Add(btn);
        }
        body.Children.Add(kindRow);

        // ───── 标签行 ─────
        foreach (var (key, label) in RatingTags)
        {
            var chipLabel = Txt(11.5, FontWeights.Normal, Theme.Primary);
            chipLabel.Text = label;
            chipLabel.VerticalAlignment = VerticalAlignment.Center;
            var chip = new Border { Padding = new Thickness(8, 0, 8, 0), Height = 24, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 5, 5), Child = chipLabel };
            var btn = IslandButton(chip, () =>
            {
                if (_toolSheet != body || dismissed || submitted) return;
                if (!chosenTags.Add(key)) chosenTags.Remove(key);
                pendingKey = null;
                invalidateDraft();
                PaintChips();
                refreshSubmit();
                Refit();
            });
            tagChips.Add((chip, chipLabel, btn, key));
            tagRow.Children.Add(btn);
        }
        body.Children.Add(tagRow);

        // ───── 正文 ─────
        var noteHost = new Border
        {
            Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(1),
            Background = Theme.Card, CornerRadius = new CornerRadius(Math.Min(14, Theme.CardRadius)),
            Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Visible, Cursor = Cursors.IBeam,
        };
        var edit = new TextBox
        {
            AcceptsReturn = true, AcceptsTab = false, AllowDrop = false, TextWrapping = TextWrapping.Wrap,
            Height = 54, MinLines = 2, MaxLines = 4, MaxLength = Qisland.Core.FeedbackSubmit.MaxNoteChars,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FontSize = 13, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, UndoLimit = 12,
        };
        AutomationProperties.SetAutomationId(edit, "Qisland.Rating.Note");
        AutomationProperties.SetHelpText(edit, "想多写几句就写在这里，可空。");
        var hint = Txt(13, FontWeights.Normal, Theme.Secondary);
        hint.Text = "想说的细节（可空）";
        hint.Margin = new Thickness(2, 0, 0, 0);
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Top;
        var textHost = new Grid();
        textHost.Children.Add(edit);
        textHost.Children.Add(hint);
        noteHost.Child = textHost;
        body.Children.Add(noteHost);
        edit.TextChanged += (_, _) => hint.Visibility = edit.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        noteHost.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (_toolSheet != body) return;
            _editing = true;
            Native.SetExStyle(_hwnd, Native.WS_EX_NOACTIVATE, false);
            if (!IsActive && !Activate()) { EndEditing(); return; }
            if (!edit.IsKeyboardFocusWithin) Keyboard.Focus(edit);
        };

        // ───── 隐私说明 ─────
        var privacy = Txt(11.5, FontWeights.Normal, Theme.Secondary);
        privacy.Text = "匿名提交，不带日志、截图或设备信息。";
        privacy.TextWrapping = TextWrapping.Wrap;
        privacy.Margin = new Thickness(6, 4, 4, 0);
        body.Children.Add(privacy);

        // ───── 状态行 + 按钮行 ─────
        var status = Txt(11.5, FontWeights.Normal, Theme.Primary);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(2, 5, 2, 0);
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(status, "Qisland.Rating.Status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var submitLabel = Txt(12.5, FontWeights.Medium, Theme.Primary);
        submitLabel.Text = "提交";
        var submitChip = new Border { Padding = new Thickness(14, 0, 14, 0), Child = submitLabel, Height = 32, CornerRadius = new CornerRadius(10) };
        submitLabel.VerticalAlignment = VerticalAlignment.Center;
        // later/never 先声明再赋值：Submit 局部函数会用到，且在 submit 的 lambda 转换点必须已确定赋值。
        Button submit = null!;
        Button later = null!;
        Button? never = null;
        submit = IslandButton(submitChip, () => Submit());
        AutomationProperties.SetAutomationId(submit, "Qisland.Rating.Submit");
        AutomationProperties.SetName(submit, "提交反馈");
        AutomationProperties.SetHelpText(submit, privacy.Text);
        submit.IsEnabled = false;

        bool inviteEntry = source == "invite";
        var laterLabel = Txt(inviteEntry ? 12.5 : 12, FontWeights.Normal, Theme.Secondary);
        laterLabel.Text = inviteEntry ? "稍后再说" : "邮件反馈";
        laterLabel.VerticalAlignment = VerticalAlignment.Center;
        if (inviteEntry)
        {
            var laterChip = new Border { Padding = new Thickness(10, 0, 10, 0), Child = laterLabel, Height = 32, CornerRadius = new CornerRadius(10) };
            later = IslandButton(laterChip, () =>
            {
                if (_toolSheet != body || submitted || dismissed) return;
                inviteState?.MarkSnoozed(); ReturnFromTools(); onDone?.Invoke();
            });
        }
        else
        {
            // 邮件反馈只是在线服务之外的备用渠道：降级为低优先级文字链接，不与「提交」争主按钮位。
            laterLabel.TextDecorations = TextDecorations.Underline;
            later = IslandButton(laterLabel, () =>
            {
                if (_toolSheet != body || submitted || dismissed) return;
                ReturnFromTools();
                _ = Dispatcher.BeginInvoke(new Action(() => OpenFeedbackFromTray()), DispatcherPriority.Background);
            });
            later.HorizontalAlignment = HorizontalAlignment.Left;
            later.VerticalAlignment = VerticalAlignment.Center;
            later.Padding = new Thickness(4, 0, 4, 0);
            later.MinHeight = 26;
            later.ToolTip = "备用渠道：用本机邮件客户端写信给我们";
        }
        AutomationProperties.SetAutomationId(later, "Qisland.Rating.Later");
        AutomationProperties.SetName(later, laterLabel.Text);

        var footer = new Grid { Margin = new Thickness(2, 6, 0, 0), MinHeight = 34 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (source == "invite")
        {
            var neverLabel = Txt(12.5, FontWeights.Normal, Theme.Secondary);
            neverLabel.Text = "不再提醒";
            var neverChip = new Border { Padding = new Thickness(10, 0, 10, 0), Child = neverLabel, Height = 32, CornerRadius = new CornerRadius(10) };
            neverLabel.VerticalAlignment = VerticalAlignment.Center;
            never = IslandButton(neverChip, () =>
            {
                if (_toolSheet != body || submitted || dismissed) return;
                inviteState?.MarkNeverAgain();
                ReturnFromTools(); onDone?.Invoke();
            });
            AutomationProperties.SetAutomationId(never, "Qisland.Rating.Never");
            AutomationProperties.SetName(never, "不再提醒主动邀请");
            neverLabel.FontFamily = Theme.Text;
            neverLabel.Foreground = Theme.Secondary;
            Grid.SetColumn(never, 0);
            footer.Children.Add(never);
        }
        Grid.SetColumn(later, 1); footer.Children.Add(later);
        Grid.SetColumn(submit, 2); footer.Children.Add(submit);
        body.Children.Add(footer);
        body.Children.Add(status);

        void Refit()
        {
            if (_toolSheet != body || dismissed) return;
            // 卡片比默认展开宽度窄：按实际宽度测高，否则换行比测量时多，底部会被裁掉。
            var measured = MeasureExpanded(body);
            try
            {
                body.Measure(new Size(body.Width > 0 ? body.Width : ExpandedW, double.PositiveInfinity));
                measured = Math.Min(MaxIslandH, Math.Ceiling(body.DesiredSize.Height));
            }
            catch { }
            _expanded.Height = _expandedH = measured;
            RetargetExpandedHeight();
        }

        void SetStatus(string text)
        {
            if (dismissed || status.Text == text) return;
            status.Text = text;
            status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Refit();
            if (text.Length != 0)
                UIElementAutomationPeer.FromElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        bool PersistEdit()
        {
            if (savedPendingPath == null) return true;
            if (submitted || FeedbackSender.IsSending) { SetStatus("正在发送，请稍后保存修改。"); return false; }
            try
            {
                var updated = Qisland.Core.FeedbackSubmit.EditPending(savedPendingPath, App.DataDir,
                    kind ?? (stars != null ? "rating" : "suggestion"), stars, chosenTags, edit.Text, Updater.Current, savedPayload);
                if (updated != null)
                {
                    savedPayload = updated;
                    // 编辑换用新幂等键写新文件，必须同步跟随，否则后续保存/重试指向已删除的旧文件。
                    savedPendingPath = Qisland.Core.FeedbackSubmit.PendingPathFor(updated, App.DataDir);
                    pendingKey = updated.IdempotencyKey;
                    SetStatus("修改已保存到本地草稿，尚未发送。");
                    return true;
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            SetStatus("修改尚未保存，原草稿已保留。请检查内容或到设置中管理草稿。");
            return false;
        }
        invalidateDraft = () =>
        {
            if (_toolSheet == body && !dismissed && !submitted && savedPendingPath != null) PersistEdit();
        };

        void SetBusy(bool busy)
        {
            submitted = busy;
            starRow.IsEnabled = !busy;
            kindRow.IsEnabled = !busy;
            tagRow.IsEnabled = !busy;
            later.IsEnabled = !busy;
            if (never != null) never.IsEnabled = !busy;
            edit.IsReadOnly = busy;
            submitLabel.Text = busy ? "提交中…" : "提交";
            if (busy) submit.IsEnabled = false;
            else PaintSubmit();
        }

        void TrackSavedDraft(SendOutcome outcome, Qisland.Core.FeedbackSubmit.Payload sent)
        {
            if (outcome.SavedLocally && outcome.PendingPath != null)
            {
                savedPendingPath = outcome.PendingPath;
                // 以磁盘上实际草稿作为编辑基准（expected 哈希校验），保证编辑后旧文件被替换且只留一份。
                savedPayload = Qisland.Core.FeedbackSubmit.LoadPending(savedPendingPath) ?? sent;
                pendingKey = savedPayload.IdempotencyKey;
            }
            else
            {
                savedPendingPath = null;
                savedPayload = null;
                pendingKey = null;
            }
        }

        async void Submit()
        {
            if (_toolSheet != body || dismissed || submitted) return;
            if (FeedbackSender.IsSending) { SetStatus("有反馈正在发送，请稍候再试。"); return; }
            if (savedPendingPath != null && !PersistEdit()) return;
            pendingKey ??= Guid.NewGuid().ToString("N");
            var payload = Qisland.Core.FeedbackSubmit.Create(
                kind ?? (stars != null ? "rating" : "suggestion"),
                stars, chosenTags, edit.Text, Updater.Current, source, pendingKey);
            if (payload == null) { SetStatus("再选个星级或写一句吧。"); return; }
            SetBusy(true);
            SetStatus("");
            sendCts?.Cancel();
            sendCts?.Dispose();
            var cts = sendCts = new CancellationTokenSource();
            SendOutcome outcome;
            try { outcome = await FeedbackSender.SendDetailedAsync(payload, App.DataDir, cts.Token); }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.IOException or InvalidOperationException or TaskCanceledException)
            {
                var pPath = Qisland.Core.FeedbackSubmit.PendingPathFor(payload, App.DataDir);
                var kept = Qisland.Core.FeedbackSubmit.TryLoadPending(pPath, out var dp, out _) && dp != null
                    && Qisland.Core.FeedbackSubmit.ContentHash(dp) == Qisland.Core.FeedbackSubmit.ContentHash(payload);
                outcome = new SendOutcome(false, cts.IsCancellationRequested ? "cancelled" : "network", kept, kept ? pPath : null);
            }
            if (ReferenceEquals(sendCts, cts)) { sendCts = null; cts.Dispose(); }
            if (dismissed || _toolSheet != body) { submitted = false; return; }
            SetBusy(false);
            if (outcome.Ok)
            {
                pendingKey = null;
                savedPendingPath = null;
                savedPayload = null;
                // 任何入口确认提交成功（主动邀请/手动评分）都停止后续主动邀请。
                RatingInvites?.MarkRated();
                (Application.Current as App)?.MarkFeedbackSubmitted();
                // 服务端确认成功才提示；短暂停留让用户看到确认，再自动收起。
                SetStatus("已收到，谢谢！");
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_toolSheet == body && !dismissed) ReturnFromTools();
                    onDone?.Invoke();
                }), DispatcherPriority.Background);
            }
            else if (outcome.Error == "cancelled")
            {
                TrackSavedDraft(outcome, payload);
                SetStatus(outcome.SavedLocally
                    ? "已取消本次发送，内容已保存到本地草稿。"
                    : "已取消本次发送。");
            }
            else if (outcome.Error == "conflict")
            {
                TrackSavedDraft(outcome, payload);
                SetStatus(outcome.SavedLocally
                    ? "这条内容与此前提交冲突，服务端未入库；本地草稿已保留，请修改内容后再提交。"
                    : "这条内容与此前提交冲突，未保存。请修改内容后再提交。");
            }
            else if (outcome.Error is "invalid" or "too_large")
            {
                TrackSavedDraft(outcome, payload);
                if (outcome.SavedLocally)
                    SetStatus(outcome.Error == "too_large"
                        ? "内容超过长度限制，服务端未入库；本地草稿仍保留在本地，可修改后再试。"
                        : "服务端未接受这条内容（" + outcome.Error + "），服务端未入库；本地草稿仍保留在本地。");
                else
                    SetStatus(outcome.Error == "too_large"
                        ? "内容超过长度限制，未保存。请精简后再提交。"
                        : "服务端未接受这条内容（" + outcome.Error + "），未保存。请修改后再提交。");
            }
            else
            {
                TrackSavedDraft(outcome, payload);
                if (outcome.SavedLocally)
                {
                    SetStatus(outcome.Error switch
                    {
                        "unconfigured" => source == "manual"
                            ? "在线反馈服务尚未上线。内容已保存到本地草稿，也可以点「邮件反馈」。"
                            : "在线反馈服务尚未上线。内容已保存到本地草稿，稍后可在设置中重试。",
                        "offline" or "network" => "现在连不上网。内容已保存到本地草稿，稍后可重试，或到设置中编辑/删除。",
                        "timeout" => "请求超时，服务端是否收到尚未确认。内容已保存到本地草稿，稍后可重试。",
                        "rate_limited" => "发送太频繁，内容已保存到本地草稿，稍后再试。",
                        "unverified" => "未收到服务端确认，内容已保存到本地草稿，稍后可在设置中重试。",
                        _ => "没能提交（" + outcome.Error + "），内容已保存到本地草稿，稍后可重试或在设置中编辑/删除。",
                    });
                }
                else
                {
                    SetStatus(outcome.Error == "save_failed"
                        ? "没能提交，而且本地草稿也保存失败，内容尚未保存。请保留文字并检查磁盘后再试。"
                        : "没能提交（" + outcome.Error + "），未保存。");
                }
            }
        }

        void PaintChips()
        {
            foreach (var (chip, label, btn, key) in kindChips)
            {
                bool on = kind == key;
                chip.Background = on ? Theme.Blue : (btn.IsMouseOver || btn.IsKeyboardFocusWithin ? Theme.Hover : Theme.Card);
                label.Foreground = on ? Brushes.White : Theme.Primary;
            }
            foreach (var (chip, label, btn, key) in tagChips)
            {
                bool on = chosenTags.Contains(key);
                chip.Background = on ? Theme.Blue : (btn.IsMouseOver || btn.IsKeyboardFocusWithin ? Theme.Hover : Theme.Card);
                label.Foreground = on ? Brushes.White : Theme.Primary;
            }
            tagRow.Visibility = kind != null ? Visibility.Visible : Visibility.Collapsed;
        }

        void PaintSubmit()
        {
            // 与服务端空反馈校验一致：至少要有星级、标签或正文之一；只选分类不算内容。
            bool hasContent = stars != null || chosenTags.Count > 0 || edit.Text.Trim().Length > 0;
            submit.IsEnabled = hasContent && !submitted;
            submitChip.Background = !submit.IsEnabled ? Theme.Fill :
                submit.IsPressed ? Theme.Press : submit.IsMouseOver || submit.IsKeyboardFocusWithin ? Theme.Hover : Theme.Card;
            submitLabel.Foreground = submit.IsEnabled ? Theme.Primary : Theme.Secondary;
        }
        refreshSubmit = PaintSubmit;
        PaintSubmit();

        for (int i = 0; i < 5; i++)
        {
            var starBtn = (Button)starRow.Children[i];
            int value = i + 1;
            starBtn.Click += (_, _) =>
            {
                if (_toolSheet != body || dismissed || submitted) return;
                // 同星再点一次取消评分：清空星级与描述（不改分类/标签/正文），状态与草稿跟着联动。
                stars = stars == value ? null : value;
                pendingKey = null;
                invalidateDraft();
                PaintStars(null);
                PaintChips();
                PaintSubmit();
                Refit();
            };
        }

        submit.MouseEnter += (_, _) => PaintSubmit();
        submit.MouseLeave += (_, _) => PaintSubmit();
        submit.IsKeyboardFocusWithinChanged += (_, _) => PaintSubmit();
        edit.TextChanged += (_, _) =>
        {
            if (submitted || dismissed) return;
            pendingKey = null;
            invalidateDraft();
            PaintSubmit();
            Refit();
        };

        body.PreviewKeyDown += (_, e) =>
        {
            if (_toolSheet != body || e.Key != Key.Escape) return;
            e.Handled = true;
            if (_editing && edit.IsKeyboardFocusWithin) { _editing = false; EndEditing(); Keyboard.ClearFocus(); }
            else ReturnFromTools();
        };

        void Palette()
        {
            noteHost.CornerRadius = new CornerRadius(Math.Min(14, Theme.CardRadius));
            noteHost.Background = Theme.Card;
            noteHost.BorderBrush = edit.IsKeyboardFocusWithin ? Theme.Hover : Brushes.Transparent;
            close.Content = FluentIcons.Create(FluentIcon.Dismiss, 14, Theme.Secondary);
            edit.FontFamily = title.FontFamily = hint.FontFamily = privacy.FontFamily = status.FontFamily =
                submitLabel.FontFamily = laterLabel.FontFamily = Theme.Text;
            title.Foreground = edit.Foreground = edit.CaretBrush = status.Foreground =
                submitLabel.Foreground = laterLabel.Foreground = Theme.Primary;
            laterLabel.Foreground = source == "invite" ? Theme.Primary : Theme.Secondary;
            edit.SelectionBrush = Theme.Blue;
            hint.Foreground = privacy.Foreground = starLabel.Foreground = starDesc.Foreground = Theme.Secondary;
            PaintStars(null);
            PaintChips();
            PaintSubmit();
        }

        Palette();
        PresentSheet(ToolKind.Feedback, body, () =>
        {
            dismissed = true;
            sendCts?.Cancel();
            sendCts?.Dispose();
            sendCts = null;
            _refreshRatingPalette = null;
            edit.IsUndoEnabled = false;
            edit.Clear();
            EndEditing();
        }, width: 340, allowSnapshot: allowSnapshot);
        if (_toolSheet != body) return "现在无法打开评价。";
        _refreshFeedbackPalette = null;
        _refreshRatingPalette = () => { Palette(); Refit(); };
        _toolHold = Environment.TickCount64 + transitMs;
        return null;
    }

    // ───── 演示素材辅助（--snapshot 用，正常流程不会调用）─────
    internal TextBox? FindRatingNote() =>
        _toolSheet is StackPanel body
            ? LogicalTreeHelper.GetChildren(body).OfType<DependencyObject>()
                .SelectMany(Descendants).OfType<TextBox>()
                .FirstOrDefault(t => AutomationProperties.GetAutomationId(t) == "Qisland.Rating.Note")
            : null;

    internal void ClickRatingStar(int value)
    {
        if (_toolSheet is not StackPanel body) return;
        var star = Descendants(body).OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == $"Qisland.Rating.Star{value}");
        star?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal void ClickRatingTag(string label)
    {
        if (_toolSheet is not StackPanel body) return;
        var tag = Descendants(body).OfType<TextBlock>()
            .FirstOrDefault(t => t.Text == label)?.Parent as Border;
        var btn = tag?.Parent as Button;
        btn?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal Button? FindRatingButton(string id) =>
        _toolSheet is StackPanel body
            ? Descendants(body).OfType<Button>()
                .FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Qisland.Rating." + id)
            : null;

    internal bool ClickRatingSubmit()
    {
        var b = FindRatingButton("Submit");
        if (b == null || !b.IsEnabled) return false;
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return true;
    }

    internal void ClickRatingLater() => FindRatingButton("Later")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal string RatingStatusText() =>
        _toolSheet is StackPanel body
            ? Descendants(body).OfType<TextBlock>()
                .FirstOrDefault(t => AutomationProperties.GetAutomationId(t) == "Qisland.Rating.Status")?.Text ?? ""
            : "";

    internal bool RatingSheetOpen => _toolSheet != null;

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var sub in Descendants(child)) yield return sub;
        }
    }
}

using Qisland.App.Design;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private Action? _refreshFeedbackPalette;
    private Action? _focusFeedbackNote;

    // Only the island / tray right-click panel calls this. No settings entry,
    // telemetry, publishing, or drafts written by Qisland.
    internal string? OpenFeedbackFromTray(Func<FeedbackDraft, bool>? openDraft = null)
    {
        if (_toolsClosed || SnapshotMode) return "现在无法打开便签。";
        if (ClickLocked) return "关闭点击穿透后，就能在岛上写。";
        if (_hidden) return "先让岛显示，再写这条便签。";
        if (Approvals?.Pending.Count > 0) return "先处理岛上待确认的操作。";
        const int transitMs = 6500;
        if (_toolKind == ToolKind.Feedback)
        {
            _toolHold = Environment.TickCount64 + transitMs;
            _focusFeedbackNote?.Invoke();
            return null;
        }

        var body = NewExpandedStack();
        KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);
        const string question = "岛哪里顺手，哪里不顺手？";
        var title = Txt(15, FontWeights.SemiBold, Theme.Primary);
        title.Text = question;
        title.Margin = new Thickness(6, 0, 4, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var close = IslandButton(FluentIcons.Create(FluentIcon.Dismiss, 14, Theme.Secondary), () => { if (_toolSheet == body) ReturnFromTools(); });
        close.Width = close.Height = 26;
        close.ToolTip = "关闭便签 (Esc)";
        AutomationProperties.SetAutomationId(close, "Qisland.Feedback.Close");
        AutomationProperties.SetName(close, "关闭并清空便签");
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        header.Children.Add(close);
        header.Children.Add(title);
        body.Children.Add(header);

        var edit = new TextBox
        {
            AcceptsReturn = true, AcceptsTab = false, AllowDrop = false, TextWrapping = TextWrapping.Wrap,
            // A detached/animating WPF TextBox can measure as one line
            // before its template loads. Reserve two lines on the first frame.
            Height = 38, MinLines = 2, MaxLines = 2, MaxLength = FeedbackDraft.MaxCharacters,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FontSize = 13, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, UndoLimit = 12,
        };
        AutomationProperties.SetAutomationId(edit, "Qisland.Feedback.Note");
        AutomationProperties.SetLabeledBy(edit, title);
        AutomationProperties.SetHelpText(edit, "例如：分屏时，岛有点挡字。按 Esc 关闭。");
        var hint = Txt(13, FontWeights.Normal, Theme.Secondary);
        hint.Text = "比如：分屏时，岛有点挡字";
        hint.Margin = new Thickness(2, 0, 0, 0);
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Top;
        var textHost = new Grid();
        textHost.Children.Add(edit);
        textHost.Children.Add(hint);
        var field = new Border
        {
            Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(1),
            Child = textHost, Cursor = Cursors.IBeam,
        };
        body.Children.Add(field);

        var note = Txt(11.5, FontWeights.Normal, Theme.Secondary);
        note.Text = "不自动发送。\n发送后作者能看到发件邮箱。";
        note.TextWrapping = TextWrapping.Wrap;
        note.VerticalAlignment = VerticalAlignment.Center;
        var status = Txt(11.5, FontWeights.Normal, Theme.Primary);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(2, 5, 2, 0);
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(status, "Qisland.Feedback.Status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var label = Txt(12.5, FontWeights.Medium, Theme.Primary);
        label.Text = "打开邮件草稿";
        var chip = new Border
        {
            Padding = new Thickness(12, 0, 12, 0), Child = label,
            Height = 32, CornerRadius = new CornerRadius(10),
        };
        label.VerticalAlignment = VerticalAlignment.Center;
        Func<FeedbackDraft, bool> launch = openDraft ?? Launcher.OpenFeedbackDraft;
        bool submitted = false, dismissed = false;
        void Refit()
        {
            if (_toolSheet != body || dismissed) return;
            _expanded.Height = _expandedH = MeasureExpanded(body);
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
        void Compose()
        {
            if (_toolSheet != body || submitted || string.IsNullOrWhiteSpace(edit.Text)) return;
            var draft = FeedbackDraft.Create(edit.Text);
            if (draft == null) { SetStatus("请把这句话缩短一些，或改成普通文字。"); return; }
            submitted = true;
            bool opened;
            // The system association owns the compose window and Send. The
            // exception message could include the URI; do not log it.
            try { opened = launch(draft); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { opened = false; }
            if (_toolSheet != body) return;
            if (opened) ReturnFromTools();
            else
            {
                submitted = false;
                _toolHold = Environment.TickCount64 + transitMs;
                SetStatus("没能打开邮件应用。便签还在，可以重试。");
            }
        }

        var compose = IslandButton(chip, Compose);
        compose.IsEnabled = false;
        AutomationProperties.SetAutomationId(compose, "Qisland.Feedback.OpenDraft");
        AutomationProperties.SetName(compose, label.Text);
        AutomationProperties.SetHelpText(compose, note.Text);
        var footer = new Grid { Margin = new Thickness(2, 7, 0, 0), MinHeight = 34 };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        note.Margin = new Thickness(4, 0, 8, 0);
        footer.Children.Add(note);
        Grid.SetColumn(compose, 1);
        footer.Children.Add(compose);
        body.Children.Add(footer);
        body.Children.Add(status);

        void PaintAction()
        {
            chip.Background = !compose.IsEnabled ? Theme.Fill :
                compose.IsPressed ? Theme.Press : compose.IsMouseOver || compose.IsKeyboardFocusWithin ? Theme.Hover : Theme.Card;
            label.Foreground = compose.IsEnabled ? Theme.Primary : Theme.Secondary;
        }
        compose.MouseEnter += (_, _) => PaintAction();
        compose.MouseLeave += (_, _) => PaintAction();
        compose.IsKeyboardFocusWithinChanged += (_, _) => PaintAction();
        compose.PreviewMouseLeftButtonDown += (_, _) => chip.Background = Theme.Press;
        compose.PreviewMouseLeftButtonUp += (_, _) => PaintAction();
        compose.LostMouseCapture += (_, _) => PaintAction();
        void Palette()
        {
            field.CornerRadius = new CornerRadius(Math.Min(14, Theme.CardRadius));
            field.Background = Theme.Card;
            field.BorderBrush = edit.IsKeyboardFocusWithin ? Theme.Hover : Brushes.Transparent;
            close.Content = FluentIcons.Create(FluentIcon.Dismiss, 14, Theme.Secondary);
            edit.FontFamily = title.FontFamily = hint.FontFamily = note.FontFamily = status.FontFamily = label.FontFamily = Theme.Text;
            title.Foreground = edit.Foreground = edit.CaretBrush = status.Foreground = label.Foreground = Theme.Primary;
            edit.SelectionBrush = Theme.Blue;
            hint.Foreground = note.Foreground = Theme.Secondary;
            PaintAction();
        }
        edit.IsKeyboardFocusWithinChanged += (_, _) => field.BorderBrush = edit.IsKeyboardFocusWithin ? Theme.Hover : Brushes.Transparent;
        edit.TextChanged += (_, _) =>
        {
            hint.Visibility = edit.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            compose.IsEnabled = !string.IsNullOrWhiteSpace(edit.Text);
            PaintAction();
            SetStatus(edit.Text.Length == FeedbackDraft.MaxCharacters ? "已写满，想再补充可以到邮件里写。" : "");
        };
        DataObject.AddPastingHandler(edit, (_, e) =>
        {
            try
            {
                if (e.DataObject.GetData(DataFormats.UnicodeText, true) is not string paste)
                {
                    e.CancelCommand();
                    SetStatus("这里只能贴文字。");
                    return;
                }
                if (paste.Length <= FeedbackDraft.MaxCharacters - (edit.Text.Length - edit.SelectionLength) &&
                    paste.ReplaceLineEndings("\r\n").Length <= FeedbackDraft.MaxCharacters - (edit.Text.Length - edit.SelectionLength))
                    return;
                e.CancelCommand();
                SetStatus("这段太长了，挑一句贴进来吧。");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                e.CancelCommand();
                SetStatus("没能贴上这段文字，可以再试一次。");
            }
        });
        body.PreviewKeyDown += (_, e) =>
        {
            if (_toolSheet != body || e.Key != Key.Escape) return;
            e.Handled = true;
            ReturnFromTools();
        };
        void FocusNote()
        {
            if (_toolSheet != body || _hwnd == IntPtr.Zero || !edit.IsVisible || _hidden || ClickLocked) return;
            _editing = true;
            Native.SetExStyle(_hwnd, Native.WS_EX_NOACTIVATE, false);
            // The user just clicked the right-click menu (or this field).
            // No synthetic keystrokes or foreground changes in idle use.
            if (!IsActive && !Activate()) { EndEditing(); return; }
            if (!edit.IsKeyboardFocusWithin) Keyboard.Focus(edit);
            if (!edit.IsKeyboardFocusWithin) EndEditing();
        }
        // The parent layer starts Hidden during a collapsed-to-expanded
        // transition. Do not request focus until WPF can actually give it.
        void OnEditorVisible(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!edit.IsVisible) return;
            edit.IsVisibleChanged -= OnEditorVisible;
            _focusFeedbackNote?.Invoke();
        }
        field.PreviewMouseLeftButtonDown += (_, _) => FocusNote();

        Palette();
        PresentSheet(ToolKind.Feedback, body, () =>
        {
            dismissed = true;
            edit.IsVisibleChanged -= OnEditorVisible;
            _refreshFeedbackPalette = _focusFeedbackNote = null;
            edit.IsUndoEnabled = false;
            edit.Clear();
            EndEditing();
        }, width: 326);
        if (_toolSheet != body) return "现在无法打开便签。";
        _refreshFeedbackPalette = () => { Palette(); Refit(); };
        _toolHold = Environment.TickCount64 + transitMs;
        _focusFeedbackNote = () => Dispatcher.BeginInvoke(new Action(FocusNote), DispatcherPriority.Input);
        if (edit.IsVisible) _focusFeedbackNote();
        else edit.IsVisibleChanged += OnEditorVisible;
        return null;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Qisland.App.Design;
using Qisland.Core;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private sealed record NoticeList(List<(DateTime Updated, TextBlock Label)> Times, ScrollViewer? Scroll);
    private bool _showAllNotices;
    private double _noticeOffset;

    private static (int Count, string Body) NoticeDetails(LiveActivity activity)
    {
        if (!activity.External && activity.Dispatch is ("wechat" or "qq"))
            return activity.Id == activity.Dispatch + ":flash"
                ? (0, "") : IslandNoticeText.MessengerDetails(activity.Body);
        const string workBuddyHint = " · 点一下打开 WorkBuddy";
        if (activity.Dispatch == "workbuddy" && activity.Body.EndsWith(workBuddyHint, StringComparison.Ordinal))
            return (0, activity.Body[..^workBuddyHint.Length]);
        return (0, activity.Body);
    }

    private static FrameworkElement? NoticeCountBadge(LiveActivity activity)
    {
        var count = NoticeDetails(activity).Count;
        if (IslandNoticeText.MessageCount(count) is not { } label) return null;
        var badge = Chip(count.ToString(System.Globalization.CultureInfo.CurrentCulture), Theme.Blue);
        badge.ToolTip = label;
        AutomationProperties.SetName(badge, label);
        if (badge is Border { Child: TextBlock number }) Align.Numeric(number);
        return badge;
    }

    private static ControlTemplate BuildIslandButtonTemplate()
    {
        var hit = new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        hit.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        hit.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = hit };
    }

    private static readonly ControlTemplate IslandButtonTemplate = BuildIslandButtonTemplate();

    private static Button IslandButton(object content, Action click)
    {
        var button = new Button { Content = content, Template = IslandButtonTemplate, Cursor = Cursors.Hand, Opacity = 0.85 };
        button.MouseEnter += (_, _) => button.Opacity = 1;
        button.MouseLeave += (_, _) => button.Opacity = 0.85;
        button.Click += (_, _) => click();
        return button;
    }

    private static Button NoticeButton(string label, Action click)
    {
        var text = Txt(12, FontWeights.Normal, Theme.Blue);
        text.Text = label;
        Align.Text(text);
        var button = IslandButton(text, click);
        AutomationProperties.SetName(button, label);
        button.Padding = new Thickness(8, 0, 8, 0);
        button.Height = 28;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    private void SetFullNoticeList(bool show)
    {
        _showAllNotices = show;
        _noticeOffset = 0;
        RebuildExpanded();
    }

    private void ResetNoticeList()
    {
        if (!_showAllNotices) return;
        _showAllNotices = false;
        _noticeOffset = 0;
        _pageCache.Remove(Page.Home);
    }

    private void BuildNoticeList(StackPanel stack, IReadOnlyList<LiveActivity> ranked, bool full)
    {
        var rows = new StackPanel();
        var times = new List<(DateTime, TextBlock)>();
        var now = DateTime.Now;
        foreach (var item in ranked.Take(full ? ranked.Count : MaxRows))
        {
            rows.Children.Add(Row(item, out var time));
            UpdateNoticeTime(time, item.Updated, now);
            times.Add((item.Updated, time));
        }
        var list = Glassy(rows);
        if (!full)
        {
            stack.Children.Add(list);
            if (ranked.Count > MaxRows)
                stack.Children.Add(NoticeButton($"还有 {ranked.Count - MaxRows} 条", () => SetFullNoticeList(true)));
            stack.Tag = new NoticeList(times, null);
            return;
        }

        var back = NoticeButton("返回主页", () => SetFullNoticeList(false));
        stack.Children.Add(back);
        var scroll = new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = MaxIslandH - 2 * PageInset - PageDotsHeight - back.Height,
        };
        DialogKit.ApplyScrollBars(scroll.Resources);
        var offset = _noticeOffset;
        scroll.Loaded += (_, _) => scroll.ScrollToVerticalOffset(offset);
        scroll.ScrollChanged += (_, _) =>
        {
            if (ReferenceEquals(_expStack, stack) && _page == Page.Home && _showAllNotices)
                _noticeOffset = scroll.VerticalOffset;
        };
        stack.Children.Add(scroll);
        stack.Tag = new NoticeList(times, scroll);
    }

    private bool ScrollNotices(int delta)
    {
        if (_page != Page.Home || _expStack?.Tag is not NoticeList { Scroll: { IsMouseOver: true } scroll } || scroll.ScrollableHeight <= 0)
            return false;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + delta * 0.8);
        return true;
    }

    private void RefreshNoticeTimes()
    {
        if (_expStack?.Tag is not NoticeList list) return;
        var now = DateTime.Now;
        foreach (var (updated, label) in list.Times) UpdateNoticeTime(label, updated, now);
    }

    private static void UpdateNoticeTime(TextBlock label, DateTime updated, DateTime now)
    {
        var text = IslandNoticeText.RelativeTime(updated, now);
        label.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        if (text != null && label.Text != text) { label.Text = text; Align.Text(label); }
    }

    internal static StackPanel NoticeText(string title, string subtitle)
    {
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        var heading = Txt(14, FontWeights.Bold, Theme.Primary);
        heading.Text = title;
        Align.Text(heading);
        lines.Children.Add(heading);
        if (subtitle.Length > 0)
        {
            var sub = Txt(12.5, FontWeights.Normal, Theme.Secondary);
            sub.Text = subtitle;
            sub.Margin = new Thickness(0, 1, 0, 0);
            Align.Text(sub);
            lines.Children.Add(sub);
        }
        return lines;
    }
}

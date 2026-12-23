using Qisland.App.Design;
using Qisland.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    // A sheet borrows the expanded layer, never a seventh page. No extra
    // startup prebuild, offscreen cache, page ghost, or background sampler.
    private enum ToolKind { None, Prompt, Cue, Mixer, Link, Feedback }
    private double _toolWidth = ExpandedW;
    private ToolKind _toolKind;
    private StackPanel? _toolSheet;
    private Action? _leaveTool;
    private long _toolHold;
    private bool ToolHeld => _toolSheet != null &&
        ((_toolKind == ToolKind.Feedback && _editing) || _toolKind == ToolKind.Cue || _toolSheet.IsMouseCaptureWithin || Environment.TickCount64 < _toolHold);

    private const int ParkId = 0x5153;
    private const string ParkSetting = Features.WindowPark;
    internal bool ParkingReady => _parkRegistered;
    private bool _parkRegistered, _parkingBusy;
    private ParkingLot? _parking;
    private ParkingDesktop? _parkDesktop;
    private bool _toolsClosed;

    internal void RegisterParking()
    {
        if (_parkRegistered) UnregHotKey(_hwnd, ParkId);
        _parkRegistered = !_toolsClosed && _hwnd != 0 && Features.On(ParkSetting) &&
            RegisterHotKey(_hwnd, ParkId, ParkShortcut.Modifiers, ParkShortcut.Key);
    }

    private void CloseTools()
    {
        _toolsClosed = true;
        CancelRelay();
        if (_parkRegistered) UnregHotKey(_hwnd, ParkId);
        _parkRegistered = false;
        _parking?.Close();
        DiscardSheet();
    }

    private static Button ToolButton(string name, string id, Action click, string? glyph = null, double font = 13)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null)
        {
            var icon = Glyph(glyph, 15, Theme.Blue);
            icon.Margin = new Thickness(0, 0, 6, 0);
            content.Children.Add(icon);
        }
        var label = Txt(font, FontWeights.Medium, Theme.Primary);
        label.Text = name;
        label.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(label);
        content.Children.Add(label);
        var b = IslandButton(content, click);
        b.Padding = new Thickness(8, 0, 8, 0);
        b.Height = 32;
        AutomationProperties.SetAutomationId(b, "Qisland.Tools." + id);
        AutomationProperties.SetName(b, name);
        return b;
    }

    // Use the existing activity bubble when a short-lived action is available.
    // It needs no new HWND, shadow, page, layout slots or polling timer.
    private bool HasRelay => _relay != null && Environment.TickCount64 < _relayUntil;
    private bool HasParked => _parking is { Entries.Count: > 0 };
    private bool AccessoryActive => !Side && !OsdActive && !(Approvals?.Pending.Count > 0) && (HasRelay || HasParked);
    private bool BubbleVisible(Mode mode) => mode != Mode.Expanded && !Side &&
        (AccessoryActive || mode == Mode.Compact && _store.HasPill(2));

    private void RefreshAccessory()
    {
        if (_toolsClosed) return;
        RebuildBubble(_store.Pill());
        _bubbleOp.Target = BubbleVisible(_mode) ? 1 : 0;
        _expDirty = true;
        if (ReducedMotion) _bubbleOp.Snap(_bubbleOp.Target);
        if (_hwnd != 0 && _mode == Mode.Expanded && !_animating && _toolSheet == null && !_editing && !_dragging && !_swiping)
            RebuildExpanded();
        if (_hwnd != 0) Kick();
    }

    private bool BuildAccessory()
    {
        _bubble.Tag = null;
        _bubble.ToolTip = null;
        _bubble.Cursor = null;
        if (!AccessoryActive) return false;
        FrameworkElement icon;
        if (HasRelay)
        {
            icon = Glyph("\uED14", 18, Theme.Primary);
            _bubble.ToolTip = "扫码到手机";
        }
        else
        {
            var latest = _parking!.Entries[0];
            icon = _parkDesktop?.IconFor(latest) is { } appIcon
                ? new Image { Source = appIcon, Width = 21, Height = 21 }
                : Glyph("\uE8F9", 16, Theme.Primary);
            _bubble.ToolTip = "恢复 " + latest.Label;
        }
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        _bubble.Child = icon;
        _bubble.Tag = this;
        _bubble.Cursor = Cursors.Hand;
        return true;
    }

    private void ActivateBubble()
    {
        if (_toolsClosed || _hidden || ClickLocked || _mode == Mode.Expanded) return;
        if (AccessoryActive && !(Approvals?.Pending.Count > 0))
        {
            if (HasRelay) RevealRelay();
            else if (HasParked) RestoreWindow(_parking!.Entries[0]);
            return;
        }
        _pinned = true;
        SetMode(Mode.Expanded);
    }

    // Leave the original page indicators untouched when there is no action.
    // Limit each side to four icons; never move the centre of the dots.
    private FrameworkElement WithParkedWindow(StackPanel dots)
    {
        if (!HasParked && !HasRelay) return dots;
        var row = new Grid { Height = PageDotsHeight, Tag = dots.Tag };
        row.Children.Add(dots);
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(left); row.Children.Add(right);
        if (HasRelay)
        {
            var code = ToolButton("", "Relay", RevealRelay, "\uED14");
            code.Width = code.Height = 26;
            code.Padding = new Thickness(0);
            code.ToolTip = "扫码到手机";
            AutomationProperties.SetName(code, "扫码到手机");
            right.Children.Add(code);
        }
        if (_parking == null) return row;
        int i = 0;
        foreach (var target in _parking.Entries)
        {
            int index = ++i;
            var restore = RestoreButton(target, "", index == 1 ? "RestoreLast" : "Restore" + index);
            restore.Width = restore.Height = 26;
            restore.Padding = new Thickness(0);
            restore.ToolTip = $"恢复 {target.Label} · {index}";
            ((FrameworkElement)((StackPanel)restore.Content).Children[0]).Margin = new Thickness(0);
            (index <= 4 ? left : right).Children.Add(restore);
        }
        return row;
    }

    private Button RestoreButton(ParkTarget target, string label, string id)
    {
        var restore = ToolButton(label, id, () => RestoreWindow(target), "\uE8F9", 12);
        if (_parkDesktop?.IconFor(target) is { } icon)
        {
            var panel = (StackPanel)restore.Content;
            panel.Children.RemoveAt(0);
            panel.Children.Insert(0, new Image
            {
                Source = icon, Height = 17, Width = 17, Margin = new Thickness(0, 0, 6, 0)
            });
        }
        restore.ToolTip = "恢复 " + target.Label;
        AutomationProperties.SetName(restore, "恢复 " + target.Label);
        return restore;
    }

    private void DiscardSheet()
    {
        if (_toolSheet == null) return;
        bool restoreDock = _toolKind == ToolKind.Cue && Side;
        _leaveTool?.Invoke();
        _leaveTool = null;
        _toolKind = ToolKind.None;
        _toolWidth = ExpandedW;
        _toolSheet.Children.Clear();
        _expanded.Children.Remove(_toolSheet);
        if (_expStack == _toolSheet) _expStack = null;
        _toolSheet = null;
        _toolHold = 0;
        _expDirty = true;
        if (restoreDock && !_toolsClosed && _hwnd != 0) RepositionForCue();
    }

    // Camera mode temporarily uses the top edge. Do not persist a layout change.
    private void RepositionForCue()
    {
        _lastRgn = null;
        _lastSysRgn = null;
        if (!_layered) Height = WinH;
        PlaceOnScreen();
        Kick();
    }

    private void ReturnFromTools()
    {
        DiscardSheet();
        _outsideSince = DateTime.Now;
        if (_mode == Mode.Expanded)
        {
            BuildExpandedTree();
            _w.Target = ExpandedW;
            RetargetExpandedHeight();
            Kick();
        }
    }

    private void PresentSheet(ToolKind kind, StackPanel body, Action? cleanup = null, double width = ExpandedW, bool allowSnapshot = false)
    {
        if (_toolsClosed || (SnapshotMode && !allowSnapshot)) return;
        DiscardSheet();
        EndEditing();
        _pendingPageFlip = null;
        _swipeStart = null;
        EndGhost();
        _flipping = false;
        _flipClock.Reset();
        _flipAlpha = 1;
        _pageX.Snap(0);
        _pageCache.Clear();
        _pageHosts.Clear();
        _expanded.Children.Clear();
        _toolWidth = _expanded.Width = width;
        if (width != ExpandedW) body.Width = width - 2 * PageInset;
        Place(_expanded, width);
        _toolKind = kind;
        _toolSheet = _expStack = body;
        if (kind == ToolKind.Cue && Side && _hwnd != 0) RepositionForCue();
        _leaveTool = cleanup;
        // Time to move the mouse to a shorter sheet, or reach for a phone.
        _toolHold = Environment.TickCount64 + (kind == ToolKind.Link ? 30000 : kind == ToolKind.Prompt ? 12000 : 3000);
        _expDirty = false;
        _expanded.Children.Add(body);
        ApplyPageOffset();
        _expanded.Height = _expandedH = MeasureExpanded(body);
        if (_mode == Mode.Expanded)
        {
            _w.Target = width;
            RetargetExpandedHeight();
            Kick();
            if (!ReducedMotion) body.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
        }
        else SetMode(Mode.Expanded);
    }

    private static TextBlock ToolNote(string text)
    {
        var note = Txt(12, FontWeights.Normal, Theme.Secondary);
        note.Text = text;
        note.Margin = new Thickness(6, 6, 6, 4);
        note.TextWrapping = TextWrapping.Wrap;
        return note;
    }

    private async void ParkForeground()
    {
        if (!_parkRegistered || _parkingBusy || _toolsClosed || SnapshotMode || ClickLocked || _hidden || _toolSheet != null) return;
        if (Approvals?.Pending.Count > 0 || _editing || _dragging || _swiping) return;
        _parking ??= new ParkingLot(_parkDesktop ??= new ParkingDesktop());
        bool ok;
        _parkingBusy = true;
        try { ok = await _parking.ParkAsync(); }
        finally { _parkingBusy = false; }
        if (_toolsClosed) return;
        if (ok) CancelRelay();
        RefreshAccessory();
        if (!ok && !ClickLocked) ParkNotice("未停靠，请选择普通窗口或释放泊位");
    }

    private async void RestoreWindow(ParkTarget target)
    {
        if (_parking == null || _toolsClosed || SnapshotMode || ClickLocked || _hidden ||
            _toolSheet != null || Approvals?.Pending.Count > 0) return;
        bool ok = await _parking.RestoreAsync(target);
        if (_toolsClosed) return;
        RefreshAccessory();
        if (!ok) { ParkNotice("窗口已变化，请从任务栏恢复"); return; }
        if (_mode != Mode.Expanded || _toolSheet != null || Approvals?.Pending.Count > 0) return;
        _pinned = false;
        _peekUntil = DateTime.MinValue;
        SetMode(DesiredRestMode());
    }

    private void ParkNotice(string text) => _store.Upsert(new IslandActivity("parking:notice", "parking", text, "",
        ActivityKind.Warning, 64, "\uE8F9", DurationSeconds: 3, ResetTtl: true));

    private void ContextTick()
    {
        if (_toolsClosed) return;
        if ((_hidden || ClickLocked || !HasRelay) && _relay != null) CancelRelay();
        if (_toolKind is ToolKind.Link or ToolKind.Prompt && Environment.TickCount64 >= _toolHold)
        {
            _pinned = false;
            SetMode(DesiredRestMode());
        }
        if (!HasParked) return;
        var count = _parking!.Entries.Count;
        _parking.Prune();
        if (count != _parking.Entries.Count) RefreshAccessory();
    }
}

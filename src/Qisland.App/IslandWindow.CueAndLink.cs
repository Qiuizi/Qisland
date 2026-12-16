using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private void ShowCue(string script)
    {
        var body = NewExpandedStack();
        var shift = new TranslateTransform();
        var lines = Txt(19, FontWeights.Medium, Theme.Primary);
        lines.UseLayoutRounding = false;
        lines.TextWrapping = TextWrapping.Wrap;
        lines.TextTrimming = TextTrimming.None;
        lines.TextAlignment = TextAlignment.Center;
        lines.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        lines.LineHeight = CueTrack.Height;
        lines.Text = script.Trim().Replace("\t", "    ");
        lines.Width = ExpandedW - PageInset * 2 - 32;
        lines.Measure(new Size(lines.Width, double.PositiveInfinity));
        lines.RenderTransform = shift;
        var viewport = new Canvas
        {
            ClipToBounds = true, Width = lines.Width, Height = CueTrack.Height * 2,
            Background = Brushes.Transparent, Cursor = Cursors.Hand
        };
        viewport.Children.Add(lines);
        viewport.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(viewport);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(controls);
        var track = new CueTrack((int)Math.Round(lines.DesiredSize.Height / CueTrack.Height));
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        var status = ToolNote("");
        status.Width = 68;
        status.TextAlignment = TextAlignment.Center;
        status.VerticalAlignment = VerticalAlignment.Center;
        Button play = null!;
        play = ToolButton("开始", "Play", () => { track.Toggle(); Sync(); });
        play.Width = 64;
        void Sync()
        {
            timer.Stop();
            string caption = track.Playing ? "暂停" : track.Done ? "重读" : track.Position == 0 ? "开始" : "继续";
            ((TextBlock)((StackPanel)play.Content).Children[0]).Text = caption;
            AutomationProperties.SetName(play, caption);
            status.Text = $"{track.Seconds} 秒/行";
            double origin = shift.Y;
            double destination = -track.Position * CueTrack.Height;
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            shift.Y = destination;
            if (!ReducedMotion && Math.Abs(origin - destination) is > 0 and <= CueTrack.Height * 1.5)
            {
                var move = new DoubleAnimation(origin, destination, TimeSpan.FromMilliseconds(270))
                {
                    EasingFunction = SoftEase, FillBehavior = FillBehavior.Stop
                };
                Timeline.SetDesiredFrameRate(move, PerfGuard.Hz);
                shift.BeginAnimation(TranslateTransform.YProperty, move);
            }
            if (!track.Playing) return;
            timer.Interval = TimeSpan.FromSeconds(track.Seconds);
            timer.Start();
        }
        timer.Tick += (_, _) => { if (_toolSheet != body) { timer.Stop(); return; } track.Turn(1); Sync(); };
        viewport.MouseLeftButtonUp += (_, e) => { track.Toggle(); Sync(); e.Handled = true; };
        body.PreviewMouseWheel += (_, e) =>
        {
            if (track.Playing) track.ChangeSpeed(-Math.Sign(e.Delta));
            else track.Turn(-Math.Sign(e.Delta));
            Sync(); e.Handled = true;
        };
        viewport.ToolTip = "单击播放或暂停，播放时滚轮调速，暂停时滚轮翻行";
        if (track.Last != 0)
        {
            controls.Children.Add(ToolButton("上一行", "Prev", () => { track.Turn(-1); Sync(); }, font:12));
            controls.Children.Add(play);
            controls.Children.Add(ToolButton("下一行", "Next", () => { track.Turn(1); Sync(); }, font:12));
            controls.Children.Add(ToolButton("慢", "Slower", () => { track.ChangeSpeed(1); Sync(); }));
            controls.Children.Add(status);
            controls.Children.Add(ToolButton("快", "Faster", () => { track.ChangeSpeed(-1); Sync(); }));
        }
        else controls.Children.Add(ToolNote("已显示全部讲稿"));
        controls.Children.Add(ToolButton("结束", "EndCue", ReturnFromTools));
        Sync();
        PresentSheet(ToolKind.Cue, body, () =>
        {
            timer.Stop();
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            lines.Text = "";
        });
    }

    private bool CanDropWebLink => !_toolsClosed && !SnapshotMode && !_hidden && !ClickLocked &&
        !_editing && _toolKind != ToolKind.Cue && !(Approvals?.Pending.Count > 0);

    private static bool HasFileDrop(IDataObject data)
    {
        try { return data.GetDataPresent(DataFormats.FileDrop); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    internal static DragDropEffects LinkDropEffect(IDataObject data, DragDropEffects allowed)
    {
        // FileDrop (including a .url file and mixed payloads) stays on the shelf.
        // Never advertise move: a dropped link must not delete the source text.
        try
        {
            if ((allowed & (DragDropEffects.Copy | DragDropEffects.Link)) == 0 ||
                data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.None;
            var effect = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
            if (data.GetDataPresent(DataFormats.UnicodeText, false) || data.GetDataPresent(DataFormats.Text, false))
                return effect;
            foreach (var format in WebPayload.Formats)
                if (data.GetDataPresent(format, false)) return effect;
            return DragDropEffects.None;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return DragDropEffects.None; }
    }

    internal static string? ReadWebDrop(IDataObject data) =>
        ReadHandOff(data) is { Kind: HandOffKind.Url } link ? link.Value : null;

    internal static HandOff ReadHandOff(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop)) return default;
            foreach (var format in WebPayload.Formats)
                if (data.GetDataPresent(format, false))
                    return HandOff.FromText(WebPayload.Read(format, data.GetData(format, false)));
            return HandOff.FromText(data.GetData(DataFormats.UnicodeText, false) as string
                ?? data.GetData(DataFormats.Text, false) as string);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
    }
}

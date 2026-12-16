using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private sealed record LocalCode(ImageSource Bitmap, int Modules, string Caption);
    private LocalCode? _relay;
    private long _relayUntil;
    private CancellationTokenSource? _relayPending;
    private bool _relayOpen;
    private int _relayGeneration;
    private readonly SemaphoreSlim _qrEncoder = new(1, 1);

    private async Task<LocalCode> EncodeAsync(HandOff item, CancellationToken token)
    {
        await _qrEncoder.WaitAsync(token);
        try
        {
            var (png, modules) = await Task.Run(() => LinkCode.Encode(item.Value), token);
            try
            {
                token.ThrowIfCancellationRequested();
                return new LocalCode(QrLoginWindow.FromBytes(png), modules, item.Label);
            }
            finally { Array.Clear(png); }
        }
        finally { _qrEncoder.Release(); }
    }

    // Called only from the existing, privacy-filtered WM_CLIPBOARDUPDATE path.
    // Keep a short-lived local bitmap, not a URL list. No clipboard polling.
    private async void PrepareRelay(string text)
    {
        if (!Features.On(Features.CopyRelay) || !CanDropWebLink || _toolSheet != null) return;
        var item = HandOff.FromCopy(text);
        if (!item.IsCode) return;
        CancelRelay();
        using var pending = new CancellationTokenSource();
        _relayPending = pending;
        try
        {
            var ready = await EncodeAsync(item, pending.Token);
            if (_relayPending != pending || !Features.On(Features.CopyRelay) || !CanDropWebLink || _toolSheet != null) return;
            _relay = ready;
            _relayUntil = Environment.TickCount64 + 20000;
            RefreshAccessory();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* An offer must stay silent. */ }
        finally { if (_relayPending == pending) _relayPending = null; }
    }

    internal void CancelRelay()
    {
        ++_relayGeneration;
        _relayPending?.Cancel();
        _relayPending = null;
        if (_relayOpen && !_toolsClosed && _toolKind == ToolKind.Link) ReturnFromTools();
        if (_relay == null) return;
        _relay = null;
        _relayUntil = 0;
        RefreshAccessory();
    }

    private void RevealRelay()
    {
        if (!HasRelay || !CanDropWebLink || !Features.On(Features.CopyRelay) || _relay is not { } ready) return;
        CancelRelay();
        ShowCode(default, ready);
    }

    private void AcceptHandOff(HandOff item)
    {
        if (!CanDropWebLink || item.Kind == HandOffKind.None) return;
        CancelRelay();
        if (item.IsCode) { ShowCode(item, null); return; }

        // Explicit choice before putting a long passage near the camera.
        var body = NewExpandedStack();
        var row = new Grid { Margin = new Thickness(6, 0, 4, 0) };
        var info = ToolNote(item.Label);
        info.VerticalAlignment = VerticalAlignment.Center;
        info.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(info);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        string script = item.Value;
        actions.Children.Add(ToolButton("提词", "Prompt", () =>
        {
            if (_toolSheet == body && CanDropWebLink) ShowCue(script);
        }, "\uE8A5"));
        actions.Children.Add(ToolButton("取消", "CancelPrompt", ReturnFromTools, font: 12));
        row.Children.Add(actions);
        body.Children.Add(row);
        PresentSheet(ToolKind.Prompt, body, () => script = "", width: 312);
    }

    private void ShowLink(string text) => AcceptHandOff(HandOff.FromText(text));

    private async void ShowCode(HandOff item, LocalCode? ready)
    {
        var body = NewExpandedStack();
        var qr = new Image { Height = 214, Width = 214, SnapsToDevicePixels = true };
        AutomationProperties.SetName(qr, "本机生成的二维码");
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
        var surface = new Border
        {
            Width = 228, Height = 228, Background = Brushes.White,
            CornerRadius = new CornerRadius(14), Child = qr
        };
        body.Children.Add(surface);
        var row = new Grid { Margin = new Thickness(6, 4, 2, 0) };
        var caption = ToolNote(ready?.Caption ?? item.Label);
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.Margin = new Thickness(4, 0, 54, 0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(caption);
        var done = ToolButton("完成", "Done", ReturnFromTools, font: 12);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        row.Children.Add(done);
        body.Children.Add(row);

        using var cancel = new CancellationTokenSource();
        void Clear() { _relayOpen = false; qr.Source = null; caption.Text = ""; }
        PresentSheet(ToolKind.Link, body, () => { cancel.Cancel(); Clear(); }, width: 228 + PageInset * 2);
        if (_toolSheet != body) return;
        _relayOpen = ready != null;
        try
        {
            var code = ready ?? await EncodeAsync(item, cancel.Token);
            if (_toolSheet != body || cancel.IsCancellationRequested) return;
            // Whole physical pixels per module, including the four-module quiet zone.
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double extent = Math.Max(214, Math.Ceiling(2 * code.Modules / scale));
            qr.Height = qr.Width = Math.Max(2, Math.Floor(extent * scale / code.Modules)) * code.Modules / scale;
            surface.Height = surface.Width = extent + 14;
            body.Width = surface.Width;
            _toolWidth = _expanded.Width = surface.Width + PageInset * 2;
            Place(_expanded, _toolWidth);
            qr.Source = code.Bitmap;
            _expanded.Height = _expandedH = MeasureExpanded(body);
            _w.Target = _toolWidth;
            RetargetExpandedHeight();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_toolSheet == body) caption.Text = "请改用较短的内容";
        }
        finally { if (_toolSheet == body) _leaveTool = Clear; }
    }
}

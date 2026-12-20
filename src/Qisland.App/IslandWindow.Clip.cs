using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Qisland.App.Design;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 剪贴板历史：文字、文件和图片（图片最多留 3 张、每张不超过 1600 万像素），最多 30 条，只放在内存里（退出即清空，不落盘）。
/// 图片不再整张解码常驻：列表只留一张小缩略图，原图压成 PNG 字节放在内存里，点回去复制时才解开。
/// 密码管理器复制的内容会带 ExcludeClipboardContentFromMonitorProcessing / CanIncludeInClipboardHistory=0 标记，直接跳过。
/// </summary>
public sealed partial class IslandWindow
{
    /// <summary>Image 是显示用的小缩略图；Full 是原图的 PNG 字节（后台压缩，复制回去时才解码）；Sig 用来判断连着复制的是不是同一张。</summary>
    private sealed record ClipItem(string Text, string[]? Files, DateTime At, System.Windows.Media.Imaging.BitmapSource? Image = null, bool Pinned = false,
        Task<byte[]?>? Full = null, ulong Sig = 0, long EncodeId = 0);
    // 置顶的文字：用户主动钉住才落盘，DPAPI 加密（只有本机本用户能解开）
    private ClipPins? _pins;
    private static string PinFile => Path.Combine(App.DataDir, "clip-pins.dat");
    private ClipPins Pins => _pins ??= ClipPins.Parse(Dpapi.Load(PinFile));

    private void SavePins()
    {
        try
        {
            if (Pins.Count == 0) { if (File.Exists(PinFile)) File.Delete(PinFile); }
            else Dpapi.Save(PinFile, Pins.Serialize());
        }
        catch (Exception ex) { App.Log("保存剪贴板置顶: " + ex.Message); }
    }

    private void TogglePin(ClipItem c)
    {
        if (c.Pinned || Pins.Contains(c.Text)) Pins.Unpin(c.Text);
        else if (!Pins.Pin(c.Text)) return;
        SavePins();
        RebuildExpanded();
    }
    private readonly Dictionary<ClipItem, string> _translated = new();
    private readonly HashSet<ClipItem> _translating = new();
    private readonly List<ClipItem> _clips = new();
    private readonly ClipEncodeQueue _clipEncodeQueue = new(ClipImageBudget.MaxPngCacheBytes);
    private readonly Dictionary<long, (System.Windows.Media.Imaging.BitmapSource Image, TaskCompletionSource<byte[]?> Tcs)> _pendingClipEncodes = new();
    private readonly object _clipEncodeGate = new();
    private long _clipGeneration;
    private long _copyBackSeq;
    private string? _selfCopy;
    internal Action<System.Windows.Media.Imaging.BitmapSource>? SetClipboardImageForTest { get; set; }
    /// <summary>隔离测试用：替换 ReadClipboard 的剪贴板数据源；默认 null 时走真实系统剪贴板。</summary>
    internal Func<System.Windows.DataObject?>? ClipboardDataForTest { get; set; }
    private DateTime _copiedFlash = DateTime.MinValue;
    // 图片很占内存（4K 截图解码后 ≈ 33 MB）：先预检尺寸与字节数再取图，只留缩略图 + 受限 PNG 字节（合计 ≤ 64 MiB）。
    // 最多留 3 张，超过 1600 万像素或无法安全预检的大图跳过历史，保留系统剪贴板原图。
    private const int MaxClipImages = ClipImageBudget.MaxClipImages;
    private const long MaxClipPixels = ClipImageBudget.MaxClipPixels;

    internal (int Encoding, int Pending, long PngBytes) ClipImageTaskStats() =>
        (_clipEncodeQueue.InFlightCount, _clipEncodeQueue.PendingCount, _clipEncodeQueue.TotalPngBytes);

    private void SetupClipboard()
    {
        PerfGuard.ImageTaskStatsProvider = ClipImageTaskStats;
        if (SnapshotMode) return;
        if (!AddClipboardFormatListener(_hwnd)) App.Log("剪贴板监听失败");
        else _clipListenerAdded = true;
    }

    private void RemoveClipListener()
    {
        if (!_clipListenerAdded) return;
        _clipListenerAdded = false;
        try { RemoveClipboardFormatListener(_hwnd); } catch { }
    }
    private bool _clipListenerAdded;

    private void RemoveClipItem(ClipItem item)
    {
        _clips.Remove(item);
        _translated.Remove(item);
        _translating.Remove(item);
        if (item.EncodeId != 0)
        {
            TaskCompletionSource<byte[]?>? pendingTcs = null;
            lock (_clipEncodeGate)
            {
                _clipEncodeQueue.Remove(item.EncodeId);
                if (_pendingClipEncodes.Remove(item.EncodeId, out var pending))
                    pendingTcs = pending.Tcs;
            }
            pendingTcs?.TrySetResult(null);
        }
    }

    private void ClearClips()
    {
        Interlocked.Increment(ref _clipGeneration);
        Interlocked.Increment(ref _copyBackSeq);
        // 让清空前已经排队或仍在 80ms 延时中的剪贴板读取立即失效，清空后的新事件照常使用新代号。
        Interlocked.Increment(ref _clipUpdate);
        _clips.Clear();
        _translated.Clear();
        _translating.Clear();
        List<TaskCompletionSource<byte[]?>> toCancel;
        lock (_clipEncodeGate)
        {
            _clipEncodeQueue.ClearAll();
            toCancel = _pendingClipEncodes.Values.Select(p => p.Tcs).ToList();
            _pendingClipEncodes.Clear();
        }
        foreach (var tcs in toCancel) tcs.TrySetResult(null);
    }

    /// <summary>先读取 DIB/PNG 头部进行尺寸和字节数预检；无法安全预检时返回 false 以跳过历史。</summary>
    internal static ClipImageBudget.PrecheckResult PrecheckClipboardBitmap(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream pngStream)
            {
                if (!pngStream.CanSeek)
                    return new ClipImageBudget.PrecheckResult(false, 0, 0, "png-non-seekable");
                long len = pngStream.Length;
                pngStream.Position = 0;
                var hdr = new byte[24];
                int read = ReadHeaderBytes(pngStream, hdr);
                return ClipImageBudget.PrecheckPng(hdr.AsSpan(0, read), len, MaxClipPixels);
            }
            if (data.GetDataPresent(DataFormats.Dib) && data.GetData(DataFormats.Dib) is Stream dibStream)
            {
                if (!dibStream.CanSeek)
                    return new ClipImageBudget.PrecheckResult(false, 0, 0, "dib-non-seekable");
                long len = dibStream.Length;
                dibStream.Position = 0;
                var hdr = new byte[40];
                int read = ReadHeaderBytes(dibStream, hdr);
                return ClipImageBudget.PrecheckDib(hdr.AsSpan(0, read), len, MaxClipPixels);
            }
        }
        catch { return new ClipImageBudget.PrecheckResult(false, 0, 0, "precheck-error"); }
        return new ClipImageBudget.PrecheckResult(false, 0, 0, "cannot-safely-precheck");
    }

    private static int ReadHeaderBytes(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private int _clipUpdate;

    private void OnClipboardUpdate()
    {
        // 剪贴板刚刚发生变化（用户复制了新内容）：尚未完成的旧图片回写立即过期，不能覆盖新内容。
        InvalidatePendingCopyBack();
        int generation = Interlocked.Increment(ref _clipUpdate);
        Dispatcher.BeginInvoke(async () =>
        {
            if (_toolsClosed || generation != _clipUpdate) return;
            CancelRelay();
            int relayGeneration = _relayGeneration;
            await Task.Delay(80);
            if (!_toolsClosed && generation == _clipUpdate) ReadClipboard(relayGeneration);
        });
    }

    internal static bool CanRecordClipboard(IDataObject data)
    {
        const string key = "CanIncludeInClipboardHistory";
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return false;
        if (!data.GetDataPresent(key)) return true;
        return data.GetData(key) switch
        {
            MemoryStream ms when ms.Length == 4 => BitConverter.ToInt32(ms.ToArray(), 0) == 1,
            byte[] b when b.Length == 4 => BitConverter.ToInt32(b, 0) == 1,
            int i => i == 1,
            bool allow => allow,
            _ => false
        };
    }

    private void ReadClipboard(int relayGeneration)
    {
        if (_windowClosed) return;
        if (DateTime.Now < SelectionGrabber.SuppressClipUntil) return;   // 划词时的临时复制 / 还原，不进历史
        try
        {
            System.Windows.IDataObject? data = ClipboardDataForTest != null ? ClipboardDataForTest() : Clipboard.GetDataObject();
            if (data == null || !CanRecordClipboard(data)) return;
            ClipItem? item = null;
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                item = new ClipItem(string.Join("  ", files.Select(Path.GetFileName)), files, DateTime.Now);
            else if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string t && !string.IsNullOrWhiteSpace(t) && t.Length < 100_000)
                item = new ClipItem(t, null, DateTime.Now);
            else if (data.GetDataPresent(DataFormats.Bitmap))
            {
                var precheck = PrecheckClipboardBitmap(data);
                if (!precheck.Allowed)
                {
                    App.Log($"剪贴板图片跳过历史：{precheck.Reason}");
                    return;
                }
                if (PerfGuard.PauseHeavyTasks)
                {
                    App.Log("剪贴板图片跳过编码：低内存保护中");
                    return;
                }
                if (Clipboard.GetImage() is not { } img) return;
                if (!ClipImageBudget.CheckDimensions(img.PixelWidth, img.PixelHeight, MaxClipPixels).Allowed) return;
                item = CreateBitmapClipItem(img);
            }
            if (item == null) return;
            if (item.Files == null && item.Text == _selfCopy) { _selfCopy = null; return; }
            if (relayGeneration == _relayGeneration && Features.On(Features.CopyRelay) && item.Image == null && item.Files == null &&
                !data.GetDataPresent("CanUploadToCloudClipboard")) PrepareRelay(item.Text);
            if (item.Image == null)
            {
                foreach (var dup in _clips.Where(c => c.Image == null && c.Text == item.Text).ToList())
                    RemoveClipItem(dup);
            }
            // 新的剪贴板内容被记录：此前尚未完成解码的图片回写已过期，不得再覆盖当前剪贴板。
            InvalidatePendingCopyBack();
            _clips.Insert(0, item);
            foreach (var old in _clips.Where(c => c.Image != null).Skip(MaxClipImages).ToList()) RemoveClipItem(old);
            while (_clips.Count > 30) RemoveClipItem(_clips[^1]);
            if (_mode == Mode.Expanded && _page is Page.Clip or Page.Widgets && !_animating && !_widgetEdit) RebuildExpanded(); else _expDirty = true;
        }
        catch { /* 剪贴板被别的程序占着，忽略这一次 */ }
    }

    private static bool ClipImageUsable(ClipItem c)
    {
        var full = c.Full;
        if (full == null) return true;
        if (!full.IsCompleted) return true;
        if (full.Status != TaskStatus.RanToCompletion) return false;
        return full.Result is { Length: > 0 };
    }

    private ClipItem? CreateBitmapClipItem(System.Windows.Media.Imaging.BitmapSource img)
    {
        if (_windowClosed) return null;
        img.Freeze();
        // 同一张图连着复制两次不重复记；用尺寸 + 采样像素粗判（已丢弃/失败的旧条目不算有效去重依据）
        var key = $"图片 {img.PixelWidth}×{img.PixelHeight}";
        var sig = ImageSig(img);
        if (_clips.FirstOrDefault() is { Image: not null, Sig: var lastSig } last && last.Text == key && lastSig == sig && sig != 0 && ClipImageUsable(last)) return null;
        var encodeId = _clipEncodeQueue.AllocateId();
        var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        long? supersededId;
        TaskCompletionSource<byte[]?>? supersededTcs = null;
        bool startNow;
        long gen;
        // 原子联动：入队与登记 _pendingClipEncodes 在同一把锁内完成，消除后台取不到工作项的空档。
        lock (_clipEncodeGate)
        {
            var enq = _clipEncodeQueue.Enqueue(encodeId, PerfGuard.PauseHeavyTasks);
            if (!enq.Accepted) return null;
            supersededId = enq.SupersededId;
            startNow = enq.StartNow;
            gen = Volatile.Read(ref _clipGeneration);
            if (supersededId is { } oldId && _pendingClipEncodes.Remove(oldId, out var oldPending))
                supersededTcs = oldPending.Tcs;
            _pendingClipEncodes[encodeId] = (img, tcs);
        }
        supersededTcs?.TrySetResult(null);
        if (supersededId is { } evictedOldId)
        {
            var oldItem = _clips.FirstOrDefault(c => c.EncodeId == evictedOldId);
            if (oldItem != null) RemoveClipItem(oldItem);
        }
        if (startNow) StartClipEncode(encodeId, img, tcs, gen);
        return new ClipItem(key, null, DateTime.Now, Thumb(img), Full: tcs.Task, Sig: sig, EncodeId: encodeId);
    }

    private void StartClipEncode(long encodeId, System.Windows.Media.Imaging.BitmapSource img,
        TaskCompletionSource<byte[]?> tcs, long gen)
    {
        _ = Task.Run(() =>
        {
            byte[]? png = null;
            try
            {
                if (!_windowClosed && gen == Volatile.Read(ref _clipGeneration) && _clipEncodeQueue.IsLive(encodeId) && !PerfGuard.PauseHeavyTasks)
                    png = EncodePng(img, ClipImageBudget.MaxPngCacheBytes);
            }
            finally
            {
                long byteLen = png?.Length ?? 0;
                ClipEncodeQueue.CompleteResult done;
                long? cancelledPending;
                long[] evictedIds;
                var toCancel = new List<TaskCompletionSource<byte[]?>>();
                var toDiscard = new List<long>();
                (long Id, System.Windows.Media.Imaging.BitmapSource Image, TaskCompletionSource<byte[]?> Tcs, long Gen)? nextToStart = null;
                bool stored;

                lock (_clipEncodeGate)
                {
                    done = _clipEncodeQueue.Complete(encodeId, byteLen, _windowClosed || PerfGuard.PauseHeavyTasks, out cancelledPending, out evictedIds);
                    if (cancelledPending is { } cpId)
                    {
                        toDiscard.Add(cpId);
                        if (_pendingClipEncodes.Remove(cpId, out var cp)) toCancel.Add(cp.Tcs);
                    }
                    if (_pendingClipEncodes.Remove(encodeId, out _)) { }
                    stored = done.Store && gen == Volatile.Read(ref _clipGeneration) && !_windowClosed && png != null;
                    if (!stored)
                    {
                        _clipEncodeQueue.Remove(encodeId);
                        toDiscard.Add(encodeId);
                    }

                    var candidateId = done.NextId;
                    while (candidateId is { } cid)
                    {
                        if (!_windowClosed && _pendingClipEncodes.TryGetValue(cid, out var nextWork))
                        {
                            nextToStart = (cid, nextWork.Image, nextWork.Tcs, Volatile.Read(ref _clipGeneration));
                            break;
                        }
                        candidateId = _clipEncodeQueue.ReleaseInFlight(cid, _windowClosed || PerfGuard.PauseHeavyTasks, out var nextCancelled);
                        if (nextCancelled is { } nc)
                        {
                            toDiscard.Add(nc);
                            if (_pendingClipEncodes.Remove(nc, out var ncWork)) toCancel.Add(ncWork.Tcs);
                        }
                    }
                }

                foreach (var cTcs in toCancel) cTcs.TrySetResult(null);
                if (!_windowClosed && toDiscard.Count > 0)
                    Dispatcher.BeginInvoke(new Action(() => DiscardUnusableClips(toDiscard)));
                if (evictedIds.Length > 0)
                {
                    var evictedSet = new HashSet<long>(evictedIds);
                    Dispatcher.BeginInvoke(() =>
                    {
                        foreach (var victim in _clips.Where(c => evictedSet.Contains(c.EncodeId)).ToList())
                            RemoveClipItem(victim);
                    });
                }

                if (stored)
                    tcs.TrySetResult(png);
                else
                    tcs.TrySetResult(null);

                if (nextToStart is { } next)
                    StartClipEncode(next.Id, next.Image, next.Tcs, next.Gen);
            }
        });
    }

    private void CopyBack(ClipItem c)
    {
        try
        {
            if (c.Image != null) { _ = CopyBackImage(c); return; }
            InvalidatePendingCopyBack();   // 新的复制操作使尚未完成的旧图片回写失效
            if (c.Files != null)
            {
                var sc = new System.Collections.Specialized.StringCollection();
                sc.AddRange(c.Files.Where(File.Exists).ToArray());
                if (sc.Count > 0) Clipboard.SetFileDropList(sc);
            }
            else { _selfCopy = c.Text; Clipboard.SetText(c.Text); }
            if (c.Pinned) { _copiedFlash = DateTime.Now; RebuildExpanded(); return; }
            _clips.Remove(c);
            var moved = c with { At = DateTime.Now };
            if (_translated.Remove(c, out var tr)) _translated[moved] = tr;
            _clips.Insert(0, moved);
            _copiedFlash = DateTime.Now;
            RebuildExpanded();
        }
        catch (Exception ex) { App.Log("写剪贴板失败: " + ex.Message); }
    }

    /// <summary>按编码 ID 移除被低内存丢弃、取消或编码失败的不可用图片条目；绝不删后来复制的新条目。</summary>
    private void DiscardUnusableClips(List<long> encodeIds)
    {
        if (_windowClosed || encodeIds.Count == 0) return;
        var ids = new HashSet<long>(encodeIds);
        var victims = _clips.Where(c => c.EncodeId != 0 && ids.Contains(c.EncodeId)).ToList();
        if (victims.Count == 0) return;
        foreach (var victim in victims) RemoveClipItem(victim);
        if (_mode == Mode.Expanded && _page is Page.Clip or Page.Widgets && !_animating && !_widgetEdit) RebuildExpanded();
        else _expDirty = true;
    }

    private void InvalidatePendingCopyBack() => Interlocked.Increment(ref _copyBackSeq);

    private async Task CopyBackImage(ClipItem c)
    {
        // 超限或编码被跳过时保留系统剪贴板原图，绝不用缩略图替换原图。
        if (c.Full == null) return;
        var gen = Volatile.Read(ref _clipGeneration);
        var copySeq = Interlocked.Increment(ref _copyBackSeq);
        try
        {
            var png = await c.Full;
            // 丢弃过期结果：等待期间若已清空、条目被淘汰、窗口关闭或用户已触发更新的复制，静默返回不解码也不写剪贴板。
            if (_windowClosed || gen != Volatile.Read(ref _clipGeneration) || copySeq != Volatile.Read(ref _copyBackSeq) || !_clips.Contains(c))
                return;
            if (png == null || png.Length == 0) return;
            using var ms = new MemoryStream(png);
            var dec = new System.Windows.Media.Imaging.PngBitmapDecoder(ms, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var img = dec.Frames[0];
            if (SetClipboardImageForTest is { } setter) setter(img);
            else Clipboard.SetImage(img);   // 系统剪贴板接手后，这份解码出来的原图随即可以回收
            _clips.Remove(c);
            _clips.Insert(0, c with { At = DateTime.Now });
            _copiedFlash = DateTime.Now;
            RebuildExpanded();
        }
        catch (Exception ex) { App.Log("写剪贴板失败: " + ex.Message); }
    }

    private static byte[]? EncodePng(System.Windows.Media.Imaging.BitmapSource img, long maxBytes)
    {
        try
        {
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
            using var bs = new BoundedWriteStream(maxBytes);
            enc.Save(bs);
            return bs.ToBoundedArray();
        }
        catch (IOException)
        {
            App.Log($"剪贴板图片编码超过 {maxBytes / 1048576} MiB 上限，已跳过");
            return null;
        }
        catch (Exception ex) { App.Log("剪贴板图片压缩失败: " + ex.GetType().Name); return null; }
    }

    /// <summary>
    /// 列表里的缩略图（48×32 DIP，按 300% 缩放算 144×96 像素，铺满时短边也够）：
    /// 像素拷进一块小数组再建位图，不留对原图的引用。
    /// </summary>
    private static System.Windows.Media.Imaging.BitmapSource? Thumb(System.Windows.Media.Imaging.BitmapSource img)
    {
        try
        {
            var k = Math.Min(1, Math.Max(144.0 / img.PixelWidth, 96.0 / img.PixelHeight));
            System.Windows.Media.Imaging.BitmapSource src = new System.Windows.Media.Imaging.FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            if (k < 1) src = new System.Windows.Media.Imaging.TransformedBitmap(src, new ScaleTransform(k, k));
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            src.CopyPixels(px, stride, 0);
            var t = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            t.Freeze();
            return t;
        }
        catch { return null; }
    }

    private void BuildClip(StackPanel stack)
    {
        var head = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(PageIcon("clip"));
        var tt = Txt(13, FontWeights.SemiBold, Theme.Primary); tt.Text = "剪贴板"; tt.Margin = new Thickness(7, 0, 0, 0);
        title.Children.Add(tt);
        var n = Txt(12, FontWeights.Normal, Theme.Tertiary);
        n.Text = DateTime.Now - _copiedFlash < TimeSpan.FromSeconds(2) ? "  已复制" : _clips.Count + Pins.Count > 0 ? $"  {_clips.Count} 条{(Pins.Count > 0 ? $" · 置顶 {Pins.Count}" : "")}" : "";
        title.Children.Add(n);
        head.Children.Add(title);
        if (_clips.Count > 0)
        {
            var clear = Txt(12, FontWeights.Medium, Theme.Secondary); clear.Text = "清空"; clear.Cursor = Cursors.Hand;
            clear.HorizontalAlignment = HorizontalAlignment.Right; clear.VerticalAlignment = VerticalAlignment.Center;
            clear.MouseLeftButtonUp += (_, e) => { e.Handled = true; ClearClips(); RebuildExpanded(); };
            head.Children.Add(clear);
        }
        stack.Children.Add(head);

        if (_clips.Count == 0 && Pins.Count == 0)
        {
            var empty = Txt(12.5, FontWeights.Normal, Theme.Tertiary);
            empty.Text = "暂无剪贴板记录\n只保存在内存里，退出就清空。钉住的文字加密保存在本机";
            empty.TextAlignment = TextAlignment.Center;
            empty.HorizontalAlignment = HorizontalAlignment.Center; empty.Margin = new Thickness(0, 18, 0, 16);
            stack.Children.Add(empty);
            return;
        }
        var list = new StackPanel();
        var rows = Pins.Items.Select(t => new ClipItem(t, null, DateTime.MinValue, null, true))
            .Concat(_clips.Where(c => c.Image != null || c.Files != null || !Pins.Contains(c.Text)).Take(8));
        foreach (var c in rows)
        {
            list.Children.Add(ClipRow(c));
            if (_translated.TryGetValue(c, out var tr)) list.Children.Add(TranslationRow(tr));
        }
        stack.Children.Add(list);
    }

    private FrameworkElement ClipRow(ClipItem c)
    {
        var g = new Grid { Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand, MinHeight = 34 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (c.Image != null)
        {
            g.ColumnDefinitions[0].Width = new GridLength(58);
            g.MinHeight = 40;
            var thumb = new Border
            {
                Width = 48, Height = 32, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new ImageBrush(c.Image) { Stretch = Stretch.UniformToFill }, BorderBrush = Theme.Fill, BorderThickness = new Thickness(1),
            };
            g.Children.Add(thumb);
        }
        else
        {
            var icon = Glyph(c.Files != null ? "\uE8B7" : LooksLikeUrl(c.Text) ? "\uE71B" : "\uE8C4", 13, Theme.Secondary);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            g.Children.Add(icon);
        }
        var oneLine = string.Join(" ", c.Text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
        var tx = Txt(13, FontWeights.Normal, Theme.Primary);
        tx.Text = oneLine.Length > 140 ? oneLine[..140] : oneLine;
        tx.TextTrimming = TextTrimming.CharacterEllipsis; tx.VerticalAlignment = VerticalAlignment.Center;
        tx.ToolTip = c.Text.Length > 600 ? c.Text[..600] + "…" : c.Text;
        Grid.SetColumn(tx, 1);
        g.Children.Add(tx);
        var ago = Txt(11.5, FontWeights.Normal, Theme.Tertiary);
        ago.Text = c.Pinned ? "" : Ago(c.At); ago.VerticalAlignment = VerticalAlignment.Center; ago.Margin = new Thickness(10, 0, 8, 0);
        Align.Numeric(ago);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(ago);
        if (c.Image == null && c.Files == null && c.Text.Length <= CueTrack.Limit)
        {
            // Don't classify clipboard history during page prebuild.
            var slot = new Border { Width = 26 };
            g.MouseEnter += (_, _) =>
            {
                if (slot.Child == null && HandOff.FromText(c.Text) is { Kind: not HandOffKind.None } item)
                    slot.Child = RoundIcon(item.IsCode ? "\uED14" : "\uE8A5", 22, () => AcceptHandOff(item), Theme.Primary,
                        item.IsCode ? "本机生成二维码" : "两行提词");
                slot.Opacity = 1;
            };
            g.MouseLeave += (_, _) => slot.Opacity = 0;
            right.Children.Add(slot);
        }
        if (c.Image == null && c.Files == null && ClipPins.CanPin(c.Text))
        {
            var pb = RoundIcon(c.Pinned ? "\uE77A" : "\uE718", 22, () => TogglePin(c), c.Pinned ? Theme.Orange : Theme.Secondary, c.Pinned ? "取消置顶" : "置顶（加密保存在本机）");
            pb.Margin = new Thickness(0, 0, 4, 0);
            pb.Opacity = c.Pinned ? 1 : 0;
            if (!c.Pinned) { g.MouseEnter += (_, _) => pb.Opacity = 1; g.MouseLeave += (_, _) => pb.Opacity = 0; }
            right.Children.Add(pb);
        }
        if (c.Image == null && c.Files == null && !LooksLikeUrl(c.Text) && c.Text.Trim().Length is > 0 and <= 2000)
        {
            var busy = _translating.Contains(c);
            var tb = RoundIcon(busy ? "\uE895" : "\uE8C1", 22, () => _ = TranslateClip(c), Theme.Blue, AiCatalog.HasCjk(c.Text) ? "译成英文" : "译成中文");
            tb.Margin = new Thickness(0, 0, 4, 0);
            tb.Opacity = _translated.ContainsKey(c) || busy ? 1 : 0;
            g.MouseEnter += (_, _) => tb.Opacity = 1;
            g.MouseLeave += (_, _) => { if (!_translated.ContainsKey(c) && !_translating.Contains(c)) tb.Opacity = 0; };
            right.Children.Add(tb);
        }
        else right.Children.Add(new Border { Width = 26 });   // 占住「译」的位置，时间一列对齐
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        AddHover(g);
        g.MouseLeftButtonUp += (_, e) => { e.Handled = true; CopyBack(c); };
        g.MouseRightButtonUp += (_, e) => { e.Handled = true; if (c.Pinned) { TogglePin(c); return; } RemoveClipItem(c); RebuildExpanded(); };
        return g;
    }

    private async Task TranslateClip(ClipItem c)
    {
        if (_translating.Contains(c)) return;
        if (_translated.Remove(c)) { RebuildExpanded(); return; }   // 再点一次收起
        var gen = Volatile.Read(ref _clipGeneration);
        _translating.Add(c);
        RebuildExpanded();
        string result;
        try { result = await AiClient.Translate(Ai, c.Text, CancellationToken.None); }
        catch (AiException ex) { result = "⚠ 翻译失败：" + ex.Message; }
        catch (Exception ex) { result = "⚠ 翻译失败：" + ex.GetType().Name; }
        finally { _translating.Remove(c); }
        // 丢弃迟到的异步结果：历史已被清空或该项已被淘汰时不再写回 _translated。
        if (gen != Volatile.Read(ref _clipGeneration) || (!c.Pinned && !_clips.Contains(c))) return;
        _translated[c] = result;
        if (_mode == Mode.Expanded && _page == Page.Clip && !_animating) RebuildExpanded(); else _expDirty = true;
    }

    private FrameworkElement TranslationRow(string text)
    {
        var b = new Border
        {
            Background = Theme.Fill, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 7), Margin = new Thickness(30, 0, 8, 4), Cursor = Cursors.Hand,
            ToolTip = "点一下复制译文",
        };
        var t = Txt(12.5, FontWeights.Normal, Theme.Primary);
        t.Text = text; t.TextWrapping = TextWrapping.Wrap; t.MaxHeight = 56; t.TextTrimming = TextTrimming.CharacterEllipsis;
        b.Child = t;
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (text.StartsWith("⚠")) return;
            try { InvalidatePendingCopyBack(); _selfCopy = text; Clipboard.SetText(text); _copiedFlash = DateTime.Now; RebuildExpanded(); } catch { }
        };
        return b;
    }

    /// <summary>同一张图的粗判：取中间一行的前 64 个像素算个指纹（和以前 SameImage 比的是同一段像素）。</summary>
    private static ulong ImageSig(System.Windows.Media.Imaging.BitmapSource a)
    {
        try
        {
            int w = Math.Min(64, a.PixelWidth), stride = w * 4;
            var pa = new byte[stride];
            new System.Windows.Media.Imaging.FormatConvertedBitmap(a, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(0, a.PixelHeight / 2, w, 1), pa, stride, 0);
            var h = 14695981039346656037UL;
            foreach (var x in pa) { h ^= x; h *= 1099511628211UL; }
            return h == 0 ? 1 : h;
        }
        catch { return 0; }
    }

    private static bool LooksLikeUrl(string s) => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalSeconds < 60 ? "刚刚" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} 分钟前" : d.TotalHours < 24 ? $"{(int)d.TotalHours} 小时前" : t.ToString("M/d");
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr h);
}

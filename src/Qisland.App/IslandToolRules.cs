using System.Globalization;
using System.IO;
using System.Text;
using QRCoder;

namespace Qisland.App;

internal static class LinkCode
{
    // Never resolve the host or reserialize the URL. A signed query or fragment
    // can be byte-sensitive. Reject ambiguous pasted text instead of guessing.
    internal static bool TryRead(string? text, out string value, out string host)
    {
        value = host = "";
        if (text is null || text.Length > 2304) return false;
        var raw = text.Trim(' ', '\t', '\r', '\n');
        if (!(raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
              raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            Encoding.UTF8.GetByteCount(raw) > 2048 ||
            raw.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\' ||
                         char.GetUnicodeCategory(c) == UnicodeCategory.Format)) return false;
        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsSurrogate(raw[i]))
            {
                if (!char.IsSurrogatePair(raw, i)) return false;
                i++;
                continue;
            }
            if (raw[i] == '%' && (i + 2 >= raw.Length || !Uri.IsHexDigit(raw[i+1]) || !Uri.IsHexDigit(raw[i+2]))) return false;
        }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
            uri.UserInfo.Length > 0 || uri.HostNameType == UriHostNameType.Unknown ||
            raw.AsSpan(raw.IndexOf("://", StringComparison.Ordinal) + 3).SplitAuthorityContainsAt()) return false;
        try { host = uri.IdnHost; }
        catch (UriFormatException) { return false; }
        value = raw;
        return true;
    }

    private static bool SplitAuthorityContainsAt(this ReadOnlySpan<char> tail)
    {
        int end = tail.IndexOfAny('/', '?', '#');
        return (end >= 0 ? tail[..end] : tail).Contains('@');
    }

    internal static (byte[] Png, int Modules) Encode(string value)
    {
        var payload = HandOff.FromText(value);
        if (!payload.IsCode) throw new ArgumentException("Not a supported QR payload");
        var raw = payload.Value;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(raw, QRCodeGenerator.ECCLevel.M,
            forceUtf8: true, utf8BOM: false, eciMode: QRCodeGenerator.EciMode.Utf8);
        using var png = new PngByteQRCode(data);
        return (png.GetGraphic(4, [0, 0, 0], [255, 255, 255], drawQuietZones: true), data.ModuleMatrix.Count);
    }
}


internal enum HandOffKind { None, Url, Text, Script }
internal readonly record struct HandOff(HandOffKind Kind, string Value, string Label)
{
    internal bool IsCode => Kind is HandOffKind.Url or HandOffKind.Text;

    // Manual drops and explicit actions only. Never turn a local path, a
    // malformed URL or a second browser target into a different QR payload.
    internal static HandOff FromText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > CueTrack.Limit) return default;
        var value = raw.Trim();
        if (LinkCode.TryRead(value, out var url, out var host)) return new(HandOffKind.Url, url, host);
        if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith('/') ||
            value.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return default;
        bool contact = value.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase)
            && value.EndsWith("END:VCARD", StringComparison.OrdinalIgnoreCase);
        bool eventCard = value.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)
            && value.EndsWith("END:VCALENDAR", StringComparison.OrdinalIgnoreCase);
        int colon = value.IndexOf(':');
        if (!contact && !eventCard && colon > 0 && Uri.CheckSchemeName(value[..colon])) return default;
        int lines = 1;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\n' || c == '\r' && (i + 1 == value.Length || value[i + 1] != '\n')) lines++;
            if (char.IsControl(c) && c is not ('\n' or '\t' or '\r')) return default;
            if (char.IsSurrogate(c))
            {
                if (!char.IsSurrogatePair(value, i)) return default;
                i++;
            }
        }
        int bytes = Encoding.UTF8.GetByteCount(value);
        if (contact || eventCard)
            return bytes > 1200 ? default : new(HandOffKind.Text, value, contact ? "联系人" : "日程");
        if (lines >= 3 || bytes > 480 || value.Length > 160)
            return new(HandOffKind.Script, value, $"讲稿 · {value.Length} 字符");
        return new(HandOffKind.Text, value, "文字");
    }

    private static readonly string[] Restricted =
    [
        "login", "signin", "sign-in", "authorize", "auth", "verify", "token", "password",
        "reset", "invite", "payment", "checkout", "callback", "session", "ticket",
        "secret", "apikey", "api-key", "private", "sso", "captcha", "oauth", "otp", "magic-link"
    ];

    // Off by default. Only consider ordinary public-looking URLs. No queries,
    // fragments, opaque encoded paths, credentials, local addresses or tokens.
    // No network lookup, no new history and no full QR displayed automatically.
    internal static HandOff FromCopy(string? raw)
    {
        if (raw is not { Length: > 0 and <= 512 } || !LinkCode.TryRead(raw, out string value, out string host) ||
            value.AsSpan().IndexOfAny('?', '#', '%') >= 0 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback || !uri.IsDefaultPort || !host.Contains('.') ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)) return default;
        foreach (string marker in Restricted)
            if (value.Contains(marker, StringComparison.OrdinalIgnoreCase)) return default;
        foreach (var part in value.Split('/').Skip(3))
        {
            if (part.Length > 32 || part.Any(c => c is '=' or '&' or ';' or '@')) return default;
            int run = 0, digits = 0;
            foreach (var c in part)
            {
                run = char.IsAsciiLetterOrDigit(c) ? run + 1 : 0;
                digits = char.IsAsciiDigit(c) ? digits + 1 : 0;
                if (run >= 16 || digits >= 6) return default;
            }
        }
        return new(HandOffKind.Url, value, host);
    }

    internal static string? DocumentKind(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".txt" or ".md" or ".rtf" or ".doc" or ".docx" or ".odt" or ".wps" => "文稿",
            ".pdf" => "PDF",
            ".ppt" or ".pptx" or ".dps" or ".odp" => "演示文稿",
            ".xlsx" or ".xls" or ".csv" or ".et" => "表格",
            _ => null
        };
}

// OLE formats vary across Chromium, Firefox and a text selection. Decode only
// data deliberately dropped by the user. No navigating, resolving or file I/O.
internal static class WebPayload
{
    internal const string Wide = "UniformResourceLocatorW", Narrow = "UniformResourceLocator",
        UriList = "text/uri-list", Mozilla = "text/x-moz-url";
    internal static readonly string[] Formats = [Wide, UriList, Mozilla, Narrow];
    private const int Limit = 8192;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);

    internal static string? Read(string format, object? raw)
    {
        string value;
        try
        {
            if (raw is string text && text.Length <= Limit) value = text;
            else
            {
                var bytes = raw switch
                {
                    MemoryStream stream when stream.Length is > 0 and <= Limit => stream.ToArray(),
                    byte[] b when b.Length is > 0 and <= Limit => b,
                    _ => null
                };
                if (bytes == null) return null;
                value = (format is Wide or Mozilla ? Utf16 : Utf8).GetString(bytes);
            }
        }
        catch (Exception e) when (e is DecoderFallbackException or IOException or ObjectDisposedException) { return null; }
        value = value.TrimStart('\uFEFF').TrimEnd('\0');
        if (value.Contains('\0')) return null;
        if (format == UriList)
        {
            var links = value.Split(['\n','\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(line => !line.StartsWith('#')).Take(2).ToArray();
            if (links.Length != 1) return null;
            value = links[0];
        }
        else if (format == Mozilla)
        {
            var fields = value.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            if (fields.Length > 2) return null;
            value = fields[0];
        }
        return LinkCode.TryRead(value, out var link, out _) ? link : null;
    }
}

internal sealed class CueTrack
{
    internal const int Limit = 12000;
    internal const int Height = 30;
    internal int Last { get; }
    internal int Position { get; private set; }
    internal int Seconds { get; private set; } = 4;
    internal bool Playing { get; private set; }
    internal bool Done => Position == Last;

    internal CueTrack(int lines) => Last = Math.Max(0, lines - 2);
    internal void ChangeSpeed(int step) => Seconds = Math.Clamp(Seconds + step, 1, 10);
    internal void Turn(int step)
    {
        Position = Math.Clamp(Position + step, 0, Last);
        if (Done) Playing = false;
    }
    internal void Toggle()
    {
        if (Last == 0) return;
        if (Done) Position = 0;
        Playing = !Playing;
    }
}

internal static class ParkShortcut
{
    internal const uint Modifiers = 0x4007; // NOREPEAT + Ctrl + Alt + Shift
    internal const uint Key = 0x50; // P
    internal static bool Matches(nint detail) =>
        (unchecked((uint)detail) & ~0x4000u) == (Key << 16 | (Modifiers & 0xF));
}

internal readonly record struct ParkTarget(nint Handle, uint Pid, uint Thread, nint Token, string Label, bool Maximized);
internal interface IParkingDesktop
{
    ParkTarget? Foreground();
    bool Minimize(ParkTarget target);
    bool SameWindow(ParkTarget target);
    bool Minimized(ParkTarget target);
    bool Restore(ParkTarget target);
    void Forget(ParkTarget target);
}

// Windows owns window placement. Only a normal minimize is requested. Even
// if Qisland is killed, a parked window can still be reached from the taskbar.
internal sealed class ParkingLot(IParkingDesktop desktop)
{
    internal const int Capacity = 8;
    private readonly List<ParkTarget> _entries = [];
    private readonly HashSet<nint> _pending = [];
    internal IReadOnlyList<ParkTarget> Entries => _entries;
    internal void Prune()
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var item = _entries[i];
            if (!_pending.Contains(item.Handle) && (!desktop.SameWindow(item) || !desktop.Minimized(item))) Remove(item);
        }
    }

    private void Remove(ParkTarget item)
    {
        if (_entries.Remove(item)) desktop.Forget(item);
    }

    internal async Task<bool> ParkAsync()
    {
        Prune();
        if (_entries.Count >= Capacity || desktop.Foreground() is not { } target ||
            _entries.Any(e => e.Handle == target.Handle) || !desktop.Minimize(target)) return false;
        _entries.Insert(0, target);
        _pending.Add(target.Handle);
        try
        {
            if (await WaitAsync(target, true)) return true;
            Remove(target);
            return false;
        }
        finally { _pending.Remove(target.Handle); }
    }

    internal async Task<bool> RestoreAsync(ParkTarget target)
    {
        if (!_entries.Contains(target) || !_pending.Add(target.Handle)) return false;
        try
        {
            if (!desktop.SameWindow(target) || !desktop.Minimized(target)) { Remove(target); return false; }
            if (!desktop.Restore(target) || !await WaitAsync(target, false)) return false;
            Remove(target);
            return true;
        }
        finally { _pending.Remove(target.Handle); }
    }

    private async Task<bool> WaitAsync(ParkTarget target, bool minimized)
    {
        for (int i = 0; i <= 8; i++)
        {
            if (!_entries.Contains(target) || !desktop.SameWindow(target)) return false;
            if (desktop.Minimized(target) == minimized) return true;
            if (i < 8) await Task.Delay(50);
        }
        return false;
    }

    internal void Close()
    {
        foreach (var entry in _entries.ToArray()) Remove(entry);
    }
}

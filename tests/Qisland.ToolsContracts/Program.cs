using Qisland.App;

int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    checks++;
}

string? dump = args is ["--new-fixture-dir", var dir] ? dir : null;
if (dump != null)
{
    if (Directory.Exists(dump) || !Path.IsPathFullyQualified(dump)) throw new ArgumentException("Choose a new absolute path.");
    Directory.CreateDirectory(dump);
}
int n = 0;
foreach (string link in new[] { "https://example.com", "HTTP://localhost:8000/a?x=3&y=%26#keep",
    "https://例子.测试/演讲?题目=灵动岛🌐", "https://[::1]:8234/a-b", "https://example.org/" + new string('a', 2028) })
{
    Check(LinkCode.TryRead("  "+ link +"\r\n", out string url, out string host) && link == url && host.Length > 0, "preserve link");
    var (bytes, modules) = LinkCode.Encode(url);
    Check(bytes[0] == 137 && modules >= 29 && modules <= 185, "invalid QR");
    if (dump != null)
    {
        File.WriteAllBytes(Path.Combine(dump, $"{n}.png"), bytes);
        File.WriteAllText(Path.Combine(dump, $"{n}.txt"), link);
    }
    n++;
}
foreach (string? link in new string?[] { null, " ", "file:///C:/test", @"D:\test", "mailto:x@example.net", "data:text/plain,Hello",
    "ftp://example.com", "javascript:alert(1)", "x://example", "//example.net", "https://", "https:///example.org",
    "https://exa mple.org", "https://a.cn/#\u202etxt", "https://a.org/%xy", "https://a.org/%", "https://a.org/\tmsg",
    "https://user:pass@example.com", "https://@example.com", @"https://host\a", "https://a.org/\uD800", "https://a.org/\uDC00",
    "https://example.org/" + new string('a', 2029), "http://a.org/" + new string('字', 680), "hello\nhttps://a.cn/",
    "https://a.org\nhttps://b.org", "https://example.org/\0js" })
    Check(!LinkCode.TryRead(link, out _, out _), "accepted an invalid link");

const string typed = "https://example.org/演示?t=2#part";
var wide = System.Text.Encoding.Unicode.GetBytes(typed + "\0");
Check(WebPayload.Read(WebPayload.Wide, wide) == typed, "wide browser URL");
using (var stream = new MemoryStream(wide))
{
    stream.Position = 4;
    Check(WebPayload.Read(WebPayload.Wide, stream) == typed && stream.Position == 4, "OLE stream position");
}
Check(WebPayload.Read(WebPayload.Mozilla, typed + "\r\n网页标题") == typed, "Firefox link");
Check(WebPayload.Read(WebPayload.Narrow, System.Text.Encoding.UTF8.GetBytes(typed+"\0")) == typed, "URL bytes");
Check(WebPayload.Read(WebPayload.UriList, "# Comment\r\n" + typed + "\r\n") == typed, "uri-list");
Check(WebPayload.Read(WebPayload.UriList, typed + "\r\nhttp://second.invalid") == null, "multiple targets");
Check(WebPayload.Read(WebPayload.Wide, new byte[8193]) == null, "oversized URL");
Check(WebPayload.Read(WebPayload.Wide, wide[..^1]) == null, "truncated UTF16");
Check(WebPayload.Read(WebPayload.Narrow, new byte[]{0xff,0xff}) == null, "invalid UTF8");
Check(WebPayload.Read(WebPayload.Mozilla, typed+"\nTitle\n"+typed) == null, "multiple Firefox URLs");
Check(WebPayload.Read(WebPayload.Narrow, typed+"\0http://different.invalid") == null, "embedded NUL");

foreach (int count in new[] { 0,1,2,3,30,1000,12000 })
{
    var c = new CueTrack(count);
    c.Toggle();
    Check(c.Playing == (count > 2), "one-screen cue playback");
    for (int i=1; i<=count+1; i++)
    {
        c.Turn(1);
        Check(c.Position == Math.Min(i, Math.Max(0, count-2)) && (c.Playing == !c.Done), "cue at end");
    }
    c.Toggle();
    Check(c.Position == 0, "replay");
    c.Turn(-1);
    Check(c.Position == 0, "negative offset");
    c.ChangeSpeed(100);
    Check(c.Seconds == 10, "speed slow");
    c.ChangeSpeed(-100);
    Check(c.Seconds == 1, "speed fast");
}

foreach (var plain in new[] { "复习要点 😊", "First line\nSecond line", "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Alex\r\nEND:VCARD",
    "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nSUMMARY:Math\r\nEND:VEVENT\r\nEND:VCALENDAR" })
{
    var handoff = HandOff.FromText(plain);
    Check(handoff.Kind == HandOffKind.Text && handoff.Value == plain, "text QR lost content");
    var (png, m) = LinkCode.Encode(plain);
    Check(png[0] == 137 && m is >= 29 and <= 185, "text QR invalid");
    if (dump != null)
    {
        File.WriteAllBytes(Path.Combine(dump, $"{n}.png"), png);
        File.WriteAllText(Path.Combine(dump, $"{n}.txt"), plain);
    }
    n++;
}
Check(HandOff.FromText("one\r\ntwo\r\nthree").Kind == HandOffKind.Script, "two-line offer");
Check(HandOff.FromText(new string('字',161)).Kind == HandOffKind.Script, "long paragraph");
Check(HandOff.FromText(new string('字',CueTrack.Limit + 1)).Kind == HandOffKind.None, "excessive cue");
Check(HandOff.FromText("https://example.org/abc?x=1#y").Kind == HandOffKind.Url, "explicit URL preserved");
foreach (var v in new[] { @"D:\work\a.pdf", @"\\server\share", "file:///C:/report", "javascript:alert(1)", "https://one.invalid\nhttps://two.invalid",
    "https://user:pass@example.org", "https://example.org/%zz", "text\0cut", "https://example.org/" + new string('a',2029) })
    Check(HandOff.FromText(v).Kind == HandOffKind.None, "unsafe explicit drop");
foreach (var v in new[] { "short note", "http://localhost/", "http://192.168.1.2/", "http://router.local/guide", "https://example.org/path?a=1",
    "https://user:pass@example.com", "https://example.org/#token", "https://example.org/secure%3Ftoken",
    "https://example.org/reset/abc", "https://example.org/123456", "https://example.org/fqSx7IVUii0VQqz4", "https://auth.example.org" })
    Check(HandOff.FromCopy(v).Kind == HandOffKind.None, "unsafe automatic copy");
Check(HandOff.FromCopy("https://example.org/guide").Kind == HandOffKind.Url, "ordinary copied URL");
Check(HandOff.DocumentKind(@"D:\class\TEXT.DOCX") == "文稿" && HandOff.DocumentKind("deck.pptx") == "演示文稿"
    && HandOff.DocumentKind("paper.PDF") == "PDF" && HandOff.DocumentKind("file.exe") == null, "document classification");

Check(ParkShortcut.Matches(0x00500007) && ParkShortcut.Matches(0x00504007), "park modifier chord");
Check(!ParkShortcut.Matches(0x00500006) && !ParkShortcut.Matches(0x0050000f) && !ParkShortcut.Matches(0x00510007)
    && !ParkShortcut.Matches(0) && (ParkShortcut.Modifiers & 0x4000) != 0, "held or wrong modifiers must not re-trigger");
var source = new Audio();
var mixer = new SessionMixer(source);
var a = new MixerRow(new(11,"Music-1"),"Music",77,false);
var b = new MixerRow(new(22,"Class-1"),"Class",95,false);
source.Rows = [a,b,a with { Key = new(0,"System") }, b with { Key = new(22,"") }];
Check(mixer.Read().SequenceEqual([b,a]) && source.Changes.Count == 0, "enumeration must not write");
Check(!mixer.Change(a,101) && !mixer.Change(a,-1), "invalid value");
Check(mixer.Change(a,42) && source.Changes.SequenceEqual([(a.Key,.42f)]), "wrong session");
source.Rows = [b, a with { Key = new(11,"Music-2") }, a with {Key=new(99,"Music-1")}];
Check(!mixer.Change(a,91), "reallocated PID or session");
source.Rows = [b, a with {Key=new(11, "Music-1", "new-output")}];
Check(!mixer.Change(a,91), "output changed");
source.Rows = [b, a with { Muted = true }];
Check(!mixer.Change(a,44), "stale mute state");
source.Rows = [b, a with { Percent = 40 }];
Check(!mixer.Change(a,44) && source.Changes.Count == 1, "changed elsewhere");
source.Rows = [a,b];
source.Reject = true;
Check(!mixer.Change(b,77), "device removal");
source.Reject = false;
Check(mixer.Change(a,77) && source.Changes.Count == 1, "no-op write");

var sibling = a with { Key = new(a.Key.Pid, "other-instance"), Percent = 25 };
source.Rows = [sibling, b, a];
Check(mixer.Change(a, 74) && source.Changes.Count == 2 && source.Changes[^1] == (a.Key,.74f),
    "two audio sessions in the same app must remain independent");
source.Rows = [sibling, b];
Check(!mixer.Change(a, 25) && source.Changes.Count == 2, "missing instance must not fall back");
var desk = new Desktop();
var lot = new ParkingLot(desk);
Check(!await lot.ParkAsync(), "no foreground");
var t = new ParkTarget(100, 10, 123, 9, "app", true);
desk.Focus = t;
Check(await lot.ParkAsync() && !await lot.ParkAsync() && lot.Entries.Count == 1, "double park");
desk.Refuse = true;
Check(!await lot.RestoreAsync(t) && lot.Entries.Count == 1, "refusal lost window");
desk.Refuse = false;
Check(await lot.RestoreAsync(t) && lot.Entries.Count == 0 && desk.Restored == t, "restore maximized");
Check(await lot.ParkAsync(), "repark");
desk.Restored = null;
desk.Parked[t.Handle] = t with { Token = 51 };
Check(!await lot.RestoreAsync(t) && desk.Restored == null && lot.Entries.Count == 0, "recycled HWND");
Check(await lot.ParkAsync(), "park again");
desk.Parked.Clear();
lot.Prune();
Check(lot.Entries.Count == 0, "external taskbar restore");
for (int i=1; i<=ParkingLot.Capacity+1; i++)
{
    desk.Focus = t with { Handle = i };
    Check(await lot.ParkAsync() == (i <= ParkingLot.Capacity), "capacity");
}
lot.Close();
Check(lot.Entries.Count == 0 && desk.Restored == null, "unplanned restore at close");
Console.WriteLine($"PASS {checks} checks; {n} QR payloads; cue, parking and single-session volume with synthetic devices. No HWND or audio device was changed.");

internal sealed class Desktop : IParkingDesktop
{
    internal Dictionary<nint, ParkTarget> Parked = [];
    internal ParkTarget? Focus, Restored;
    internal bool Refuse;
    public ParkTarget? Foreground() => Focus;
    public bool SameWindow(ParkTarget t) => Parked.GetValueOrDefault(t.Handle).Token == t.Token;
    public bool Minimized(ParkTarget t) => Parked.ContainsKey(t.Handle) && Restored != t;
    public bool Minimize(ParkTarget t) { Parked[t.Handle]=t; Restored=null; return true; }
    public bool Restore(ParkTarget t) { if(Refuse) return false; Restored=t; return true; }
    public void Forget(ParkTarget t) { if (SameWindow(t)) Parked.Remove(t.Handle); }
}

internal sealed class Audio : ISessionReader
{
    internal MixerRow[] Rows = [];
    internal bool Reject;
    internal List<(SessionKey,float)> Changes = [];
    public void Visit(Func<MixerRow, Func<float,bool>, bool> visit)
    {
        foreach(var row in Rows)
            if (visit(row, level => { if (Reject) return false; Changes.Add((row.Key, level)); return true; })) break;
    }
}

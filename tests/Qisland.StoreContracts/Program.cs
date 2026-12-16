using System.Diagnostics;
using System.Globalization;
using Qisland.App;
using Qisland.Core;
using ActivityKind = Qisland.Core.ActivityKind;

// Test the actual UI-thread store and ranking kernel, without Win32, WPF or live data.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int passed = 0, failed = 0;
void Check(bool ok, string name)
{
    if (ok) passed++;
    else { failed++; Console.Error.WriteLine("FAIL " + name); }
}
static bool Has(ActivityStore store, int minimum)
{
#if CLASSIC_BASELINE
    return store.Pill().Count >= minimum;
#else
    return store.HasPill(minimum);
#endif
}
static IslandActivity Make(int i) =>
    new("sample-" + i, "notes", "Item " + i, "Body " + i, ActivityKind.Info, i % 7,
        OpenUri:"https://example.org/" + i, AppId:"sample/" + i);

var store = new ActivityStore();
int changes = 0;
store.Changed += () => changes++;
var item = Make(1);
void Snapshot(IslandActivity a, bool quiet, bool expected, string name)
{
    var before = changes;
    store.ReplaceSource("notes", [a], quiet: quiet);
    Check(changes - before == (expected ? 1 : 0), name);
}
Snapshot(item, false, true, "first");
Snapshot(item, false, false, "no-op");
Snapshot(item = item with { Priority=89 }, false, true, "priority only");
Snapshot(item = item with { OpenUri=null }, false, true, "link removed");
Snapshot(item = item with { AppId=null }, false, true, "app target removed");
Snapshot(item = item with { Dispatch="timer" }, false, true, "dispatch only");
Snapshot(item, true, true, "quiet only");
Check(!Has(store,1), "quiet cards stay out of pill");
Snapshot(item, true, false, "second quiet no-op");
Check(store.Get(item.Id) is { OpenUri:null, AppId:null, Priority:89, Quiet:true }, "snapshot clears target");
var batch = Enumerable.Range(0, 32).Select(Make).ToArray();
var before = changes;
store.ReplaceSource("notes", batch);
Check(changes == before+1, "one event per batch");
store.ReplaceSource("notes", batch);
Check(changes == before+1, "no-op batch");
store.UpsertExternal(Make(99));
store.ReplaceSource("notes", []);
Check(store.Get("sample-99")?.External == true && store.Ranked().Count == 1, "preserve external source label");
var subscriptions = new ActivityStore();
int oldCount=0, newCount=0;
void Old() => oldCount++;
void New() => newCount++;
subscriptions.Changed += Old;
subscriptions.AgentActivity += _ => { subscriptions.Changed -= Old; subscriptions.Changed += New; };
subscriptions.ReplaceSource("notes", [item with {Id="agent:test"}]);
subscriptions.RaiseChanged();
Check(oldCount == 0 && newCount == 2, "Agent callbacks may update subscriptions during a batch");

var cases = new ActivityStore();
bool focus = false;
FocusMode.Own = () => focus;
for (int i=0; i<72; i++)
{
    var row = Make(i);
    if (i % 4 == 0) row = row with {Source="weather"};
    else if (i % 7 == 0) row = row with {Kind=ActivityKind.WaitingApproval};
    else if (i % 11 == 0) row = row with {Kind=ActivityKind.Error};
    else if (i % 13 == 0) row = row with {Dispatch="timer"};
    cases.Upsert(row, sticky:true, quiet:i%3==0);
    foreach (bool on in new[]{false,true})
    {
        focus=on;
        var visible = cases.Ranked().Where(x=> !x.Quiet && (!focus || FocusMode.Passes(x))).ToList();
        Check(cases.Pill().SequenceEqual(visible), "pill stable order in and out of focus");
        foreach (var n in new[]{1, 2, visible.Count, visible.Count+1}) Check(Has(cases,n)==(visible.Count>=n), "threshold");
    }
}
focus=false;
var pending = new ActivityStore();
pending.Upsert(item, sticky:false);
pending.Get(item.Id)!.Expires = DateTime.Now.AddSeconds(-1);
int expired = 0;
pending.Changed += () => expired++;
pending.Expire(); pending.Expire();
Check(expired == 1 && pending.Get(item.Id)==null,"one expiry notification");
Console.WriteLine($"Store contracts: {passed} passed, {failed} failed.");
if (args is ["--bench"])
{
    var bench = new ActivityStore();
    var idle = new ActivityStore();
    bench.ReplaceSource("notes", batch);
    Measure("unchanged-32", 4000, () => { bench.ReplaceSource("notes", batch); return bench.Get("sample-0")!.Priority; });
    Measure("threshold-pair-32", 12000, () => (Has(bench,1)?1:0)+(Has(bench,2)?2:0));
    Measure("expire-none-32", 30000, () => { bench.Expire(); return 1; });
    Measure("empty-threshold", 30000, () => Has(idle,1)?1:0);
    Measure("rank-visible-32", 8000, () => bench.Pill().Count);
}
return failed == 0 ? 0 : 1;

static void Measure(string name, int loops, Func<int> action)
{
    long checksum=0;
    for (int i=0; i<1500; i++) checksum+=action();
    double[] ns=new double[9], alloc=new double[9];
    for(int round=0; round<ns.Length; round++)
    {
        GC.Collect();
        long bytes=GC.GetAllocatedBytesForCurrentThread(), start=Stopwatch.GetTimestamp();
        for (int i=0; i<loops; i++) checksum+=action();
        ns[round]=Stopwatch.GetElapsedTime(start).TotalNanoseconds/loops;
        alloc[round]=(GC.GetAllocatedBytesForCurrentThread()-bytes)/(double)loops;
    }
    Array.Sort(ns);
    Array.Sort(alloc);
    Console.WriteLine($"{name} n={loops} ns/op={ns[4]:F1} bytes/op={alloc[4]:F1} checksum={checksum}");
}

namespace Qisland.App
{
    internal static class App
    {
        // File.Exists only: an absent random directory gives the product defaults.
        internal static string DataDir { get; } = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        internal static void Log(string _) { }
    }
}

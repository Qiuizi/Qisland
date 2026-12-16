using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.App;
using Button = System.Windows.Controls.Button;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Qisland.App.Tests;

// Exercises real WPF button delegates and the sheet lifecycle without Show(),
// App.Main, real global hotkeys, COM audio writes, or clipboard access.
internal static class IslandTools
{
    private static void Assert(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException(why);
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var n in Children(child)) yield return n;
    }

    private static Button ButtonFor(DependencyObject node, string id) =>
        Children(node).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Qisland.Tools." + id);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Until(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        tick.Tick += (_, _) => { if (done() || watch.Elapsed.TotalSeconds > 5) frame.Continue = false; };
        tick.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { tick.Stop(); }
        Assert(done(), "timed out waiting for the offline fixture");
    }

    internal static int Run()
    {
        Assert(System.Runtime.InteropServices.Marshal.SizeOf<ParkingDesktop.Placement>() == 44, "WINDOWPLACEMENT ABI");
        Assert(!Features.On(Features.WindowPark) && !Features.On(Features.CopyRelay), "new global features must be opt-in");
        var secret = new DataObject();
        secret.SetData("CanIncludeInClipboardHistory", new System.IO.MemoryStream(new byte[4]), false);
        Assert(!IslandWindow.CanRecordClipboard(secret), "excluded history marker");
        var excluded = new DataObject();
        excluded.SetData("ExcludeClipboardContentFromMonitorProcessing", new byte[4], false);
        Assert(!IslandWindow.CanRecordClipboard(excluded), "private clipboard marker");
        var browser = new DataObject();
        const string target = "https://example.org/中文?x=7#keep";
        browser.SetData(WebPayload.Wide, new System.IO.MemoryStream(System.Text.Encoding.Unicode.GetBytes(target + "\0")), false);
        browser.SetData(DataFormats.UnicodeText, "https://label.invalid", false);
        Assert(IslandWindow.ReadWebDrop(browser) == target, "browser URL lost to plain label");
        var multi = new DataObject();
        multi.SetData(WebPayload.UriList, "https://one.invalid\nhttps://two.invalid", false);
        Assert(IslandWindow.ReadWebDrop(multi) == null, "ambiguous multi-drop");
        var d = new DataObject();
        d.SetData(DataFormats.UnicodeText, "https://example.org/a?x=1#two", false);
        Assert(IslandWindow.LinkDropEffect(d, DragDropEffects.Copy | DragDropEffects.Move) == DragDropEffects.Copy,
            "web link must use COPY");
        Assert(IslandWindow.LinkDropEffect(d, DragDropEffects.Move) == DragDropEffects.None, "move-only link");
        Assert(IslandWindow.LinkDropEffect(d, DragDropEffects.Link) == DragDropEffects.Link, "link-only source");
        Assert(IslandWindow.ReadWebDrop(d) == "https://example.org/a?x=1#two", "web link changed");
        d.SetData(DataFormats.FileDrop, new[]{@"D:\Qisland-QA\synthetic.url"}, false);
        Assert(IslandWindow.ReadWebDrop(d) == null && IslandWindow.LinkDropEffect(d, DragDropEffects.Copy) == DragDropEffects.None, "mixed drop must stay on shelf");

        Assert(IslandWindow.ReadHandOff(d).Kind == HandOffKind.None, "mixed file was reclassified");
        var textDrop = new DataObject();
        textDrop.SetData(DataFormats.UnicodeText, "短文字🌐", false);
        Assert(IslandWindow.ReadHandOff(textDrop).Kind == HandOffKind.Text, "plain drop");
        var script = new DataObject();
        script.SetData(DataFormats.UnicodeText, "第一行\n第二行\n第三行\n第四行", false);
        Assert(IslandWindow.ReadHandOff(script).Kind == HandOffKind.Script, "script drop");
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        static int Count(Type type, string name) =>
            (type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;
        int iconsBefore = Count(typeof(AppIcons), "Loaded"), layoutBefore = Count(typeof(CapsuleStore), "Changed");
        Thread? worker = null;
        var audio = new FakeSessions();
        var island = new IslandWindow(new ActivityStore(), warmIcons:false) { Mixer = new SessionMixer(audio) };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = island.GetType();
        object? Get(string name) => type.GetField(name,flags)!.GetValue(island);
        void Put(string name, object value) => type.GetField(name,flags)!.SetValue(island,value);
        object? Call(string name, params object?[] values) => type.GetMethod(name,flags)!.Invoke(island,values);
        StackPanel Body() => (StackPanel)Get("_toolSheet")!;
        try
        {
            // Keep the actual HWND and clipboard/hotkey hooks uninitialized.
            Put("_mode", Enum.Parse(type.GetNestedType("Mode", flags)!, "Expanded"));
            Assert((nint)Get("_hwnd")! == 0, "probe created a desktop window");
            Assert(Call("PageDots") is StackPanel { Children.Count: 6 }, "changed bare page footer");
            Assert(Count(typeof(AppIcons), "Loaded") == iconsBefore + 1, "icon hook");
            Assert(Count(typeof(CapsuleStore), "Changed") == layoutBefore + 1, "layout hook");
            var desktop = new FakeDesktop();
            var lot = new ParkingLot(desktop);
            Assert(lot.ParkAsync().GetAwaiter().GetResult(), "fake park");
            Put("_parking", lot);
            foreach (double scale in new[]{1d,1.25,1.5,1.75,2,2.5,3})
            {
                var footer = (Grid)Call("PageDots")!;
                VisualTreeHelper.SetRootDpi(footer,new DpiScale(scale,scale));
                footer.Measure(new Size(428,28));
                footer.Arrange(new Rect(0,0,428,28));
                var icon = ButtonFor(footer,"RestoreLast");
                var fallback = ((StackPanel)icon.Content).Children[0] as TextBlock;
                Assert(fallback?.Text == "\uE8F9", "fallback must be a single glyph");
                Assert(icon.ActualWidth > 0 && icon.TranslatePoint(new Point(icon.ActualWidth,0),footer).X < 148,
                    "tool icons collide with page dots");
                Assert(footer.Tag is Border[] { Length: 6 }, "lost page dots");
            }
            Assert(type.GetMethod("ShowTools",flags) == null && type.GetMethod("EnterText",flags) == null,
                "the launcher/modal editor must not return");
            Call("PrepareRelay", "https://example.org/guide");
            Assert(Get("_relay") == null && Get("_relayPending") == null, "copy relay default off");
            Features.Set(Features.CopyRelay, true);
            Call("PrepareRelay", "https://example.org/authorize?token=secret");
            Assert(Get("_relay") == null && Get("_relayPending") == null, "automatic credential QR");
            Call("PrepareRelay", "https://example.org/guide");
            Until(() => Get("_relay") != null);
            Assert(Get("_toolSheet") == null, "copy must not open a QR");
            var readyIcon = ButtonFor((Grid)Call("PageDots")!, "Relay");
            Click(readyIcon);
            var relayed = Children(Body()).OfType<Image>().Single();
            Assert(relayed.Source != null && Get("_relay") == null, "copy did not prepare a local bitmap");
            Call("OnCollapsed");
            Assert(relayed.Source == null && !(bool)Get("_relayOpen")!, "relayed QR survived collapse");
            Call("PrepareRelay", "https://example.org/second");
            Call("OnCollapsed");
            Assert(Get("_relayPending") == null && Get("_relay") == null, "in-flight relay survived collapse");
            Features.Set(Features.CopyRelay, false);
            Call("AcceptHandOff",IslandWindow.ReadHandOff(textDrop));
            var note = Children(Body()).OfType<Image>().Single();
            Until(() => note.Source != null);
            Assert((double)Get("_toolWidth")! < 320, "QR must use a content-sized island");
            Call("OnCollapsed");
            Assert(note.Source == null, "text QR survived collapse");
            Call("ShowMixer");
            Until(() => Children(Body()).OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "Qisland.Tools.Lower1"));
            Assert(audio.Writes == 0, "opening volume made a change");
            Click(ButtonFor(Body(),"Lower1"));
            Until(() => ButtonFor(Body(),"Refresh").IsEnabled);
            Assert(audio.Writes == 1 && audio.Last == 0.45f,"wrong session or change");
            Call("AcceptHandOff", IslandWindow.ReadHandOff(script));
            Assert(!Children(Body()).OfType<Canvas>().Any(), "script started before choice");
            Click(ButtonFor(Body(), "Prompt"));
            var viewport = Children(Body()).OfType<Canvas>().Single();
            var text = (TextBlock)viewport.Children[0];
            Assert(viewport.Height == 60 && viewport.ClipToBounds, "two lines");
            Body().Measure(new Size(452, double.PositiveInfinity));
            Body().Arrange(new Rect(0,0,452,Body().DesiredSize.Height));
            var end = ButtonFor(Body(), "EndCue");
            Assert(end.TranslatePoint(new Point(end.ActualWidth, 0), Body()).X <= 429, "cue controls clipped");
            Click(ButtonFor(Body(),"Play"));
            Assert(AutomationProperties.GetName(ButtonFor(Body(),"Play")) == "暂停", "play");
            Click(ButtonFor(Body(),"Next"));
            Click(ButtonFor(Body(),"Next"));
            Assert(AutomationProperties.GetName(ButtonFor(Body(),"Play")) == "重读", "end");
            Call("ShowLink", "https://example.org/" + new string('x', 2028));
            Assert(Children(Body()).OfType<Canvas>().Single() == viewport, "a drop interrupted cue mode");
            Call("OnCollapsed");
            Call("ShowLink", "https://example.org/" + new string('x', 2028));
            Image pending = Children(Body()).OfType<Image>().Single();
            Call("OnCollapsed");
            Call("ShowLink", "https://example.org/a#b");
            Assert(text.Text.Length == 0, "script not removed");
            Image qr = Children(Body()).OfType<Image>().Single();
            Until(() => qr.Source != null);
            Assert(pending.Source == null, "an old QR was rendered after collapse");
            Call("OnCollapsed");
            Assert(qr.Source == null && Get("_toolSheet") == null, "QR survived collapse");
            Put("_mode", Enum.Parse(type.GetNestedType("Mode", flags)!, "Idle"));
            Call("RefreshAccessory");
            Assert(((Border)Get("_bubble")!).Child != null, "missing park icon");
            Call("ActivateBubble");
            Assert(lot.Entries.Count == 0 && desktop.Restored,"window did not restore");
            // Create a dormant worker with no capture request or window handle;
            // verify shutdown wakes it. Never enable glass or sample a desktop.
            var glass = (GlassBackdrop)Get("_glass")!;
            var glassType = glass.GetType();
            glassType.GetMethod("EnsureWorker", flags)!.Invoke(glass,null);
            worker = (Thread)glassType.GetField("_worker", flags)!.GetValue(glass)!;
            Assert((nint)Get("_hwnd")! == 0 && !island.IsVisible, "unexpected presentation");
        }
        finally
        {
            island.SettleNow();
            island.Close();
            SynchronizationContext.SetSynchronizationContext(context);
        }
        Assert(worker != null && worker.Join(TimeSpan.FromSeconds(2)), "capture worker not stopped");
        Assert(Count(typeof(AppIcons), "Loaded") == iconsBefore, "retained icon hook");
        Assert(Count(typeof(CapsuleStore), "Changed") == layoutBefore, "retained layout hook");
        Console.WriteLine("PASS classic-530: no hub; 7 DPI scales; direct parking, browser, file and text routes; privacy-filtered relay, two-line cue, fake session volume and cleanup.");
        return 0;
    }

    private sealed class FakeSessions : ISessionReader
    {
        internal int Writes;
        internal float Last;
        public void Visit(Func<MixerRow, Func<float,bool>, bool> visitor)
        {
            visitor(new(new(21,"lecture"),"Lecture",50,false), v => { Writes++; Last=v; return true; });
        }
    }
    private sealed class FakeDesktop : IParkingDesktop
    {
        internal bool Restored;
        public ParkTarget? Foreground() => new(43,10,22,15,"Synthetic",false);
        public bool SameWindow(ParkTarget t) => true;
        public bool Minimized(ParkTarget t) => !Restored;
        public bool Minimize(ParkTarget t) => true;
        public bool Restore(ParkTarget t) => Restored=true;
        public void Forget(ParkTarget t) { }
    }
}

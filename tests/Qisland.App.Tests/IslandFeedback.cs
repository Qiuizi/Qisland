using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Qisland.App;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Qisland.App.Tests;

internal static class IslandFeedback
{
    private static int _checks;
    private static void Assert(bool passes, string why)
    {
        if (!passes) throw new InvalidOperationException(why);
        _checks++;
    }

    private static IEnumerable<DependencyObject> Nodes(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var node in Nodes(child)) yield return node;
    }

    internal static int Run()
    {
        const string probe = "分屏时，岛有点挡字🙂 &bcc=local@example.invalid?\n第二行：%0A+#";
        var expected = probe.ReplaceLineEndings("\r\n");
        var uri = FeedbackDraft.Create(probe)?.UriText ?? throw new InvalidOperationException("valid note rejected");
        Assert(uri.StartsWith(FeedbackDraft.Start, StringComparison.Ordinal), "fixed scheme and recipient");
        var query = uri[(uri.IndexOf('?') + 1)..].Split('&');
        Assert(query.Length == 2 && query[0] == "subject=Qisland%20%E5%8F%8D%E9%A6%88", "only promised mail headers");
        Assert(query[1].StartsWith("body=") && Uri.UnescapeDataString(query[1][5..]) == expected, "UTF-8 body / CRLF");
        Assert(query[1].Contains("%0D%0A") && query[1].Contains("%26bcc%3D") && !query[1].Contains('#'), "newlines and header delimiters encoded");
        foreach (string value in new[] { "", " \r\n ", new string('岛', 161), "x\0y", "x\u0001", "\ud800x", "x\udc00" })
            Assert(FeedbackDraft.Create(value) == null, "invalid or oversized draft rejected");
        Assert(FeedbackDraft.Create(new string('岛', 160)) is { UriText.Length: < FeedbackDraft.MaxUriLength }, "bounded dense Chinese draft");

        var originalLook = Theme.Current;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var island = new IslandWindow(new ActivityStore(), warmIcons: false);
        var handle = new WindowInteropHelper(island);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        object? Get(string name) => type.GetField(name, flags)!.GetValue(island);
        void Put(string name, object value) => type.GetField(name, flags)!.SetValue(island, value);
        object? Call(string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(island, args);
        StackPanel Body() => (StackPanel)Get("_toolSheet")!;
        T Control<T>(string id) where T : FrameworkElement =>
            Nodes(Body()).OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == "Qisland.Feedback." + id);

        try
        {
            // Exercise the actual right-click panel, XAML Click binding and inline
            // close, without starting App.Main or displaying a single window.
            typeof(App).GetField("_window", flags)!.SetValue(app, island);
            Launcher.DryRun = true;
            var tray = new TrayControls(app);
            var surface = (FrameworkElement)tray.Content;
            surface.Measure(new System.Windows.Size(tray.Width, tray.Height));
            surface.Arrange(new Rect(0, 0, tray.Width, tray.Height));
            surface.UpdateLayout();
            var entry = (Button)tray.FindName("FeedbackLink");
            var appearance = (Button)tray.FindName("AppearanceLink");
            Assert(AutomationProperties.GetAutomationId(entry) == "Qisland.Feedback" &&
                entry.Style == appearance.Style && entry.ActualHeight == appearance.ActualHeight &&
                Math.Abs(entry.ActualWidth-appearance.ActualWidth) < .1 && entry.ActualWidth > 220,
                "feedback matches appearance row");
            var row = entry.TransformToAncestor(surface).TransformBounds(new Rect(entry.RenderSize));
            Assert(row.Bottom < surface.ActualHeight && row.Top > 0, "entry reachable in right-click panel");
            bool trayClosed = false;
            tray.Closed += (_, _) => trayClosed = true;
            Put("_hidden", true);
            Put("_manualHide", true);
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!trayClosed && Get("_toolSheet") == null && ((TextBlock)tray.FindName("FeedbackAvailability")).Visibility == Visibility.Visible,
                "a manually hidden island leaves the explanation in the tray");
            Put("_manualHide", false);
            Put("_hidden", true);
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(trayClosed && Get("_toolSheet") is StackPanel && Get("_hidden") is false &&
                app.Windows.OfType<Window>().All(w => !w.IsVisible), "tray feedback wakes a scene-hidden island and opens the shared rating card inline");
            Assert(Nodes(Body()).OfType<TextBox>().Any(c => AutomationProperties.GetAutomationId(c) == "Qisland.Rating.Note"),
                "tray 意见反馈 opens the same RatingCard as settings and invites");
            Nodes(Body()).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Qisland.Rating.Close")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Get("_toolSheet") == null, "shared card closes from tray entry");
            Put("_hidden", false);
            var launches = 0;
            bool Fake(FeedbackDraft draft)
            {
                Assert(draft.UriText == uri, "hand off only the deliberate note");
                Assert(!draft.ToString()!.Contains("mailto:"), "accidental object formatting cannot reveal the draft");
                launches++;
                if (launches == 2) throw new InvalidOperationException("fake client failure");
                return launches == 3;
            }
            Assert(island.OpenFeedbackFromTray(Fake) == null, "mail fallback note still opens from the card's mail action");
            var unsent = Control<TextBox>("Note");
            unsent.Text = "不要发";
            var oldClose = Control<Button>("Close");
            oldClose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Get("_toolSheet") == null && unsent.Text == "" && !unsent.IsUndoEnabled, "mouse dismissal wipes editor and undo");
            Call("SetMode", Call("DesiredRestMode"));

            Put("_hidden", true);
            Assert(island.OpenFeedbackFromTray(Fake) != null && Get("_toolSheet") == null && launches == 0, "hidden island stays hidden");
            Put("_hidden", false);
            Assert(island.OpenFeedbackFromTray(Fake) == null, "right-click opens an inline note");
            var editor = Control<TextBox>("Note");
            var submit = Control<Button>("OpenDraft");
            var status = Control<TextBlock>("Status");
            oldClose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(editor == Control<TextBox>("Note"), "stale close cannot dismiss a later note");
            Assert(handle.Handle == IntPtr.Zero && !island.IsVisible, "build and interact without showing check window");
            Assert(!submit.IsEnabled && editor.Text.Length == 0 && editor.AcceptsReturn && !editor.AcceptsTab &&
                editor.MaxLines == 2 && editor.MinLines == 2 && !editor.AllowDrop && !submit.IsDefault &&
                KeyboardNavigation.GetTabNavigation(Body()) == KeyboardNavigationMode.Cycle &&
                AutomationProperties.GetLabeledBy(editor) is TextBlock { Text: "岛哪里顺手，哪里不顺手？" }, "short accessible editor");
            var dismiss = Control<Button>("Close");
            Assert(Nodes(Body()).OfType<Button>().Count() == 2 && !dismiss.IsDefault && !dismiss.IsCancel,
                "a single compose action and one accessible dismissal");
            Assert(Nodes(Body()).OfType<TextBlock>().Any(t => t.Text.Contains("不自动发送") && t.Text.Contains("发件邮箱")), "visible privacy disclosure");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(launches == 0, "a blank note cannot invoke the client");
            var tooLong = new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, new string('本', 161));
            var attemptedPaste = new System.Windows.DataObjectPastingEventArgs(tooLong, false, System.Windows.DataFormats.UnicodeText);
            editor.RaiseEvent(attemptedPaste);
            Assert(attemptedPaste.CommandCancelled && editor.Text.Length == 0 && status.Visibility == Visibility.Visible && launches == 0,
                "an oversized paste is rejected as a whole, without reading the clipboard");
            editor.Text = probe;
            Assert(submit.IsEnabled, "only typing enables the deliberate handoff");
            Assert(island.OpenFeedbackFromTray(Fake) == null && Control<TextBox>("Note") == editor && editor.Text == probe && launches == 0,
                "right-clicking again returns to the same transient draft");
            Assert(status.Visibility == Visibility.Collapsed, "editing resets a previous warning");
            foreach (var look in Enum.GetValues<Theme.Look>())
            foreach (double scale in new[]{ 1d, 1.25, 1.5, 1.75, 2, 2.25, 2.5, 3 })
            {
                VisualTreeHelper.SetRootDpi((FrameworkElement)Get("_root")!, new DpiScale(scale, scale));
                island.ApplyLook(look);
                var body = Body();
                body.Measure(new System.Windows.Size(326, double.PositiveInfinity));
                body.Arrange(new Rect(0, 0, 326, body.DesiredSize.Height));
                body.UpdateLayout();
                var bounds = submit.TransformToAncestor(body).TransformBounds(new Rect(submit.RenderSize));
                Assert(ReferenceEquals(editor.Foreground, Theme.Primary) && editor.Text == probe,
                    "live light/dark palette refresh keeps exactly one draft");
                Assert(editor.ActualHeight >= 36 && editor.ActualWidth > 240, "reserve two visible lines before loading");
                Assert(body.DesiredSize.Height is > 130 and < 170 && bounds.Bottom <= body.ActualHeight + 1 &&
                    bounds.Right <= body.ActualWidth + 1 && submit.ActualWidth > 70,
                    $"shallow panel and unobstructed action at {scale}x, {look}");
                Assert(Math.Abs(VisualTreeHelper.GetDpi(body).DpiScaleX - scale) < .01, $"DPI propagated: {scale}");
                var noteBounds = editor.TransformToAncestor(body).TransformBounds(new Rect(editor.RenderSize));
                Assert(noteBounds.Left >= 0 && noteBounds.Right <= body.ActualWidth + .5 && noteBounds.Bottom <= bounds.Top &&
                    bounds.Top >= 0 && bounds.Left > 0, $"editor and action do not overlap at {scale}x, {look}");
                Assert(body.DesiredSize.Height <= (double)Get("_expandedH")!+1,
                    $"current shell fits the content at {scale}x, {look}: {body.DesiredSize.Height} vs {Get("_expandedH")}");
            }

            // The text input keeps the island open during keyboard-only use, even
            // after the short pointer-travel grace period.
            Put("_toolHold", 0L);
            Put("_editing", true);
            Assert((bool)type.GetProperty("ToolHeld", flags)!.GetValue(island)!, "typing holds the current note");
            Put("_editing", false);
            editor.Text = new string('岛', FeedbackDraft.MaxCharacters + 1);
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(launches == 0 && status.Visibility == Visibility.Visible, "overlong text does not get truncated and handed off");
            editor.Text = probe;
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(launches == 1 && editor.Text == probe && status.Visibility == Visibility.Visible, "client rejection keeps the draft");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(launches == 2 && editor.Text == probe && status.Text.Contains("没能"), "client exception stays private and inline");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(launches == 3 && Get("_toolSheet") == null && editor.Text.Length == 0 && !editor.IsUndoEnabled, "successful handoff clears text and undo");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(launches == 3, "old detached button cannot replay a draft");

            Assert(island.OpenFeedbackFromTray(Fake) == null && Control<TextBox>("Note").Text.Length == 0, "reopen starts blank");
            // Simulate routed WPF keys with a hidden sink, never sending keys
            // into the user's foreground app or invoking a mail handler.
            using (var input = new HwndSource(new HwndSourceParameters("Qisland hidden key test")
                { WindowStyle = 0, Width = 1, Height = 1 }))
            {
                var typing = Control<TextBox>("Note");
                typing.Text = probe;
                var enter = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, input, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                typing.RaiseEvent(enter);
                Assert(Get("_toolSheet") != null && launches == 3, "Enter does not dispatch mail");
                var escape = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, input, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                typing.RaiseEvent(escape);
                Assert(escape.Handled && Get("_toolSheet") == null && typing.Text == "" && !typing.IsUndoEnabled && launches == 3,
                    "Esc clears the draft without dispatch");
            }
            Assert(island.OpenFeedbackFromTray(Fake) == null, "reopen after Esc");
            var transient = Control<TextBox>("Note");
            transient.Text = new string('本', 159);
            var splitPaste = new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, "\n");
            var over = new System.Windows.DataObjectPastingEventArgs(splitPaste, false, System.Windows.DataFormats.UnicodeText);
            transient.RaiseEvent(over);
            Assert(over.CommandCancelled, "reserve both characters of CRLF");
            transient.Select(10, 1);
            var fits = new System.Windows.DataObjectPastingEventArgs(splitPaste, false, System.Windows.DataFormats.UnicodeText);
            transient.RaiseEvent(fits);
            Assert(!fits.CommandCancelled, "selection replacement allows an exact fit");
            transient.Text = probe;
            Call("SetMode", Call("DesiredRestMode"));
            Assert(Get("_toolSheet") == null && transient.Text.Length == 0 && !transient.IsUndoEnabled && launches == 3,
                "collapse forgets the local note without dispatch");

            for (int i = 0; i < 32; i++)
            {
                Assert(island.OpenFeedbackFromTray(Fake) == null, "repeat open");
                var each = Control<TextBox>("Note");
                each.Text = probe;
                Control<Button>("Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(Get("_toolSheet") == null && Get("_refreshFeedbackPalette") == null && Get("_focusFeedbackNote") == null &&
                    Get("_leaveTool") == null && Get("_editing") is false && each.Text == "" && !each.CanUndo && launches == 3,
                    "repeat close: no dangling hooks, note, activation or replay");
            }
            Assert(island.OpenFeedbackFromTray(Fake) == null, "note can open after collapse");
            var closing = Control<TextBox>("Note");
            closing.Text = probe;
            island.Close();
            Assert(closing.Text.Length == 0 && !closing.IsUndoEnabled && handle.Handle == IntPtr.Zero && launches == 3, "closing cleans up without showing or launching");
        }
        finally
        {
            if (Get("_toolsClosed") is false) island.Close();
            Launcher.DryRun = false;
            Theme.Apply(originalLook);
        }
        Console.WriteLine($"PASS feedback-530: {_checks} checks, no genuine clipboard, client launch or network");
        return 0;
    }
}

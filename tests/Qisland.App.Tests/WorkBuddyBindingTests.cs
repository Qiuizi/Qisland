using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Threading;
using Qisland.App;
using Qisland.Core;

namespace Qisland.App.Tests;

// Actual binding flow, native WPF dispatcher, entirely in-memory HTTP/credentials.
// The browser callback is replaced; no application instance or network is used.
internal static class WorkBuddyBindingTests
{
    private const string UiFailure = "WB_BIND_UI_UNRESPONSIVE_DURING_STATUS";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(8);
    private static readonly DateTime Now = new(2026, 12, 16, 9, 35, 0, DateTimeKind.Utc);

    internal static int Run(bool full)
    {
        try
        {
            SlowStatus();
            if (full)
            {
                Cancel("cancel");
                Cancel("dispose");
                Cancel("mode");
                Cancel("disable");
                StatusTimeout();
                ForeignLock();
                NormalChecks();
            }
            Console.WriteLine(full ? "WorkBuddy binding: 8 scenarios passed (offline only)" : "WorkBuddy binding: dispatcher scenario passed (offline only)");
            return 0;
        }
        catch (Failure ex) { Console.WriteLine("FAIL " + ex.Message); return ex.Message == UiFailure ? 23 : 1; }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }

    internal static int Safety()
    {
        var failed = 0;
        void Case(string name, Action body)
        {
            try { body(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + (ex is Failure ? ex.Message : ex.GetType().Name)); }
        }
        Case("bind cannot overlap existing check", () =>
        {
            using var f = new Fixture("already-checking");
            f.Normal.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Await(f.Ui.InvokeAsync(f.Svc.CheckNow).Task);
            Await(f.Normal.ReadEntered.Task);
            try
            {
                var bind = f.Start();
                Await(f.Ui.InvokeAsync(() => { }).Task);
                Need(f.Svc.Running && !f.Svc.BindingInProgress && f.Http.AuthCalls == 0 && f.OpenCount == 0,
                    "bind entered while check was active");
                Need(!Await(bind).Ok, "active check allowed bind");
            }
            finally
            {
                f.Normal.Hold.TrySetResult();
                f.Svc.CancelBind();
                Need(SpinWait.SpinUntil(() => !f.Svc.Running, Budget), "normal check did not unwind");
            }
        });
        Case("cancel before first request", () =>
        {
            using var f = new Fixture("cancel-first");
            var result = Await(f.Start(progress: _ => f.Svc.CancelBind()));
            Need(!result.Ok && f.Svc.SilentRequestCounts.AuthRequests == 0 && f.OpenCount == 0, "authorization started after cancellation");
        });
        Case("browser errors omit authorization details", () =>
        {
            using var f = new Fixture("browser-failure");
            var result = Await(f.Start(failOpen: true));
            Need(!result.Ok && !result.Message.Contains("offline-qisland-binding") && !f.Svc.BindStatus.Contains("state="), "URL leaked into binding UI");
        });
        Case("queued activation never starts an ordinary check", () =>
        {
            using var f = new Fixture("queued-toggle", enabled: false, queuedToggle: true);
            f.Http.ReleaseStatus.TrySetResult();
            var result = Await(f.Start());
            Await(f.Ui.InvokeAsync(() => { }, DispatcherPriority.Background).Task);
            Need(result.Ok && !f.Svc.Running && f.Normal.Runs == 0 && f.Http.Claims == 0 &&
                f.Http.Reads == 1, "queued feature notification entered ordinary check");
        });
        Case("failed ledger replacement is reported", () =>
        {
            using var f = new Fixture("locked-ledger");
            var raw = new WorkBuddyCheckinState { ActivityDate = "2026-12-16" }.Serialize();
            File.WriteAllText(f.LedgerPath, raw);
            using var reader = File.Open(f.LedgerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            f.Http.ReleaseStatus.TrySetResult();
            var result = Await(f.Start());
            Need(result.Ok && result.Message.Contains("未保存") && File.ReadAllText(f.LedgerPath) == raw,
                "a failed ledger save was not reported");
            Need(!f.LockHeld() && f.Http.Claims == 0 && f.Normal.Runs == 0, "failed save leaked the lock or submitted");
        });
        Case("corrupt ledger stays intact", () =>
        {
            using var f = new Fixture("damaged-ledger");
            File.WriteAllText(f.LedgerPath, "{bad");
            f.Http.ReleaseStatus.TrySetResult();
            var result = Await(f.Start());
            Need(result.Ok && result.Message.Contains("只读") && File.ReadAllText(f.LedgerPath) == "{bad" &&
                f.Http.Reads == 0 && f.Http.Claims == 0 && !f.LockHeld(), "corrupt ledger not protected/reported");
        });
        Case("claimable response from a different day is not actionable", () =>
        {
            var fake = new NormalClient { Result = new(WorkBuddyProbeStatus.Claimable, "2026-12-15") };
            var state = new WorkBuddyCheckinState();
            var result = WorkBuddyCheckinEngine.ExecuteOnce(WorkBuddyCheckinConfig.Parse("09:00"),
                new(Now, true, false, true, true, true, false, false, Manual: true), () => state.Clone(),
                s => { state = s.Clone(); return true; }, a => a(), fake);
            Need(result.ClaimCalls == 0 && fake.Claims == 0 && state.LastClaimActivityDate != "2026-12-16", "stale eligibility reached claim");
        });
        Case("unknown statuses cannot fall through to claim", () =>
        {
            var fake = new NormalClient { Result = new((WorkBuddyProbeStatus)999, "2026-12-16") };
            var result = WorkBuddyCheckinEngine.ExecuteOnce(WorkBuddyCheckinConfig.Parse("09:00"),
                new(Now, true, false, true, true, true, false, false, Manual: true), () => new(),
                _ => true, a => a(), fake);
            Need(result.ClaimCalls == 0 && fake.Claims == 0, "unrecognized state reached claim");
        });
        Case("out-of-range expiry cannot crash settings", () =>
        {
            using var f = new Fixture("bad-expiry");
            f.Creds.TrySave(new() { ExpiresAtUnix = long.MaxValue, Uid = "offline-expiry" }, out _);
            Need(f.Svc.BindingInfo.ExpiresAtUtc == null, "invalid expiry displayed");
        });
        foreach (var reason in new[] { "toggle", "midnight", "control" })
            Case("retry after 401: " + reason, () => RetryAfterRefresh(reason));
        return failed == 0 ? 0 : 1;
    }

    // Both requests and the refresh are simulated in memory. The first
    // authorization failure is definitive; only an eligible retry may proceed.
    private static void RetryAfterRefresh(string reason)
    {
        var clock = Now;
        var enabled = true;
        var store = new FakeCredentials();
        store.TrySave(new() { AccessToken = "offline", RefreshToken = "offline", Uid = "offline", Domain = "codebuddy.cn" }, out _);
        using var http = new RetryHttp(() =>
        {
            if (reason == "toggle") enabled = false;
            if (reason == "midnight") clock = Now.AddDays(1);
        });
        using var client = new WorkBuddySilentClient(() => true, () => enabled, store, http, () => clock);
        var obs = client.ReadToday(CancellationToken.None);
        Need(obs.Status == WorkBuddyProbeStatus.Claimable, "retry fixture not eligible");
        var result = client.ClaimOnce(obs.AccountTag, CancellationToken.None);
        var allowed = reason == "control";
        Need(http.Refreshes == 1 && http.Attempts == (allowed ? 2 : 1) && result.Invoked == allowed,
            "post-refresh retry did not re-check eligibility");
    }

    private sealed class RetryHttp(Action onRefresh) : HttpMessageHandler
    {
        public int Attempts { get; private set; }
        public int Refreshes { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var status = HttpStatusCode.OK;
            var body = """{"code":0}""";
            switch (request.RequestUri!.AbsolutePath)
            {
                case WorkBuddySilentConstants.EpCheckinStatus:
                    body = """{"code":0,"data":{"active":true,"today_checked_in":false}}""";
                    break;
                case WorkBuddySilentConstants.EpDailyCheckin:
                    if (++Attempts == 1) status = HttpStatusCode.Unauthorized;
                    break;
                case WorkBuddySilentConstants.EpTokenRefresh:
                    Refreshes++;
                    onRefresh();
                    body = """{"code":0,"data":{"access_token":"offline","expires_in":1814400}}""";
                    break;
                default: throw new Failure("unexpected fake request");
            }
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static void SlowStatus()
    {
        // Already enabled: a pre-fix failure specifically proves Dispatcher
        // blocking, not a competing scheduled check during the enable callback.
        using var f = new Fixture("slow-status");
        var finish = f.Start();
        Await(f.Http.StatusEntered.Task);
        Need(f.LockHeld(), "binding status did not hold the state file lock");
        var pulse = f.Ui.InvokeAsync(() => {
            Need(f.Svc.BindingInProgress, "binding ended before the delayed status settled");
            f.Svc.Tick();
            f.Svc.CheckNow();
        }).Task;
        if (!pulse.Wait(TimeSpan.FromSeconds(1))) throw new Failure(UiFailure);
        Await(pulse);
        Need(!Await(f.Start()).Ok, "duplicate bind not refused");
        Need(f.LockHeld(), "file lock released while the read was pending");
        f.Http.ReleaseStatus.TrySetResult();
        Need(Await(finish).Ok, "successful synthetic bind reported incorrectly");
        Need(!f.LockHeld() && !f.Svc.BindingInProgress, "bind lock/slot not released");
        Need(f.Http.Reads == 1 && f.Http.AuthCalls == 3 && f.OpenCount == 1, "one fake state/poll/account/status flow expected");
        Need(f.Http.Claims == 0 && f.Normal.Runs == 0, "binding allowed a concurrent check or claim");
        var state = WorkBuddyCheckinState.Parse(File.ReadAllText(f.LedgerPath));
        Need(state.Phase != WorkBuddyCheckinPhase.ConfirmedSuccess, "binding credited a reward instead of only reading");
        Console.WriteLine("PASS delayed status, WPF heartbeat, one bind, sole lock, duplicate check/bind blocked, zero claim");
    }

    private static void Cancel(string action)
    {
        using var f = new Fixture(action, enabled: false, ownsClient: action == "dispose");
        var finish = f.Start();
        Await(f.Http.StatusEntered.Task);
        Need(f.LockHeld(), "cancel fixture has no lock");
        Await(f.Ui.InvokeAsync(() =>
        {
            switch (action)
            {
                case "dispose": f.Svc.Dispose(); break;
                case "mode": f.Svc.SetSilentMode(false); break;
                case "disable": f.Disable(); break;
                default: f.Svc.CancelBind(); break;
            }
        }).Task);
        var result = Await(finish);
        Need(result.Ok && result.Message.Contains("已绑定") && result.Message.Contains("取消"), "saved binding/canceled check not distinguished");
        Need(f.Creds.SaveCount == 1 && !f.LockHeld() && !f.Svc.BindingInProgress, "cancellation leaked lock/slot");
        Need(!File.Exists(f.LedgerPath), "canceled status performed a late ledger write");
        Need(f.Http.Claims == 0 && f.Normal.Runs == 0, "enabling at bind or cancellation started a check/claim");
        if (action == "dispose") Need(f.OwnedClientDisposed(), "owned client still alive after the network check unwound");
        Console.WriteLine($"PASS {action}: canceled backcheck, lock released, no late save or claim");
    }

    private static void StatusTimeout()
    {
        using var f = new Fixture("timeout", requestTimeout: TimeSpan.FromMilliseconds(500));
        var finish = f.Start();
        Await(f.Http.StatusEntered.Task);
        Need(f.LockHeld(), "timeout fixture has no lock");
        Need(Await(finish).Ok && !f.LockHeld() && !f.Svc.BindingInProgress, "timeout did not settle binding");
        Need(f.Http.Reads is >= 1 and <= 2 && f.Http.Claims == 0 && f.Normal.Runs == 0, "timeout exceeded expected fallback or attempted claim");
        Console.WriteLine("PASS offline status timeout bounded and lock released");
    }

    private static void ForeignLock()
    {
        using var f = new Fixture("other-owner", enabled: false);
        using var other = File.Open(f.LockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var result = Await(f.Start());
        Need(result.Ok && result.Message.Contains("等待后台锁释放后核对状态"), "bind did not defer when another owner held lock");
        Need(f.Http.Reads == 0 && f.Http.Claims == 0 && f.Normal.Runs == 0, "contended bind read or submitted");
        Need(f.LockHeld(), "binding stole existing lock");
        Console.WriteLine("PASS already-owned lock is respected; no status or claim");
    }

    private static void NormalChecks()
    {
        foreach (var manual in new[] { false, true })
        {
            using var f = new Fixture(manual ? "manual" : "scheduled");
            Await(f.Ui.InvokeAsync(() => { if (manual) f.Svc.CheckNow(); else f.Svc.Tick(); }).Task);
            Await(f.Normal.ReadEntered.Task);
            Need(SpinWait.SpinUntil(() => !f.Svc.Running, Budget), "ordinary fake check did not finish");
            Need(f.Normal.Reads == 1 && f.Normal.Claims == 0 && f.Http.AuthCalls == 0, "ordinary check used wrong route");
        }
        Console.WriteLine("PASS ordinary manual/scheduled checks still reach configured fake client");
    }

    private static void Need(bool condition, string error) { if (!condition) throw new Failure(error); }
    private static T Await<T>(Task<T> task) => task.WaitAsync(Budget).GetAwaiter().GetResult();
    private static void Await(Task task) => task.WaitAsync(Budget).GetAwaiter().GetResult();
    private sealed class Failure(string message) : Exception(message);

    private sealed class Fixture : IDisposable
    {
        private readonly Thread _thread;
        private readonly WorkBuddySilentClient _client;
        private readonly bool _ownsClient;
        private readonly bool _queuedToggle;
        private bool _enabled;
        private bool _silentMode;
        private int _open;
        public Dispatcher Ui { get; }
        public FakeHttp Http { get; } = new();
        public FakeCredentials Creds { get; } = new();
        public NormalClient Normal { get; } = new();
        public WorkBuddyCheckinService Svc { get; }
        public string Dir { get; }
        public string LockPath => Path.Combine(Dir, "workbuddy-checkin.lock");
        public string LedgerPath => Path.Combine(Dir, "workbuddy-checkin.json");
        public int OpenCount => Volatile.Read(ref _open);

        public Fixture(string name, bool enabled = true, TimeSpan? requestTimeout = null, bool ownsClient = false, bool queuedToggle = false)
        {
            var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
            _thread = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
                ready.TrySetResult(d);
                Dispatcher.Run();
            }) { Name = "offline-workbuddy-dispatcher", IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Ui = Await(ready.Task);
            Dir = Path.Combine(App.DataDir, name);
            Directory.CreateDirectory(Dir);
            _enabled = enabled;
            _ownsClient = ownsClient;
            _queuedToggle = queuedToggle;
            _client = new WorkBuddySilentClient(() => _enabled, () => true, Creds, Http, () => Now,
                requestTimeout: requestTimeout ?? TimeSpan.FromSeconds(6));
            Svc = new WorkBuddyCheckinService(new ActivityStore(), action => Ui.BeginInvoke(action), Dir, Normal,
                () => false, () => Now, () => true, () => true, () => true, () => false, () => false,
                silentClient: _client, credStore: Creds, isEnabled: () => _enabled, isAutoClaimEnabled: () => true,
                isSilentMode: () => _silentMode, setSilentMode: v => _silentMode = v, setCheckinEnabled: SetEnabled, ownsSilentClient: _ownsClient);
        }

        private void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            // Production posts to the dispatcher. Exercise synchronous
            // reentrancy too, in case a caller dispatches directly.
            if (_queuedToggle) Ui.BeginInvoke(new Action(Svc.OnToggle));
            else Svc.OnToggle();
        }

        public void Disable() => SetEnabled(false);

        public bool OwnedClientDisposed()
        {
            try { _ = Await(_client.ReadTodayAsync(CancellationToken.None)); return false; }
            catch (ObjectDisposedException) { return true; }
        }

        public Task<(bool Ok, string Message)> Start(Action<string>? progress = null, bool failOpen = false)
        {
            var finish = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            Ui.BeginInvoke(new Action(async () =>
            {
                try
                {
                    finish.TrySetResult(await Svc.StartBindAsync(progress, url =>
                    {
                        Need(url == FakeHttp.Url, "test unexpectedly attempted real browser handoff");
                        if (failOpen) throw new InvalidOperationException("could not open " + url);
                        Interlocked.Increment(ref _open);
                    }));
                }
                catch (Exception ex) { finish.TrySetException(ex); }
            }));
            return finish.Task;
        }

        public bool LockHeld()
        {
            try { using var _ = File.Open(LockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (FileNotFoundException) { return false; }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return true; }
            return false;
        }

        public void Dispose()
        {
            Http.ReleaseStatus.TrySetResult();
            Svc.Dispose();
            Ui.BeginInvokeShutdown(DispatcherPriority.Background);
            // A deliberate pre-fix deadlock stays on the fixture's background
            // thread. Do not wait indefinitely and never terminate a host app.
            _thread.Join(TimeSpan.FromMilliseconds(200));
            if (!_ownsClient) _client.Dispose();
            Http.Dispose();
        }
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        public const string Url = "https://copilot.tencent.com/login?state=offline-qisland-binding";
        public TaskCompletionSource StatusEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseStatus { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _auth, _reads, _claims;
        public int AuthCalls => Volatile.Read(ref _auth);
        public int Reads => Volatile.Read(ref _reads);
        public int Claims => Volatile.Read(ref _claims);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            r.RequestUri!.AbsolutePath switch
            {
                "/v2/plugin/auth/state" when r.Method == HttpMethod.Post => Auth("""{"code":0,"data":{"state":"offline-qisland-binding","authUrl":"https://copilot.tencent.com/login?state=offline-qisland-binding"}}"""),
                "/v2/plugin/auth/token" when r.Method == HttpMethod.Get => Auth("""{"code":0,"data":{"access_token":"offline-fixture","refresh_token":"offline-fixture","expires_in":1814400,"domain":"codebuddy.cn"}}"""),
                "/v2/plugin/login/account" when r.Method == HttpMethod.Get => Auth("""{"code":0,"data":{"uid":"offline-fixture","nickname":"offline-fixture"}}"""),
                WorkBuddySilentConstants.EpCheckinStatus or WorkBuddySilentConstants.EpCheckinStatusFallback when r.Method == HttpMethod.Post => await Status(ct).ConfigureAwait(false),
                WorkBuddySilentConstants.EpDailyCheckin => RejectClaim(),
                _ => throw new Failure("unexpected fake request; no sockets exist in fixture"),
            };

        private HttpResponseMessage Auth(string json) { Interlocked.Increment(ref _auth); return Json(json); }
        private async Task<HttpResponseMessage> Status(CancellationToken ct)
        {
            Interlocked.Increment(ref _reads);
            StatusEntered.TrySetResult();
            await ReleaseStatus.Task.WaitAsync(ct).ConfigureAwait(false);
            return Json("""{"code":0,"data":{"active":true,"today_checked_in":false}}""");
        }
        private HttpResponseMessage RejectClaim() { Interlocked.Increment(ref _claims); throw new Failure("binding attempted claim"); }
        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeCredentials : IWorkBuddyCredentialStore
    {
        private WorkBuddySilentCredential? _data;
        private int _saves;
        public int SaveCount => Volatile.Read(ref _saves);
        public WorkBuddyCredentialLoadResult Load()
        {
            var d = Volatile.Read(ref _data);
            return d == null ? new(WorkBuddyCredentialLoadStatus.None, null) : new(WorkBuddyCredentialLoadStatus.Ok, d.Clone());
        }
        public bool TrySave(WorkBuddySilentCredential data, out string? error)
        {
            Volatile.Write(ref _data, data.Clone());
            Interlocked.Increment(ref _saves);
            error = null;
            return true;
        }
        public LogoutOutcome Clear(IEnumerable<string> knownCredentialIds)
        {
            Volatile.Write(ref _data, null);
            throw new Failure("the binding fixture must never disconnect an account");
        }
    }

    private sealed class NormalClient : IWorkBuddyClient
    {
        private int _reads, _claims;
        public int Reads => Volatile.Read(ref _reads);
        public int Claims => Volatile.Read(ref _claims);
        public int Runs => Reads + Claims;
        public TaskCompletionSource? Hold { get; set; }
        public WorkBuddyObservation? Result { get; init; }
        public TaskCompletionSource ReadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsEnabled() => true;
        public WorkBuddyObservation ReadToday(CancellationToken ct)
        {
            Interlocked.Increment(ref _reads);
            ReadEntered.TrySetResult();
            Hold?.Task.Wait(Budget, ct);
            return Result ?? new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-12-16");
        }
        public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct)
        {
            Interlocked.Increment(ref _claims);
            throw new Failure("ordinary fixture must not claim");
        }
    }
}

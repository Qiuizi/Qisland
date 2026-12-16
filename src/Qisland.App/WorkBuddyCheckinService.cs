using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Qisland.Core;
using ActivityKind = Qisland.Core.ActivityKind;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Qisland.App;

/// <summary>
/// WorkBuddy 每日签到协调服务：
/// - 默认关闭（<see cref="Features.WorkBuddyCheckin"/> / <see cref="Features.WorkBuddySilent"/> 在 OptIn 集合）。
/// - 静默模式与桌面模式严格互斥：开启静默模式后，后台仅通过单账号加密凭据走 HTTP API（不弹浏览器、不开 WorkBuddy、不抢焦点、失败不回退 OCR）。
/// - 桌面模式保持原有只读 OCR 与社区桌面引擎链路。
/// </summary>
public sealed class WorkBuddyCheckinService : IDisposable
{
    public const string ActivityId = "workbuddy:checkin";
    public const string Source = "workbuddy";

    private readonly ActivityStore _store;
    private readonly Action<Action> _post;
    private readonly Func<bool> _isDemoOrSnapshot;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<bool> _unlocked;
    private readonly Func<bool> _netReady;
    private readonly Func<bool> _idleReady;
    private readonly Func<bool> _focusActive;
    private readonly Func<bool> _fullscreen;
    private readonly Func<bool> _isEnabled;
    private readonly Func<bool> _isAutoClaimEnabled;
    private readonly Func<bool> _isSilentMode;
    private readonly Action<bool>? _setSilentMode;
    private readonly Action<bool>? _setCheckinEnabled;
    private readonly IWorkBuddyCredentialStore? _credStore;
    private readonly WorkBuddySilentClient? _silentClient;
    private readonly bool _ownsSilentClient;
    private readonly IWorkBuddyClient _client;
    private readonly string _statePath;
    private readonly string _timePath;
    private readonly string _lockPath;

    private readonly object _operationGate = new();
    private CancellationTokenSource _runCts = new();
    private int _ownedSilentClientDisposed;
    private CancellationTokenSource? _bindingCts;
    private int _running;
    private int _disposed;
    private WorkBuddyCheckinConfig _config;
    private WorkBuddyCheckinState _state;
    private (string ActivityDate, string? AccountTag)? _inMemoryPendingAccount;
    private string _lastNotifiedSig = "";
    private bool _lastRunHitRemote;
    private string _bindStatus = "";

    public event Action? Changed;

    public WorkBuddyCheckinService(ActivityStore store, Action<Action> post, Func<bool>? isDemoOrSnapshot = null)
        : this(
            store,
            post,
            App.DataDir,
            new DpapiWorkBuddyCredentialStore(Path.Combine(App.DataDir, "workbuddy-auth.bin")),
            isDemoOrSnapshot ?? (() => false),
            () => DateTime.UtcNow,
            IsDesktopUnlocked,
            App.NetReady,
            () => App.IdleTime() >= TimeSpan.FromMinutes(2),
            () => FocusMode.Active,
            IsForegroundFullscreen)
    {
    }

    private WorkBuddyCheckinService(
        ActivityStore store,
        Action<Action> post,
        string dataDir,
        DpapiWorkBuddyCredentialStore credStore,
        Func<bool> isDemoOrSnapshot,
        Func<DateTime> utcNow,
        Func<bool> unlocked,
        Func<bool> netReady,
        Func<bool> idleReady,
        Func<bool> focusActive,
        Func<bool> fullscreen)
    {
        _store = store;
        _post = post;
        _credStore = credStore;
        _isDemoOrSnapshot = isDemoOrSnapshot;
        _utcNow = utcNow;
        _unlocked = unlocked;
        _netReady = netReady;
        _idleReady = idleReady;
        _focusActive = focusActive;
        _fullscreen = fullscreen;
        _isEnabled = () => Features.On(Features.WorkBuddyCheckin);
        _isAutoClaimEnabled = () => Features.On(Features.WorkBuddyCheckin) && Features.On(Features.WorkBuddyAutoClaim);
        _isSilentMode = () => Features.On(Features.WorkBuddySilent);
        _setSilentMode = v => Features.Set(Features.WorkBuddySilent, v);
        _setCheckinEnabled = v => Features.Set(Features.WorkBuddyCheckin, v);

        _silentClient = new WorkBuddySilentClient(
            _isEnabled,
            _isAutoClaimEnabled,
            credStore,
            utcNow: utcNow,
            log: App.Log);
        _ownsSilentClient = true;

        var desktopClient = new WorkBuddyCommunityClient(new WorkBuddyReadOnlyOcrClient(
            _isEnabled,
            CaptureWorkBuddyWindows,
            utcNow,
            (win, diag, winCount) => App.Log(
                $"WorkBuddy 窗口读取: 窗口 {winCount} 个，截取 {win.Width}x{win.Height}，OCR 识别 {diag.TotalLines} 行，锚点 {diag.AnchorCount}，区域 {diag.PanelLineCount} -> {diag.Stage}")));

        _client = new WorkBuddyDispatchClient(_isSilentMode, _silentClient, desktopClient);
        _statePath = Path.Combine(dataDir, "workbuddy-checkin.json");
        _timePath = Path.Combine(dataDir, "workbuddy-checkin-time.txt");
        _lockPath = Path.Combine(dataDir, "workbuddy-checkin.lock");

        _config = LoadConfig();
        _state = LoadState();
    }

    internal WorkBuddyCheckinService(
        ActivityStore store,
        Action<Action> post,
        string dataDir,
        IWorkBuddyClient client,
        Func<bool> isDemoOrSnapshot,
        Func<DateTime> utcNow,
        Func<bool> unlocked,
        Func<bool> netReady,
        Func<bool> idleReady,
        Func<bool> focusActive,
        Func<bool> fullscreen,
        WorkBuddySilentClient? silentClient = null,
        IWorkBuddyCredentialStore? credStore = null,
        Func<bool>? isEnabled = null,
        Func<bool>? isAutoClaimEnabled = null,
        Func<bool>? isSilentMode = null,
        Action<bool>? setSilentMode = null,
        Action<bool>? setCheckinEnabled = null,
        bool ownsSilentClient = false)
    {
        _store = store;
        _post = post;
        _client = client;
        _silentClient = silentClient;
        _ownsSilentClient = ownsSilentClient;
        _credStore = credStore;
        _isDemoOrSnapshot = isDemoOrSnapshot;
        _utcNow = utcNow;
        _unlocked = unlocked;
        _netReady = netReady;
        _idleReady = idleReady;
        _focusActive = focusActive;
        _fullscreen = fullscreen;
        _isEnabled = isEnabled ?? (() => Features.On(Features.WorkBuddyCheckin));
        _isAutoClaimEnabled = isAutoClaimEnabled ?? (() => _isEnabled() && Features.On(Features.WorkBuddyAutoClaim));
        _isSilentMode = isSilentMode ?? (() => Features.On(Features.WorkBuddySilent));
        _setSilentMode = setSilentMode;
        _setCheckinEnabled = setCheckinEnabled;

        _statePath = Path.Combine(dataDir, "workbuddy-checkin.json");
        _timePath = Path.Combine(dataDir, "workbuddy-checkin-time.txt");
        _lockPath = Path.Combine(dataDir, "workbuddy-checkin.lock");

        _config = LoadConfig();
        _state = LoadState();
    }

    public bool Enabled => _isEnabled();
    public bool AutoClaimEnabled => _isAutoClaimEnabled();
    public bool SilentMode => _isSilentMode();
    public bool Running => Volatile.Read(ref _running) == 1;
    public bool BindingInProgress => Volatile.Read(ref _bindingCts) != null;
    public string BindStatus => _bindStatus;
    public WorkBuddyCheckinConfig Config => _config;
    public WorkBuddyCheckinState CurrentState => _state.Clone();
    public bool ClientAvailable => Launcher.ExePath(Source) != null;

    public WorkBuddySilentBindingInfo BindingInfo =>
        _silentClient?.GetBindingInfo(BindingInProgress)
        ?? new WorkBuddySilentBindingInfo(false, false, false, "", "", null, BindingInProgress);

    public (int StatusQueries, int ClaimRequests, int RefreshRequests, int AuthRequests) SilentRequestCounts =>
        _silentClient != null
            ? (_silentClient.StatusQueries, _silentClient.ClaimRequests, _silentClient.RefreshRequests, _silentClient.AuthRequests)
            : (0, 0, 0, 0);

    public string SourceSummary
    {
        get
        {
            var s = _state;
            var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
            if (s.Phase == WorkBuddyCheckinPhase.CorruptReadOnly)
                return "状态文件异常（只读核对模式）";

            if (s.LastRemoteQueryAtUtc is { } remoteAt && string.Equals(s.ActivityDate, today, StringComparison.Ordinal))
            {
                var t = (remoteAt + WorkBuddyCheckinEngine.BeijingOffset).ToString("HH:mm:ss");
                return _lastRunHitRemote
                    ? $"来源：远端服务端实查（北京时间 {t}）"
                    : $"来源：本地状态缓存（上次远端实查 {t}，本次未发起网络请求）";
            }

            if (string.Equals(s.LastClaimActivityDate, today, StringComparison.Ordinal) && s.LastClaimSubmittedAtUtc is { } subAt)
            {
                var t = (subAt + WorkBuddyCheckinEngine.BeijingOffset).ToString("HH:mm:ss");
                var ch = s.LastClaimChannel == "silent" ? "静默模式" : "桌面端";
                return $"来源：本地状态缓存（含今日 {t} {ch}提交记录，尚未进行远端查询）";
            }

            if (s.LastConfirmedAtUtc is { } cAt)
                return $"来源：本地状态缓存（{WorkBuddyCheckinEngine.FormatConfirmationTime(cAt)}）";

            return "来源：本地状态缓存（今日暂无服务端查询记录）";
        }
    }

    public string StatusSummary
    {
        get
        {
            var s = _state;
            var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
            if (s.Phase == WorkBuddyCheckinPhase.CorruptReadOnly)
                return $"状态文件损坏，已切换只读核对（{s.CorruptError ?? "格式无效"}）";
            if (!Enabled)
            {
                return s.LastConfirmedAtUtc is { } c
                    ? $"已关闭 · {WorkBuddyCheckinEngine.FormatConfirmationTime(c)}"
                    : "已关闭";
            }
            if (SilentMode && !BindingInfo.IsBound)
                return "静默模式未绑定腾讯账号 · 请先点击「绑定腾讯账号」";
            if (SilentMode && (BindingInfo.IsExpired || s.Phase == WorkBuddyCheckinPhase.PausedLogin) && s.ReasonCode != "login_required_pending_verify")
                return "腾讯账号授权已失效，请重新连接";
            if (s.Phase is WorkBuddyCheckinPhase.ConfirmedSuccess or WorkBuddyCheckinPhase.ConfirmedAlready
                && string.Equals(s.ActivityDate, today, StringComparison.Ordinal))
            {
                return $"{s.Detail} · {WorkBuddyCheckinEngine.FormatConfirmationTime(s.LastConfirmedAtUtc)}";
            }
            if (!string.IsNullOrWhiteSpace(s.Detail))
            {
                if (s.ReasonCode == "account_unverified" && s.ActivityDate == today)
                {
                    if (s.LastSource == "remote_api")
                    {
                        var subText = s.LastClaimSubmittedAtUtc is { } sub
                            ? $" · 已保留 {(sub + WorkBuddyCheckinEngine.BeijingOffset):HH:mm} 原提交"
                            : "";
                        return s.Detail + subText;
                    }
                    return $"今日已领取（WorkBuddy 页面） · {s.LastAttemptAtUtc?.ToLocalTime():HH:mm} 核对";
                }
                var confirm = s.LastConfirmedAtUtc is not null
                    ? $" · {WorkBuddyCheckinEngine.FormatConfirmationTime(s.LastConfirmedAtUtc)}"
                    : " · 今日无本机确认记录";
                return s.Detail + confirm;
            }
            return "等待检查 · 今日无本机执行记录";
        }
    }

    public void Tick()
    {
        if (Volatile.Read(ref _disposed) == 1 || !Enabled) return;
        Trigger(manual: false);
    }

    public void OnWake()
    {
        if (Volatile.Read(ref _disposed) == 1 || !Enabled) return;
        Trigger(manual: false);
    }

    public void CheckNow() => Trigger(manual: true);

    public bool OpenClient() => Launcher.Open(Source);

    public void SetSilentMode(bool silent)
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        if (!silent) CancelBind();
        CancelCurrentRun();
        _lastRunHitRemote = false;
        _setSilentMode?.Invoke(silent);
        _post(() => Changed?.Invoke());
    }

    public Task<(bool Ok, string Message)> StartBindAsync(Action<string>? onProgress = null) =>
        StartBindAsync(onProgress, url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose());

    // Supplies the shell hand-off independently so the real binding flow can
    // also be verified offline, without opening a browser.
    internal async Task<(bool Ok, string Message)> StartBindAsync(Action<string>? onProgress, Action<string> openAuthorizationPage)
    {
        CancellationTokenSource cts;
        lock (_operationGate)
        {
            if (Volatile.Read(ref _disposed) == 1 || _silentClient == null)
                return (false, "静默签到客户端未初始化");
            if (BindingInProgress) return (false, "已有授权流程正在进行");
            if (Running) return (false, "正在检查签到状态，请稍后再连接账号");
            cts = new CancellationTokenSource();
            Volatile.Write(ref _bindingCts, cts);
        }

        var bindingSaved = false;
        void Report(string text)
        {
            if (Volatile.Read(ref _disposed) == 1) return;
            _bindStatus = text;
            onProgress?.Invoke(text);
            _post(() => Changed?.Invoke());
        }

        try
        {
            cts.Token.ThrowIfCancellationRequested();
            Report("正在向腾讯授权端点申请登录链接…");
            cts.Token.ThrowIfCancellationRequested();
            var start = await _silentClient.StartAuthAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (!start.Success || string.IsNullOrWhiteSpace(start.State) || string.IsNullOrWhiteSpace(start.AuthUrl))
            {
                Report(start.Error ?? "无法发起腾讯登录授权");
                return (false, _bindStatus);
            }

            try
            {
                openAuthorizationPage(start.AuthUrl);
                App.Log("WorkBuddy 静默授权: 已打开腾讯登录页，等待用户完成授权");
            }
            catch (Exception ex)
            {
                // Shell errors can include the entire short-lived authorization URL.
                App.Log("WorkBuddy 静默授权: 打开浏览器失败 " + ex.GetType().Name);
                Report("无法打开登录页，请检查默认浏览器后重试");
                return (false, _bindStatus);
            }

            Report("已在浏览器打开腾讯登录页，等待您在页面完成授权…");
            var deadline = _utcNow() + WorkBuddySilentConstants.AuthPollMaxWait;

            while (!cts.IsCancellationRequested && _utcNow() < deadline)
            {
                await Task.Delay(WorkBuddySilentConstants.AuthPollInterval, cts.Token);
                var poll = await _silentClient.PollAuthOnceAsync(start.State, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (poll.Expired)
                {
                    Report(poll.Error ?? "授权会话已过期，请重新点击绑定");
                    return (false, _bindStatus);
                }
                if (poll.Success)
                {
                    Report("已收到授权回执，正在验证账号并加密保存…");
                    cts.Token.ThrowIfCancellationRequested();
                    var (ok, msg, _) = await _silentClient.CompleteAuthAndSaveAsync(start.State, poll, cts.Token);
                    if (!ok)
                    {
                        Report(msg);
                        return (false, msg);
                    }

                    bindingSaved = true;
                    var finalMsg = await ApplyBindAndVerifyReadOnlyAsync(cts.Token, msg);
                    Report(finalMsg);
                    return (true, finalMsg);
                }
            }

            cts.Token.ThrowIfCancellationRequested();
            Report("等待登录超时（10 分钟），请重新点击绑定");
            return (false, _bindStatus);
        }
        catch (OperationCanceledException)
        {
            var msg = bindingSaved ? "腾讯账号已绑定；签到状态核对已取消。" : "已取消腾讯账号授权";
            Report(msg);
            return (bindingSaved, msg);
        }
        catch (Exception ex)
        {
            App.Log("WorkBuddy 静默授权异常: " + ex.GetType().Name);
            var msg = bindingSaved ? "腾讯账号已绑定；暂时无法核对签到状态，请稍后检查。" : "授权暂时未完成，请稍后重试。";
            Report(msg);
            return (bindingSaved, msg);
        }
        finally
        {
            Interlocked.Exchange(ref _bindingCts, null)?.Dispose();
            DisposeOwnedSilentClientIfIdle();
            if (Volatile.Read(ref _disposed) == 0) _post(() => Changed?.Invoke());
        }
    }

    public void CancelBind()
    {
        var cts = Volatile.Read(ref _bindingCts);
        try { cts?.Cancel(); } catch { }
    }

    public bool DisconnectSilentAccount(out string message)
    {
        CancelBind();
        CancelCurrentRun();
        _lastRunHitRemote = false;

        var ok = WithExclusiveLock(() =>
        {
            var ids = new List<string>();
            if (_credStore?.Load().Credential is { CredentialId: { Length: > 0 } cid })
                ids.Add(cid);
            var res = _credStore?.Clear(ids) ?? LogoutOutcome.Removed;
            if (res == LogoutOutcome.Failed)
                return new(false, false, _state.Phase, "删除加密凭据失败，请关闭占用后重试", 0, 0, 0);

            var state = LoadState();
            state.AuthExpiredNotified = false;
            if (state.Phase == WorkBuddyCheckinPhase.PausedLogin)
            {
                state.Phase = WorkBuddyCheckinPhase.None;
                state.ReasonCode = "";
                state.Detail = "";
                state.NextRetryAtUtc = null;
                state.PreSubmitFailures = 0;
            }
            SaveState(state);
            _state = state;
            return new(true, false, state.Phase, "已断开腾讯静默授权绑定", 0, 0, 0);
        }, out var outcome);

        if (!ok)
        {
            message = "另一个 Qisland 实例正在运行检查，请稍后断开";
            return false;
        }
        message = outcome.Summary;
        if (outcome.Executed)
        {
            _bindStatus = message;
            _lastNotifiedSig = "";
            _post(() =>
            {
                _store.Remove(ActivityId);
                Changed?.Invoke();
            });
            App.Log("WorkBuddy 静默授权: 已断开绑定并清理凭据");
            return true;
        }
        return false;
    }

    private async Task<string> ApplyBindAndVerifyReadOnlyAsync(CancellationToken ct, string bindMsg)
    {
        ct.ThrowIfCancellationRequested();
        CancelCurrentRun();
        if (!SilentMode) _setSilentMode?.Invoke(true);
        if (!Enabled) _setCheckinEnabled?.Invoke(true);
        // Features.Changed uses Dispatcher.BeginInvoke. Let those callbacks
        // observe the binding guard even when the lock is busy or the status
        // completes synchronously. It must not enqueue a regular claim.
        await Task.Yield();
        ct.ThrowIfCancellationRequested();

        // Preference callbacks above stay on the caller's UI thread. The file
        // lock, ledger operations and async status query belong to a worker.
        var outcome = await Task.Run(() => VerifyBoundStatusAsync(ct, bindMsg), ct);
        ct.ThrowIfCancellationRequested();
        _lastNotifiedSig = "";
        _post(() =>
        {
            _store.Remove(ActivityId);
            Changed?.Invoke();
        });
        return outcome?.Summary ?? $"{bindMsg}（等待后台锁释放后核对状态）";
    }

    private async Task<WorkBuddyRunOutcome?> VerifyBoundStatusAsync(CancellationToken ct, string bindMsg)
    {
        try
        {
            using var checkinLock = OpenCheckinLock();
            ct.ThrowIfCancellationRequested();
            var state = LoadState();
            var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
            WorkBuddyCheckinEngine.RollDay(state, today, _config.Serialize(), preservePausedLogin: true);

            state.AuthExpiredNotified = false;
            if (state.Phase == WorkBuddyCheckinPhase.PausedLogin)
            {
                state.Phase = WorkBuddyCheckinPhase.None;
                state.ReasonCode = "";
                state.Detail = "";
                state.PreSubmitFailures = 0;
                state.NextRetryAtUtc = null;
            }

            if (state.Phase == WorkBuddyCheckinPhase.CorruptReadOnly)
                return new(false, false, state.Phase, $"{bindMsg}；本地签到状态异常，保持只读，未改写记录。", 0, 0, 0);
            if (_silentClient == null) return null;
            // The same exclusive lock spans the entire read and ledger
            // update. Binding never enters the claim path.
            var obs = await _silentClient.ReadTodayAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var now = _utcNow();
            if (WorkBuddyCheckinEngine.ActivityDay(now) != today)
                return new(false, false, state.Phase, $"{bindMsg}；签到日期已变化，请重新检查。", 1, 0, 0);
            WorkBuddyCheckinEngine.ApplyRemoteBindProbe(state, obs, today, now);
            if (!SaveState(state))
                return new(false, false, state.Phase, $"{bindMsg}；核对结果未保存，请稍后重新检查。", 1, 0, 0);
            _lastRunHitRemote = obs.IsRemote && obs.Status != WorkBuddyProbeStatus.TransientError;
            _state = LoadState();
            App.Log($"WorkBuddy 静默绑定核对: source={_state.LastSource} claim=0 -> {_state.Phase}");
            return new(true, false, _state.Phase, $"{bindMsg} · {_state.Detail}", 1, 0, 0);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public bool SetTime(string raw, out string message)
    {
        if (!WorkBuddyCheckinConfig.TryParseTime(raw, out var parsed))
        {
            message = "时间格式不对，请填 24 小时制 HH:mm（例如 09:00）";
            return false;
        }
        var cfg = new WorkBuddyCheckinConfig($"{parsed.Hours:00}:{parsed.Minutes:00}");
        Directory.CreateDirectory(Path.GetDirectoryName(_timePath)!);
        if (!AtomicFile.TryWrite(_timePath, Encoding.UTF8.GetBytes(cfg.Serialize() + "\n"), out var err))
        {
            message = "保存时间失败：" + (err ?? "无法写入");
            return false;
        }
        _config = cfg;
        message = $"已保存计划时间 {cfg.Serialize()}（北京时间）";
        _post(() => Changed?.Invoke());
        return true;
    }

    public void OnToggle()
    {
        if (!Enabled)
        {
            CancelBind();
            CancelCurrentRun();
            _post(() =>
            {
                _store.Remove(ActivityId);
                Changed?.Invoke();
            });
            return;
        }
        _post(() => Changed?.Invoke());
        Trigger(manual: false);
    }

    public WorkBuddyRunOutcome RunSynchronouslyForTest(bool manual)
    {
        var outcome = RunCore(manual, CancellationToken.None);
        _post(() => Changed?.Invoke());
        return outcome;
    }

    internal static int CheckFromCommandLine()
    {
        using var service = new WorkBuddyCheckinService(new ActivityStore(), _ => { });
        var outcome = service.RunCore(true, CancellationToken.None);
        return outcome.Phase switch
        {
            WorkBuddyCheckinPhase.ConfirmedSuccess or WorkBuddyCheckinPhase.ConfirmedAlready => 0,
            WorkBuddyCheckinPhase.PendingVerify => 2,
            _ => 1,
        };
    }

    private void Trigger(bool manual)
    {
        CancellationTokenSource previous;
        CancellationToken token;
        lock (_operationGate)
        {
            if (Volatile.Read(ref _disposed) == 1 || _isDemoOrSnapshot())
            {
                if (manual) App.Log("WorkBuddy 检查跳过(手动): 服务已停止或处于演示/截图模式");
                return;
            }
            if (!Enabled && !manual) return;
            // Binding may turn on the feature, which synchronously calls
            // OnToggle; it must not launch a normal check or claim.
            if (BindingInProgress)
            {
                if (manual) App.Log("WorkBuddy 检查跳过(手动): 账号授权或绑定核对正在进行");
                return;
            }
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                if (manual)
                {
                    App.Log("WorkBuddy 检查跳过(手动): 上一次检查仍在进行");
                    _post(() => Changed?.Invoke());
                }
                return;
            }
            var cts = new CancellationTokenSource();
            token = cts.Token;
            previous = Interlocked.Exchange(ref _runCts, cts);
        }
        try { previous.Cancel(); previous.Dispose(); } catch { }
        if (manual) App.Log("WorkBuddy 检查触发(手动): 开始读取状态");

        _ = Task.Run(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                RunCore(manual, token);
            }
            catch (OperationCanceledException)
            {
                if (manual) App.Log("WorkBuddy 检查跳过(手动): 检查已取消");
            }
            catch (Exception ex) { App.Log("WorkBuddy 签到: " + ex.Message); }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
                DisposeOwnedSilentClientIfIdle();
                if (Volatile.Read(ref _disposed) == 0) _post(() => Changed?.Invoke());
            }
        });
    }

    private WorkBuddyRunOutcome RunCore(bool manual, CancellationToken ct)
    {
        var silent = SilentMode;
        var prevRemoteAt = _state.LastRemoteQueryAtUtc;
        var env = new WorkBuddyEnvironment(
            UtcNow: _utcNow(),
            Enabled: Enabled,
            IsDemoOrSnapshot: _isDemoOrSnapshot(),
            SessionUnlocked: silent || _unlocked(),
            NetReady: _netReady(),
            IdleReady: silent || _idleReady(),
            FocusActive: !silent && _focusActive(),
            Fullscreen: !silent && _fullscreen(),
            Manual: manual,
            Silent: silent);

        var outcome = WorkBuddyCheckinEngine.ExecuteOnce(
            _config,
            env,
            LoadState,
            SaveState,
            action => WithExclusiveLock(action, out var lockedOutcome)
                ? lockedOutcome
                : new WorkBuddyRunOutcome(false, false, _state.Phase, "另一个 Qisland 实例正在处理，本次跳过", 0, 0, 0),
            _client,
            ct);

        _state = LoadState();
        _lastRunHitRemote = outcome.Executed
            && _state.LastSource == "remote_api"
            && _state.LastRemoteQueryAtUtc is { } nowRemoteAt
            && (prevRemoteAt == null || nowRemoteAt >= prevRemoteAt);

        if (outcome.Executed)
        {
            if (silent)
            {
                var (sq, cq, rq, _) = SilentRequestCounts;
                App.Log($"WorkBuddy 静默检查({(manual ? "手动" : "自动")}): source={(_state.LastSource.Length > 0 ? _state.LastSource : "-")} read={outcome.ReadCalls} reverify={outcome.ReverifyCalls} claim={outcome.ClaimCalls} http_status={sq} http_claim={cq} http_refresh={rq} -> {outcome.Phase} · {outcome.Summary}");
            }
            else
            {
                App.Log($"WorkBuddy 检查({(manual ? "手动" : "自动")}): read={outcome.ReadCalls} claim={outcome.ClaimCalls} -> {outcome.Phase} · {outcome.Summary}");
            }
            NotifyIfNeeded(outcome);
        }
        else if (manual)
        {
            if (silent && outcome.Phase is WorkBuddyCheckinPhase.ConfirmedSuccess or WorkBuddyCheckinPhase.ConfirmedAlready)
                App.Log($"WorkBuddy 静默检查跳过(手动): 命中本地缓存（{outcome.Phase}），本次未请求服务端 -> {outcome.Summary}");
            else
                App.Log($"WorkBuddy 检查跳过(手动): {outcome.Phase} · {outcome.Summary}");
        }
        return outcome;
    }

    private void NotifyIfNeeded(WorkBuddyRunOutcome outcome)
    {
        if (_isDemoOrSnapshot()) return;
        var silent = SilentMode;
        var isAuthExpired = outcome.Phase == WorkBuddyCheckinPhase.PausedLogin
            || (outcome.Phase == WorkBuddyCheckinPhase.PendingVerify && _state.ReasonCode == "login_required_pending_verify");

        if (silent && isAuthExpired)
        {
            var shouldNotify = false;
            WithExclusiveLock(() =>
            {
                var st = LoadState();
                if (!st.AuthExpiredNotified)
                {
                    st.AuthExpiredNotified = true;
                    SaveState(st);
                    _state = st;
                    shouldNotify = true;
                }
                return outcome;
            }, out _);
            if (!shouldNotify) return;
        }

        var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
        var sig = $"{today}:{outcome.Phase}:{outcome.Summary}";
        if (sig == _lastNotifiedSig) return;

        var (title, kind) = outcome.Phase switch
        {
            WorkBuddyCheckinPhase.ConfirmedSuccess => ("WorkBuddy 今日签到成功", ActivityKind.Done),
            WorkBuddyCheckinPhase.ConfirmedAlready => ("WorkBuddy 今日已领取", ActivityKind.Done),
            WorkBuddyCheckinPhase.PendingVerify when _state.ReasonCode == "account_unverified" =>
                (silent ? "WorkBuddy 远端已核对今日已领" : "WorkBuddy 页面显示今日已领取", ActivityKind.Done),
            WorkBuddyCheckinPhase.PendingVerify when _state.ReasonCode == "login_required_pending_verify" =>
                ("WorkBuddy 授权已失效（待核实已保留）", ActivityKind.Warning),
            WorkBuddyCheckinPhase.PendingVerify => ("WorkBuddy 签到结果待核实", ActivityKind.Warning),
            WorkBuddyCheckinPhase.PausedLogin => (silent ? "WorkBuddy 静默授权已失效" : "WorkBuddy 需先登录", ActivityKind.Warning),
            WorkBuddyCheckinPhase.PausedEnded => ("WorkBuddy 加油站活动已结束", ActivityKind.Info),
            WorkBuddyCheckinPhase.UnsupportedVersion => (silent ? "WorkBuddy 服务端状态异常（未提交）" : "WorkBuddy 当前版本暂不支持自动签到", ActivityKind.Warning),
            WorkBuddyCheckinPhase.PendingRuleVerification => (outcome.Summary.Contains("请打开", StringComparison.Ordinal) ? "WorkBuddy 请打开「Buddy 加油站」" : "WorkBuddy 自动签到待验证", ActivityKind.Info),
            WorkBuddyCheckinPhase.CorruptReadOnly => ("WorkBuddy 签到记录损坏（只读核对）", ActivityKind.Warning),
            _ => ("", ActivityKind.Info),
        };
        if (title.Length == 0) return;

        _lastNotifiedSig = sig;
        var body = silent
            ? (isAuthExpired ? "点击前往设置重新连接腾讯账号" : outcome.Summary + " · 点一下查看设置")
            : outcome.Summary + " · 点一下打开 WorkBuddy";
        _post(() => _store.Upsert(new IslandActivity(
            Id: ActivityId,
            Source: Source,
            Title: title,
            Body: body,
            Kind: kind,
            Priority: 28,
            DurationSeconds: 14,
            ResetTtl: true,
            Dispatch: Source)));
    }

    private WorkBuddyCheckinConfig LoadConfig()
    {
        try
        {
            return File.Exists(_timePath) ? WorkBuddyCheckinConfig.Parse(File.ReadAllText(_timePath, Encoding.UTF8)) : new();
        }
        catch { return new(); }
    }

    private WorkBuddyCheckinState LoadState()
    {
        try
        {
            if (!File.Exists(_statePath)) return new WorkBuddyCheckinState { ScheduledTime = _config.Serialize() };
            var st = WorkBuddyCheckinState.Parse(File.ReadAllText(_statePath, Encoding.UTF8));
            if (AutoClaimEnabled && st.Phase == WorkBuddyCheckinPhase.PendingRuleVerification
                && st.ReasonCode is "unverified_client" or "auto_claim_blocked" && st.LastClaimActivityDate != st.ActivityDate)
                st.Phase = WorkBuddyCheckinPhase.None;
            if (st.Phase == WorkBuddyCheckinPhase.PendingVerify
                && _inMemoryPendingAccount is { } pending
                && string.Equals(pending.ActivityDate, st.ActivityDate, StringComparison.Ordinal))
            {
                st.PendingAccountTag = pending.AccountTag;
            }
            return st;
        }
        catch (Exception ex)
        {
            return WorkBuddyCheckinState.Parse("invalid:" + ex.Message);
        }
    }

    private bool SaveState(WorkBuddyCheckinState state)
    {
        if (state.Phase == WorkBuddyCheckinPhase.CorruptReadOnly) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var bytes = Encoding.UTF8.GetBytes(state.Serialize());
            if (!AtomicFile.TryWrite(_statePath, bytes, out _)) return false;
            if (state.Phase == WorkBuddyCheckinPhase.PendingVerify)
                _inMemoryPendingAccount = (state.ActivityDate, state.PendingAccountTag);
            else
                _inMemoryPendingAccount = null;
            return true;
        }
        catch { return false; }
    }

    private bool WithExclusiveLock(Func<WorkBuddyRunOutcome> body, out WorkBuddyRunOutcome outcome)
    {
        outcome = default!;
        try
        {
            using var fs = OpenCheckinLock();
            outcome = body();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private FileStream OpenCheckinLock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_lockPath)!);
        return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void CancelCurrentRun()
    {
        try { _runCts.Cancel(); } catch { }
    }

    public void Dispose()
    {
        lock (_operationGate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        }
        CancelBind();
        CancelCurrentRun();
        try { _runCts.Dispose(); } catch { }
        DisposeOwnedSilentClientIfIdle();
    }

    private void DisposeOwnedSilentClientIfIdle()
    {
        // A canceled client still releases its semaphore in an async finally.
        // Dispose it only once both callers have unwound, without blocking WPF.
        if (_ownsSilentClient && Volatile.Read(ref _disposed) == 1 && !BindingInProgress && !Running &&
            Interlocked.Exchange(ref _ownedSilentClientDisposed, 1) == 0)
            _silentClient?.Dispose();
    }

    private static bool IsDesktopUnlocked()
    {
        try
        {
            var h = OpenInputDesktop(0, false, 0x0001 /*DESKTOP_READOBJECTS*/);
            if (h == IntPtr.Zero) return false;
            CloseDesktop(h);
            return true;
        }
        catch { return false; }
    }

    private static bool IsForegroundFullscreen()
    {
        try
        {
            var notify = SHQueryUserNotificationState(out var st) == 0 ? st : 0;
            return Native.ForegroundIsFullscreen(notify);
        }
        catch { return false; }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(IntPtr hDesktop);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    private delegate bool EnumProc(IntPtr h, IntPtr l);

    private static (IReadOnlyList<WorkBuddyOcrWindowCapture>? Windows, string? Error) CaptureWorkBuddyWindows(CancellationToken ct)
    {
        var targets = FindVisibleWorkBuddyWindows();
        if (targets.Count == 0)
        {
            var detail = Launcher.ExePath(Source) == null
                ? "未找到可读取的 WorkBuddy 窗口或客户端安装路径，请先打开 WorkBuddy"
                : "未检测到可见的 WorkBuddy 主窗口，请先打开 WorkBuddy 并进入「Buddy 加油站」面板再检查";
            return (null, detail);
        }

        var captures = new List<WorkBuddyOcrWindowCapture>(targets.Count);
        var hadInvalidSize = false;
        var hadBlankPixels = false;
        string? ocrError = null;

        foreach (var (hwnd, rect) in targets)
        {
            ct.ThrowIfCancellationRequested();
            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0)
            {
                hadInvalidSize = true;
                continue;
            }

            using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                try { PrintWindow(hwnd, hdc, 2 /*PW_RENDERFULLCONTENT*/); }
                finally { g.ReleaseHdc(hdc); }

                if (!HasVisiblePixels(bmp))
                {
                    if (Native.GetForegroundWindow() != hwnd)
                    {
                        hadBlankPixels = true;
                        continue;
                    }
                    g.CopyFromScreen(rect.Left, rect.Top, 0, 0, bmp.Size);
                }
            }

            if (!HasVisiblePixels(bmp))
            {
                hadBlankPixels = true;
                continue;
            }

            try
            {
                var lines = RecognizeBitmap(bmp, ct);
                captures.Add(new WorkBuddyOcrWindowCapture(lines, w, h));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ocrError ??= "Windows OCR 识别失败：" + ex.Message;
            }
        }

        if (captures.Count > 0)
            return (captures, null);
        if (ocrError != null)
            return (null, ocrError);
        if (hadBlankPixels)
            return (null, "WorkBuddy 窗口当前未在前台或内容未渲染，请把它切到前台展示「Buddy 加油站」后再检查");
        if (hadInvalidSize)
            return (null, "WorkBuddy 窗口尺寸异常，暂时无法识别");
        return (null, "WorkBuddy 窗口截图为空，暂无法识别状态");
    }

    internal static IReadOnlyList<WorkBuddyOcrLine> RecognizeBitmap(System.Drawing.Bitmap bmp, CancellationToken ct)
    {
        var eng = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN")) ?? OcrEngine.TryCreateFromUserProfileLanguages();
        if (eng == null)
            throw new InvalidOperationException("系统未安装简体中文 OCR 语言包");

        var data = bmp.LockBits(
            new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        byte[] bytes;
        try
        {
            var rowBytes = bmp.Width * 4;
            bytes = new byte[rowBytes * bmp.Height];
            for (var y = 0; y < bmp.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bytes, y * rowBytes, rowBytes);
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        using var sb = SoftwareBitmap.CreateCopyFromBuffer(
            bytes.AsBuffer(),
            BitmapPixelFormat.Bgra8,
            bmp.Width,
            bmp.Height,
            BitmapAlphaMode.Premultiplied);
        var res = eng.RecognizeAsync(sb).AsTask(ct).GetAwaiter().GetResult();
        var list = new List<WorkBuddyOcrLine>(res.Lines.Count);
        foreach (var line in res.Lines)
        {
            if (line.Words.Count == 0)
            {
                list.Add(new(line.Text));
                continue;
            }
            var minX = double.MaxValue;
            var minY = double.MaxValue;
            var maxX = double.MinValue;
            var maxY = double.MinValue;
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }
            list.Add(new(
                line.Text,
                (int)Math.Round(minX),
                (int)Math.Round(minY),
                (int)Math.Round(Math.Max(0, maxX - minX)),
                (int)Math.Round(Math.Max(0, maxY - minY))));
        }
        return list;
    }

    private static List<(IntPtr Hwnd, Native.RECT Rect)> FindVisibleWorkBuddyWindows()
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("WorkBuddy"))
            using (p) pids.Add((uint)p.Id);
        var list = new List<(IntPtr Hwnd, Native.RECT Rect)>();
        if (pids.Count == 0) return list;

        // 按系统 Z-order 保留所有可见且尺寸足够的 WorkBuddy 顶层/弹窗窗口，避免忽略独立弹窗或无标题模态窗
        EnumWindows((h, _) =>
        {
            if (list.Count >= 4) return false;
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(h) || IsIconic(h))
                return true;
            if (!GetWindowRect(h, out var r)) return true;
            var w = r.Right - r.Left;
            var height = r.Bottom - r.Top;
            var area = (long)w * height;
            if (w >= 240 && height >= 200 && area >= 48_000)
                list.Add((h, r));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static bool HasVisiblePixels(System.Drawing.Bitmap bmp)
    {
        if (bmp.Width < 16 || bmp.Height < 16) return false;
        var first = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
        for (var iy = 1; iy <= 10; iy++)
        {
            var y = bmp.Height * iy / 11;
            for (var ix = 1; ix <= 10; ix++)
            {
                var x = bmp.Width * ix / 11;
                var c = bmp.GetPixel(x, y);
                if (c.R != 0 || c.G != 0 || c.B != 0)
                {
                    if (c.R != first.R || c.G != first.G || c.B != first.B)
                        return true;
                }
            }
        }
        return false;
    }
}

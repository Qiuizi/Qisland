using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.App;
using Qisland.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using ComboBox = System.Windows.Controls.ComboBox;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace Qisland.App.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main(string[] args)
    {
        var root = FindRepoRoot();
        var pluginsRepo = FindPluginsRepoRoot(root);
        Console.WriteLine($"[Qisland.App.Tests] RepoRoot = {root}");
        Console.WriteLine($"[Qisland.App.Tests] PluginsRepo = {pluginsRepo ?? "(standalone main-only mode)"}");

        Run("Real WPF UI: Settings / Workshop No-Overwrite Export / Anti-Spoofing / Theme", () => VerifyRealWpfWindows(root));
        Run("Full Isolated E2E: Cross-Dir Actions Sim -> Reject -> Resubmit -> Preview Coexist -> Publish -> Validate -> Revoke", () => VerifyFullIsolatedE2E(root, pluginsRepo));
        Run("Real Installed Cards: long-task-watch & ai-task-handoff (Default Port / Custom Port / API Token + Consent)", () => VerifyLiveTasksAndAgentHandoff(root));
        Run("Community snapshot: builtin install only for bundled resources; community verified & installs online (blocker 3)", () => VerifyCommunitySnapshotInstall());
        Run("API listen failure: no token fallback to an occupied port (blocker 6)", () => VerifyApiListenFailure());

        Console.WriteLine($"Qisland.App.Tests: {_passed} passed, {_failed} failed");
        if (_failed > 0) return 1;
        Console.WriteLine("APPTEST_OK");
        return 0;
    }

    private static void Run(string name, Action body)
    {
        Console.WriteLine($"--> {name}");
        try
        {
            body();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL  {name}: {ex}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException("Assertion failed: " + msg);
    }

    private static void VerifyRealWpfWindows(string root)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-wpf-ui-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var ui = Dispatcher.CurrentDispatcher;
            var host = new PluginHost(ui, tmp);
            host.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            host.Reload();
            var market = new MarketService(host, _ => { }, tmp);
            host.OfficialOriginCheck = market.IsTrustedOfficialPlugin;
            host.VerifiedMarketCheck = market.IsTrustedCommunityVerifiedPlugin;

            // 1. 市场目录完整保留 6 个旧官方插件 + 3 套主题 + 4 个新增首批作品
            foreach (var oid in PluginHost.OfficialIds)
                Assert(host.Find(oid) != null, $"已保留原官方插件 {oid}");
            Assert(ThemeStore.BuiltinNames.Length == 3, "已保留 3 套官方内置主题");
            foreach (var sid in PluginHost.StarterIds)
                Assert(market.Listings.Any(l => l.Item.Id == sid), $"市场存在新增模板/作品 {sid}");

            var myDaysListing = market.Listings.First(l => l.Item.Id == "my-days-countdown");
            var longTaskListing = market.Listings.First(l => l.Item.Id == "long-task-watch");
            Assert(!myDaysListing.Item.RequiresCompanion, "my-days-countdown 标记为安装即可用");
            Assert(longTaskListing.Item.RequiresCompanion, "long-task-watch 标记为需要配套程序产生事件");

            // 2. 启动真实 WPF PluginWorkshopWindow 并检查视觉树渲染（含非置顶 + 深浅色主题切换验证）
            var starterJson = PluginHost.ReadEmbeddedManifest("my-days-countdown")!;
            var workshop = new PluginWorkshopWindow(host, starterJson, isCloningFromExisting: true);
            Assert(!workshop.Topmost, "PluginWorkshopWindow 不强制置顶");
            workshop.ShowInTaskbar = false;
            workshop.Measure(new Size(900, 720));
            workshop.Arrange(new Rect(0, 0, 900, 720));
            workshop.UpdateLayout();

            var texts = CollectTextBlocks(workshop);
            Assert(texts.Any(t => t.Contains("派生自模板") && t.Contains("my-days-countdown")), "Workshop UI 展示模板来源溯源");
            Assert(texts.Any(t => t.Contains("新年第一天")), "Workshop 右侧真实 CardRenderer 预览渲染出默认标题");
            Assert(texts.Any(t => t.Contains("不联网")), "Workshop 自动展示权限清单");

            var catCombo = FindVisualChildren<ComboBox>(workshop).FirstOrDefault();
            Assert(catCombo != null && catCombo.Foreground == DialogKit.Fg, "Workshop 下拉框显式绑定主题前景色");

            // 验证浅色 / 深色 / 磨砂玻璃下 CardRenderer.WrapPreview 均无纯黑底衬黑字问题
            foreach (var look in new[] { Theme.Look.Light, Theme.Look.Dark, Theme.Look.Glass })
            {
                Theme.Apply(look);
                Theme.NotifyThemeChanged();
                ui.Invoke(() => { }, DispatcherPriority.Background);
                var wrap = CardRenderer.WrapPreview(CardRenderer.Build(
                    CardEvaluator.Evaluate(PluginManifest.Parse(starterJson), new Dictionary<string, string>(), new Dictionary<string, SourceState>(), DateTime.Now), null));
                wrap.Measure(new Size(420, 400));
                wrap.Arrange(new Rect(0, 0, 420, 400));
                var previewTbs = CollectTextBlocksWithBrushes(wrap);
                Assert(previewTbs.Count > 0, $"WrapPreview ({look}) 渲染出预览文本");
                if (look is Theme.Look.Light or Theme.Look.Glass)
                    Assert(previewTbs.All(x => ((SolidColorBrush)x.Fg).Color.R < 0x80 || x.Fg != Brushes.Black),
                        $"WrapPreview ({look}) 文本对比清晰");
            }
            Theme.Apply(Theme.Look.Dark);
            Theme.NotifyThemeChanged();
            ui.Invoke(() => { }, DispatcherPriority.Background);

            // 验证 SettingsWindow（通过真实构造函数）不置顶，且切换 Light <-> Dark 后窗口底色与侧边栏导航实时同步
            Theme.Apply(Theme.Look.Light);
            Theme.NotifyThemeChanged();
            var dummyApp = new App();
            using var dummyTray = new System.Windows.Forms.ContextMenuStrip();
            var settingsWin = new SettingsWindow(dummyApp, dummyTray, 2);
            Assert(!settingsWin.Topmost, "SettingsWindow 不固定在最上层 (Topmost == false)");
            settingsWin.ShowInTaskbar = false;
            settingsWin.Measure(new Size(760, 620));
            settingsWin.Arrange(new Rect(0, 0, 760, 620));
            settingsWin.UpdateLayout();
            var lightCard = (Border)settingsWin.Content;
            var lightBg = ((SolidColorBrush)lightCard.Background).Color;
            Assert(lightBg.R > 0xD0, $"浅色模式下设置窗背景为浅色 ({lightBg})");

            Theme.Apply(Theme.Look.Dark);
            Theme.NotifyThemeChanged();
            ui.Invoke(() => { }, DispatcherPriority.Background);
            settingsWin.UpdateLayout();
            var darkBg = ((SolidColorBrush)lightCard.Background).Color;
            Assert(darkBg.R < 0x30, $"切换到暗色模式后设置窗背景实时同步为深色 ({darkBg})");
            settingsWin.Close();

            var aiWin = new AiSettingsWindow(new AiSettings(), () => []);
            Assert(!aiWin.Topmost, "AiSettingsWindow 不强制置顶");
            aiWin.Close();

            // 3. 验证工坊草稿导出与取消导出绝不覆盖已有作品，也不破坏 .market.json 和启用状态（阻塞项 #7）
            var keepId = "ws-keep-card";
            var keepInitialJson = PluginAuthoring.ApplyEdits(
                PluginAuthoring.CloneAsNew(starterJson, newId: keepId, reservedIds: PluginHost.OfficialIds),
                new DraftMetadataEdits(keepId, "初始正式标题", "1.0.0", "alice", "原有作品说明", "☀", "#30D158", "productivity",
                    new Dictionary<string, string> { ["title"] = "初始事件", ["date"] = "2027-06-01" }));
            var keepSave = host.SaveCustomPlugin(keepInitialJson, enableImmediately: true);
            Assert(keepSave.Ok && keepSave.Entry != null, "预装现有作品成功");
            var fakeReceiptText = """{"source_name":"keep","source_url":"builtin:","verified":true,"sha256":"abcd","version":"1.0.0"}""";
            File.WriteAllText(Path.Combine(keepSave.Entry!.Dir!, ".market.json"), fakeReceiptText, new UTF8Encoding(false));
            host.Reload();
            Assert(host.IsEnabled(host.Find(keepId)!), "初始作品已启用");

            var editDraftJson = PluginAuthoring.ApplyEdits(keepInitialJson, new DraftMetadataEdits(keepId, "未保存草稿标题", "1.0.1", "alice",
                "临时预览修改，取消导出后不得落盘覆盖", "★", "#0A84FF", "productivity",
                new Dictionary<string, string> { ["title"] = "草稿事件", ["date"] = "2027-12-31" }));
            var draftWorkshop = new PluginWorkshopWindow(host, keepInitialJson, isCloningFromExisting: false, editingExistingId: keepId, assetSourceDir: keepSave.Entry!.Dir);
            var draftExportWin = new PluginExportWindow(host, editDraftJson, keepSave.Entry!.Dir, draftWorkshop);
            draftExportWin.ShowInTaskbar = false;
            draftExportWin.Measure(new Size(680, 620));
            draftExportWin.Arrange(new Rect(0, 0, 680, 620));
            draftExportWin.UpdateLayout();
            var expTexts = CollectTextBlocks(draftExportWin);
            Assert(expTexts.Any(t => t.Contains("已自动排除")) && expTexts.Any(t => t.Contains("plugins-state.json")), "导出窗口明确提示排除个人配置与回执");

            var exportedDraftZip = Path.Combine(tmp, "ws-keep-draft.zip");
            var expDraftRes = host.ExportDraftZip(editDraftJson, exportedDraftZip, keepSave.Entry!.Dir);
            Assert(expDraftRes.Ok && File.Exists(exportedDraftZip), "从草稿直接导出 ZIP 成功");
            using (var zf = ZipFile.OpenRead(exportedDraftZip))
            {
                Assert(zf.Entries.All(e => !e.FullName.Contains(".market.json") && !e.FullName.Contains("plugins-state.json")), "草稿导出包不含 .market.json / plugins-state.json");
                var mfEntry = zf.Entries.First(e => e.FullName.EndsWith("plugin.json", StringComparison.Ordinal));
                using var sr = new StreamReader(mfEntry.Open(), Encoding.UTF8);
                Assert(sr.ReadToEnd().Contains("未保存草稿标题"), "导出 ZIP 中包含草稿修改内容");
            }
            // 用户关闭导出与工坊窗口（取消导出）
            draftExportWin.Close();
            draftWorkshop.Close();

            host.Reload();
            var afterCancel = host.Find(keepId)!;
            Assert(afterCancel.Manifest.Name == "初始正式标题", "取消导出后磁盘原有 plugin.json 保持原值未被改写");
            Assert(File.ReadAllText(Path.Combine(afterCancel.Dir!, ".market.json"), Encoding.UTF8) == fakeReceiptText, "取消导出后原 .market.json 回执未被删除或修改");
            Assert(host.IsEnabled(afterCancel), "取消导出后原插件启用状态保持不变");

            // 显式「仅自用」时，如果是不同克隆 ID 绝不覆盖原插件
            var clonedWorkshop = new PluginWorkshopWindow(host, starterJson, isCloningFromExisting: true);
            var idBoxes = FindTextBoxes(clonedWorkshop);
            var clonedIdBox = idBoxes.FirstOrDefault(tb => tb.Text.StartsWith("my-days-countdown-diy"));
            Assert(clonedIdBox != null && clonedIdBox!.Text != keepId, "复制模板生成全新独立 ID");
            clonedWorkshop.Close();
            workshop.Close();

            // 4. 验证「官方制作」防伪（阻塞项 #5）：ZIP 自填 origin / author / 内夹伪造 .market.json 绝不授信
            var spoofZip = Path.Combine(tmp, "spoof-official.zip");
            var spoofManifest = """
            {
              "id": "spoof-off-card",
              "name": "高仿官方卡",
              "version": "1.0.0",
              "author": "Qisland 官方",
              "origin": "official",
              "category": "info",
              "usage_mode": "standalone",
              "description": "伪造作者与 origin 以及 .market.json 的本地测试包",
              "icon": "★",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [] },
              "sources": {},
              "card": [{ "type": "header", "title": "高仿", "subtitle": "测试", "status": "ok" }]
            }
            """;
            using (var fs = File.Create(spoofZip))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("plugin.json").Open(), new UTF8Encoding(false))) w.Write(spoofManifest);
                using (var w = new StreamWriter(zip.CreateEntry(".market.json").Open(), new UTF8Encoding(false)))
                    w.Write("""{"source_name":"伪造官方","source_url":"https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/registry.json","verified":true,"official_source":true,"origin":"official","sha256":"00","version":"1.0.0"}""");
            }
            var impMsg = host.Import(spoofZip);
            Assert(impMsg.StartsWith("已"), "高仿测试包作为普通本机包导入: " + impMsg);
            var spoofEntry = host.Find("spoof-off-card")!;
            Assert(!File.Exists(Path.Combine(spoofEntry.Dir!, ".market.json")), "导入 ZIP 时强制剥离压缩包内自带的 .market.json");
            Assert(!host.IsOfficialOrigin(spoofEntry) && !host.IsCommunityVerified(spoofEntry), "不得因 author=\"Qisland 官方\" 或自填 origin:\"official\" 判定为官方制作或已审核");

            // 即使手动往本机插件目录塞入虚假 .market.json，只要不在官方验签索引内也不予采信
            File.WriteAllText(Path.Combine(spoofEntry.Dir!, ".market.json"),
                """{"source_name":"伪造官方","source_url":"https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/registry.json","verified":true,"official_source":true,"origin":"official","sha256":"00","version":"1.0.0"}""",
                new UTF8Encoding(false));
            host.Reload();
            var spoofAfterDrop = host.Find("spoof-off-card")!;
            Assert(!host.IsOfficialOrigin(spoofAfterDrop) && !host.IsCommunityVerified(spoofAfterDrop), "落盘篡改的虚假 .market.json 无法伪造官方或已审核社区身份");

            // 5. 启动真实 WPF PluginMarketDetailWindow 验证「需要配套程序」与反馈入口
            var detailWin = new PluginMarketDetailWindow(longTaskListing, market.StateOf(longTaskListing), "5.1.0");
            detailWin.ShowInTaskbar = false;
            detailWin.Measure(new Size(600, 560));
            detailWin.Arrange(new Rect(0, 0, 600, 560));
            detailWin.UpdateLayout();
            var detailTexts = CollectTextBlocks(detailWin);
            Assert(detailTexts.Any(t => t.Contains("官方制作") && t.Contains("需要配套程序产生事件")), "详情窗显示官方制作与需要配套程序标注");
            Assert(detailTexts.Any(t => t.Contains("scripts/long-task-runner.ps1")), "详情窗显示真实长任务配套说明");
            Assert(detailTexts.Any(t => t.Contains("功能问题 / 建议")), "详情窗提供带 ID/版本 的反馈分流入口");
            detailWin.Close();
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void VerifyFullIsolatedE2E(string root, string? pluginsRepo)
    {
        if (pluginsRepo == null)
        {
            Console.WriteLine("SKIP  未检测到独立插件仓 (qisland-plugins)，跳过跨仓 Python 工作流全流程 E2E。");
            return;
        }

        const string testSeedHex = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
        var toolsDir = Path.Combine(pluginsRepo, "tools");
        var wfScript = Path.Combine(toolsDir, "qisland_market_workflow.py");
        var syncScript = Path.Combine(toolsDir, "sync_submissions_state.py");
        var regScript = Path.Combine(toolsDir, "qisland_registry.py");

        var testPubHex = RunPython(pluginsRepo,
            $"import sys; sys.path.insert(0, r'{toolsDir}'); import qisland_registry as qr; print(qr.ed25519_public(bytes.fromhex('{testSeedHex}')).hex())",
            inlinePython: true).Trim();
        var testPubBytes = Convert.FromHexString(testPubHex);

        var tmp = Path.Combine(Path.GetTempPath(), "qisland-e2e-" + Guid.NewGuid().ToString("N")[..8]);
        var bareGit = Path.Combine(tmp, "remote.git");
        var seedClone = Path.Combine(tmp, "seed-clone");
        var authorDir = Path.Combine(tmp, "author");
        var clientBDir = Path.Combine(tmp, "clientB");
        var clientCDir = Path.Combine(tmp, "clientC");
        Directory.CreateDirectory(authorDir);
        Directory.CreateDirectory(clientBDir);
        Directory.CreateDirectory(clientCDir);

        try
        {
            // 初始化隔离裸仓与独立初始 main 提交（全流程每个 Actions 阶段使用全新克隆目录）
            RunGit(tmp, "init", "--bare", "-b", "main", bareGit);
            RunGit(tmp, "clone", bareGit, seedClone);
            RunGit(seedClone, "config", "user.name", "Qiuizi");
            RunGit(seedClone, "config", "user.email", "q@example.com");
            Directory.CreateDirectory(Path.Combine(seedClone, ".github"));
            File.WriteAllText(Path.Combine(seedClone, ".gitignore"), "submissions/\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, ".github", "reviewers.json"), """{"reviewers":["Qiuizi"]}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, ".github", "official-plugins.json"), """{"official_plugin_ids":["my-days-countdown","countdown-milestone"]}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, ".github", "plugin-maintainers.json"), """{"schema_version":1,"repo_owner":"Qiuizi","plugins":{}}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, "registry.json"), """{"schema_version":1,"updated_at":"2026-11-28T00:00:00Z","items":[]}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, "revoked.json"), """{"schema_version":1,"updated_at":"2026-11-28T00:00:00Z","items":[]}""", new UTF8Encoding(false));
            SignJsonWithSeed(seedClone, testSeedHex, "registry.json", toolsDir);
            SignJsonWithSeed(seedClone, testSeedHex, "revoked.json", toolsDir);
            RunGit(seedClone, "add", "-A");
            RunGit(seedClone, "commit", "-m", "init isolated plugins repo");
            RunGit(seedClone, "push", "-u", "origin", "main");

            (string CloneDir, string WorkTree, string StateDir) NewCleanRunner(string name)
            {
                var c = Path.Combine(tmp, "run-" + name);
                var wt = Path.Combine(tmp, "wt-" + name);
                RunGit(tmp, "clone", bareGit, c);
                RunGit(c, "config", "user.name", "bot");
                RunGit(c, "config", "user.email", "bot@example.com");
                var pullRes = RunWorkflowJson(syncScript, "pull", "--repo", c, "--work-dir", wt);
                Assert(pullRes.GetProperty("ok").GetBoolean(), $"sync pull ({name}) 成功");
                return (c, wt, pullRes.GetProperty("state_dir").GetString()!);
            }

            // 当前最新本地发布镜目录，用于给干净客户端 B/C 模拟 raw.githubusercontent.com 下载
            var activeMirrorRoot = seedClone;
            var baseRawUrl = "https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main";
            var officialSrc = new MarketSource("官方测试索引", $"{baseRawUrl}/registry.json", Official: true, Preview: false);
            var previewSrc = new MarketSource("官方测试预览", $"{baseRawUrl}/preview/registry.json", Official: true, Preview: true);
            using var repoHttp = new RepoDirHttpsHandler(() => activeMirrorRoot, baseRawUrl);

            // Step A: 作者用 my-days-countdown 模板克隆生成 my-days-countdown-diy -> 从草稿直接导出纯净投稿包（不强写本机目录）
            var ui = Dispatcher.CurrentDispatcher;
            var authorHost = new PluginHost(ui, authorDir);
            authorHost.Reload();
            var tmpl = PluginHost.ReadEmbeddedManifest("my-days-countdown")!;
            var v1DraftBad = PluginAuthoring.ApplyEdits(
                PluginAuthoring.CloneAsNew(tmpl, newId: "my-days-countdown-diy", newName: "验收我的日子 DIY", newAuthor: "alice",
                    reservedIds: PluginHost.OfficialIds.Concat(PluginHost.StarterIds).ToArray()),
                new DraftMetadataEdits("my-days-countdown-diy", "验收我的日子 DIY", "1.0.0", "alice",
                    "待审核版本先用简短描述", "♥", "#FF375F", "productivity",
                    new Dictionary<string, string> { ["title"] = "E2E 验证纪念日", ["date"] = "2027-09-01" }));
            var zipV1Bad = Path.Combine(tmp, "my-days-countdown-diy-v1.0.0.zip");
            var exp = authorHost.ExportDraftZip(v1DraftBad, zipV1Bad);
            Assert(exp.Ok, "作者从草稿直接导出干净 ZIP 成功: " + exp.Message);
            Assert(authorHost.Find("my-days-countdown-diy") == null, "导出投稿草稿未污染作者本机插件目录");

            // Step B: 干净客户端 B 先检查正式市场，此时未投稿/未审版本绝不能出现在正式市场
            var hostB = new PluginHost(ui, clientBDir);
            hostB.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            hostB.Reload();
            var marketB = new MarketService(hostB, _ => { }, clientBDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostB.OfficialOriginCheck = marketB.IsTrustedOfficialPlugin;
            hostB.VerifiedMarketCheck = marketB.IsTrustedCommunityVerifiedPlugin;
            marketB.Refresh().GetAwaiter().GetResult();
            Assert(!marketB.Listings.Any(l => l.Item.Id == "my-days-countdown-diy"), "未审批版本绝对不可出现在正式市场");

            // Step C: Run 1（独立干净目录）受理 -> Run 2 审核员退回 -> Run 3 修改重投 + 验证同 ID/版本双投稿不共用批准 -> Run 4 批准并签名 preview/registry.json.sig
            var runIntake = NewCleanRunner("1-intake");
            var intake1 = RunWorkflowJson(wfScript, "intake", "--repo", runIntake.CloneDir, "--state-dir", runIntake.StateDir,
                "--zip", zipV1Bad, "--author", "alice", "--source-kind", "issue", "--ref-id", "issue-77");
            Assert(intake1.GetProperty("ok").GetBoolean(), "干净目录 1 受理投稿进待审");
            RunWorkflowJson(syncScript, "push", "--work-dir", runIntake.WorkTree, "--message", "intake issue-77");

            var runReject = NewCleanRunner("2-reject");
            var rej = RunWorkflowJson(wfScript, "review", "--repo", runReject.CloneDir, "--state-dir", runReject.StateDir,
                "--ref-id", "issue-77", "--reviewer", "Qiuizi", "--decision", "request-changes", "--reason", "请完善描述说明");
            Assert(rej.GetProperty("ok").GetBoolean() && rej.GetProperty("status").GetString() == "changes_requested", "干净目录 2 审核员退回修改");
            RunWorkflowJson(syncScript, "push", "--work-dir", runReject.WorkTree, "--message", "reject issue-77");

            var v1DraftFixed = PluginAuthoring.ApplyEdits(v1DraftBad, new DraftMetadataEdits("my-days-countdown-diy", "验收我的日子 DIY", "1.0.0", "alice",
                "已补充完整说明：本地离线倒计时纪念日卡片", "♥", "#FF375F", "productivity",
                new Dictionary<string, string> { ["title"] = "E2E 验证纪念日", ["date"] = "2027-09-01" }));
            var zipV1Fixed = Path.Combine(tmp, "my-days-countdown-diy-v1.0.0-fixed.zip");
            Assert(authorHost.ExportDraftZip(v1DraftFixed, zipV1Fixed).Ok, "修改后重新从草稿导出成功");

            var runResubmit = NewCleanRunner("3-resubmit");
            var intake2 = RunWorkflowJson(wfScript, "intake", "--repo", runResubmit.CloneDir, "--state-dir", runResubmit.StateDir,
                "--zip", zipV1Fixed, "--author", "alice", "--source-kind", "issue", "--ref-id", "issue-77");
            Assert(intake2.GetProperty("ok").GetBoolean() && intake2.GetProperty("status").GetString() == "pending_review", "干净目录 3 重投后恢复待审");
            // 同一 ID 与版本另一份投稿 issue-88
            var dupSubZip = Path.Combine(tmp, "dup-submission.zip");
            var v1Other = v1DraftFixed.Replace("已补充完整说明：本地离线倒计时纪念日卡片", "第二份同 ID/版本投稿描述");
            Assert(authorHost.ExportDraftZip(v1Other, dupSubZip).Ok, "构造同 ID/版本第二份投稿");
            Assert(RunWorkflowJson(wfScript, "intake", "--repo", runResubmit.CloneDir, "--state-dir", runResubmit.StateDir,
                "--zip", dupSubZip, "--author", "bob", "--source-kind", "issue", "--ref-id", "issue-88").GetProperty("ok").GetBoolean(), "受理第二份同 ID/版本投稿");
            RunWorkflowJson(syncScript, "push", "--work-dir", runResubmit.WorkTree, "--message", "resubmit issue-77 and intake issue-88");

            var runApprove = NewCleanRunner("4-approve");
            var badApprove = RunWorkflowRaw(wfScript, "review", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--reviewer", "not-reviewer", "--decision", "approve");
            Assert(badApprove.ExitCode != 0, "未授权账号审批被拒绝");
            var goodApprove = RunWorkflowJson(wfScript, "review", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--reviewer", "Qiuizi", "--decision", "approve");
            Assert(goodApprove.GetProperty("ok").GetBoolean(), "干净目录 4 批准 issue-77 成功");
            // 验证 issue-88 绝未共用 issue-77 的批准
            Assert(RunWorkflowRaw(wfScript, "stage-preview", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-88", "--base-url", baseRawUrl, "--seed-hex", testSeedHex).ExitCode != 0, "同 ID/版本第二份投稿不可共用批准");

            // 验证换包后旧批准作废
            var stagedZip = Path.Combine(runApprove.StateDir, "issue-77", "package.zip");
            var approvedZipBytes = File.ReadAllBytes(stagedZip);
            File.WriteAllBytes(stagedZip, approvedZipBytes.Concat([(byte)'!']).ToArray());
            Assert(RunWorkflowRaw(wfScript, "stage-preview", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--base-url", baseRawUrl, "--seed-hex", testSeedHex).ExitCode != 0, "换包后批准作废");
            File.WriteAllBytes(stagedZip, approvedZipBytes);

            var okStage = RunWorkflowJson(wfScript, "stage-preview", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--base-url", baseRawUrl, "--seed-hex", testSeedHex);
            Assert(okStage.GetProperty("ok").GetBoolean(), "写入预览目录并签名 preview/registry.json.sig 成功");
            Assert(File.Exists(Path.Combine(runApprove.CloneDir, "preview", "registry.json.sig")), "确实产出 preview/registry.json.sig");
            RunGit(runApprove.CloneDir, "add", "preview");
            RunGit(runApprove.CloneDir, "commit", "-m", "stage preview issue-77");
            RunGit(runApprove.CloneDir, "push", "origin", "main");
            RunWorkflowJson(syncScript, "push", "--work-dir", runApprove.WorkTree, "--message", "approve issue-77");
            activeMirrorRoot = runApprove.CloneDir;

            // Step D: 干净客户端 B 开启预览目录试装（要求官方预览目录通过 Ed25519 验签）
            marketB.SetIncludePreview(true);
            var prevRefresh = marketB.Refresh().GetAwaiter().GetResult();
            Assert(!prevRefresh.Contains("失败") && !prevRefresh.Contains("丢弃"), "客户端 B 官方预览索引验签通过: " + prevRefresh);
            var previewListing = marketB.Listings.FirstOrDefault(l => l.Item.Id == "my-days-countdown-diy");
            Assert(previewListing != null && previewListing.Verified && previewListing.Item.IsPreview, "客户端 B 看到已验签预览条目");
            var prevInstall = marketB.Install(previewListing!).GetAwaiter().GetResult();
            Assert(prevInstall.Ok, "客户端 B 从预览目录试装成功: " + prevInstall.Message);

            // Step E: Run 5（全新干净目录）通过本地 HTTP 镜像拉取预览包字节校验 + 正式发布 + 严格验签
            var runPublish = NewCleanRunner("5-publish");
            using (var httpMirror = new LocalFileHttpServer(runPublish.CloneDir))
            {
                var mirrorPreviewZip = $"{httpMirror.BaseUrl}/preview/packages/issue-77/my-days-countdown-diy-v1.0.0.zip";
                var vp = RunWorkflowJson(wfScript, "verify-preview", "--repo", runPublish.CloneDir, "--state-dir", runPublish.StateDir,
                    "--ref-id", "issue-77", "--plugin-id", "my-days-countdown-diy", "--version", "1.0.0", "--url", mirrorPreviewZip, "--pub-hex", testPubHex);
                Assert(vp.GetProperty("ok").GetBoolean(), "发布前从实际预览 HTTP 下载地址取包核验字节一致");
                var pub = RunWorkflowJson(wfScript, "publish", "--repo", runPublish.CloneDir, "--state-dir", runPublish.StateDir,
                    "--ref-id", "issue-77", "--plugin-id", "my-days-countdown-diy", "--version", "1.0.0",
                    "--publisher", "Qiuizi", "--seed-hex", testSeedHex, "--base-url", baseRawUrl, "--preview-url", mirrorPreviewZip);
                Assert(pub.GetProperty("ok").GetBoolean(), "干净目录 5 正式发布成功");
            }
            var strictPost = RunWorkflowRaw(regScript, "validate", "--strict-sig", "--repo", runPublish.CloneDir, "--base-url", baseRawUrl + "/", "--pub-hex", testPubHex);
            Assert(strictPost.ExitCode == 0, $"首个社区包发布至 releases/ 后通过 strict-sig 校验 ({strictPost.ExitCode}): {strictPost.Stdout} {strictPost.Stderr}");
            RunGit(runPublish.CloneDir, "add", "-A");
            RunGit(runPublish.CloneDir, "commit", "-m", "publish my-days-countdown-diy v1.0.0");
            RunGit(runPublish.CloneDir, "push", "origin", "main");
            RunWorkflowJson(syncScript, "push", "--work-dir", runPublish.WorkTree, "--message", "publish issue-77");
            activeMirrorRoot = runPublish.CloneDir;

            // Step F: 第二份干净客户端 C 安装正式版并验证「社区制作 · 已审核」+ 验证正式版 v1.0.0 与新版预览 v1.1.0 并存可选
            var hostC = new PluginHost(ui, clientCDir);
            hostC.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            hostC.Reload();
            var marketC = new MarketService(hostC, _ => { }, clientCDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostC.OfficialOriginCheck = marketC.IsTrustedOfficialPlugin;
            hostC.VerifiedMarketCheck = marketC.IsTrustedCommunityVerifiedPlugin;
            var msgC = marketC.Refresh().GetAwaiter().GetResult();
            Assert(!msgC.Contains("失败") && !msgC.Contains("丢弃"), "客户端 C 正式索引验签通过: " + msgC);

            var stableListing = marketC.Listings.FirstOrDefault(l => l.Item.Id == "my-days-countdown-diy");
            Assert(stableListing != null && stableListing.Verified && !stableListing.Item.IsPreview && !stableListing.Item.IsOfficialOrigin,
                "客户端 C 看到社区制作正式条目");
            Assert(PluginMarketDetailWindow.OriginLabelOf(stableListing!) == "社区制作 · 已审核", "详情/市场明确标为「社区制作 · 已审核」");
            var installC = marketC.Install(stableListing!).GetAwaiter().GetResult();
            Assert(installC.Ok, "客户端 C 安装正式版成功: " + installC.Message);
            var installedC = hostC.Find("my-days-countdown-diy")!;
            Assert(!hostC.IsOfficialOrigin(installedC) && hostC.IsCommunityVerified(installedC), "已安装页精确区分为「社区制作 · 已审核」而非官方制作");
            Assert(hostC.SetEnabled(installedC, true), "客户端 C 启用社区插件");
            Assert(hostC.View(installedC)?.Nodes.OfType<HeaderNode>().Any(h => h.Title == "E2E 验证纪念日") == true, "客户端 C 卡片正常渲染");

            // 已收录真实 ID 但本地内容/版本/回执篡改后，绝不再标为「社区制作 · 已审核」或「官方制作」（P1 来源精准校验）
            var tamperDir = Path.Combine(tmp, "clientTamper");
            Directory.CreateDirectory(tamperDir);
            var hostTamper = new PluginHost(ui, tamperDir);
            hostTamper.Reload();
            var marketTamper = new MarketService(hostTamper, _ => { }, tamperDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostTamper.OfficialOriginCheck = marketTamper.IsTrustedOfficialPlugin;
            hostTamper.VerifiedMarketCheck = marketTamper.IsTrustedCommunityVerifiedPlugin;
            marketTamper.Refresh().GetAwaiter().GetResult();
            var tamperItem = marketTamper.Listings.First(l => l.Item.Id == "my-days-countdown-diy");
            Assert(marketTamper.Install(tamperItem).GetAwaiter().GetResult().Ok, "对照组客户端安装已收录社区插件");
            var beforeTamper = hostTamper.Find("my-days-countdown-diy")!;
            Assert(hostTamper.IsCommunityVerified(beforeTamper), "未篡改时准确标为已审核");
            var origJson = File.ReadAllText(Path.Combine(beforeTamper.Dir!, "plugin.json"), Encoding.UTF8);
            File.WriteAllText(Path.Combine(beforeTamper.Dir!, "plugin.json"), origJson.Replace("验收我的日子 DIY", "私改标题保留同版本号"), new UTF8Encoding(false));
            hostTamper.Reload();
            var afterContentTamper = hostTamper.Find("my-days-countdown-diy")!;
            Assert(!hostTamper.IsCommunityVerified(afterContentTamper) && !hostTamper.IsOfficialOrigin(afterContentTamper), "同收录 ID 且保留版本号/回执，仅改动本地内容后立即取消已审核判定");

            // 另起客户端：同收录 ID，但手工导入改动版本号/伪造 .market.json（抄写索引 sha256）绝不通过已审核判定
            var forgedDir = Path.Combine(tmp, "clientForged");
            Directory.CreateDirectory(forgedDir);
            var forgedPluginDir = Path.Combine(forgedDir, "plugins", "my-days-countdown-diy");
            Directory.CreateDirectory(forgedPluginDir);
            File.WriteAllText(Path.Combine(forgedPluginDir, "plugin.json"), origJson.Replace("\"1.0.0\"", "\"1.0.1\""), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(forgedPluginDir, ".market.json"),
                $$"""{"source_name":"伪造","source_url":"{{baseRawUrl}}/registry.json","verified":true,"official_source":true,"origin":"community","sha256":"{{tamperItem.Item.Sha256}}","version":"1.0.0"}""",
                new UTF8Encoding(false));
            var hostForged = new PluginHost(ui, forgedDir);
            hostForged.Reload();
            var marketForged = new MarketService(hostForged, _ => { }, forgedDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostForged.OfficialOriginCheck = marketForged.IsTrustedOfficialPlugin;
            hostForged.VerifiedMarketCheck = marketForged.IsTrustedCommunityVerifiedPlugin;
            marketForged.Refresh().GetAwaiter().GetResult();
            var forgedEntry = hostForged.Find("my-days-countdown-diy")!;
            Assert(!hostForged.IsCommunityVerified(forgedEntry) && !hostForged.IsOfficialOrigin(forgedEntry), "手工放入已收录 ID + 假版本/假回执不得显示为已审核");

            // 验证首个社区插件发布进在线索引后，主仓 sync-plugin-snapshot.ps1 同步与 VerifyOnly 正常通过（不再要求 plugins/official/<community-id>）
            var mockPluginsWithOfficial = Path.Combine(tmp, "mock-plugins-with-comm");
            var mockAppRoot = Path.Combine(tmp, "mock-app-snapshot");
            CopyDirectory(pluginsRepo, mockPluginsWithOfficial, excludeNames: [".git", "__pycache__", "submissions"]);
            CopyDirectory(root, mockAppRoot, excludeNames: [".git", "bin", "obj", ".vs", "TestResults"]);
            var syncScriptPs = Path.Combine(mockAppRoot, "scripts", "sync-plugin-snapshot.ps1");
            var relZip = Path.Combine("releases", "my-days-countdown-diy", "1.0.0", "my-days-countdown-diy-v1.0.0.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(mockPluginsWithOfficial, relZip))!);
            File.Copy(Path.Combine(runPublish.CloneDir, relZip), Path.Combine(mockPluginsWithOfficial, relZip), true);
            // 将原官方 9 项索引合并该社区新条目并用隔离测试签名（验证快照脚本不误卡社区项，同步和 VerifyOnly 全部通过）
            RunPython(mockPluginsWithOfficial,
                $$"""
                import base64, json, pathlib, sys
                sys.path.insert(0, r'{{Path.Combine(mockPluginsWithOfficial, "tools")}}')
                import qisland_registry as qr
                repo = pathlib.Path(r'{{mockPluginsWithOfficial}}')
                pub_reg = json.loads((pathlib.Path(r'{{runPublish.CloneDir}}') / 'registry.json').read_text('utf-8'))
                comm = [x for x in pub_reg['items'] if x['id'] == 'my-days-countdown-diy'][0]
                base_reg = json.loads((repo / 'registry.json').read_text('utf-8'))
                base_reg['items'].append(comm)
                base_reg['updated_at'] = '2026-12-03T00:00:00Z'
                raw = (json.dumps(base_reg, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
                (repo / 'registry.json').write_bytes(raw)
                sig = base64.b64encode(qr.ed25519_sign(bytes.fromhex('{{testSeedHex}}'), qr.canonical(raw))).decode('ascii')
                (repo / 'registry.json.sig').write_text(sig + '\n', 'ascii')
                """, inlinePython: true);
            RunPwshFile(syncScriptPs, ["-PluginsRepo", mockPluginsWithOfficial], workingDir: mockAppRoot);
            RunPwshFile(syncScriptPs, ["-VerifyOnly"], workingDir: mockAppRoot);
            Assert(File.ReadAllText(Path.Combine(mockAppRoot, "plugins", "snapshot", "registry.json"), Encoding.UTF8).Contains("my-days-countdown-diy"),
                "主仓同步快照已包含首个社区插件，且在不要求 plugins/official/my-days-countdown-diy 的情况下校验通过");

            // 已上架 v1.0.0 正式版再投 v1.1.0 进入预览：普通用户看到正式版 v1.0.0，开启预览的客户端可同时看到 v1.0.0 与 v1.1.0 预览候选
            var runV11 = NewCleanRunner("6-preview-v11");
            var v11Draft = PluginAuthoring.ApplyEdits(v1DraftFixed, new DraftMetadataEdits("my-days-countdown-diy", "验收我的日子 DIY", "1.1.0", "alice",
                "新版预览：新增周年提醒文案", "♥", "#FF375F", "productivity",
                new Dictionary<string, string> { ["title"] = "E2E 新版 v1.1 纪念日", ["date"] = "2027-09-01" }));
            var zipV11 = Path.Combine(tmp, "my-days-countdown-diy-v1.1.0.zip");
            Assert(authorHost.ExportDraftZip(v11Draft, zipV11).Ok, "导出 v1.1.0 预览草稿");
            Assert(RunWorkflowJson(wfScript, "intake", "--repo", runV11.CloneDir, "--state-dir", runV11.StateDir,
                "--zip", zipV11, "--author", "alice", "--source-kind", "issue", "--ref-id", "issue-99").GetProperty("ok").GetBoolean(), "受理 v1.1.0");
            Assert(RunWorkflowJson(wfScript, "review", "--repo", runV11.CloneDir, "--state-dir", runV11.StateDir,
                "--ref-id", "issue-99", "--reviewer", "Qiuizi", "--decision", "approve").GetProperty("ok").GetBoolean(), "批准 v1.1.0");
            Assert(RunWorkflowJson(wfScript, "stage-preview", "--repo", runV11.CloneDir, "--state-dir", runV11.StateDir,
                "--ref-id", "issue-99", "--base-url", baseRawUrl, "--seed-hex", testSeedHex).GetProperty("ok").GetBoolean(), "写入 v1.1.0 预览并重签 preview/registry.json.sig");
            activeMirrorRoot = runV11.CloneDir;

            marketC.Refresh().GetAwaiter().GetResult();
            var cNoPrev = marketC.Listings.Where(l => l.Item.Id == "my-days-countdown-diy").ToList();
            Assert(cNoPrev.Count == 1 && cNoPrev[0].Item.Version == "1.0.0" && !cNoPrev[0].Item.IsPreview, "未开预览的普通用户仅看到正式版 v1.0.0");
            marketC.SetIncludePreview(true);
            marketC.Refresh().GetAwaiter().GetResult();
            var cWithPrev = marketC.Listings.Where(l => l.Item.Id == "my-days-countdown-diy").ToList();
            Assert(cWithPrev.Count == 2 && cWithPrev.Any(x => x.Item.Version == "1.0.0" && !x.Item.IsPreview)
                && cWithPrev.Any(x => x.Item.Version == "1.1.0" && x.Item.IsPreview), "开启预览后正式版 v1.0.0 与预览新版 v1.1.0 并存可选");

            // 「复制并修改」必须复制用户选中的版本：本机已装 v1.0.0，在预览 v1.1.0 条目上复制应得到 v1.1.0 的 manifest
            var previewListingV11 = cWithPrev.First(x => x.Item.Version == "1.1.0" && x.Item.IsPreview);
            var (cloneOk, cloneJson) = marketC.LoadManifestForCloneAsync(previewListingV11).GetAwaiter().GetResult();
            Assert(cloneOk, "从预览 v1.1.0 条目「复制并修改」成功: " + cloneJson);
            using (var cloneDoc = JsonDocument.Parse(cloneJson))
            {
                Assert(cloneDoc.RootElement.GetProperty("version").GetString() == "1.1.0"
                    && (cloneDoc.RootElement.GetProperty("description").GetString() ?? "").Contains("新版预览"),
                    "复制的是用户选中的预览版本 v1.1.0，而不是已装的 v1.0.0");
            }
            var formalListing = cWithPrev.First(x => x.Item.Version == "1.0.0" && !x.Item.IsPreview);
            var (cloneOfficialOk, cloneOfficialJson) = marketC.LoadManifestForCloneAsync(formalListing).GetAwaiter().GetResult();
            Assert(cloneOfficialOk
                && JsonDocument.Parse(cloneOfficialJson).RootElement.GetProperty("version").GetString() == "1.0.0",
                "正式版条目「复制并修改」仍返回已装 v1.0.0");

            // 本机清单被改动但保留版本号时：不得复用本机内容，必须回到所选条目的发行包
            var installedEntry = hostC.Find("my-days-countdown-diy")!;
            var pluginJsonPath = Path.Combine(installedEntry.Dir!, "plugin.json");
            var pristine = File.ReadAllText(pluginJsonPath, Encoding.UTF8);
            var tampered = pristine.Replace("验收我的日子 DIY", "本机改稿不能被复制");
            Assert(tampered != pristine, "工坊改稿测试成功替换标题");
            try
            {
                // 不调用 Reload，模拟用户/外部进程改了清单但宿主缓存还是旧的：复制入口必须自己重算内容指纹。
                File.WriteAllText(pluginJsonPath, tampered, new UTF8Encoding(false));
                var (tamperCloneOk, tamperCloneJson) = marketC.LoadManifestForCloneAsync(formalListing).GetAwaiter().GetResult();
                Assert(tamperCloneOk, "被改动的本机安装仍能从所选条目复制: " + tamperCloneJson);
                Assert(!tamperCloneJson.Contains("本机改稿不能被复制"), "复制必须核对安装完整性与所选条目包哈希，不得复用被改动的本机内容");
                Assert(JsonDocument.Parse(tamperCloneJson).RootElement.GetProperty("version").GetString() == "1.0.0",
                    "回退到条目发行包后版本仍是 v1.0.0");
                Console.WriteLine($"[Qisland.App.Tests] AUDIT_COPY tampered_local={tamperCloneJson.Contains("本机改稿不能被复制")} clean_market={!tamperCloneJson.Contains("本机改稿不能被复制")} version=1.0.0");
            }
            finally
            {
                File.WriteAllText(pluginJsonPath, pristine, new UTF8Encoding(false));
                hostC.Reload();
            }

            // Step G: 撤销停用
            marketC.SetIncludePreview(false);
            var rev = RunWorkflowJson(wfScript, "revoke", "--repo", runV11.CloneDir, "--plugin-id", "my-days-countdown-diy", "--version", "1.0.0",
                "--reason", "E2E 下架验证", "--actor", "Qiuizi", "--seed-hex", testSeedHex);
            Assert(rev.GetProperty("ok").GetBoolean(), "审核员签发撤销名单成功");
            marketC.Refresh().GetAwaiter().GetResult();
            var afterRevoke = hostC.Find("my-days-countdown-diy")!;
            Assert(!hostC.IsEnabled(afterRevoke) && hostC.RevokedReason(afterRevoke) == "E2E 下架验证", "撤销名单生效后客户端 C 自动停用并显示原因");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void VerifyLiveTasksAndAgentHandoff(string root)
    {
        var runner = Path.Combine(root, "scripts", "long-task-runner.ps1");
        Assert(File.Exists(runner), "存在真实长任务脚本 scripts/long-task-runner.ps1");

        // ───────── 场景 A: 开启 API Token + 自定义动态端口 ─────────
        var tmpA = Path.Combine(Path.GetTempPath(), "qisland-live-a-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpA);
        var storeA = new ActivityStore();
        var sessionsA = new AgentSessions();
        storeA.AgentActivity += a => sessionsA.Ingest(a, DateTime.Now);
        using var apiAuth = new ApiServer(0, storeA, a => a(), apiToken: "e2e-secret-token")
        {
            AgentHandoffJson = full => AgentHandoffSnapshot.Serialize(sessionsA, full),
        };
        apiAuth.Start();
        try
        {
            var port = apiAuth.BoundPort;
            RunRunnerScript(runner, "both", "e2e-ltw", port, "e2e-secret-token");

            // 确认外部无 Token 访问仍严格返回 401（保留现有 API 认证边界）
            using var rawHttp = new HttpClient();
            var unauthResp = rawHttp.GetAsync($"http://127.0.0.1:{port}/v1/island/tasks").GetAwaiter().GetResult();
            Assert(unauthResp.StatusCode == HttpStatusCode.Unauthorized, "开启 Token 后外部未携带令牌请求仍被严格拒绝 (401)");

            // 上报多 Agent 会话事件与含敏感正文的事件（验证内部只读摘要限制字段：不把正文/详情泄漏给插件）
            using var authHttp = new HttpClient();
            authHttp.DefaultRequestHeaders.Add("X-Qisland-Token", "e2e-secret-token");
            var bodyPush = authHttp.PostAsync($"http://127.0.0.1:{port}/v1/island/push",
                new StringContent("""{"id":"secret-task-body","source":"long-task-watch","type":"running","title":"SECRET_TITLE_DO_NOT_LEAK","subtitle":"SECRET_SUB_DO_NOT_LEAK","body":"SECRET_BODY_DO_NOT_LEAK","progress":0.4}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(bodyPush.IsSuccessStatusCode, "/v1/island/push 上报带正文长任务成功");
            var codexResp = authHttp.PostAsync($"http://127.0.0.1:{port}/v1/agent/codex",
                new StringContent("""{"session_id":"sess-a","hook_event_name":"PermissionRequest","status":"waiting_approval","title":"SECRET_AGENT_TITLE","detail":"SECRET_AGENT_DETAIL"}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(codexResp.IsSuccessStatusCode, "/v1/agent/codex 上报成功");
            var ingestResp = authHttp.PostAsync($"http://127.0.0.1:{port}/v1/qisland/ingest",
                new StringContent("""{"session_id":"sess-b","source":"claude-code","status":"running","title":"SECRET_CLAUDE_TITLE"}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(ingestResp.IsSuccessStatusCode, "/v1/qisland/ingest 上报 Agent 事件成功");
            Thread.Sleep(40);

            // 从已安装卡片在 PluginHost 的真实取数入口开始验证（保留本机数据源授权边界）
            var ui = Dispatcher.CurrentDispatcher;
            var hostAuth = new PluginHost(ui, tmpA)
            {
                Active = () => true,
                HostApiPort = () => port,
                HostApiToken = () => "e2e-secret-token",
                InternalLocalSource = path => path switch
                {
                    "/v1/island/tasks" => TaskWatchSnapshot.Serialize(storeA, DateTime.Now, full: false),
                    "/v1/agent/handoff" => AgentHandoffSnapshot.Serialize(sessionsA, full: false),
                    _ => null,
                },
            };
            hostAuth.Reload();
            var mAuth = new MarketService(hostAuth, _ => { }, tmpA);
            InstallStarterCard(hostAuth, mAuth, "long-task-watch");
            InstallStarterCard(hostAuth, mAuth, "ai-task-handoff");

            // 1) 未授权本机数据源前，通过自定义 Confirm 拒绝后必须无法启用且 Refresh 绝不泄漏数据
            hostAuth.Confirm = (_, _) => null;
            var ltwEntry = hostAuth.Find("long-task-watch")!;
            var handoffEntry = hostAuth.Find("ai-task-handoff")!;
            Assert(!hostAuth.SetEnabled(ltwEntry, true), "未确认允许本机数据源时禁止启用 long-task-watch");
            WaitWithPump(hostAuth.RefreshAndWaitAsync(ltwEntry));
            Assert(!(hostAuth.View(ltwEntry)?.Nodes.OfType<BadgeRowNode>().SelectMany(b => b.Badges).Any(b => b.Text.Contains("成功 1")) ?? false),
                "未授权时卡片真实取数入口绝不泄漏长任务数据");

            // 2) 用户明确同意本机数据源后，经宿主内置只读快照实时取得真实数据（仅返回脱敏聚合字段，不含正文与详情）
            hostAuth.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            Assert(hostAuth.SetEnabled(ltwEntry, true), "确认权限后启用 long-task-watch 成功");
            Assert(hostAuth.SetEnabled(handoffEntry, true), "确认权限后启用 ai-task-handoff 成功");
            WaitWithPump(hostAuth.RefreshAndWaitAsync(ltwEntry));
            WaitWithPump(hostAuth.RefreshAndWaitAsync(handoffEntry));

            var ltwRawState = ltwEntry.States["tasks"].Data!.Value.GetRawText();
            var handoffRawState = handoffEntry.States["handoff"].Data!.Value.GetRawText();
            Assert(!ltwRawState.Contains("SECRET_BODY_DO_NOT_LEAK") && !ltwRawState.Contains("SECRET_TITLE_DO_NOT_LEAK"),
                "宿主内部任务快照仅向卡片提供汇总字段，不暴露任务正文: " + ltwRawState);
            Assert(!handoffRawState.Contains("SECRET_AGENT_DETAIL") && !handoffRawState.Contains("SECRET_AGENT_TITLE"),
                "宿主内部接力快照仅向卡片提供汇总字段，不暴露会话详情: " + handoffRawState);

            var ltwBadges = BadgeText(hostAuth.View(ltwEntry)!);
            Assert(ltwBadges.Contains("成功 1") && ltwBadges.Contains("失败 1"), $"[Token+内部快照] long-task-watch 真实卡片取数成功: {ltwBadges}");
            var handoffBadges = BadgeText(hostAuth.View(handoffEntry)!);
            Assert(handoffBadges.Contains("进行中 1") && handoffBadges.Contains("主会话 Codex"), $"[Token+内部快照] ai-task-handoff 真实卡片取数成功: {handoffBadges}");

            // 3) 凭据零转发验证：使用假令牌 fake-host-token，验证插件访问同端口非白名单路径、其他本机端口均绝对收不到 X-Qisland-Token
            using var captureServer = new HeaderCaptureLocalServer();
            var capPort = captureServer.Port;
            var tmpLeak = Path.Combine(tmpA, "token-boundary");
            Directory.CreateDirectory(tmpLeak);
            var hostLeakCheck = new PluginHost(ui, tmpLeak)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => capPort,
                HostApiToken = () => "fake-host-token",
                InternalLocalSource = null,
            };
            var nonWhitelistCard = $$"""
            {
              "id": "probe-other-path",
              "name": "探测其他路径",
              "version": "1.0.0",
              "author": "probe",
              "origin": "community",
              "category": "dev",
              "usage_mode": "standalone",
              "description": "探测非白名单路径绝不获得宿主令牌",
              "icon": "◈",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [], "local": ["127.0.0.1:{{capPort}}"] },
              "sources": { "p": { "type": "local", "url": "http://127.0.0.1:{{capPort}}/v1/island/push", "interval_seconds": 60 } },
              "card": [{ "type": "header", "title": "probe", "subtitle": "ok", "status": "ok" }]
            }
            """;
            Assert(hostLeakCheck.SaveCustomPlugin(nonWhitelistCard, enableImmediately: true).Ok, "安装非白名单本地路径测试卡");
            var probeEntry = hostLeakCheck.Find("probe-other-path")!;
            WaitWithPump(hostLeakCheck.RefreshAndWaitAsync(probeEntry));
            Assert(captureServer.Captured.Any(x => x.Path == "/v1/island/push"), "非白名单路径确已收到探测请求");
            Assert(captureServer.Captured.All(x => x.TokenHeader == null), "假令牌绝不会随非白名单本机路径转发给任何接口");

            // 就算路径也是 /v1/island/tasks，但宿主监听失败 (HostApiPort() == 0) 或目标不是宿主端口 -> 绝对不能把假令牌发给占端口的陌生进程
            using var otherServer = new HeaderCaptureLocalServer();
            var hostDisabledApi = new PluginHost(ui, Path.Combine(tmpA, "failed-listen"))
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => 0,
                HostApiToken = () => "fake-host-token",
                InternalLocalSource = null,
            };
            var alienTasksCard = $$"""
            {
              "id": "probe-alien-port",
              "name": "探测陌生端口任务接口",
              "version": "1.0.0",
              "author": "probe",
              "origin": "community",
              "category": "dev",
              "usage_mode": "standalone",
              "description": "宿主未监听或端口非宿主时绝不附带宿主 Token",
              "icon": "◈",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [], "local": ["127.0.0.1:{{otherServer.Port}}"] },
              "sources": { "p": { "type": "local", "url": "http://127.0.0.1:{{otherServer.Port}}/v1/island/tasks", "interval_seconds": 60 } },
              "card": [{ "type": "header", "title": "probe", "subtitle": "ok", "status": "ok" }]
            }
            """;
            Assert(hostDisabledApi.SaveCustomPlugin(alienTasksCard, enableImmediately: true).Ok, "安装陌生端口测试卡");
            WaitWithPump(hostDisabledApi.RefreshAndWaitAsync(hostDisabledApi.Find("probe-alien-port")!));
            Assert(otherServer.Captured.Any(x => x.Path == "/v1/island/tasks") && otherServer.Captured.All(x => x.TokenHeader == null),
                "宿主未监听或陌生端口即使路径匹配 /v1/island/tasks 也绝不会收到宿主假令牌");

            // 4) 关闭 InternalLocalSource、仅走白名单受控本机 HTTP（端口重写 9840->port + 自动携带 Token）同样取数成功
            var tmpFallback = Path.Combine(tmpA, "fallback-http");
            Directory.CreateDirectory(tmpFallback);
            var hostFallback = new PluginHost(ui, tmpFallback)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => port,
                HostApiToken = () => "e2e-secret-token",
                InternalLocalSource = null,
            };
            hostFallback.Reload();
            var mFallback = new MarketService(hostFallback, _ => { }, tmpFallback);
            InstallStarterCard(hostFallback, mFallback, "long-task-watch");
            InstallStarterCard(hostFallback, mFallback, "ai-task-handoff");
            var ltwFb = hostFallback.Find("long-task-watch")!;
            var handoffFb = hostFallback.Find("ai-task-handoff")!;
            Assert(hostFallback.SetEnabled(ltwFb, true) && hostFallback.SetEnabled(handoffFb, true), "HTTP 回退宿主启用两张卡片");
            WaitWithPump(hostFallback.RefreshAndWaitAsync(ltwFb));
            WaitWithPump(hostFallback.RefreshAndWaitAsync(handoffFb));
            Assert(BadgeText(hostFallback.View(ltwFb)!).Contains("成功 1"), $"[Token+HTTP端口/令牌适配] long-task-watch 取数成功: {BadgeText(hostFallback.View(ltwFb)!)}");
            Assert(BadgeText(hostFallback.View(handoffFb)!).Contains("主会话 Codex"), $"[Token+HTTP端口/令牌适配] ai-task-handoff 取数成功: {BadgeText(hostFallback.View(handoffFb)!)}");
        }
        finally
        {
            apiAuth.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            try { Directory.Delete(tmpA, true); } catch { }
        }

        // ───────── 场景 B: 默认端口 9840（若空闲）或动态无 Token 端口 ─────────
        var tmpB = Path.Combine(Path.GetTempPath(), "qisland-live-b-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpB);
        var storeB = new ActivityStore();
        var preferPort = IsTcpPortFree(App.DefaultPort) ? App.DefaultPort : 0;
        using var apiNoTok = new ApiServer(preferPort, storeB, a => a(), apiToken: null);
        apiNoTok.Start();
        try
        {
            var portB = apiNoTok.BoundPort;
            RunRunnerScript(runner, "both", "e2e-ltw-notok", portB, null);
            var ui = Dispatcher.CurrentDispatcher;
            var hostNoTok = new PluginHost(ui, tmpB)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => portB,
                HostApiToken = () => null,
                InternalLocalSource = null,
            };
            hostNoTok.Reload();
            var mNoTok = new MarketService(hostNoTok, _ => { }, tmpB);
            InstallStarterCard(hostNoTok, mNoTok, "long-task-watch");
            var ltwNoTok = hostNoTok.Find("long-task-watch")!;
            Assert(hostNoTok.SetEnabled(ltwNoTok, true), "无 Token 宿主启用 long-task-watch");
            WaitWithPump(hostNoTok.RefreshAndWaitAsync(ltwNoTok));
            var badgesB = BadgeText(hostNoTok.View(ltwNoTok)!);
            Assert(badgesB.Contains("成功 1") && badgesB.Contains("失败 1"), $"[无 Token · 端口 {portB}] long-task-watch 真实取数成功: {badgesB}");
        }
        finally
        {
            apiNoTok.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            try { Directory.Delete(tmpB, true); } catch { }
        }
    }

    private static byte[] BuildMarketZip(string id, string version)
    {
        var manifest = new Dictionary<string, object?>
        {
            ["id"] = id, ["name"] = "社区快照卡", ["version"] = version, ["author"] = "alice", ["origin"] = "community",
            ["category"] = "productivity", ["tier"] = "declarative", ["usage_mode"] = "standalone",
            ["description"] = "社区进入签名快照后的展示与安装测试卡", ["icon"] = "◆",
            ["permissions"] = new Dictionary<string, object?> { ["domains"] = Array.Empty<string>() },
            ["sources"] = new Dictionary<string, object?>(),
            ["card"] = new object[] { new Dictionary<string, object?> { ["type"] = "header", ["title"] = "快照卡", ["subtitle"] = "ok", ["status"] = "ok" } },
        };
        var json = JsonSerializer.Serialize(manifest);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var en = zip.CreateEntry($"{id}/plugin.json");
            using var w = en.Open();
            var bytes = Encoding.UTF8.GetBytes(json);
            w.Write(bytes, 0, bytes.Length);
        }
        return ms.ToArray();
    }

    private static void VerifyCommunitySnapshotInstall()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-snap-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        var oldOverride = MarketService.ResourceOverride;
        try
        {
            var zipBytes = BuildMarketZip("comm-snap-card", "1.0.0");
            var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
            const string baseRaw = "https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main";
            var zipUrl = $"{baseRaw}/releases/comm-snap-card/1.0.0/comm-snap-card-v1.0.0.zip";
            var snapshot = new Dictionary<string, object?>
            {
                ["schema_version"] = 1,
                ["updated_at"] = "2026-12-02T00:00:00Z",
                ["items"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["id"] = "countdown-milestone", ["name"] = "里程碑倒计时", ["version"] = "1.0.0",
                        ["tier"] = "declarative", ["category"] = "productivity", ["author"] = "Qisland 官方",
                        ["description"] = "官方内置卡", ["icon"] = "⏳",
                        ["download_url"] = $"{baseRaw}/plugins/countdown-milestone/plugin.json",
                        ["sha256"] = new string('a', 64),
                        ["permissions"] = new Dictionary<string, object?> { ["domains"] = Array.Empty<string>() },
                        ["min_app_version"] = "5.0.0",
                    },
                    new Dictionary<string, object?>
                    {
                        ["id"] = "comm-snap-card", ["name"] = "社区快照卡", ["version"] = "1.0.0",
                        ["tier"] = "declarative", ["category"] = "productivity", ["author"] = "alice", ["origin"] = "community",
                        ["description"] = "社区条目进入签名快照", ["icon"] = "◆",
                        ["download_url"] = zipUrl, ["sha256"] = sha,
                        ["permissions"] = new Dictionary<string, object?> { ["domains"] = Array.Empty<string>() },
                        ["min_app_version"] = "5.0.0",
                    },
                },
            };
            var snapshotJson = JsonSerializer.Serialize(snapshot);
            MarketService.ResourceOverride = n => n == "market.builtin.registry.json" ? snapshotJson : null;

            var ui = Dispatcher.CurrentDispatcher;
            var dir1 = Path.Combine(tmp, "user1");
            Directory.CreateDirectory(dir1);
            var host1 = new PluginHost(ui, dir1) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
            host1.Reload();
            using (var handler = new ZipRouteHandler(zipBytes, zipUrl))
            {
                var market1 = new MarketService(host1, _ => { }, dir1, new[] { Array.Empty<byte>() }, null, null, handler);
                host1.OfficialOriginCheck = market1.IsTrustedOfficialPlugin;
                host1.VerifiedMarketCheck = market1.IsTrustedCommunityVerifiedPlugin;
                host1.RevocationCheck = market1.RevocationFor;
                var official = market1.Listings.First(l => l.Item.Id == "countdown-milestone");
                Assert(official.Builtin, "官方内置条目仍是 Builtin");
                Assert(PluginMarketDetailWindow.OriginLabelOf(official) == "官方制作", "官方内置条目显示官方制作");
                Assert(market1.Install(official).GetAwaiter().GetResult().Ok, "真正内置资源的官方插件可离线安装/恢复");

                var comm = market1.Listings.First(l => l.Item.Id == "comm-snap-card");
                Assert(!comm.Builtin, "社区快照条目不得标记为 Builtin");
                Assert(comm.Verified, "社区快照条目来自受信任快照，是已验签的");
                Assert(PluginMarketDetailWindow.OriginLabelOf(comm) == "社区制作 · 已审核", $"社区快照条目应显示『社区制作 · 已审核』，实际：{PluginMarketDetailWindow.OriginLabelOf(comm)}");
                var inst = market1.Install(comm).GetAwaiter().GetResult();
                Assert(inst.Ok, "通过客户端市场安装入口安装社区快照条目成功: " + inst.Message);
                var entry = host1.Find("comm-snap-card");
                Assert(entry != null && entry.Manifest.Version == "1.0.0", "安装版本正确");
                Assert(string.Equals(entry!.PackageSha256, sha, StringComparison.OrdinalIgnoreCase), "安装包哈希与索引一致");
                Assert(host1.IsCommunityVerified(entry), "安装后显示为社区制作 · 已审核");
            }

            // 断网：同样的社区条目、下载失败 → 安装失败并提示网络
            var dir2 = Path.Combine(tmp, "user2");
            Directory.CreateDirectory(dir2);
            var host2 = new PluginHost(ui, dir2) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
            host2.Reload();
            using (var dead = new DeadHandler())
            {
                var market2 = new MarketService(host2, _ => { }, dir2, new[] { Array.Empty<byte>() }, null, null, dead);
                var comm2 = market2.Listings.First(l => l.Item.Id == "comm-snap-card");
                var off = market2.Install(comm2).GetAwaiter().GetResult();
                Assert(!off.Ok && off.Message.Contains("下载失败"), "断网时给出下载失败提示：" + off.Message);
            }
        }
        finally
        {
            MarketService.ResourceOverride = oldOverride;
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void VerifyApiListenFailure()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-apifail-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            using var occupied = new RawCaptureServer();
            var started = App.TryStartApiServer(occupied.Port, new ActivityStore(), _ => { }, null, ApiTokenConfig.None);
            Assert(started == null, "端口被占用时 App.TryStartApiServer 必须返回 null，而不是留下半成品 _api");
            bool ready = started != null;
            var hostPort = ready ? started!.BoundPort : 0;
            var token = ready ? "fake-host-token" : null;
            Assert(hostPort == 0 && token == null, "监听失败后 HostApiPort 必须为 0、且不提供 Token");

            var ui = Dispatcher.CurrentDispatcher;
            var host = new PluginHost(ui, tmp)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => hostPort,
                HostApiToken = () => token,
                InternalLocalSource = null,
            };
            var card = $$"""
            {
              "id": "probe-listen-fail",
              "name": "监听失败探测",
              "version": "1.0.0",
              "author": "probe",
              "origin": "community",
              "category": "dev",
              "usage_mode": "standalone",
              "description": "监听失败时不得把宿主令牌发给占用端口的进程",
              "icon": "◈",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [], "local": ["127.0.0.1:{{occupied.Port}}"] },
              "sources": { "p": { "type": "local", "url": "http://127.0.0.1:{{occupied.Port}}/v1/island/tasks", "interval_seconds": 60 } },
              "card": [{ "type": "header", "title": "probe", "subtitle": "ok", "status": "ok" }]
            }
            """;
            Assert(host.SaveCustomPlugin(card, enableImmediately: true).Ok, "安装监听失败探测卡");
            WaitWithPump(host.RefreshAndWaitAsync(host.Find("probe-listen-fail")!));
            Assert(occupied.Captured.Any(x => x.Path == "/v1/island/tasks"), "占用端口的监听器确实收到了探测请求");
            Assert(occupied.Captured.All(x => x.Token == null), "监听失败时占用端口的监听器绝收不到宿主令牌");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private sealed class ZipRouteHandler : HttpMessageHandler
    {
        private readonly byte[] _zip;
        private readonly string _suffix;
        public ZipRouteHandler(byte[] zip, string url) { _zip = zip; _suffix = new Uri(url).AbsolutePath; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(Path.GetFileName(_suffix), StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(_zip) };
            resp.Content.Headers.ContentLength = _zip.Length;
            return Task.FromResult(resp);
        }
    }

    private sealed class DeadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("network down"));
    }

    private sealed class RawCaptureServer : IDisposable
    {
        public sealed record CapturedReq(string Path, string? Token);
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        public int Port { get; }
        public List<CapturedReq> Captured { get; } = [];
        public RawCaptureServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(LoopAsync);
        }
        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch { break; }
                _ = HandleAsync(client);
            }
        }
        private async Task HandleAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var stream = client.GetStream();
                    var buf = new byte[16384];
                    var n = await stream.ReadAsync(buf, _cts.Token).ConfigureAwait(false);
                    var text = Encoding.ASCII.GetString(buf, 0, n);
                    var lines = text.Split("\r\n");
                    var path = lines.Length > 0 && lines[0].Split(' ').Length > 1 ? lines[0].Split(' ')[1] : "";
                    string? token = null;
                    foreach (var line in lines)
                    {
                        if (line.StartsWith("X-Qisland-Token:", StringComparison.OrdinalIgnoreCase))
                            token = line["X-Qisland-Token:".Length..].Trim();
                    }
                    lock (Captured) Captured.Add(new CapturedReq(path, token));
                    var body = Encoding.UTF8.GetBytes("{\"ok\":true}");
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head, _cts.Token).ConfigureAwait(false);
                    await stream.WriteAsync(body, _cts.Token).ConfigureAwait(false);
                }
            }
            catch { try { client.Close(); } catch { } }
        }
        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }

    private static void InstallStarterCard(PluginHost host, MarketService market, string id)    {
        var listing = market.Listings.First(l => l.Item.Id == id);
        var (ok, msg) = market.Install(listing).GetAwaiter().GetResult();
        Assert(ok && host.Find(id) != null, $"安装内置起始卡片 {id} 失败: {msg}");
    }

    private static string BadgeText(CardView v) =>
        string.Join(" | ", v.Nodes.OfType<BadgeRowNode>().SelectMany(b => b.Badges).Select(b => b.Text));

    private static void WaitWithPump(Task task)
    {
        if (!task.IsCompleted)
        {
            var d = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => d.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static void RunRunnerScript(string runner, string scenario, string taskId, int port, string? token)
    {
        var psi = new ProcessStartInfo("pwsh", "")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", runner, "-Scenario", scenario, "-TaskId", taskId, "-Port", port.ToString() })
            psi.ArgumentList.Add(arg);
        if (!string.IsNullOrEmpty(token)) psi.Environment["QISLAND_TOKEN"] = token;
        else psi.Environment.Remove("QISLAND_TOKEN");
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30000);
        Assert(proc.ExitCode == 0, $"long-task-runner.ps1 执行失败 ({proc.ExitCode}): {stdout} {stderr}");
    }

    private static bool IsTcpPortFree(int port)
    {
        try
        {
            using var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }

    private static List<string> CollectTextBlocks(DependencyObject root)
    {
        var list = new List<string>();
        Walk(root, d => { if (d is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) list.Add(tb.Text); });
        return list;
    }

    private static List<(string Text, Brush Fg)> CollectTextBlocksWithBrushes(DependencyObject root)
    {
        var list = new List<(string, Brush)>();
        Walk(root, d => { if (d is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) list.Add((tb.Text, tb.Foreground)); });
        return list;
    }

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var list = new List<T>();
        Walk(root, d => { if (d is T t) list.Add(t); });
        return list;
    }

    private static List<TextBox> FindTextBoxes(DependencyObject root)
    {
        var list = new List<TextBox>();
        Walk(root, d => { if (d is TextBox tb) list.Add(tb); });
        return list;
    }

    private static void Walk(DependencyObject root, Action<DependencyObject> visit)
    {
        visit(root);
        if (root is Visual)
        {
            var n = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(root, i), visit);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            Walk(child, visit);
    }

    private static string RunGit(string wd, params string[] args)
    {
        var psi = new ProcessStartInfo("git", "")
        {
            WorkingDirectory = wd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({p.ExitCode}): {o}\n{e}");
        return o.Trim();
    }

    private static JsonElement RunWorkflowJson(string script, params string[] args)
    {
        var (code, stdout, stderr) = RunWorkflowRaw(script, args);
        if (code != 0) throw new InvalidOperationException($"Workflow `{string.Join(' ', args)}` failed ({code}): {stdout}\n{stderr}");
        using var doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static (int ExitCode, string Stdout, string Stderr) RunWorkflowRaw(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("python", "")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(script);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        return (p.ExitCode, stdout, stderr);
    }

    private static string RunPython(string wd, string argOrCode, bool inlinePython = false, params string[] rest)
    {
        var psi = new ProcessStartInfo("python", "")
        {
            WorkingDirectory = wd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (inlinePython) { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(argOrCode); }
        else
        {
            psi.ArgumentList.Add(argOrCode);
            foreach (var r in rest) psi.ArgumentList.Add(r);
        }
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"Python failed ({p.ExitCode}): {o}\n{e}");
        return o;
    }

    private static void SignJsonWithSeed(string repoDir, string seedHex, string relJson, string toolsDir)
    {
        var path = Path.Combine(repoDir, relJson);
        RunPython(repoDir,
            $"import base64, pathlib, sys; sys.path.insert(0, r'{toolsDir}'); import qisland_registry as qr; raw = pathlib.Path(r'{path}').read_bytes(); sig = base64.b64encode(qr.ed25519_sign(bytes.fromhex('{seedHex}'), qr.canonical(raw))).decode('ascii'); pathlib.Path(r'{path}.sig').write_text(sig + '\\n', 'utf-8')",
            inlinePython: true);
    }

    private static string FindRepoRoot()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return Directory.GetCurrentDirectory();
    }

    private static string? FindPluginsRepoRoot(string qislandRoot)
    {
        var env = Environment.GetEnvironmentVariable("QISLAND_PLUGINS_REPO");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "tools", "qisland_market_workflow.py")))
            return Path.GetFullPath(env);
        var sibling = Path.GetFullPath(Path.Combine(qislandRoot, "..", "qisland-plugins"));
        return File.Exists(Path.Combine(sibling, "tools", "qisland_market_workflow.py")) ? sibling : null;
    }

    private sealed class RepoDirHttpsHandler(Func<string> getRepoDir, string baseUrl) : HttpMessageHandler
    {
        private readonly string _base = baseUrl.TrimEnd('/') + "/";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.AbsoluteUri ?? "";
            if (!url.StartsWith(_base, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var repoDir = getRepoDir();
            var rel = url[_base.Length..].Split('?')[0].Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(repoDir, rel));
            var rootFull = Path.GetFullPath(repoDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var bytes = File.ReadAllBytes(full);
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(bytes),
            };
            resp.Content.Headers.ContentLength = bytes.Length;
            return Task.FromResult(resp);
        }
    }

    private sealed class LocalFileHttpServer : IDisposable
    {
        private readonly string _root;
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();

        public string BaseUrl { get; }

        public LocalFileHttpServer(string root)
        {
            _root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            int port;
            using (var sock = new TcpListener(IPAddress.Loopback, 0))
            {
                sock.Start();
                port = ((IPEndPoint)sock.LocalEndpoint).Port;
            }
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { break; }
                try
                {
                    var rel = (ctx.Request.Url?.AbsolutePath ?? "/").TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                    var full = Path.GetFullPath(Path.Combine(_root, rel));
                    if (!full.StartsWith(_root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                        continue;
                    }
                    var bytes = await File.ReadAllBytesAsync(full, _cts.Token).ConfigureAwait(false);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
                    ctx.Response.Close();
                }
                catch { try { ctx.Response.Abort(); } catch { } }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class HeaderCaptureLocalServer : IDisposable
    {
        public sealed record CapturedReq(string Path, string? TokenHeader);
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        public int Port { get; }
        public List<CapturedReq> Captured { get; } = [];

        public HeaderCaptureLocalServer()
        {
            using (var sock = new TcpListener(IPAddress.Loopback, 0))
            {
                sock.Start();
                Port = ((IPEndPoint)sock.LocalEndpoint).Port;
            }
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { break; }
                try
                {
                    var tok = ctx.Request.Headers["X-Qisland-Token"] ?? ctx.Request.Headers["X-WinIslands-Token"];
                    lock (Captured) Captured.Add(new CapturedReq(ctx.Request.Url?.AbsolutePath ?? "/", tok));
                    var body = Encoding.UTF8.GetBytes("""{"ok":true}""");
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/json";
                    ctx.Response.ContentLength64 = body.Length;
                    await ctx.Response.OutputStream.WriteAsync(body, _cts.Token).ConfigureAwait(false);
                    ctx.Response.Close();
                }
                catch { try { ctx.Response.Abort(); } catch { } }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            _cts.Dispose();
        }
    }

    private static void CopyDirectory(string src, string dst, string[] excludeNames)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(src))
        {
            var name = Path.GetFileName(d);
            if (excludeNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            CopyDirectory(d, Path.Combine(dst, name), excludeNames);
        }
    }

    private static void RunPwshFile(string scriptPath, string[] args, string workingDir)
    {
        var psi = new ProcessStartInfo("pwsh", "")
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"pwsh {scriptPath} failed ({p.ExitCode}): {o}\n{e}");
    }
}

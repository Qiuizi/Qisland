using System.Text;
using System.Text.RegularExpressions;
using Qisland.Core;

// Qisland 4.3 / 5.0 新增的核心解析逻辑自检：AI 额度解析与阈值防抖、IMAP 验证码（MIME 解码 + 假服务器走一遍只读流程）、外设电量；
// 5.0 零代码 DIY：收起胶囊编排、组件顺序迁移、theme.json 校验钳位与差异合并、快捷按钮的网址 / 路径 / 本机地址校验；
// 5.0 插件：L2 声明式卡片（解析、白名单、内网拒绝、重定向、间隔钳位、JSON 路径、模板转义、6 种原语）、L3 分级与权限升级检测、6 个官方示例插件；
// 5.0 插件市场：Ed25519（RFC 8032 官方向量）、registry.json / revoked.json 解析与验签、撤销命中、min_app_version、下载校验、Setup.exe 脚本与发布脚本检查。
// 用法：dotnet run --project tests/Qisland.SelfTest   全部通过打印 SELFTEST_OK，有失败返回 1。

var failed = 0; var passed = 0;
void Check(bool cond, string name)
{
    if (cond) { passed++; return; }
    failed++; Console.WriteLine("FAIL  " + name);
}
void Eq<T>(T actual, T expected, string name)
{
    if (EqualityComparer<T>.Default.Equals(actual, expected)) { passed++; return; }
    failed++; Console.WriteLine($"FAIL  {name}: 期望 {expected}，实际 {actual}");
}

// ───────────── 活动点击与跳转 ─────────────
{
    foreach (var (kind, dispatch, id) in new (ActivityKind, string, string)[]
    {
        (ActivityKind.Running, "timer", "timer:focus"),
        (ActivityKind.Info, "timer", "timer:focus"),
        (ActivityKind.Running, "media", "media"),
        (ActivityKind.Running, "codex", "agent:codex:1"),
        (ActivityKind.WaitingApproval, "codex", "agent:codex:2"),
        (ActivityKind.Warning, "call", "call"),
        (ActivityKind.Running, "meeting", "call"),
        (ActivityKind.Info, "otp", "otp:1"),
        (ActivityKind.Warning, "homework", "ykt:expired"),
        (ActivityKind.Warning, "homework", "ykt:expired-note"),
        (ActivityKind.Warning, "homework", "xxt:expired"),
        (ActivityKind.Warning, "homework", "xxt:expired-note"),
    })
        Check(!ActivityDismiss.OnClick(kind, dispatch, id), $"点击保留 {id} {kind}");

    foreach (var (kind, dispatch, id) in new (ActivityKind, string, string)[]
    {
        (ActivityKind.Info, "wechat", "wechat:1"),
        (ActivityKind.Info, "qq", "qq:flash"),
        (ActivityKind.Info, "info-station", "info:item:1"),
        (ActivityKind.Info, "info-station", "info:brief:2026-12-10"),
        (ActivityKind.Warning, "info-deadline", "info:deadline:1"),
        (ActivityKind.Warning, "weather-alert", "wx:alert:1"),
        (ActivityKind.Running, "push", "ext:push:1"),
        (ActivityKind.Done, "codex", "agent:codex:3"),
        (ActivityKind.Error, "codex", "agent:codex:4"),
        (ActivityKind.Done, "timer", "timer:done"),
    })
        Check(ActivityDismiss.OnClick(kind, dispatch, id), $"点击消费 {id} {kind}");
    Check(ActivityDismiss.OnClick(ActivityKind.Warning, "info-deadline", "info:deadline:1", sticky: true), "常驻截止仍可点击消费");
    Check(!ActivityDismiss.OnClick(ActivityKind.Info, "update", "update", sticky: true), "常驻更新提示沿用原行为");

    var seen = InfoStationSeen.Recent(["info:deadline:old", "info:item:1", "info:deadline:keep", "info:item:1", "unrelated"]);
    Check(seen.SequenceEqual(["info:deadline:old", "info:item:1", "info:deadline:keep"]), "已看记录去重并过滤无关 ID");
    Check(!InfoStationSeen.Allows(seen, "info-station", "info:item:1"), "已看过的资讯过滤");
    Check(!InfoStationSeen.Allows(seen, "info-deadline", "info:deadline:keep"), "已看过的截止过滤");
    Check(InfoStationSeen.Allows(seen, "info-station", "info:deadline:new"), "新截止可显示");
    Check(InfoStationSeen.Allows(seen, "push", "info:item:1"), "非信息站动作不受已看记录影响");
    var pruned = InfoStationSeen.Prune(seen, InfoStationSeen.DeadlinePrefix, new HashSet<string> { "info:deadline:keep" });
    Check(pruned.SequenceEqual(["info:item:1", "info:deadline:keep"]), "只修剪已离开接口的同类记录");
    Check(InfoStationSeen.Allows(pruned, "info-deadline", "info:deadline:old"), "截止消失后重新出现可显示");
    var capped = InfoStationSeen.Recent(Enumerable.Range(1, 205).Select(n => $"info:item:{n}"));
    Eq(capped.Count, 200, "已看记录上限 200");
    Eq(capped[^1], "info:item:200", "上限保留最近点击的 200 条");

    var deadlines = InfoStationProvider.ReadDeadlines("""{"deadlines":[{"id":1,"title":"已看截止","days_left":5,"open_url":"https://example.com/due"}]}""", out var deadlineIds);
    Check(deadlineIds?.Contains("info:deadline:1") == true, "截止离开 3 天展示范围时仍在接口内");
    Eq(deadlines[0].OpenUri, "https://example.com/due", "信息站截止携带安全链接");
    InfoStationProvider.ReadDeadlines("{}", out var invalidDeadlineIds);
    Check(invalidDeadlineIds == null, "缺少截止列表的响应不可用于修剪");
    InfoStationProvider.ReadItems("""[{"id":1,"title":"示例"}]""", 80, out var fullPage, limit: 1);
    Check(fullPage == null, "资讯满页不凭缺失修剪已看记录");
    var items = InfoStationProvider.ReadItems("""[{"id":1,"title":"示例","score":90,"link":"https://example.com/item"}]""", 80);
    Eq(items[0].OpenUri, "https://example.com/item", "信息站资讯携带安全链接");

    (string title, long area, bool iconic)[] windows = [("查看器", 960_000, false), ("Weixin", 180_000, false), ("项目群", 0, true)];
    Eq(JumpPlan.PickWindow(windows, JumpPlan.WeChatMainTitles), 1, "主窗口标题优先于更大的查看器");
    Eq(JumpPlan.PickWindow(windows, JumpPlan.WeChatMainTitles, "项目群"), 2, "最小化的同名会话优先于主窗口");
    Eq(JumpPlan.PickWindow(windows, JumpPlan.WeChatMainTitles, "项目", strict: true), -1, "会话标题只做完全匹配");
    Eq(JumpPlan.PickWindow(windows, ["QQ"]), 0, "主标题均不匹配时回退到面积最大窗口");

    Check(JumpPlan.For("wechat", null, "hwnd:0x123", true, "项目群").SequenceEqual([JumpStep.ChatWindowHandle, JumpStep.WeChat]), "微信闪烁窗口优先，失效后回退主窗口");
    Check(JumpPlan.For("wechat", null, "Weixin.Example", true, "项目群").SequenceEqual([JumpStep.ChatWindowTitle, JumpStep.WeChat]), "微信系统通知按同名会话再回退主窗口");
    Check(JumpPlan.For("wechat", null, "Weixin.Example", true, "微信").SequenceEqual([JumpStep.WeChat]), "隐私标题直接找微信主窗口");
    Check(JumpPlan.For("wechat", null, "hwnd:0x0", true, "项目群").SequenceEqual([JumpStep.WeChat]), "无效句柄直接回退微信主窗口");
    Check(JumpPlan.For("qq", "https://example.com/session", "QQ.exe", true, "项目群").SequenceEqual([JumpStep.Uri, JumpStep.ChatWindowTitle, JumpStep.App, JumpStep.Aumid]), "安全直达链接在 QQ 会话和应用回退之前");
    Check(JumpPlan.For("push", "file:///example", null, false).Count == 0, "跳转计划拒绝不在白名单里的协议");

    const string push = """{"title":"示例","open_url":"https://example.com/push"}""";
    foreach (var route in new[] { PayloadRoute.Push, PayloadRoute.Ingest, PayloadRoute.Auto })
        Eq(IslandPayload.Decode(push, route).Cards.Single().Draft.OpenUri, "https://example.com/push", $"{route} 解析 open_url");
    Eq(QislandIngest.Parse(push).Single().OpenUri, "https://example.com/push", "Ingest 普通卡片解析 open_url");
    var agent = IslandPayload.Decode("""{"kind":"codex","payload":{"type":"task-complete","open_url":"codex://threads/example"}}""", PayloadRoute.Ingest);
    Eq(agent.Cards.Single().Draft.OpenUri, "codex://threads/example", "Codex 接入事件解析 open_url");
    Eq(IslandPayload.Decode("""{"title":"示例","open_url":"file:///example"}""", PayloadRoute.Push).Cards.Single().Draft.OpenUri, null, "推送过滤不安全的 open_url");
    Eq(IslandPayload.Decode("""{"title":"示例","url":"https://example.com/legacy"}""", PayloadRoute.Push).Cards.Single().Draft.OpenUri, "https://example.com/legacy", "继续支持旧 url 字段");
}

// ───────────── AI 额度 ─────────────
{
    var cred = AiUsage.ClaudeCredential("{\"claudeAiOauth\":{\"accessToken\":\"sk-ant-oat01-x\",\"refreshToken\":\"r\",\"expiresAt\":1893456000000,\"subscriptionType\":\"max\"}}");
    Check(cred != null && cred.Token == "sk-ant-oat01-x" && cred.Extra == "max", "Claude 登录文件");
    Eq(cred!.ExpiresAt, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), "Claude 过期时间（毫秒）");
    Check(!cred.Expired(new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc)), "Claude 未过期");
    Check(cred.Expired(new DateTime(2030, 1, 1, 0, 0, 30, DateTimeKind.Utc)), "Claude 过期前 60 秒算过期");
    Check(!cred.ToString().Contains("sk-ant"), "凭据 ToString 不带令牌");
    Check(AiUsage.ClaudeCredential("{\"claudeAiOauth\":{}}") == null, "Claude 没令牌");
    Check(AiUsage.ClaudeCredential("not json") == null, "Claude 坏 JSON");

    var c = AiUsage.ParseClaude("{\"five_hour\":{\"utilization\":6.0,\"resets_at\":\"2026-04-08T18:59:59Z\"},\"seven_day\":{\"utilization\":35,\"resets_at\":\"2026-04-14T16:59:59+00:00\"},\"seven_day_opus\":null,\"extra_usage\":{\"is_enabled\":true}}", "max");
    Check(c != null && c.Windows.Count == 2, "Claude 两个窗口（opus 为 null 跳过）");
    Eq(c!.Windows[0].UsedPercent, 6.0, "Claude 5 小时");
    Eq(c.Windows[1].Label, "本周", "Claude 本周标签");
    Eq(c.Windows[0].ResetsAt, new DateTime(2026, 4, 8, 18, 59, 59, DateTimeKind.Utc), "Claude 重置时间");
    Check(AiUsage.ParseClaude("{\"error\":{\"type\":\"permission_error\"}}") == null, "Claude 403 体");
    Eq(AiUsage.ParseClaude("{\"five_hour\":{\"utilization\":130}}")!.Windows[0].UsedPercent, 100.0, "Claude 超过 100 夹住");

    // Cursor：JWT 的 sub 拼 Cookie
    static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var jwt = "eyJhbGciOiJIUzI1NiJ9." + B64Url("{\"sub\":\"github|user_01ABC\",\"exp\":1893456000,\"type\":\"session\"}") + ".sig";
    Eq(AiUsage.JwtSub(jwt), "github|user_01ABC", "Cursor JWT sub");
    Eq(AiUsage.JwtExpiry(jwt), new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), "Cursor JWT exp");
    Eq(AiUsage.CursorCookie(jwt), "github%7Cuser_01ABC%3A%3A" + jwt, "Cursor Cookie 格式");
    Check(AiUsage.JwtSub("garbage") == null, "坏 JWT");
    var cu = AiUsage.ParseCursor("{\"billingCycleEnd\":\"2026-05-02T14:11:55.000Z\",\"membershipType\":\"pro\",\"individualUsage\":{\"plan\":{\"enabled\":true,\"used\":2000,\"limit\":2000,\"autoPercentUsed\":12,\"apiPercentUsed\":64,\"totalPercentUsed\":38}}}");
    Check(cu != null && cu.Windows.Count == 3 && cu.Plan == "pro", "Cursor 三条（总 + 两池）");
    Eq(cu!.Windows[0].UsedPercent, 38.0, "Cursor 本月总量");
    Eq(cu.Windows[2].Label, "指定模型", "Cursor 指定模型池");
    var cu2 = AiUsage.ParseCursor("{\"individualUsage\":{\"plan\":{\"used\":500,\"limit\":2000}}}");
    Eq(cu2!.Windows.Single().UsedPercent, 25.0, "Cursor 老格式按美分算");
    Check(AiUsage.ParseCursor("{\"individualUsage\":{\"overall\":{\"used\":3}}}") == null, "Cursor 企业无 plan 不硬造");

    var g = AiUsage.ParseGemini("{\"buckets\":[{\"modelId\":\"gemini-2.5-pro\",\"remainingFraction\":0.25,\"resetTime\":\"2026-05-23T02:48:06Z\"},{\"modelId\":\"gemini-2.5-pro\",\"remainingFraction\":0.6},{\"modelId\":\"gemini-2.5-flash\",\"remainingFraction\":1,\"tokenType\":\"REQUESTS\"}]}");
    Check(g != null && g.Windows.Count == 2, "Gemini Pro + Flash");
    Eq(g!.Windows[0].UsedPercent, 75.0, "Gemini Pro 取最紧的一桶");
    Eq(g.Windows[1].UsedPercent, 0.0, "Gemini Flash 满额（缺 remainingAmount 也认）");
    Eq(AiUsage.ParseGeminiLoad("{\"cloudaicompanionProject\":\"proj-1\",\"currentTier\":{\"name\":\"Gemini Code Assist\"}}"), ("proj-1", "Gemini Code Assist"), "Gemini loadCodeAssist 字符串项目");
    Eq(AiUsage.ParseGeminiLoad("{\"cloudaicompanionProject\":{\"id\":\"p2\"}}").Project, "p2", "Gemini loadCodeAssist 对象项目");
    Check(AiUsage.GeminiCredential("{\"access_token\":\"ya29.x\",\"expiry_date\":1700000000000}")!.Expired(DateTime.UtcNow), "Gemini 过期令牌");

    var k = AiUsage.ParseKimi("{\"user\":{\"membership\":{\"level\":\"LEVEL_INTERMEDIATE\"}},\"usage\":{\"limit\":\"100\",\"used\":\"47\",\"remaining\":\"53\",\"resetTime\":\"2026-08-05T14:27:53.584450Z\"},\"limits\":[{\"window\":{\"duration\":300,\"timeUnit\":\"TIME_UNIT_MINUTE\"},\"detail\":{\"limit\":\"100\",\"used\":\"5\",\"remaining\":\"95\",\"resetTime\":\"2026-08-04T20:27:53Z\"}}]}");
    Check(k != null && k.Windows.Count == 2, "Kimi 5 小时 + 本周");
    Eq(k!.Windows[0].Label, "5 小时", "Kimi 300 分钟 → 5 小时");
    Eq(k.Windows[0].UsedPercent, 5.0, "Kimi 5 小时用量（字符串数字）");
    Eq(k.Windows[1].UsedPercent, 47.0, "Kimi 本周用量");
    Eq(AiUsage.ParseKimi("{\"usage\":{\"limit\":\"100\",\"remaining\":\"90\"}}")!.Windows[0].UsedPercent, 10.0, "Kimi 只有 remaining");
    Check(AiUsage.ParseKimi("{\"usage\":{\"limit\":\"0\"}}") == null, "Kimi 限额 0 不显示");
    Check(AiUsage.KimiCredential("{\"access_token\":\"t\",\"expires_at\":1893456000}") is { ExpiresAt: not null }, "Kimi 过期时间（秒）");

    // 阈值防抖
    var a = new QuotaAlerts();
    var r1 = new DateTime(2026, 11, 26, 18, 0, 0);
    Eq(a.Check("claude", "5h", 50, r1), 0, "50% 不提醒");
    Eq(a.Check("claude", "5h", 71, r1), 70, "过 70% 提醒");
    Eq(a.Check("claude", "5h", 75, r1), 0, "70 档不重复");
    Eq(a.Check("claude", "5h", 92, r1), 90, "过 90% 再提醒");
    Eq(a.Check("claude", "5h", 99, r1), 0, "90 档不重复");
    Eq(a.Check("claude", "5h", 95, r1.AddMinutes(5)), 0, "重置时间小抖动不算新周期");
    Eq(a.Check("claude", "5h", 93, r1.AddHours(5)), 90, "新周期重新提醒");
    Eq(a.Check("claude", "week", 72, null), 70, "不同窗口分开计");
    var saved = a.Serialize();
    var b = new QuotaAlerts(); b.Load(saved);
    Eq(b.Check("claude", "5h", 95, r1.AddHours(5)), 0, "重启后读回状态不重复轰炸");
    Eq(b.Check("claude", "week", 40, null), 0, "用量掉回去");
    Eq(b.Check("claude", "week", 71, null), 70, "掉回 10 个点以下后再上来重新提醒");
    b.Load("garbage\nx\t55\t\n");
    Eq(b.Serialize(), "", "坏状态文件忽略");
}

// ───────────── 邮件验证码 ─────────────
{
    Eq(Mime.DecodeHeader("=?UTF-8?B?5oKo55qE6aqM6K+B56CB5pivIDQ4MjkxNg==?="), "您的验证码是 482916", "编码字 B");
    Eq(Mime.DecodeHeader("=?utf-8?Q?=E9=AA=8C=E8=AF=81=E7=A0=81_123456?="), "验证码 123456", "编码字 Q（下划线是空格）");
    Eq(Mime.DecodeHeader("=?UTF-8?B?6aqM6K+B?= =?UTF-8?B?56CB?="), "验证码", "相邻编码字之间空白去掉");
    var gbk = Mime.Charset("gb2312").GetBytes("登录验证码");
    Eq(Mime.DecodeHeader("=?gb2312?B?" + Convert.ToBase64String(gbk) + "?="), "登录验证码", "GB2312 按 GB18030 解");
    Eq(Mime.DecodeHeader("Plain subject"), "Plain subject", "普通主题原样");
    Eq(Mime.Raw8(Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("验证码"))), "验证码", "头部直接 8 位 UTF-8");
    Eq(Mime.Raw8(Encoding.Latin1.GetString(gbk)), "登录验证码", "头部直接 8 位 GBK");
    Eq(Encoding.UTF8.GetString(Mime.QuotedPrintable("=E9=AA=8C=E8=AF=81=\r\n=E7=A0=81: 6655")), "验证码: 6655", "QP 软换行");
    Eq(MailOtp.SenderName("\"=?UTF-8?B?5oub5ZWG6ZO26KGM?=\" <noreply@cmbchina.com>"), "招商银行", "发件人显示名");
    Eq(MailOtp.SenderName("<noreply@github.com>"), "github.com", "无显示名用域名");
    Eq(MailOtp.HtmlToText("<html><style>p{}</style><p>Your code&nbsp;is <b>739201</b></p></html>"), "Your code is 739201", "HTML 转文本");

    Eq(MailOtp.Extract("【GitHub】Your verification code", "Your verification code is: 902731. It expires in 10 minutes."), "902731", "正文里的验证码");
    Eq(MailOtp.Extract("您的验证码 556677", ""), "556677", "主题里的验证码");
    Check(MailOtp.Extract("订单已发货", "订单号 20261126 金额 128.50 元") == null, "没有验证码关键字");
    Check(MailOtp.Extract("月度账单", "本期应还 3,286.00 元，尾号 1234") == null, "账单不误认");
    var longBody = new string('x', 5000) + " 验证码 112233";
    Check(MailOtp.Extract("hi", longBody) == null, "正文只看前 1800 字");
    Eq(MailOtp.Extract("hi", "验证码 445566 " + new string('y', 5000)), "445566", "长正文开头的验证码");
    // Otp 正则回归：句号结尾可以认，小数 / 版本号 / 时间不能误认
    Eq(Otp.Extract("您的验证码是 384920。"), "384920", "中文句号结尾");
    Eq(Otp.Extract("Your code is 384920."), "384920", "英文句号结尾");
    Check(Otp.Extract("验证码 1234.5678") == null, "小数不算验证码");
    Check(Otp.Extract("验证码版本 4.3.0 已发布") == null, "版本号不算验证码");
    Check(Otp.Extract("验证码 2026-11-26 过期") == null, "日期不算验证码");

    // multipart：text/plain 是 base64，另有 html
    var plain = Convert.ToBase64String(Encoding.UTF8.GetBytes("您好，您的登录验证码为 864209，5 分钟内有效。"));
    var mp = "--b1\r\nContent-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: 7bit\r\n\r\n<p>html 版</p>\r\n--b1\r\nContent-Type: text/plain; charset=\"utf-8\"\r\nContent-Transfer-Encoding: base64\r\n\r\n" + plain + "\r\n--b1--\r\n";
    var hdr = Mime.Headers("Content-Type: multipart/alternative;\r\n boundary=\"b1\"\r\n\r\n");
    Eq(Mime.BodyText(hdr, mp), "您好，您的登录验证码为 864209，5 分钟内有效。", "multipart 优先 text/plain");
    var htmlOnly = "--z\r\nContent-Type: text/html; charset=gbk\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n" +
                   string.Concat(Mime.Charset("gbk").GetBytes("<b>验证码</b> 3141").Select(x => x < 0x80 && x != '=' ? ((char)x).ToString() : "=" + x.ToString("X2"))) + "\r\n--z--";
    Eq(Mime.BodyText(Mime.Headers("Content-Type: multipart/mixed; boundary=z\r\n\r\n"), htmlOnly), "验证码 3141", "只有 GBK html + QP");
    var truncated = "--b1\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n" + plain[..20];
    Check(Mime.BodyText(hdr, truncated).StartsWith("您好"), "截断的 base64 只解能解的部分");
    Check(Mime.BodyText(Mime.Headers("Content-Type: image/png\r\n\r\n"), "xx") == "", "非文本不解");

    Eq(MailPreset.Guess("abc@foxmail.com")?.Host, "imap.qq.com", "foxmail 归 QQ");
    Eq(MailPreset.Guess("x@163.com")?.Port, 993, "163 端口");
    Check(MailPreset.Guess("x@company.cn") == null, "未知域名不猜");
    Eq(ImapClient.Quote("p\"a\\ss"), "\"p\\\"a\\\\ss\"", "LOGIN 参数转义");
    Eq(string.Join(",", ImapClient.ParseSearch(["* SEARCH 3 5 18", "Q005 OK"])), "3,5,18", "SEARCH 解析");

    // 假 IMAP 服务器：走一遍「登录 → ID → 只读打开 → 记最大 UID → 新邮件 → 只 PEEK 读取」，并检查从没发过改邮件的命令
    var srv = new FakeImap();
    var cli = new ImapClient();
    cli.Attach(srv);
    var ct = CancellationToken.None;
    var greet = cli.ReadLineAsync(ct).GetAwaiter().GetResult();
    Check(greet.Text.StartsWith("* OK"), "问候");
    cli.LoginAsync("me@163.com", "auth\"code", ct).GetAwaiter().GetResult();
    Check(srv.Commands.Any(x => x.StartsWith("ID (")), "网易要求的 ID 命令发了");
    Eq(cli.ExamineInboxAsync(ct).GetAwaiter().GetResult(), 1711L, "UIDVALIDITY");
    Eq(cli.MaxUidAsync(ct).GetAwaiter().GetResult(), 41L, "最大 UID");
    Eq(cli.UidsAfterAsync(41, ct).GetAwaiter().GetResult().Count, 0, "n:* 没新邮件时回的最后一封要过滤掉");
    srv.NewMail = true;
    cli.NoopAsync(ct).GetAwaiter().GetResult();
    var uids = cli.UidsAfterAsync(41, ct).GetAwaiter().GetResult();
    Eq(string.Join(",", uids), "42", "新邮件 UID");
    var peek = cli.PeekAsync(42, 16384, ct).GetAwaiter().GetResult();
    Check(peek != null, "PEEK 读到");
    Eq(peek!.Subject, "【某平台】登录验证", "PEEK 主题（编码字）");
    Eq(MailOtp.Extract(peek.Subject, peek.Text), "730144", "PEEK 正文认出验证码");
    Eq(peek.Date, new DateTime(2026, 11, 26, 12, 30, 5, DateTimeKind.Utc), "INTERNALDATE");
    cli.LogoutAsync(ct).GetAwaiter().GetResult();
    Check(srv.Commands.All(x => !x.Contains("STORE") && !x.Contains("EXPUNGE") && !x.Contains("COPY") && !x.Contains("APPEND") && !x.Contains("SELECT ")), "只读：没有改邮件的命令");
    Check(srv.Commands.Where(x => x.StartsWith("UID FETCH")).All(x => x.Contains("BODY.PEEK[")), "取信只用 BODY.PEEK");
    Check(srv.Commands.Any(x => x.StartsWith("EXAMINE")), "用 EXAMINE 只读打开");

    var bad = new FakeImap { RejectLogin = true };
    var cli2 = new ImapClient(); cli2.Attach(bad);
    cli2.ReadLineAsync(ct).GetAwaiter().GetResult();
    try { cli2.LoginAsync("me@qq.com", "wrong", ct).GetAwaiter().GetResult(); Check(false, "错误授权码应失败"); }
    catch (ImapClient.ImapException ex) { Check(ex.Auth && ex.Message.Contains("授权码") && !ex.Message.Contains("wrong"), "登录失败提示友好且不含密码"); }
}

// ───────────── 外设电量 ─────────────
{
    Eq(Peripherals.Classify("Honor Mouse CRL-M"), PeripheralKind.Mouse, "按名字认鼠标");
    Eq(Peripherals.Classify("X", appearance: 0x03C1), PeripheralKind.Keyboard, "BLE 外观 键盘");
    Eq(Peripherals.Classify("X", appearance: 0x03C2), PeripheralKind.Mouse, "BLE 外观 鼠标");
    Eq(Peripherals.Classify("X", appearance: 0x03C4), PeripheralKind.Gamepad, "BLE 外观 手柄");
    Eq(Peripherals.Classify("X", appearance: 0x0941), PeripheralKind.Headset, "BLE 外观 耳塞");
    Eq(Peripherals.Classify("X", codMajor: 5, codMinor: 0x20), PeripheralKind.Mouse, "经典蓝牙 外设/鼠标");
    Eq(Peripherals.Classify("X", codMajor: 5, codMinor: 0x10), PeripheralKind.Keyboard, "经典蓝牙 外设/键盘");
    Eq(Peripherals.Classify("X", codMajor: 5, codMinor: 0x02), PeripheralKind.Gamepad, "经典蓝牙 手柄");
    Eq(Peripherals.Classify("X", codMajor: 4), PeripheralKind.Headset, "经典蓝牙 音频");
    Eq(Peripherals.Classify("Xbox Wireless Controller"), PeripheralKind.Gamepad, "Xbox 手柄");
    Eq(Peripherals.Classify("OPPO Enco Air5 Pro"), PeripheralKind.Headset, "Enco 耳机");
    Eq(Peripherals.Classify("Something"), PeripheralKind.Other, "认不出");
    Eq(Peripherals.ShortName("A very very long device name here"), "A very very l…", "长名字截短");
    Eq(Peripherals.ShortName("  "), "无线设备", "空名字");
    Check(Peripherals.Valid(0) && Peripherals.Valid(100) && !Peripherals.Valid(255) && !Peripherals.Valid(-1) && !Peripherals.Valid(null), "电量合法范围");
    var sorted = Peripherals.Sort([new("a", "B键盘", PeripheralKind.Keyboard, 80, "ble"), new("b", "A鼠标", PeripheralKind.Mouse, 15, "ble"), new("c", "C耳机", PeripheralKind.Headset, 80, "bt")]);
    Eq(sorted[0].Id, "b", "低电量排最前");
    var lb = new LowBatteryAlerts();
    Eq(lb.Check("m", 50), 0, "50% 不提醒");
    Eq(lb.Check("m", 19), 20, "20% 档");
    Eq(lb.Check("m", 18), 0, "20% 档不重复");
    Eq(lb.Check("m", 9), 10, "10% 档");
    Eq(lb.Check("m", 5), 0, "10% 档不重复");
    Eq(lb.Check("m", 35), 0, "充上电");
    Eq(lb.Check("m", 20), 20, "充电后重新计");
    Eq(lb.Check("k", 8), 10, "直接掉到 10% 只提醒一次");
    Eq(lb.Check("k", 15), 0, "回升到 15% 不再提醒 20 档");

    Eq(CompactStats.Speed(0), "0K", "网速 0");
    Eq(CompactStats.Speed(850 * 1024), "850K", "网速 K");
    Eq(CompactStats.Speed(1.2 * 1024 * 1024), "1.2M", "网速 M 一位小数");
    Eq(CompactStats.Speed(25 * 1024 * 1024), "25M", "网速大于 10M 不带小数");
    Eq(CompactStats.Speed(double.NaN), "0K", "网速 NaN");
    Eq(CompactStats.Pct(0.456), "46%", "百分比");
    Eq(CompactStats.Parse("cpu,net"), CompactStats.Items.Cpu | CompactStats.Items.Net, "选项解析");
    Eq(CompactStats.Parse(""), CompactStats.Items.Cpu | CompactStats.Items.Mem, "默认 CPU + 内存");
    Eq(CompactStats.Serialize(CompactStats.Items.Mem | CompactStats.Items.Net), "mem,net", "选项序列化");
}

// ───────────── 4.3 第二波：封面取色 ─────────────
{
    byte[] Img(int w, int h, Func<int, int, (byte r, byte g, byte b)> f)
    {
        var a = new byte[w * h * 4];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) { var (r, g, b) = f(x, y); var i = (y * w + x) * 4; a[i] = b; a[i + 1] = g; a[i + 2] = r; a[i + 3] = 255; }
        return a;
    }
    // 大面积深蓝 + 小块橙：主色应是蓝
    var blue = Img(64, 64, (x, y) => x < 56 ? ((byte)30, (byte)60, (byte)160) : ((byte)240, (byte)140, (byte)20));
    var d = ArtColor.Dominant(blue, 64, 64, 64 * 4);
    Check(d is { } dc && dc.B > dc.R && dc.B > dc.G, "封面主色取面积大的蓝");
    // 黑白灰封面：不上色
    Check(ArtColor.Dominant(Img(32, 32, (x, y) => ((byte)(x * 8), (byte)(x * 8), (byte)(x * 8))), 32, 32, 128) == null, "黑白封面不取色");
    Check(ArtColor.Dominant(new byte[10], 32, 32, 128) == null, "像素不够不崩");
    // 红色跨 0°：两边的红合成一簇
    var red = ArtColor.Dominant(Img(32, 32, (x, y) => x % 2 == 0 ? ((byte)220, (byte)30, (byte)50) : ((byte)220, (byte)50, (byte)30)), 32, 32, 128);
    Check(red is { } rc && rc.R > 150 && rc.G < 80, "跨 0° 的红");

    // 钳位：各种极端输入在深色 / 浅色岛上都落在柔和区间，并且和底色 ≥ 3:1
    var extremes = new[] { new Rgb(255, 255, 0), new Rgb(0, 0, 255), new Rgb(10, 0, 20), new Rgb(255, 0, 255), new Rgb(0, 255, 0), new Rgb(250, 250, 250), new Rgb(128, 0, 0) };
    foreach (var c in extremes)
    {
        var dk = ArtColor.Soften(c, true);
        var (_, s1, l1) = ArtColor.ToHsl(dk);
        Check(ArtColor.Contrast(dk, ArtColor.DarkBase) >= 3.0 && l1 <= 0.80 && s1 <= 0.62, $"深色岛钳位 {c}→{dk}");
        var lt = ArtColor.Soften(c, false);
        Check(ArtColor.Contrast(lt, ArtColor.LightBase) >= 3.0, $"浅色岛钳位 {c}→{lt}");
        // 光晕最浓处（26%）叠在深色底上，白字对比度仍 ≥ 7:1（AAA）
        var glow = ArtColor.Over(dk, 0.26, ArtColor.DarkBase);
        Check(ArtColor.Contrast(new Rgb(0xF5, 0xF5, 0xF7), glow) >= 7, $"光晕下白字对比度 {c}");
        // 浅色主题光晕 18% 叠在白底上，深色字 ≥ 7:1
        var glowL = ArtColor.Over(lt, 0.18, ArtColor.LightBase);
        Check(ArtColor.Contrast(new Rgb(0x1D, 0x1D, 0x1F), glowL) >= 7, $"浅色光晕下黑字对比度 {c}");
    }
    Eq(ArtColor.FromHsl(0, 1, 0.5), new Rgb(255, 0, 0), "HSL→RGB 红");
    var (hh, ss, ll) = ArtColor.ToHsl(new Rgb(0, 128, 255));
    Check(Math.Abs(hh - 210) < 1 && ss > 0.99 && Math.Abs(ll - 0.5) < 0.01, "RGB→HSL");
    Check(Math.Abs(ArtColor.Contrast(new Rgb(0, 0, 0), new Rgb(255, 255, 255)) - 21) < 0.01, "黑白对比度 21");
}

// ───────────── 4.3 第二波：逐字歌词 ─────────────
{
    // 增强 LRC
    var e = Lrc.Parse("[00:10.00]<00:10.00>你<00:10.50>好<00:11.00>世界<00:12.00>\n[00:13.00]<00:13.00>再见\n[00:15.00]普通的一句");
    Eq(e.Count, 3, "增强 LRC 行数");
    Eq(e[0].Text, "你好世界", "增强 LRC 去掉逐字时间");
    Check(e[0].Words is { Count: 3 } w0 && w0[2].Text == "世界" && w0[2].Duration == TimeSpan.FromSeconds(1), "增强 LRC 逐字");
    Check(e[1].Words is { Count: 1 } w1 && w1[0].Duration == TimeSpan.FromSeconds(2), "最后一个字唱到下一句");
    Check(e[2].Words == null, "普通行没有逐字");
    Eq(Lrc.WordAt(e[0].Words!, TimeSpan.FromSeconds(9.9)), (-1, 0.0), "逐字：还没开始");
    Eq(Lrc.WordAt(e[0].Words!, TimeSpan.FromSeconds(10.25)), (0, 0.5), "逐字：第一个字唱一半");
    Eq(Lrc.WordAt(e[0].Words!, TimeSpan.FromSeconds(12.5)), (3, 0.0), "逐字：唱完");
    Check(Math.Abs(Lrc.CharProgress(e[0].Words!, TimeSpan.FromSeconds(11.5)) - 0.75) < 1e-9, "按字数的整句进度");
    // 多时间标签的重复行不挂逐字
    var rep = Lrc.Parse("[00:01.00][00:20.00]<00:01.00>啦<00:02.00>");
    Check(rep.Count == 2 && rep.All(l => l.Words == null), "重复行不挂逐字");
    // offset 也作用到逐字
    var off = Lrc.Parse("[offset:+500]\n[00:10.00]<00:10.00>啊<00:11.00>");
    Check(off[0].Words is { Count: 1 } ow && ow[0].At == TimeSpan.FromSeconds(9.5), "offset 作用到逐字");
    // 翻译合并保留逐字
    var tr = Lrc.Parse("[00:10.00]<00:10.00>Hello <00:10.50>world<00:11.00>", "[00:10.00]你好世界");
    Check(tr[0].Translation == "你好世界" && tr[0].Words is { Count: 2 }, "翻译合并保留逐字");

    // 酷狗 KRC（解密后的文本）
    var krc = Krc.Parse("[ar:歌手]\n[ti:歌名]\n[offset:0]\n[1000,2000]<0,500,0>一<500,500,0>二<1000,1000,0>三四\n[4000,1000]<0,1000,0>五");
    Eq(krc.Count, 2, "KRC 行数");
    Eq(krc[0].Text, "一二三四", "KRC 整句");
    Check(krc[0].Words is { Count: 3 } kw && kw[1].At == TimeSpan.FromMilliseconds(1500) && kw[2].Duration == TimeSpan.FromMilliseconds(1000), "KRC 逐字时间");
    var krcOff = Krc.Parse("[offset:200]\n[1000,500]<100,400,0>啊");
    Check(krcOff[0].At == TimeSpan.FromMilliseconds(800) && krcOff[0].Words![0].At == TimeSpan.FromMilliseconds(900), "KRC offset");
}

// ───────────── 日历：只有 DURATION 的日程 ─────────────
{
    Eq(CalendarIcs.ParseDuration("PT1H30M"), TimeSpan.FromMinutes(90), "DURATION PT1H30M");
    Eq(CalendarIcs.ParseDuration("P1DT2H"), TimeSpan.FromHours(26), "DURATION P1DT2H");
    Eq(CalendarIcs.ParseDuration("P2W"), TimeSpan.FromDays(14), "DURATION P2W");
    Check(CalendarIcs.ParseDuration("-PT15M") == null && CalendarIcs.ParseDuration("P") == null && CalendarIcs.ParseDuration("PT") == null && CalendarIcs.ParseDuration("abc") == null, "坏 DURATION");
    var day = DateTime.Today.AddDays(1);
    var ics = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a1\r\nSUMMARY:组会\r\nDTSTART:" + day.ToString("yyyyMMdd") + "T140000\r\nDURATION:PT45M\r\nEND:VEVENT\r\nEND:VCALENDAR";
    var ev = CalendarIcs.Expand(ics, DateTime.Today, DateTime.Today.AddDays(3), TimeZoneInfo.Local);
    Check(ev.Count == 1 && ev[0].End - ev[0].Start == TimeSpan.FromMinutes(45), "只有 DURATION 的日程按时长结束");
}

// ───────────── 4.3 第三波：更新包挑选 ─────────────
{
    string? PickZip(bool sc, params string[] names) { string? z = null; var rank = -1; foreach (var n in names) { var k = ReleaseAsset.Rank(n, sc); if (k >= 0 && k >= rank) { rank = k; z = n; } } return z; }
    Eq(PickZip(false, "Qisland-4.3.0-full-x64.zip", "Qisland-4.3.0-win-x64.zip"), "Qisland-4.3.0-win-x64.zip", "依赖运行时：拿 win-x64 包");
    Eq(PickZip(false, "Qisland-4.3.0-win-x64.zip", "Qisland-4.3.0-full-x64.zip"), "Qisland-4.3.0-win-x64.zip", "依赖运行时：顺序反过来也不拿 full");
    Eq(PickZip(true, "Qisland-4.3.0-win-x64.zip", "Qisland-4.3.0-full-x64.zip"), "Qisland-4.3.0-full-x64.zip", "自带运行时：拿 full 包");
    Check(PickZip(true, "Qisland-4.2.0-win-x64.zip") == null, "自带运行时：没有 full 包就不自动更新");
    Eq(PickZip(false, "notes.txt", "Qisland.zip"), "Qisland.zip", "旧规则：没有 win-x64 时用第一个 zip");
    Eq(PickZip(false, "Qisland-5.4.0-portable-x64.zip", "Qisland-5.4.0-win-x64.zip"), "Qisland-5.4.0-win-x64.zip", "依赖运行时：portable 在前也拿 win-x64");
    Eq(PickZip(false, "Qisland-5.4.0-win-x64.zip", "Qisland-5.4.0-portable-x64.zip"), "Qisland-5.4.0-win-x64.zip", "依赖运行时：portable 在后也拿 win-x64");
    Eq(PickZip(true, "Qisland-5.4.0-portable-x64.zip", "Qisland-5.4.0-full-x64.zip"), "Qisland-5.4.0-full-x64.zip", "自带运行时：portable 不顶替 full");
    Check(PickZip(false, "Qisland-5.4.0-portable-x64.zip") == null && PickZip(true, "Qisland-5.4.0-portable-x64.zip") == null, "独立便携包不作为自动更新包");
    // 4.2.0 及以前的规则（第一个 zip 或带 win-x64 的）永远拿不到 full 包
    string? Old(params string[] names) { string? z = null; foreach (var n in names) { if (!n.EndsWith(".zip")) continue; if (z == null || n.Contains("win-x64")) z = n; } return z; }
    Eq(Old("Qisland-4.3.0-full-x64.zip", "Qisland-4.3.0-win-x64.zip"), "Qisland-4.3.0-win-x64.zip", "旧更新器不会误拿 full 包");
    Check(!"Qisland-4.3.0-full-x64.zip".Contains("win-x64"), "full 包名不含 win-x64");
}

// ───────────── 5.0 零代码 DIY：收起胶囊编排 ─────────────
{
    var def = CapsuleLayout.Parse(null);
    Check(def.IsDefault(CapsuleState.Idle) && def.IsDefault(CapsuleState.Playing), "没有文件 = 4.3 原样（默认编排）");
    Eq(string.Join(",", def.Shown(CapsuleState.Idle, CapsuleSlot.Left)), "clock", "默认空闲左槽是时间");
    Eq(string.Join(",", def.Shown(CapsuleState.Idle, CapsuleSlot.Right)), "quota,weather", "默认空闲右槽：额度环 + 天气");
    Eq(string.Join(",", def.Shown(CapsuleState.Playing, CapsuleSlot.Right)), "bars", "默认播放右槽只有频谱");
    Check(!def.IsOn(CapsuleState.Playing, "clock"), "播放时的时间默认关");

    var round = CapsuleLayout.Parse(def.Serialize());
    Check(round.Idle.SequenceEqual(def.Idle) && round.Playing.SequenceEqual(def.Playing), "编排序列化往返一致");

    var l = CapsuleLayout.Parse("idle.left = weather\nidle.center = clock, -stats\nidle.right = quota\nplaying.right = clock, bars\nplaying.left = cover\n");
    Eq(string.Join(",", l.Shown(CapsuleState.Idle, CapsuleSlot.Center)), "clock,countdown", "自定义：时间居中，隐藏的系统状态不显示，漏写的倒计时补在后面");
    Check(l.Idle.Any(e => e.Id == "countdown" && e.On && e.Slot == CapsuleSlot.Center), "文件里漏掉的项按默认位置补上（倒计时回到中间）");
    Eq(string.Join(",", l.Shown(CapsuleState.Playing, CapsuleSlot.Right)), "clock,bars", "播放右槽按文件顺序");
    Check(l.IsOn(CapsuleState.Playing, "title") && l.Playing.First(e => e.Id == "title").Slot == CapsuleSlot.Center, "歌名漏写也补回中间");
    var re = CapsuleLayout.Parse(l.Serialize());
    Check(re.Idle.SequenceEqual(l.Idle) && re.Playing.SequenceEqual(l.Playing), "自定义编排往返一致");
    var g = CapsuleLayout.Default();
    g.Move(CapsuleState.Idle, 0, 1);   // 时间往下拖进中间那一组
    Check(g.Idle[0].Id == "countdown" && g.Idle[1] is { Id: "clock", Slot: CapsuleSlot.Center }, "拖过组界就跟着换槽位");
    g.Set(CapsuleState.Idle, "clock", slot: CapsuleSlot.Right);
    Check(g.Idle[^1] is { Id: "clock", Slot: CapsuleSlot.Right } && g.Idle.Select(e => e.Slot).SequenceEqual(g.Idle.Select(e => e.Slot).Order()), "改槽位后列表仍按左 / 中 / 右分组");
    var pl = CapsuleLayout.Default();
    pl.Move(CapsuleState.Playing, 1, 0);
    Check(pl.Playing.First(e => e.Id == "title").Slot == CapsuleSlot.Center && pl.Playing[0].Id == "cover", "歌名拖不出中间槽位");

    var junk = CapsuleLayout.Parse("idle.left = clock, clock, evil, ../x\nfoo.bar = clock\nidle.middle = weather\n# idle.left = weather\nIDLE.RIGHT = Weather");
    Eq(junk.Idle.Count(e => e.Id == "clock"), 1, "重复项只留一个");
    Check(junk.Idle.All(e => CapsuleLayout.Catalog(CapsuleState.Idle).Any(c => c.Id == e.Id)), "不认识的项 / 槽位 / 状态都忽略");
    Check(junk.Idle.First(e => e.Id == "weather").Slot == CapsuleSlot.Right, "大小写不敏感");
    var none = CapsuleLayout.Parse("idle.left = -clock, -weather, -countdown, -stats, -quota");
    Check(none.IsDefault(CapsuleState.Idle), "一项都不显示时退回默认，胶囊不会变空壳");
    var lockT = CapsuleLayout.Parse("playing.left = title, cover");
    Check(lockT.Playing.First(e => e.Id == "title").Slot == CapsuleSlot.Center, "歌名固定在中间");
    lockT.Set(CapsuleState.Playing, "title", slot: CapsuleSlot.Right);
    Check(lockT.Playing.First(e => e.Id == "title").Slot == CapsuleSlot.Center, "Set 也挪不走歌名");
    var mv = CapsuleLayout.Default();
    mv.Move(CapsuleState.Idle, 0, 4);
    Eq(mv.Idle[^1].Id, "clock", "拖拽排序：第一项挪到最后");
    mv.Move(CapsuleState.Idle, 4, 99);
    Eq(mv.Idle[^1].Id, "clock", "越界目标夹住");
    Check(CapsuleLayout.Parse("idle.left = clock\r\nidle.right = weather\r\n").IsOn(CapsuleState.Idle, "weather"), "Windows 换行");
}

// ───────────── 5.0：组件页顺序（widgets.txt 旧文件迁移） ─────────────
{
    string[] known = ["weather", "school", "quick", "todo", "clip", "calendar", "timer", "health", "system", "devices"];
    var old = WidgetOrder.Parse(["# Qisland 组件页", "weather", "-todo", "clip", "calendar", "timer", "system"], known);
    Eq(string.Join(",", old.Select(w => w.Id)), "weather,school,quick,todo,clip,calendar,timer,health,system,devices", "旧文件：新组件插在默认位置，顺序保留");
    Check(!old.First(w => w.Id == "todo").On, "旧文件里隐藏的仍然隐藏");
    Check(old.First(w => w.Id == "quick").On, "新加的快捷按钮默认显示（没按钮时卡片自己不占位）");
    var custom = WidgetOrder.Parse(["system", "weather", "-clip", "bogus", "SYSTEM"], known);
    Eq(custom[0].Id, "system", "自定义顺序保留");
    Eq(custom.Count, known.Length, "不认识的行忽略、重复的去掉、缺的补齐");
    var lines = WidgetOrder.Serialize(custom, known);
    var back = WidgetOrder.Parse(lines, known);
    Check(back.SequenceEqual(custom), "widgets.txt 往返一致");
    var mv = custom.ToList(); WidgetOrder.Move(mv, 0, 2);
    Eq(mv[2].Id, "system", "拖拽：0 → 2");
    WidgetOrder.Move(mv, -1, 3);
    Eq(mv[2].Id, "system", "非法来源不动");
}

// ───────────── 5.0：theme.json 主题包 ─────────────
{
    Eq(Argb.Parse("#0A84FF"), new Argb(0xFF, 0x0A, 0x84, 0xFF), "颜色 #RRGGBB");
    Eq(Argb.Parse("#0A84FF80"), new Argb(0x80, 0x0A, 0x84, 0xFF), "颜色 #RRGGBBAA（CSS 写法）");
    Eq(Argb.Parse("#fff"), new Argb(0xFF, 0xFF, 0xFF, 0xFF), "颜色 #RGB");
    Check(Argb.Parse("red") == null && Argb.Parse("#12345") == null && Argb.Parse("#GGGGGG") == null && Argb.Parse("rgb(1,2,3)") == null, "非法颜色不认");
    Check(Math.Abs(Argb.Contrast(new Argb(255, 0, 0, 0), new Argb(255, 255, 255, 255)) - 21) < 0.01, "黑白对比度 21");

    var p = ThemePack.Parse("{\"name\":\"测试\",\"material\":\"solid\",\"background\":\"#101018\",\"text\":\"#F0F0F0\",\"accent\":\"#8C7DFF\",\"radius\":28,\"opacity\":0.9}", out var err, out var warn);
    Check(p != null && err == null && warn.Count == 0, "合法主题包");
    Eq(p!.Radius, 28.0, "圆角");
    Check(p.DarkBase, "深色底 → 深色外观");

    var bad = ThemePack.Parse("{\"name\":\"坏\",\"material\":\"solid\",\"background\":\"#10101800\",\"text\":\"#111111\",\"radius\":999,\"opacity\":0,\"blur\":-3,\"card\":\"#FFFFFFFF\",\"accent\":\"javascript:alert(1)\",\"font\":\"Arial; } <script>\",\"evil\":1}", out err, out warn);
    Check(bad != null, "坏字段不整份拒绝");
    Eq(bad!.Background!.Value.A, (byte)0xE6, "纯色底透明度下限（不会透明到看不见）");
    Check(bad.Text == null, "文字和底色对比度不够时退回默认");
    Eq(bad.Radius, ThemePack.MaxRadius, "圆角上限");
    Eq(bad.Opacity, ThemePack.MinOpacity, "不透明度下限 0.6");
    Eq(bad.Blur, 0.0, "模糊下限 0");
    Eq(bad.Card!.Value.A, (byte)0xC8, "卡片透明度上限");
    Check(bad.Accent == null && bad.Font == null, "非法强调色、带脚本字符的字体名都丢掉");
    Check(warn.Count >= 8 && warn.Any(w => w.Contains("evil")), "每一处忽略 / 钳位都有说明");

    var glass = ThemePack.Parse("{\"name\":\"雾\",\"material\":\"frosted\",\"background\":\"#FFFFFF05\"}", out _, out _);
    Eq(glass!.Background!.Value.A, (byte)0x26, "玻璃底透明度下限 15%");

    string?[] fatal = [null, "", "[]", "\"x\"", "{\"author\":\"a\"}", "{name:1", "{\"name\":\"\\u0000\\u0007\"}", "{\"name\":\"" + new string('x', 40000) + "\"}"];
    Check(fatal.All(f => ThemePack.Parse(f, out var e, out _) == null && e != null), "空 / 非对象 / 没名字 / 坏 JSON / 超过 32 KB 整份拒绝");
    Check(ThemePack.Parse("{\"name\":1}", out _, out _) == null, "name 不是文字");
    var deep = "{\"name\":\"d\",\"x\":" + string.Concat(Enumerable.Repeat("[", 50)) + string.Concat(Enumerable.Repeat("]", 50)) + "}";
    Check(ThemePack.Parse(deep, out var de, out _) == null && de != null, "嵌套过深拒绝");
    var rtl = ThemePack.Parse("{\"name\":\"a\\u202Eb\\nc\"}", out _, out _);
    Eq(rtl!.Name, "abc", "名字去掉控制字符和反向字符");
    var longName = ThemePack.Parse("{\"name\":\"" + new string('名', 50) + "\"}", out _, out var lw);
    Check(longName!.Name.Length == 24 && lw.Count == 1, "名字截到 24 字");

    var basePack = ThemePack.Parse("{\"name\":\"底\",\"background\":\"#101010\",\"backgroundEnd\":\"#000000\",\"accent\":\"#FF0000\",\"radius\":20}", out _, out _)!;
    var diff = ThemePack.Parse("{\"name\":\"差异\",\"accent\":\"#00FF00\"}", out _, out _)!;
    var merged = basePack.Merge(diff);
    Check(merged.Accent == new Argb(0xFF, 0, 0xFF, 0) && merged.Radius == 20 && merged.Background == basePack.Background && merged.BackgroundEnd == basePack.BackgroundEnd, "差异合并：只盖写了的字段");
    var diff2 = ThemePack.Parse("{\"name\":\"换底\",\"background\":\"#202020\"}", out _, out _)!;
    Check(basePack.Merge(diff2).BackgroundEnd == null, "只换上端底色时不沿用旧的渐变下端");

    var exp = p.ToJson();
    var back = ThemePack.Parse(exp, out _, out var bw);
    Check(back != null && bw.Count == 0 && back == p, "导出再导入完全一致");
    Check(exp.Contains("\"测试\"") && exp.Contains("qisland-theme/1"), "导出中文不转义、带格式标记");
    Eq(ThemePack.SafeFileName("极夜/曜石..\\x"), "极夜曜石x.json", "导入文件名只留安全字符");
    Eq(ThemePack.SafeFileName("../.."), "theme.json", "空文件名兜底");
    var noBg = ThemePack.Parse("{\"name\":\"黑字\",\"text\":\"#050505\"}", out _, out _)!;
    Check(noBg.Text != null && noBg.Sanitized(null, new Argb(0xFF, 0x12, 0x12, 0x14)).Text == null, "没写底色时按当前外观的底色检查对比度");

    // 仓库里的三套官方主题：都要能无警告通过校验，文字对比度合格
    var dir = AppContext.BaseDirectory;
    for (var i = 0; i < 6 && !Directory.Exists(Path.Combine(dir, "themes")); i++) dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)) ?? dir;
    var themeDir = Path.Combine(dir, "themes");
    var files = Directory.Exists(themeDir) ? Directory.GetFiles(themeDir, "*.json") : [];
    Eq(files.Length, 3, "仓库 themes/ 里 3 套官方主题");
    foreach (var f in files)
    {
        var tp = ThemePack.Parse(File.ReadAllText(f), out var te, out var tw);
        Check(tp != null && te == null && tw.Count == 0, "官方主题无警告：" + Path.GetFileName(f) + (tw.Count > 0 ? " " + string.Join("；", tw) : ""));
        Check(tp?.Text != null && tp.Subtext != null && tp.Accent != null && tp.Background != null, "官方主题字段齐全：" + Path.GetFileName(f));
    }
}

// ───────────── 5.0：快捷按钮 ─────────────
{
    Check(QuickActions.SafeWebUrl("https://github.com/Qiuizi/Qisland") != null, "https 网址");
    Check(QuickActions.SafeWebUrl("http://example.com/a?b=c") != null, "http 网址");
    string[] badUrls = ["javascript:alert(1)", "file:///C:/Windows/win.ini", "ftp://x.com", "https://", "github.com", "https://a.com/ b", "https://user:pw@a.com", "ms-settings:privacy", "https://a.com\n", " ", "vbscript:x"];
    Check(badUrls.All(u => QuickActions.SafeWebUrl(u) == null), "非 http(s)、不完整、带空白 / 账号的网址都拒绝");

    Check(QuickActions.SafeLoopbackUrl("http://127.0.0.1:9840/v1/island/push") != null, "本机 127.0.0.1");
    Check(QuickActions.SafeLoopbackUrl("http://localhost:8080/run") != null, "本机 localhost");
    Check(QuickActions.SafeLoopbackUrl("http://[::1]:9840/") != null, "本机 ::1");
    string[] badLocal = ["http://192.168.1.2:80/", "http://127.0.0.1.evil.com:80/", "http://localhost.evil.com:9840/", "http://127.0.0.1/", "https://example.com:443/", "http://0.0.0.0:9840/", "http://127.0.0.2:9840/"];
    Check(badLocal.All(u => QuickActions.SafeLoopbackUrl(u) == null), "非回环地址 / 没写端口都拒绝");

    Func<string, bool> exists = s => s is @"C:\Windows\System32\notepad.exe" or @"D:\Demo";
    Check(QuickActions.ValidatePath(@"C:\Windows\System32\notepad.exe", exists) == null, "存在的程序路径");
    Check(QuickActions.ValidatePath(@"D:\Demo", exists) == null, "存在的文件夹");
    Check(QuickActions.ValidatePath(@"C:\nope.exe", exists) == "这个路径不存在", "不存在的路径拒绝");
    string[] badPaths = ["notepad.exe", @"C:\a.exe"" & calc", @"C:\a.exe | calc", @"C:\a.exe > x", @"\\server\share\x.exe", @"C:\Windows\..\x.exe", @"%COMSPEC%", "cmd /c calc", @"C:\a^b.exe", "", @"C:", "C:x.exe", "//server/share"];
    Check(badPaths.All(b => QuickActions.ValidatePath(b, _ => true) != null), "相对路径、命令行字符、网络共享、.. 都拒绝");

    var ok = new QuickAction("★", "主页", QuickKind.Url, "https://github.com");
    Check(QuickActions.Validate(ok, null) == null, "合法网页按钮");
    Check(QuickActions.Validate(ok with { Title = "" }, null) != null, "没名字不行");
    Check(QuickActions.Validate(new QuickAction("☕", "歇会", QuickKind.Notify, "站起来走走"), null) == null, "岛上提醒");
    Check(QuickActions.Validate(new QuickAction("☕", "歇会", QuickKind.Notify, new string('a', 121)), null) != null, "提醒超长");
    Check(QuickActions.Validate(new QuickAction("⚡", "推送", QuickKind.Local, "http://127.0.0.1:9840/v1/island/push", new string('a', 5000)), null) != null, "请求内容超长");
    Eq(QuickActions.CleanTitle("一二三四五六七八九十"), "一二三四五六七八", "标题最多 8 个字");
    Eq(QuickActions.CleanIcon(""), "⚡", "空图标兜底");
    Eq(QuickActions.CleanIcon("👨‍👩‍👧🚀🎵"), "👨‍👩‍👧🚀", "图标最多两个字符元素（组合 emoji 算一个）");
    Eq(QuickActions.CleanTitle("a\u0000b\nc"), "abc", "标题去控制字符");

    var list = new List<QuickAction>
    {
        ok,
        new("✎", "记事本", QuickKind.Open, @"C:\Windows\System32\notepad.exe"),
        new("☕", "歇会", QuickKind.Notify, "站起来走走"),
        new("⚡", "推送", QuickKind.Local, "http://127.0.0.1:9840/v1/island/push", "{\"title\":\"hi\"}"),
    };
    var json = QuickActions.Serialize(list);
    var back = QuickActions.Parse(json);
    Check(back.SequenceEqual(list), "快捷按钮序列化往返一致");
    Check(json.Contains("记事本") && !json.Contains("\\u"), "存盘中文不转义");
    var mixed = QuickActions.Parse("[{\"icon\":\"★\",\"title\":\"坏\",\"kind\":\"url\",\"target\":\"javascript:alert(1)\"},{\"title\":\"x\",\"kind\":\"shell\",\"target\":\"calc\"},{\"title\":\"本机\",\"kind\":\"local\",\"target\":\"http://10.0.0.1:80/\"},{\"title\":\"好\",\"kind\":\"url\",\"target\":\"https://a.com\"},null]");
    Eq(mixed.Count, 1, "读文件时坏按钮（脚本网址、未知动作、非本机地址）跳过");
    Check(QuickActions.Parse("not json").Count == 0 && QuickActions.Parse(null).Count == 0 && QuickActions.Parse("{}").Count == 0, "坏文件 = 没按钮");
    var many = QuickActions.Serialize(Enumerable.Range(0, 20).Select(i => ok with { Title = "b" + i }));
    Eq(QuickActions.Parse(many).Count, QuickActions.Max, "最多 12 个");
}

// ───────────── 5.0：L2 声明式卡片 / L3 分级 ─────────────
{
    static System.Text.Json.JsonElement J(string s) => System.Text.Json.JsonDocument.Parse(s).RootElement.Clone();
    var now = new DateTime(2026, 11, 28, 10, 0, 0);

    // plugin.json 解析
    var good = PluginManifest.Parse("""
    { "id": "demo-card", "name": "演示", "tier": "declarative", "icon": "★",
      "permissions": { "domains": ["api.example.com"] },
      "config_schema": [ { "key": "repo", "label": "仓库", "type": "text", "default": "a/b", "pattern": "^[a-z]+/[a-z]+$" } ],
      "sources": { "r": { "type": "https", "url": "https://api.example.com/repos/{{config.repo|path}}", "interval_seconds": 5, "headers": { "Accept": "application/json" } } },
      "card": [ { "type": "header", "title": "{{config.repo}}" }, { "type": "metric", "value": "{{r.stars|compact}}" } ] }
    """);
    Check(good.IsValid, "L2 plugin.json 解析：" + string.Join("；", good.Errors));
    Eq(good.Tier, PluginTier.Declarative, "tier = declarative");
    Eq(good.Sources[0].IntervalSeconds, 60, "刷新间隔钳到 ≥ 60 秒");
    Eq(PluginManifest.Parse("""{ "id": "x", "type": "declarative-card", "card": [ { "type": "header", "title": "t" } ] }""").Tier, PluginTier.Declarative, "type: declarative-card 也认");
    Eq(PluginManifest.Parse("""{ "id": "old", "entry": "run.ps1", "permissions": ["network"] }""").Tier, PluginTier.Process, "旧版带 entry 的插件识别为 L3");
    Eq(UrlPolicy.ClampInterval(0), CardLimits.DefaultIntervalSeconds, "没写间隔用默认 300 秒");
    Eq(UrlPolicy.ClampInterval(999999), CardLimits.MaxIntervalSeconds, "间隔上限 1 天");

    string Bad(string json) => string.Join("；", PluginManifest.Parse(json).Errors);
    Check(Bad("""{ "id": "x", "tier": "declarative", "entry": "run.ps1", "card": [ { "type": "header", "title": "t" } ] }""").Contains("entry"), "L2 不能带 entry");
    Check(Bad("""{ "id": "x", "tier": "declarative", "script": "alert(1)", "card": [ { "type": "header", "title": "t" } ] }""").Contains("script"), "L2 不能带 script");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com","b.com","c.com","d.com"] }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("最多"), "域名最多 3 个");
    foreach (var d in new[] { "127.0.0.1", "localhost", "192.168.1.1", "printer.local", "nas.lan", "[::1]", "*.github.com", "intranet" })
        Check(!PluginManifest.Parse($$"""{ "id": "x", "permissions": { "domains": ["{{d}}"] }, "card": [ { "type": "header", "title": "t" } ] }""").IsValid, "白名单拒绝 " + d);
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "sources": { "r": { "type": "https", "url": "https://b.com/x" } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("白名单"), "数据源域名必须在白名单里");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "sources": { "r": { "type": "https", "url": "http://a.com/x" } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("https"), "只允许 https");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "sources": { "r": { "type": "https", "url": "https://a.com:8443/x" } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("443"), "只允许 443 端口");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "config_schema": [ { "key": "h", "type": "text" } ], "sources": { "r": { "type": "https", "url": "https://{{config.h}}/x" } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("模板"), "域名部分不能用模板");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "sources": { "r": { "type": "https", "url": "https://u:p@a.com/x" } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("用户名"), "网址不能带账号密码");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "sources": { "r": { "type": "https", "url": "https://a.com/x", "headers": { "Host": "evil.com" } } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("Host"), "不允许覆盖 Host 头");
    Check(Bad("""{ "id": "x", "permissions": { "domains": ["a.com"] }, "sources": { "r": { "type": "https", "url": "https://a.com/x", "headers": { "Authorization": "Bearer x" } } }, "card": [ { "type": "header", "title": "t" } ] }""").Length > 0, "不允许 Authorization 头");
    Check(UrlPolicy.IsHeaderAllowed("User-Agent", "Qisland", out _) && !UrlPolicy.IsHeaderAllowed("Accept", "a\r\nX-Evil: 1", out _), "请求头值不能换行注入");
    Check(Bad("""{ "id": "x", "sources": { "r": { "type": "ftp", "url": "x" } }, "card": [ { "type": "header", "title": "t" } ] }""").Contains("不支持"), "未知数据源类型");
    Check(Bad("""{ "id": "x", "card": [ { "type": "header", "title": "{{nope.a}}" } ] }""").Contains("nope"), "引用不存在的数据源");
    Check(Bad("""{ "id": "x", "card": [ { "type": "header", "title": "{{config.k}}" } ] }""").Contains("参数"), "引用没声明的参数");
    Check(Bad("""{ "id": "x", "card": [ { "type": "header", "title": "{{now.date|eval}}" } ] }""").Contains("过滤器"), "不认识的过滤器");
    Check(Bad("""{ "id": "../evil", "card": [ { "type": "header", "title": "t" } ] }""").Contains("id"), "id 防路径穿越");
    Check(Bad("{ not json").Contains("JSON"), "坏 JSON");
    Check(Bad(new string(' ', 70000)).Length > 0, "超大 plugin.json 拒绝");
    Check(Bad("""{ "id": "x", "card": [] }""").Length > 0, "空 card 拒绝");

    // 运行时网址检查 / 内网拒绝 / 重定向
    string[] dom = ["api.example.com"];
    Check(UrlPolicy.CheckHttps("https://api.example.com/a?b=1", dom, out _, out _), "白名单内 https 通过");
    foreach (var u in new[] { "http://api.example.com/", "https://api.example.com:8443/", "https://127.0.0.1/", "https://2130706433/", "https://0x7f000001/", "https://[::1]/", "https://evil.com/", "https://api.example.com.evil.com/", "https://user@api.example.com/", "https://localhost/" })
        Check(!UrlPolicy.CheckHttps(u, dom, out _, out _), "运行时拒绝 " + u);
    var from = new Uri("https://api.example.com/a");
    Check(UrlPolicy.CheckRedirect(from, "/b", dom, 1, out var nx, out _) && nx!.AbsoluteUri == "https://api.example.com/b", "白名单内相对重定向");
    Check(!UrlPolicy.CheckRedirect(from, "https://evil.com/", dom, 1, out _, out _), "禁止跨白名单重定向");
    Check(!UrlPolicy.CheckRedirect(from, "http://api.example.com/b", dom, 1, out _, out _), "禁止降级到 http 的重定向");
    Check(!UrlPolicy.CheckRedirect(from, "/b", dom, CardLimits.MaxRedirects + 1, out _, out _), "重定向次数有上限");
    foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "172.31.255.255", "192.168.0.1", "169.254.169.254", "100.64.0.1", "0.0.0.0", "224.0.0.1", "::1", "fe80::1", "fd00::1", "::ffff:192.168.1.1", "::ffff:127.0.0.1" })
        Check(!UrlPolicy.IsPublicAddress(System.Net.IPAddress.Parse(ip)), "建连时拒绝内网 / 回环 " + ip);
    foreach (var ip in new[] { "140.82.112.6", "1.1.1.1", "2606:4700:4700::1111", "172.32.0.1" })
        Check(UrlPolicy.IsPublicAddress(System.Net.IPAddress.Parse(ip)), "公网地址放行 " + ip);
    Eq(CardLimits.MaxBodyBytes, 256 * 1024, "响应体上限 256 KiB");
    Eq(CardLimits.RequestTimeout, TimeSpan.FromSeconds(8), "单次超时 8 秒");

    // 本机数据源：必须声明 + 逐项同意（同意由宿主管，这里查声明）
    var local = PluginManifest.Parse("""{ "id": "lan", "permissions": { "local": ["127.0.0.1:9840"] }, "sources": { "s": { "type": "local", "url": "http://127.0.0.1:9840/v1/health" } }, "card": [ { "type": "header", "title": "t" } ] }""");
    Check(local.IsValid && local.LocalSources.Single() == "127.0.0.1:9840", "本机数据源声明");
    Check(!UrlPolicy.CheckLocal("http://127.0.0.1:9841/", local.LocalSources, out _, out _), "本机数据源换端口拒绝");
    Check(!PluginManifest.Parse("""{ "id": "lan", "permissions": { "local": ["8.8.8.8:53"] }, "card": [ { "type": "header", "title": "t" } ] }""").IsValid, "公网地址不能当本机数据源");

    // JSON 路径
    var doc = J("""{ "a": { "b": [ { "n": "x" }, { "n": "y" } ] }, "k-1": 5, "list": [1, 2, 3, 4], "deep": [[[1]]] }""");
    Eq(JsonPick.Select(doc, "$.a.b[0].n").Single().GetString(), "x", "点路径 + 数组下标");
    Eq(JsonPick.Select(doc, "$.a.b[-1].n").Single().GetString(), "y", "负下标取最后一个");
    Eq(JsonPick.Select(doc, "$['k-1']").Single().GetInt32(), 5, "引号字段名");
    Eq(JsonPick.Select(doc, "$.a.b[*].n").Count, 2, "[*] 展开");
    Eq(JsonPick.Select(doc, "$.nope.x").Count, 0, "不存在的路径为空");
    Check(!JsonPick.IsValidPath("$..a", out _) && !JsonPick.IsValidPath("$.a[?(@.x)]", out _) && !JsonPick.IsValidPath("$.a[*].b[*]", out _), "不支持递归下降 / 过滤表达式 / 多个 [*]");
    Check(!JsonPick.IsValidPath(string.Concat(Enumerable.Repeat(".a", 30)), out _), "路径深度有上限");

    // 模板与转义
    var ctx = new CardContext
    {
        Config = new Dictionary<string, string> { ["repo"] = "a/b", ["q"] = "x y&z=1#frag", ["evil"] = "../../admin", ["cur"] = "USD", ["inj"] = "{{config.repo}}" },
        Data = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["r"] = J("""{ "stars": 12345, "title": "Hello\u0007\nWorld", "rates": { "USD": 0.14 }, "pushed": "2026-11-27T10:00:00+08:00", "pts": [{ "d": 10 }, { "d": 20 }, { "d": 15 }, { "d": 30 }], "long": "%%LONG%%" }""".Replace("%%LONG%%", new string('a', 5000))),
        },
        Now = now,
    };
    Eq(CardTemplate.Render("{{r.stars|compact}} ★", ctx), "12.3k ★", "compact");
    Eq(CardTemplate.Render("{{r.stars|num}}", ctx), "12,345", "千分位");
    Eq(CardTemplate.Render("{{r.rates.{cur}|inv|fixed:2}}", ctx), "7.14", "路径里引用配置 + 倒数 + 小数位");
    Eq(CardTemplate.Render("{{r.stars|div:1000|round:1}}k", ctx), "12.3k", "简单算术");
    Eq(CardTemplate.Render("{{r.stars|mul:0|percent}}", ctx), "0%", "百分比映射");
    Eq(CardTemplate.Render("{{r:$.pts[*].d|sum}} / {{r:$.pts[*].d|max}} / {{r:$.pts[*].d|delta|sign}}", ctx), "75 / 30 / +20", "数组聚合");
    Eq(CardTemplate.Render("{{r:$.pts[*].d|growth:2|percent|sign}}", ctx), "+50%", "环比");
    Eq(CardTemplate.Render("{{r.title}}", ctx), "Hello World", "控制字符清掉");
    Check(CardTemplate.Render("{{r.long}}", ctx).Length <= CardLimits.MaxText + 1, "超长字符串截断");
    Eq(CardTemplate.Render("{{r.missing}}|{{r.missing|default:无}}", ctx), "—|无", "缺数据显示 —，default 兜底");
    Eq(CardTemplate.Render("{{config.inj}}", ctx), "{{config.repo}}", "值里的 {{ }} 不会被二次展开");
    Eq(CardTemplate.Render("{{r.pushed|ago}}", ctx), "1 天前", "相对时间");
    Eq(CardTemplate.RenderUrl("https://api.example.com/repos/{{config.repo|path}}", ctx), "https://api.example.com/repos/a/b", "path 按段编码保留 /");
    Eq(CardTemplate.RenderUrl("https://api.example.com/s?q={{config.q}}", ctx), "https://api.example.com/s?q=x%20y%26z%3D1%23frag", "默认整体 URL 编码，& = # 不能注入参数");
    Eq(CardTemplate.RenderUrl("https://api.example.com/x/{{config.repo}}", ctx), "https://api.example.com/x/a%2Fb", "默认编码连 / 也转义");
    Check(CardTemplate.RenderUrl("https://api.example.com/repos/{{config.evil|path}}", ctx) == null, "path 里的 .. 拒绝");
    Check(CardTemplate.RenderUrl("https://api.example.com/{{r.missing}}", ctx) == null, "缺参数不发请求");
    var bad = new CardContext { Config = new Dictionary<string, string> { ["cur"] = "../x" }, Data = ctx.Data, Now = now };
    Eq(CardTemplate.Render("{{r.rates.{cur}}}", bad), "—", "路径占位符只接受字母数字");

    // 6 种原语校验
    IReadOnlyList<string> noS = [], noC = [];
    Check(PluginManifest.PrimitiveTypes.Length == 6, "原语正好 6 种");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "metric" }"""), noS, noC).Count > 0, "metric 缺 value");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "progress", "value": 0.5 }"""), noS, noC).Count == 0, "progress 数字值");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "sparkline", "points": [1, 2, "x"] }"""), noS, noC).Count > 0, "sparkline 只收数字");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "sparkline", "points": [1, 2, 3] }"""), noS, noC).Count == 0, "sparkline 数字数组");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "badge_row", "badges": [ {"text":"1"},{"text":"2"},{"text":"3"},{"text":"4"},{"text":"5"},{"text":"6"},{"text":"7"} ] }"""), noS, noC).Count > 0, "徽章最多 6 个");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "badge_row", "badges": [ { "text": "a", "tone": "rainbow" } ] }"""), noS, noC).Count > 0, "徽章颜色白名单");
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "action_row", "actions": [ {"label":"a","kind":"refresh"},{"label":"b","kind":"refresh"},{"label":"c","kind":"refresh"},{"label":"d","kind":"refresh"},{"label":"e","kind":"refresh"} ] }"""), noS, noC).Count > 0, "按钮最多 4 个");
    foreach (var u in new[] { "http://a.com", "javascript:alert(1)", "file:///C:/x", "ms-settings:privacy", "https://{{config.x}}/", "https://u@a.com/" })
        Check(PluginManifest.ValidatePrimitive(J($$"""{ "type": "action_row", "actions": [ { "label": "x", "kind": "open_url", "url": "{{u}}" } ] }"""), noS, noC).Count > 0, "按钮拒绝 " + u);
    foreach (var k in new[] { "run", "exec", "shell", "open_file", "post" })
        Check(PluginManifest.ValidatePrimitive(J($$"""{ "type": "action_row", "actions": [ { "label": "x", "kind": "{{k}}" } ] }"""), noS, noC).Count > 0, "按钮动作只有 open_url / refresh：拒绝 " + k);
    Check(PluginManifest.ValidatePrimitive(J("""{ "type": "chart3d" }"""), noS, noC).Count > 0, "未知原语");

    // 求值：错误态 / 加载中 / 正常
    var st = new Dictionary<string, SourceState>();
    var cfg = good.EffectiveConfig(null);
    Eq(cfg["repo"], "a/b", "默认配置");
    Eq(good.EffectiveConfig(new Dictionary<string, string> { ["repo"] = "BAD VALUE" })["repo"], "a/b", "不合法的配置退回默认值");
    var v0 = CardEvaluator.Evaluate(good, cfg, st, now);
    Check(v0.Pending && v0.Notice == "加载中…" && ((HeaderNode)v0.Nodes[0]).Status == "idle", "加载中");
    st["r"] = new SourceState(null, "超时", now);
    var v1 = CardEvaluator.Evaluate(good, cfg, st, now);
    Check(v1.Notice != null && ((HeaderNode)v1.Nodes[0]).Status == "error" && ((MetricNode)v1.Nodes[1]).Value == "—", "错误态：状态点变红、数值显示 —");
    st["r"] = new SourceState(J("""{ "stars": 2048 }"""), null, now);
    var v2 = CardEvaluator.Evaluate(good, cfg, st, now);
    Check(v2.Notice == null && ((MetricNode)v2.Nodes[1]).Value == "2k" && ((HeaderNode)v2.Nodes[0]).Title == "a/b", "正常渲染");
    Eq(CardEvaluator.SourceUrl(good, good.Sources[0], cfg, new Dictionary<string, System.Text.Json.JsonElement>(), out _)!.AbsoluteUri, "https://api.example.com/repos/a/b", "宿主拼出的请求地址");

    // 倒计时
    var cd = CardCountdown.Compute("2026-12-01", "2026-11-01", now)!.Value;
    Eq(cd.GetProperty("days").GetInt32(), 3, "倒计时天数");
    Check(Math.Abs(cd.GetProperty("progress").GetDouble() - 27.4167 / 30) < 0.001, "倒计时进度");
    Check(CardCountdown.Compute("2026-01-01", "", now)!.Value.GetProperty("passed").GetBoolean(), "已过去的日期");
    Check(CardCountdown.Compute("明天", "", now) == null, "坏日期");

    // L3 输出
    var l3 = PluginManifest.Parse("""{ "id": "legacy", "entry": "run.ps1", "config": { "city": "x" } }""");
    Check(l3.IsValid && l3.Tier == PluginTier.Process, "L3 解析");
    var out1 = ProcessOutput.Parse(l3, """{ "components": [ { "text": "CPU 30%", "icon": "\uE950" }, { "text": "下载", "progress": 0.42 } ] }""", now);
    Check(out1 != null && out1.Nodes.OfType<ProgressNode>().Single().Fraction == 0.42 && out1.Nodes.OfType<BadgeRowNode>().Single().Badges[0].Text == "CPU 30%", "旧版组件输出转卡片");
    var out2 = ProcessOutput.Parse(l3, """{ "card": [ { "type": "metric", "value": "42", "unit": "℃" }, { "type": "action_row", "actions": [ { "label": "坏", "kind": "exec" } ] } ] }""", now);
    Check(out2 != null && out2.Nodes.Count == 1 && out2.Nodes[0] is MetricNode, "L3 输出 card 同样过原语校验（exec 按钮丢掉）");
    Check(ProcessOutput.Parse(l3, new string('x', 70 * 1024), now) == null, "L3 输出超限丢弃");
    Check(!PluginManifest.Parse("""{ "id": "x", "entry": "../../Windows/System32/cmd.exe" }""").IsValid, "L3 入口不能越出插件目录");
    Check(!PluginManifest.Parse("""{ "id": "x", "entry": "run.js" }""").IsValid, "L3 入口类型白名单");

    // 权限升级检测
    var g1 = PluginGrant.Of(good);
    Eq(PluginPermissions.Escalations(null, g1).Count, 1, "首次启用要确认");
    Eq(PluginPermissions.Escalations(g1, g1).Count, 0, "没变化不用再确认");
    var more = PluginManifest.Parse(good.Domains.Count == 1 ? """{ "id": "demo-card", "permissions": { "domains": ["api.example.com", "cdn.example.com"] }, "card": [ { "type": "header", "title": "t" } ] }""" : "");
    Check(PluginPermissions.Escalations(g1, PluginGrant.Of(more)).Any(x => x.Contains("cdn.example.com")), "域名增多要重新确认");
    var fewer = PluginManifest.Parse("""{ "id": "demo-card", "permissions": { "domains": [] }, "card": [ { "type": "header", "title": "t" } ] }""");
    Eq(PluginPermissions.Escalations(g1, PluginGrant.Of(fewer)).Count, 0, "域名变少不用确认");
    var up = PluginManifest.Parse("""{ "id": "demo-card", "tier": "process", "entry": "run.ps1" }""");
    Check(PluginPermissions.Escalations(g1, PluginGrant.Of(up, "AA")).Any(x => x.Contains("L3")), "L2 升级为 L3 要重新确认");
    var p1 = PluginGrant.Of(up, "AA");
    Check(PluginPermissions.Escalations(p1, PluginGrant.Of(up, "BB")).Any(x => x.Contains("SHA-256")), "L3 入口内容变了要重新确认");
    Check(PluginPermissions.Escalations(p1, PluginGrant.Of(PluginManifest.Parse("""{ "id": "demo-card", "tier": "process", "entry": "other.exe" }"""), "AA")).Any(x => x.Contains("入口文件")), "L3 换入口要重新确认");
    Check(PluginPermissions.Escalations(g1, PluginGrant.Of(local)).Any(x => x.Contains("本机数据源")), "新增本机数据源要重新确认");

    // 6 个官方示例插件：全量 Schema 校验 + 离线样例数据求值
    var root = AppContext.BaseDirectory;
    while (root != null && !Directory.Exists(Path.Combine(root, "plugins", "official"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
    Check(root != null, "找到 plugins/official");
    var officials = root == null ? [] : Directory.GetDirectories(Path.Combine(root, "plugins", "official")).OrderBy(x => x).ToArray();
    Eq(officials.Length, 6, "官方示例插件 6 个");
    var mocks = new Dictionary<string, Dictionary<string, string>>
    {
        ["github-repo-radar"] = new() { ["repo"] = """{ "stargazers_count": 1280, "forks_count": 96, "open_issues_count": 7, "subscribers_count": 21, "language": "C#", "description": "Windows 灵动岛", "pushed_at": "2026-11-27T12:00:00Z" }""" },
        ["exchange-rate-watch"] = new() { ["rx"] = """{ "result": "success", "time_last_update_unix": 1764288000, "rates": { "CNY": 1, "USD": 0.1406, "EUR": 0.1215, "JPY": 21.6, "HKD": 1.094 } }""" },
        ["hn-top-pulse"] = new() { ["top"] = "[101, 102, 103]", ["s1"] = """{ "id": 101, "title": "Show HN: 示例", "score": 512, "by": "demo", "descendants": 128, "time": 1764280000 }""", ["s2"] = """{ "id": 102, "title": "Second story", "score": 300 }""" },
        ["npm-package-stats"] = new() { ["range"] = "{ \"downloads\": [" + string.Join(",", Enumerable.Range(0, 30).Select(i => $"{{ \"day\": \"2026-10-{i + 1:00}\", \"downloads\": {1000 + i * 37 + (i % 7 == 5 ? -300 : 0)} }}")) + "] }" },
    };
    foreach (var dir in officials)
    {
        var id = Path.GetFileName(dir);
        var m = PluginManifest.Parse(File.ReadAllText(Path.Combine(dir, "plugin.json")));
        Check(m.IsValid, $"官方插件 {id} 校验通过：" + string.Join("；", m.Errors));
        Eq(m.Id, id, $"官方插件 {id} 目录名 = id");
        Eq(m.Tier, PluginTier.Declarative, $"官方插件 {id} 是 L2");
        Check(m.Domains.Count <= 3 && m.LocalSources.Count == 0 && m.Entry.Length == 0, $"官方插件 {id} 权限最小");
        Check(m.Version.Length > 0 && m.Description.Length > 0 && m.Author.Length > 0, $"官方插件 {id} 元数据完整");
        Check(m.Sources.Where(s => s.Type == "https").All(s => s.IntervalSeconds >= 60), $"官方插件 {id} 刷新间隔 ≥ 60s");
        var states = new Dictionary<string, SourceState>();
        if (mocks.TryGetValue(id, out var mk)) foreach (var (k, v) in mk) states[k] = new SourceState(J(v), null, now);
        var view = CardEvaluator.Evaluate(m, m.EffectiveConfig(null), states, now);
        Check(view.Notice == null && view.Nodes.Count == m.Card.Count, $"官方插件 {id} 离线样例数据渲染完整");
        var texts = view.Nodes.SelectMany(n => n switch { HeaderNode h => new[] { h.Title, h.Subtitle }, MetricNode x => new[] { x.Value }, BadgeRowNode b => b.Badges.Select(y => y.Text).ToArray(), _ => [] });
        Check(!texts.Any(t => t.Contains("{{") || t == "—"), $"官方插件 {id} 没有漏填的字段");
        foreach (var s in m.Sources.Where(s => s.Type == "https"))
        {
            var data = CardEvaluator.LocalData(m, m.EffectiveConfig(null), now);
            foreach (var (k, v) in states) if (v.Data is { } d) data[k] = d;
            Check(CardEvaluator.SourceUrl(m, s, m.EffectiveConfig(null), data, out var why) != null, $"官方插件 {id} 数据源 {s.Id} 地址合法：{why}");
        }
        foreach (var a in view.Nodes.OfType<ActionRowNode>().SelectMany(r => r.Actions)) Check(a.Kind == "refresh" || a.Url?.StartsWith("https://") == true, $"官方插件 {id} 按钮 {a.Label} 只开 https");
    }
    var npm = PluginManifest.Parse(File.ReadAllText(Path.Combine(officials.First(o => o.EndsWith("npm-package-stats")), "plugin.json")));
    var scoped = CardEvaluator.SourceUrl(npm, npm.Sources[0], npm.EffectiveConfig(new Dictionary<string, string> { ["package"] = "@types/node" }), new Dictionary<string, System.Text.Json.JsonElement>(), out _);
    Eq(scoped?.AbsoluteUri, "https://api.npmjs.org/downloads/range/last-month/%40types/node", "npm 作用域包名按段编码");
}

// ───────────── 5.0 第三波：Ed25519（RFC 8032 7.1 官方测试向量） ─────────────
{
    static byte[] H(string s) => Convert.FromHexString(s);
    var vectors = new (string Sk, string Pk, string Msg, string Sig, string Name)[]
    {
        ("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60", "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "",
         "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b", "TEST 1（空消息）"),
        ("4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb", "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72",
         "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00", "TEST 2（1 字节）"),
        ("c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7", "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025", "af82",
         "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a", "TEST 3（2 字节）"),
        ("833fe62409237b9d62ec77587520911e9a759cec1d19755b7da901b96dca3d42", "ec172b93ad5e563bf4932c70e1245034c35467ef2efd4d64ebf819683467e2bf",
         "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
         "dc2a4459e7369633a52b1bf277839a00201009a3efbf3ecb69bea2186c26b58909351fc9ac90b3ecfdfbc7c66431e0303dca179c138ac17ad9bef1177331a704", "TEST SHA(abc)"),
    };
    foreach (var (sk, pk, msg, sig, name) in vectors)
    {
        Eq(Convert.ToHexString(Ed25519.PublicKeyFromSeed(H(sk))).ToLowerInvariant(), pk, $"Ed25519 {name} 公钥");
        Eq(Convert.ToHexString(Ed25519.Sign(H(sk), H(msg))).ToLowerInvariant(), sig, $"Ed25519 {name} 签名逐字节一致");
        Check(Ed25519.Verify(H(pk), H(msg), H(sig)), $"Ed25519 {name} 验签通过");
        var m2 = H(msg + "00");
        Check(!Ed25519.Verify(H(pk), m2, H(sig)), $"Ed25519 {name} 消息多一个字节就不过");
        var s2 = H(sig); s2[5] ^= 0x01;
        Check(!Ed25519.Verify(H(pk), H(msg), s2), $"Ed25519 {name} 签名 R 改一位就不过");
        var s3 = H(sig); s3[40] ^= 0x80;
        Check(!Ed25519.Verify(H(pk), H(msg), s3), $"Ed25519 {name} 签名 S 改一位就不过");
    }
    // 非规范 S（S + L）：数学上也能验过，但必须拒绝（防签名延展）
    var (_, pk1, _, sig1, _) = vectors[0];
    var sBig = new System.Numerics.BigInteger(H(sig1)[32..], isUnsigned: true) + (System.Numerics.BigInteger.Pow(2, 252) + System.Numerics.BigInteger.Parse("27742317777372353535851937790883648493"));
    var sRaw = sBig.ToByteArray(isUnsigned: true); var malleable = H(sig1); Array.Clear(malleable, 32, 32); Array.Copy(sRaw, 0, malleable, 32, Math.Min(32, sRaw.Length));
    Check(!Ed25519.Verify(H(pk1), [], malleable), "Ed25519 拒绝非规范签名（S ≥ L）");
    Check(!Ed25519.Verify(H(pk1)[..31], [], H(sig1)), "Ed25519 公钥长度不对返回 false");
    Check(!Ed25519.Verify(H(pk1), [], H(sig1)[..63]), "Ed25519 签名长度不对返回 false");
    Check(!Ed25519.Verify(Enumerable.Repeat((byte)0xFF, 32).ToArray(), [], H(sig1)), "Ed25519 解不出的公钥点返回 false");
    Check(!Ed25519.Verify(H(vectors[1].Pk), [], H(sig1)), "Ed25519 换一把公钥就不过");
    var seed = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    var big = Encoding.UTF8.GetBytes(new string('x', 5000));
    Check(Ed25519.Verify(Ed25519.PublicKeyFromSeed(seed), big, Ed25519.Sign(seed, big)), "Ed25519 随机密钥签 5 KB 消息再验过");
}

// ───────────── 5.0 第三波：插件市场 · 签名与哈希规则 ─────────────
{
    var seed = Convert.FromHexString("4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb");
    var keys = new[] { Ed25519.PublicKeyFromSeed(seed) };
    var lf = Encoding.UTF8.GetBytes("{\n  \"a\": 1\n}\n");
    var crlf = Encoding.UTF8.GetBytes("\uFEFF{\r\n  \"a\": 1\r\n}\r\n");
    Eq(MarketTrust.PackageSha256(lf), MarketTrust.PackageSha256(crlf), "JSON 哈希：CRLF / BOM 和 LF 是同一个值");
    var sig = MarketTrust.Sign(seed, crlf);
    Check(MarketTrust.Verify(lf, sig, keys), "在 Windows（CRLF）上签的，GitHub raw（LF）返回的也能验过");
    Check(MarketTrust.Verify(lf, "ed25519:" + sig + "\n", keys), "签名文件可以带 ed25519: 前缀和换行");
    Check(!MarketTrust.Verify(Encoding.UTF8.GetBytes("{\n  \"a\": 2\n}\n"), sig, keys), "内容改一个字就验不过");
    Check(!MarketTrust.Verify(lf, sig, MarketTrust.OfficialKeys), "别人的私钥签的，官方公钥验不过");
    Check(!MarketTrust.Verify(lf, null, keys) && !MarketTrust.Verify(lf, "not base64!", keys) && !MarketTrust.Verify(lf, Convert.ToBase64String(new byte[10]), keys), "没有签名 / 坏签名都算不过");
    var zip = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x0D, 0x0A, 0x0D };
    Eq(MarketTrust.PackageSha256(zip), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zip)).ToLowerInvariant(), "zip 包按原始字节算（不去 \\r）");
    Eq(MarketTrust.OfficialKeys.Count, 1, "内置 1 把官方公钥");
    Check(MarketTrust.OfficialKeys.All(k => k.Length == 32), "官方公钥 32 字节");
}

// ───────────── 5.0 第三波：registry.json / revoked.json 解析 ─────────────
{
    var root = AppContext.BaseDirectory;
    while (root != null && !File.Exists(Path.Combine(root, "plugins", "snapshot", "registry.json"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
    Check(root != null, "找到 plugins/snapshot");
    if (root != null)
    {
        var snap = Path.Combine(root, "plugins", "snapshot");
        var pluginsRepo = Environment.GetEnvironmentVariable("QISLAND_PLUGINS_REPO");
        if (string.IsNullOrWhiteSpace(pluginsRepo))
        {
            var sibling = Path.GetFullPath(Path.Combine(root, "..", "qisland-plugins"));
            if (File.Exists(Path.Combine(sibling, "registry.json"))) pluginsRepo = sibling;
        }

        var regBytes = File.ReadAllBytes(Path.Combine(snap, "registry.json"));
        var revBytes = File.ReadAllBytes(Path.Combine(snap, "revoked.json"));
        Check(MarketTrust.Verify(regBytes, File.ReadAllText(Path.Combine(snap, "registry.json.sig"))), "快照 registry.json 的签名用内置官方公钥验过");
        Check(MarketTrust.Verify(revBytes, File.ReadAllText(Path.Combine(snap, "revoked.json.sig"))), "快照 revoked.json 的签名用内置官方公钥验过");
        var tampered = (byte[])regBytes.Clone(); tampered[Array.IndexOf(tampered, (byte)'5')] = (byte)'6';
        Check(!MarketTrust.Verify(tampered, File.ReadAllText(Path.Combine(snap, "registry.json.sig"))), "registry.json 被改了一个字节就验不过");

        var reg = MarketRegistry.Parse(Encoding.UTF8.GetString(regBytes));
        Check(reg.IsValid && reg.Warnings.Count == 0, "快照 registry.json 合格：" + reg.Error + string.Join("；", reg.Warnings));
        Check(reg.Items.Count >= 9, $"快照目录至少 9 项内置官方内容（实得 {reg.Items.Count}）");
        foreach (var oid in OfficialCatalog.PluginIds)
            Check(reg.Items.Any(i => i.Id == oid && i.Kind == MarketKind.Plugin && i.Tier == PluginTier.Declarative), $"包含官方随包插件 {oid}");
        foreach (var tid in OfficialCatalog.ThemeIds)
            Check(reg.Items.Any(i => i.Id == tid && i.Kind == MarketKind.Theme), $"包含官方随包主题 {tid}");
        Check(reg.Items.All(i => MarketCategories.All.Contains(i.Category)), "分类都在 效率 / 开发 / 信息 / 主题包 里");
        Check(MarketCategories.All.All(c => reg.Items.Any(i => i.Category == c)), "四个分类都有内容");
        var rawBasePrefix = MarketSources.OfficialRegistry[..^"registry.json".Length];
        Check(reg.Items.All(i => i.DownloadUrl.StartsWith(rawBasePrefix, StringComparison.Ordinal)), "下载地址都在官方索引仓库下");
        foreach (var i in reg.Items)
        {
            if (i.Kind == MarketKind.Theme && OfficialCatalog.ThemeIds.Contains(i.Id))
            {
                var src = Path.Combine(root, "themes", i.Id + ".json");
                Check(File.Exists(src), $"{i.Id} 源文件在主程序仓库中");
                if (File.Exists(src))
                {
                    Eq(MarketTrust.PackageSha256(File.ReadAllBytes(src)), i.Sha256, $"{i.Id} 的 sha256 和程序内置的文件一致");
                    Check(MarketGate.CheckPackage(i, File.ReadAllBytes(src)) == null, $"{i.Id} 下载校验通过");
                }
            }
            else if (i.Kind == MarketKind.Plugin && OfficialCatalog.PluginIds.Contains(i.Id))
            {
                var src = Path.Combine(root, "plugins", "official", i.Id, "plugin.json");
                Check(File.Exists(src), $"{i.Id} 源文件在主程序仓库中");
                if (File.Exists(src))
                {
                    Eq(MarketTrust.PackageSha256(File.ReadAllBytes(src)), i.Sha256, $"{i.Id} 的 sha256 和程序内置的文件一致");
                    Check(MarketGate.CheckPackage(i, File.ReadAllBytes(src)) == null, $"{i.Id} 下载校验通过");
                    var m = PluginManifest.Parse(File.ReadAllText(src));
                    Check(MarketGate.ManifestMismatch(i, m).Count == 0, $"{i.Id} 包内容和索引声明一致：" + string.Join("；", MarketGate.ManifestMismatch(i, m)));
                }
            }

            if (!string.IsNullOrWhiteSpace(pluginsRepo))
            {
                var relPath = i.DownloadUrl[rawBasePrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                var copy = Path.Combine(pluginsRepo, relPath);
                Check(File.Exists(copy), $"{i.Id} 独立插件仓目标文件存在 ({relPath})");
                if (File.Exists(copy))
                {
                    Eq(MarketTrust.PackageSha256(File.ReadAllBytes(copy)), i.Sha256, $"{i.Id} 的 sha256 和独立插件仓目标一致");
                    Check(MarketGate.CheckPackage(i, File.ReadAllBytes(copy)) == null, $"{i.Id} 下载校验与独立插件仓一致");
                }
            }
        }

        var rev = RevocationList.Parse(Encoding.UTF8.GetString(revBytes));
        Check(rev.IsValid && rev.Items.Count == 2, "快照 revoked.json 合格（2 个示例）");
        Check(rev.Match("example-revoked-card", "3.1.0", null) != null, "示例：按 id 撤销所有版本");
        Check(rev.Match("example-old-card", "0.9.0", null) != null && rev.Match("example-old-card", "1.0.0", null) == null, "示例：只撤销列出的版本");
        Check(reg.Items.All(i => rev.Match(i.Id, i.Version, i.Sha256) == null), "官方 9 项都不在撤销名单里");
        Check(File.Exists(Path.Combine(snap, "README.md")), "plugins/snapshot/README.md 存在");

        if (!string.IsNullOrWhiteSpace(pluginsRepo))
        {
            foreach (var f in new[] { "README.md", "AI_PLUGIN_PROMPT.md", ".github/workflows/validate-plugin.yml", ".github/workflows/pr-intake-collect.yml", ".github/workflows/submission-intake.yml", ".github/workflows/submission-review.yml", ".github/workflows/publish-plugin.yml", "tools/qisland_registry.py", "tools/qisland_market_workflow.py", "tools/sync_submissions_state.py", "tools/safe_attachment.py", "tools/safe_git_ops.py", ".gitattributes" })
                Check(File.Exists(Path.Combine(pluginsRepo, f)), "独立插件仓有 " + f);
            var wf = File.ReadAllText(Path.Combine(pluginsRepo, ".github", "workflows", "validate-plugin.yml"));
            Check(wf.Contains("qisland_registry.py validate") && wf.Contains("pull_request"), "PR 工作流会跑 validate");
            var py = File.ReadAllText(Path.Combine(pluginsRepo, "tools", "qisland_registry.py"));
            Check(MarketTrust.OfficialKeys.All(k => py.Contains(Convert.ToHexString(k).ToLowerInvariant())), "Python 工具里的官方公钥和客户端一致");

            // 撤销判定共用样例：同一组用例同时驱动 Python 管理工具与客户端，防止两边规则漂移。
            var vecPath = Path.Combine(pluginsRepo, "tools", "revocation-vectors.json");
            Check(File.Exists(vecPath), "独立插件仓有撤销判定共用样例 tools/revocation-vectors.json");
            if (File.Exists(vecPath))
            {
                using var vdoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(vecPath));
                foreach (var c in vdoc.RootElement.GetProperty("cases").EnumerateArray())
                {
                    var name = c.GetProperty("name").GetString() ?? "?";
                    var docJson = "{\"schema_version\":1,\"updated_at\":\"2026-01-01T00:00:00Z\",\"items\":"
                        + c.GetProperty("items").GetRawText() + "}";
                    var list = RevocationList.Parse(docJson);
                    Check(list.IsValid, "撤销样例可解析：" + name);
                    var probe = c.GetProperty("probe");
                    var pid = probe.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    var pver = probe.TryGetProperty("version", out var vEl) && vEl.ValueKind == System.Text.Json.JsonValueKind.String ? vEl.GetString() : null;
                    var psha = probe.TryGetProperty("sha256", out var sEl) && sEl.ValueKind == System.Text.Json.JsonValueKind.String ? sEl.GetString() : null;
                    var expect = c.TryGetProperty("expect_reason", out var eEl) && eEl.ValueKind == System.Text.Json.JsonValueKind.String ? eEl.GetString() : null;
                    Eq(list.Match(pid, pver, psha), expect, "撤销判定与客户端一致：" + name);
                }
            }
        }
    }

    // 反例：整份作废 / 单项跳过
    Check(!MarketRegistry.Parse("""{ "schema_version": 2, "updated_at": "2026-11-28T00:00:00Z", "items": [] }""").IsValid, "schema_version 不对整份作废");
    Check(!MarketRegistry.Parse("""{ "schema_version": 1, "items": [] }""").IsValid, "缺 updated_at 整份作废");
    Check(!MarketRegistry.Parse("[1,2]").IsValid && !MarketRegistry.Parse("{oops").IsValid && !MarketRegistry.Parse("").IsValid, "坏 JSON / 非对象 / 空 都作废");
    string Item(string patch) => "{ \"id\": \"x-card\", \"name\": \"X\", \"version\": \"1.0.0\", \"tier\": \"declarative\", \"category\": \"info\", \"download_url\": \"https://example.com/x/plugin.json\", \"sha256\": \"" + new string('a', 64) + "\", \"permissions\": { \"domains\": [\"api.example.com\"] }" + patch + " }";
    MarketRegistry R(params string[] items) => MarketRegistry.Parse("{ \"schema_version\": 1, \"updated_at\": \"2026-11-28T00:00:00Z\", \"items\": [" + string.Join(",", items) + "] }");
    Eq(R(Item("")).Items.Count, 1, "合格的一项");
    foreach (var (patch, why) in new[]
    {
        (", \"download_url\": \"http://example.com/x.json\"", "http 下载地址"),
        (", \"download_url\": \"https://127.0.0.1/x.json\"", "IP 字面量下载地址"),
        (", \"download_url\": \"https://localhost/x.json\"", "localhost 下载地址"),
        (", \"download_url\": \"https://example.com:8443/x.json\"", "非默认端口"),
        (", \"download_url\": \"https://u:p@example.com/x.json\"", "带账号密码"),
        (", \"sha256\": \"abc\"", "sha256 太短"),
        (", \"tier\": \"native\"", "不认识的 tier"),
        (", \"category\": \"games\"", "不认识的分类"),
        (", \"category\": \"theme\", \"tier\": \"process\"", "主题包不能是 L3"),
        (", \"version\": \"latest\"", "版本号不合法"),
        (", \"min_app_version\": \"five\"", "min_app_version 不合法"),
        (", \"permissions\": { \"domains\": [\"a.com\",\"b.com\",\"c.com\",\"d.com\"] }", "L2 超过 3 个域名"),
        (", \"permissions\": { \"domains\": [\"192.168.1.1\"] }", "权限里写内网 IP"),
        (", \"id\": \"../evil\"", "id 带路径"),
    })
    {
        var r = R(Item(patch), Item(", \"id\": \"ok-card\""));
        Check(r.IsValid && r.Items.Count == 1 && r.Items[0].Id == "ok-card" && r.Warnings.Count == 1, "坏项跳过、好项保留：" + why);
    }
    var dup = R(Item(""), Item(", \"version\": \"2.0.0\""));
    Check(dup.Items.Count == 1 && dup.Items[0].Version == "1.0.0" && dup.Warnings.Count == 1, "重复 id 只留第一项");
    var l3 = R(Item(", \"tier\": \"process\", \"permissions\": {}")).Items.Single();
    Check(l3.Permissions.RunsProgram && !l3.Permissions.Offline, "L3 项标成「会运行本机程序」");
    Check(R(Item(", \"permissions\": { \"domains\": [] }")).Items.Single().Permissions.Offline, "没有域名的 L2 标成「不联网」");

    // 撤销名单
    var rl = RevocationList.Parse("""
    { "schema_version": 1, "updated_at": "2026-11-28T00:00:00Z", "items": [
      { "id": "bad-card", "reason": "发布者账号被盗" },
      { "id": "old-card", "versions": ["1.0.0", "1.0.1"], "reason": "请求太频繁" },
      { "sha256": "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB", "reason": "这个包被篡改过" },
      { "reason": "两者都没写，忽略" },
      { "id": "../x", "reason": "id 不合法，忽略" } ] }
    """);
    Check(rl.IsValid && rl.Items.Count == 3, "撤销名单解析（不合格的条目忽略）");
    Eq(rl.Match("BAD-CARD", "9.9.9", null), "发布者账号被盗", "按 id 命中（不分大小写、所有版本）");
    Check(rl.Match("old-card", "1.0.1", null) != null && rl.Match("old-card", "v1.0.0", null) != null && rl.Match("old-card", "1.1.0", null) == null, "只命中列出的版本");
    Check(rl.Match("any-id", "1.0.0", new string('b', 64)) != null, "按 sha256 精确命中（不管 id）");
    Check(rl.Match("any-id", "1.0.0", new string('c', 64)) == null && rl.Match("good-card", "1.0.0", null) == null, "不在名单里不命中");
    Check(!RevocationList.Parse("""{ "schema_version": 1, "items": [] }""").IsValid, "撤销名单缺 updated_at 作废");
}

// ───────────── 5.0 第三波：min_app_version / 安装计划 / 下载校验 / 来源 ─────────────
{
    MarketItem It(string ver = "1.2.0", string min = "5.0.0", PluginTier tier = PluginTier.Declarative, string cat = "dev", string sha = "", params string[] domains) =>
        new("demo-card", "演示", ver, tier, cat, "社区", "", "◆", "https://example.com/demo/plugin.json", sha.Length > 0 ? sha : new string('a', 64),
            new MarketPermissions(domains, [], tier == PluginTier.Process), min, "");
    Check(MarketGate.CheckAppVersion(It(), "4.3.0") is { } why && why.Contains("5.0.0"), "4.3.0 装不了 min 5.0.0 的插件，并说明原因");
    Check(MarketGate.CheckAppVersion(It(), "5.0.0") == null && MarketGate.CheckAppVersion(It(), "5.2.1") == null, "5.0.0 / 5.2.1 满足 min 5.0.0");
    Check(MarketGate.CheckAppVersion(It(), "5.0.0-preview.2") == null, "预览版按正式版号算（5.0.0-preview.2 满足 5.0.0）");
    Check(MarketGate.CheckAppVersion(It(min: "5.1.0"), "5.0.9") != null, "5.0.9 不满足 5.1.0");
    Check(MarketGate.CheckAppVersion(It(min: ""), "1.0.0") == null, "没写 min_app_version 不设门槛");
    Eq(MarketGate.Plan(It(), null, "5.0.0", null), MarketState.Install, "没装 → 安装");
    Eq(MarketGate.Plan(It(), "1.1.0", "5.0.0", null), MarketState.Update, "装了旧版 → 更新");
    Eq(MarketGate.Plan(It(), "1.2.0", "5.0.0", null), MarketState.Installed, "同版本 → 已安装");
    Eq(MarketGate.Plan(It(), "2.0.0", "5.0.0", null), MarketState.Installed, "本地更新 → 不降级");
    Eq(MarketGate.Plan(It(), null, "4.3.0", null), MarketState.Incompatible, "版本不够 → 需要新版");
    Eq(MarketGate.Plan(It(), "1.0.0", "4.3.0", null), MarketState.Installed, "版本不够但已装旧版 → 不提示更新");
    var rv = RevocationList.Parse("""{ "schema_version": 1, "updated_at": "2026-11-28T00:00:00Z", "items": [ { "id": "demo-card", "versions": ["1.2.0"], "reason": "x" } ] }""");
    Eq(MarketGate.Plan(It(), "1.1.0", "5.0.0", rv), MarketState.Revoked, "撤销的版本 → 不让装");

    var body = Encoding.UTF8.GetBytes("{ \"id\": \"demo-card\" }");
    var good = It(sha: MarketTrust.PackageSha256(body));
    Check(MarketGate.CheckPackage(good, body) == null, "SHA-256 一致 → 通过");
    Check(MarketGate.CheckPackage(It(), body)?.Contains("SHA-256") == true, "SHA-256 对不上 → 丢弃");
    Check(MarketGate.CheckPackage(good, []) != null, "空文件拒绝");
    var zip = new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3 };
    Check(MarketGate.CheckPackage(It(cat: "theme", sha: MarketTrust.PackageSha256(zip)), zip) != null, "主题包不能是 zip");
    Check(MarketGate.CheckPackage(It(tier: PluginTier.Process, sha: MarketTrust.PackageSha256(body)), body) != null, "L3 必须是 zip");
    Check(MarketGate.CheckPackage(It(tier: PluginTier.Process, sha: MarketTrust.PackageSha256(zip)), zip) == null, "L3 zip 且哈希一致 → 通过");

    var l2 = PluginManifest.Parse("""{ "id": "demo-card", "version": "1.2.0", "tier": "declarative", "permissions": { "domains": ["api.example.com"] }, "card": [ { "type": "header", "title": "t" } ] }""");
    Check(MarketGate.ManifestMismatch(It("1.2.0", "5.0.0", PluginTier.Declarative, "dev", "", "api.example.com"), l2).Count == 0, "包和索引一致");
    Check(MarketGate.ManifestMismatch(It("1.2.0", "5.0.0", PluginTier.Declarative, "dev", ""), l2).Any(x => x.Contains("api.example.com")), "包里多要了域名 → 拒绝");
    Check(MarketGate.ManifestMismatch(It("1.3.0", "5.0.0", PluginTier.Declarative, "dev", "", "api.example.com"), l2).Any(x => x.Contains("版本")), "版本不一致 → 拒绝");
    var sneaky = PluginManifest.Parse("""{ "id": "demo-card", "version": "1.2.0", "entry": "run.ps1" }""");
    Check(MarketGate.ManifestMismatch(It(), sneaky).Any(x => x.Contains("L3")), "索引写 L2、包里是 L3 → 拒绝（不能偷偷升级成会运行程序的插件）");
    var other = PluginManifest.Parse("""{ "id": "other-card", "version": "1.2.0", "card": [ { "type": "header", "title": "t" } ] }""");
    Check(MarketGate.ManifestMismatch(It(), other).Any(x => x.Contains("id")), "包里的 id 不一致 → 拒绝");

    var t0 = DateTimeOffset.Parse("2026-11-28T00:00:00Z");
    Check(MarketGate.IsRollback(t0.AddDays(-1), t0), "比上次验过的旧 → 判为回放");
    Check(!MarketGate.IsRollback(t0, t0) && !MarketGate.IsRollback(t0.AddHours(1), t0) && !MarketGate.IsRollback(t0, null), "同一份 / 更新的 / 第一次 → 接受");

    foreach (var (u, ok, name) in new[]
    {
        ("https://raw.githubusercontent.com/a/b/main/registry.json", true, "GitHub raw"),
        ("http://example.com/registry.json", false, "http"),
        ("https://10.0.0.2/registry.json", false, "内网 IP"),
        ("https://nas.local/registry.json", false, ".local"),
        ("https://example.com:444/registry.json", false, "非 443 端口"),
        ("https://example.com/registry.txt", false, "不是 .json"),
        ("file:///C:/registry.json", false, "file://"),
    }) Eq(MarketSources.IsValidSourceUrl(u, out _), ok, "自定义索引源地址：" + name);
    Eq(MarketSources.Mirror("https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/plugins/x/plugin.json"), "https://cdn.jsdelivr.net/gh/Qiuizi/qisland-plugins@main/plugins/x/plugin.json", "GitHub raw → jsDelivr 镜像");
    Eq(MarketSources.Mirror(MarketSources.OfficialRegistry), MarketSources.OfficialRegistryMirror, "官方索引的镜像地址");
    Check(MarketSources.Mirror("https://example.com/a/b/c/d.json") == null && MarketSources.Mirror("https://raw.githubusercontent.com/a/b") == null, "不是 GitHub raw 不给镜像");
    Eq(MarketSources.Sibling(MarketSources.OfficialRegistry, "revoked.json"), "https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/revoked.json", "同目录的 revoked.json");
    Eq(MarketSources.Sibling(MarketSources.OfficialRegistryMirror, "registry.json.sig"), "https://cdn.jsdelivr.net/gh/Qiuizi/qisland-plugins@main/registry.json.sig", "镜像上的 .sig");

    // 合并：第三方源不能冒用官方 id（哪怕版本更高）；同为验签的取高版本；筛选与搜索
    var off = new MarketSource("官方索引", MarketSources.OfficialRegistry, true);
    var third = new MarketSource("某源", "https://example.com/registry.json", false);
    var merged = MarketCatalog.Merge([
        new MarketListing(It("1.0.0"), off, true, true),
        new MarketListing(It("9.0.0"), third, false, false),
        new MarketListing(It("1.1.0"), off, true, false),
        new MarketListing(It("1.0.0") with { Id = "theme-a", Name = "主题 A", Category = "theme" }, off, true, true),
        new MarketListing(It("0.1.0") with { Id = "pomodoro", Name = "番茄钟", Category = "productivity", Description = "专注计时" }, third, false, false),
    ]);
    Eq(merged.Count, 3, "合并后按 id 去重");
    var demo = merged.Single(x => x.Item.Id == "demo-card");
    Check(demo.Verified && demo.Item.Version == "1.1.0", "第三方源冒用官方 id 无效，验过签的里取最高版本");
    Eq(merged[0].Item.Category, "productivity", "按 效率 → 开发 → 信息 → 主题包 排");
    Eq(MarketCatalog.Filter(merged, "theme", null).Single().Item.Id, "theme-a", "分类筛选：主题包");
    Eq(MarketCatalog.Filter(merged, "all", "专注").Single().Item.Id, "pomodoro", "搜索描述");
    Eq(MarketCatalog.Filter(merged, null, "DEMO").Count, 1, "搜索 id 不分大小写");
    Eq(MarketCatalog.Filter(merged, "all", "开发").Single().Item.Id, "demo-card", "搜索分类名");
    Eq(MarketCatalog.Filter(merged, "all", "不存在的词").Count, 0, "搜不到返回空");

    Check(SemVer.IsValid("5.0.0") && SemVer.IsValid("v1.2") && SemVer.IsValid("5.0.0-preview.2") && !SemVer.IsValid("latest") && !SemVer.IsValid("1..2") && !SemVer.IsValid(null), "SemVer.IsValid");
}

// ───────────── 5.0 第三波：Setup.exe 安装脚本与发布脚本 ─────────────
{
    Eq(ReleaseAsset.Rank("Qisland-5.0.0-Setup.exe", true), -1, "自带运行时的更新器不会拿 Setup.exe");
    Eq(ReleaseAsset.Rank("Qisland-5.0.0-Setup.exe", false), -1, "依赖运行时的更新器不会拿 Setup.exe");
    Eq(ReleaseAsset.Rank("SHA256SUMS-5.0.0.txt", true), -1, "校验文件不是更新包");
    Eq(ReleaseAsset.Rank("Qisland-5.0.0-full-x64.zip", true), 2, "Setup.exe 装的（有 hostfxr.dll）只用 full 包更新");
    Eq(ReleaseAsset.Rank("Qisland-5.4.0-portable-x64.zip", false), -1, "依赖运行时更新器不选独立便携包");
    Eq(ReleaseAsset.Rank("Qisland-5.4.0-portable-x64.zip", true), -1, "自带运行时更新器不选独立便携包");
    Eq(SetupInfo.SetupFileName("v5.0.0"), "Qisland-5.0.0-Setup.exe", "Setup.exe 文件名");
    Check(SetupInfo.SameDir(@"C:\Users\x\AppData\Local\Programs\Qisland\", @"c:/users/x/appdata/local/programs/qisland") && !SetupInfo.SameDir(@"C:\A\Qisland", @"C:\B\Qisland") && !SetupInfo.SameDir(null, "x"), "安装目录比较（大小写 / 斜杠 / 结尾）");

    var root = AppContext.BaseDirectory;
    while (root != null && !File.Exists(Path.Combine(root, "installer", "Qisland.iss"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
    Check(root != null, "找到 installer/Qisland.iss");
    if (root != null)
    {
        var issPath = Path.Combine(root, "installer", "Qisland.iss");
        var raw = File.ReadAllBytes(issPath);
        Check(raw.Length > 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, ".iss 是带 BOM 的 UTF-8（Inno Setup 才认得中文）");
        var iss = Encoding.UTF8.GetString(raw).Replace("\r\n", "\n");
        bool Has(string s) => iss.Contains(s, StringComparison.Ordinal);
        Check(Has($"#define AppIdGuid \"{SetupInfo.AppId.Trim('{', '}')}\"") && Has("AppId={{{#AppIdGuid}}"), "AppId 和 SetupInfo.AppId 一致");
        Check(Has("DefaultDirName=" + SetupInfo.DefaultDirName + "\n"), "默认装到 {localappdata}\\Programs\\Qisland");
        Check(Has("PrivilegesRequired=lowest\n"), "免管理员权限");
        Check(Has("UsePreviousAppDir=yes") && Has("UsePreviousTasks=yes") && Has("DisableDirPage=auto"), "覆盖更新沿用上次的目录和选项");
        Check(Has("CloseApplications=yes") && Has("CloseApplicationsFilter={#AppExe}") && Has("RestartApplications=no"), "安装前关闭正在运行的 Qisland");
        Check(Has("function PrepareToInstall(") && Has("FindOurRunningPids(") && Has("QueryFullProcessImageNameW") && Has("taskkill.exe'), '/PID '") && !Has("/IM {#AppExe}"), "按规范化完整映像路径匹配 PID，先温和请它退出，再强制结束");
        Check(Has("SetupIconFile=..\\src\\Qisland.App\\Assets\\qisland.ico") && File.Exists(Path.Combine(root, "src", "Qisland.App", "Assets", "qisland.ico")), "安装程序图标用 qisland.ico");
        Check(Has("UninstallDisplayIcon={app}\\{#AppExe}"), "卸载图标用程序图标");
        Check(Has("LicenseFile=..\\LICENSE") && File.Exists(Path.Combine(root, "LICENSE")) && File.ReadAllText(Path.Combine(root, "LICENSE")).Contains("MIT License"), "MIT 许可协议页");
        Check(Has("OutputBaseFilename=Qisland-{#AppVersion}-Setup") && string.Format(SetupInfo.SetupFileFormat, "{#AppVersion}") == "Qisland-{#AppVersion}-Setup.exe", "产物名 Qisland-<版本>-Setup.exe");
        Check(Has("Name: \"chinesesimplified\"; MessagesFile: \"{#ChineseIsl}\"") && Has("Name: \"english\"; MessagesFile: \"compiler:Default.isl\""), "中英文安装界面");
        var zhIsl = Path.Combine(root, "installer", "Languages", "ChineseSimplified.isl");
        Check(Has("#elif FileExists(AddBackslash(SourcePath) + \"Languages\\ChineseSimplified.isl\")") && File.Exists(zhIsl) && File.ReadAllText(zhIsl).Contains("LanguageID=$0804"), "仓库附带简体中文 .isl（官方 Inno Setup 安装包不带），编译器没有时自动改用它");
        Check(Has("chinesesimplified.TaskAutostart=") && Has("english.TaskAutostart=") && Has("chinesesimplified.AskDeleteData=") && Has("english.AskDeleteData="), "自定义文案中英文都有");
        Check(Has("Name: \"desktopicon\";") && Has("Flags: unchecked") && Has("Name: \"autostart\";"), "勾选：桌面快捷方式（默认不勾）、开机自启");
        Check(Has("ValueName: \"Qisland\"; ValueData: \"\"\"{app}\\{#AppExe}\"\" --autostart\"; Tasks: autostart; Check: ShouldWriteRunAutostart") && !Has("Flags: uninsdeletevalue") && Has("RemoveRunValueIfOurs") && Has("RemoveLogonTaskIfOurs"), "开机自启按可执行文件归属及静默保留策略写入并清理 Run 与计划任务");
        Check(Has("AutostartStateName = 'autostart.state'") && Has("AutostartStateSetOurExe") && Has("AutostartStateRemoveOurExe")
            && Has("PreserveExistingAutostart") && Has("QISLAND_KEEP_AUTOSTART") && Has("HasExplicitTasksParam")
            && Has("WriteUninstallerRecord") && Has(SetupInfo.UninstallerVersionValue) && Has(SetupInfo.UninstallerDirValue)
            && Has(SetupInfo.UninstallerLogCleanValue) && Has("MigrateLegacyUninstallLog")
            && Has("ResolveOwnedQislandUninstaller") && Has("ParseAndVerifyDatLog") && Has("BuildAndWriteSanitizedDat")
            && Has("SnapshotPreInstallState") && Has("DeinitializeSetup") && Has("QuietUninstallString"),
            "安装器使用跨版本隔离的 autostart.state、静默覆盖保留现行自启、确认归属并备份注册表与卸载器后再迁移切换并支持回滚恢复");
        Check(Has("PrepareRollbackSnapshotAndVerify") && Has("FindExistingQislandUninstallerCandidate")
            && Has("EnteredInstallStep") && Has("PreserveIncompleteRollbackMaterials")
            && Has("VerifyRestoredUninstallerPair") && Has("SnapshotFailed") && Has("RollbackVerifyFailed")
            && Has("UninstallLogMode=overwrite") && Has("GetPersistentRecoveryDir")
            && Has("LoadPersistentRecoverySnapshot") && Has("GetCustomSetupExitCode")
            && Has("RollbackPreserveFailed") && Has("IsSilentCmdArgs")
            && Has("MoveFileExW") && Has("ResolveRecoveryJournalInDir") && Has("rolled-back-uninstaller-only")
            && Has("WaitForAppHandoff") && Has("qisland-setup-ack/2") && Has("CanInstallStageProceed")
            && Has("CreateUniqueStagingPath") && Has("HasReparsePointInSubpath")
            && Has("VerifyFinalPathInsideAppDir") && Has("IsExeReferencedByAnyEntrypoint")
            && !Has("'qisland-unins-staged.tmp'") && !Has("ManifestPath + '.tmp'") && !Has("ManifestPath + '.bak'"),
            "安装器将可核验持久化旧安装快照作为 PrepareToInstall 覆盖前置条件，回滚后回读双卸载入口并验证文件对，不完整时保留恢复材料并报错，且绝不覆写固定名字的用户文件");
        Check(Has("Description: \"{cm:LaunchNow}\"; Flags: nowait postinstall skipifsilent")
            && Has("Flags: nowait postinstall skipifnotsilent; Check: ShouldRelaunchAfterSilentUpdate"),
            "装完可勾选启动，Setup 静默升级支持重启");
        Check(Has("{userappdata}\\Qisland") && Has("MB_YESNO or MB_DEFBUTTON2") && Has("not UninstallSilent()"), "卸载时询问是否删数据，默认「否」，静默卸载从不删");
        Check(!Has("{localappdata}\\Qisland'") && !Has("DelTree(ExpandConstant('{localappdata}"), "不会去删 %LOCALAPPDATA% 下的其他东西");
        Check(!Has("DelTree(ExpandConstant('{app}')") && Has("LoadUninstallManifest") && Has("CleanManifestedUpdateFiles") && Has("qisland-files/1") && Has("GetSHA256OfFile"), "卸载仅移除安装器登记文件与按 SHA-256 证实归属的更新文件，不递归删安装目录");
        Check(Has("Source: \"{#SourceDir}\\*\"") && Has("#define SourceDir \"..\\publish\\Qisland-full\""), "安装包基于自带运行时的发布目录");
        Check(Has("ArchitecturesInstallIn64BitMode=x64compatible") && Has("MinVersion=10.0.17763"), "只装 x64 的 Windows 10 1809+");
        var code = iss[(iss.IndexOf("[Code]", StringComparison.Ordinal) + 6)..];
        code = System.Text.RegularExpressions.Regex.Replace(code, @"'[^']*'|//[^\n]*|\{[^}]*\}", " ");
        Eq(System.Text.RegularExpressions.Regex.Matches(code, @"\b(begin|record|case|try)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count,
           System.Text.RegularExpressions.Regex.Matches(code, @"\bend\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count, "[Code] 的块起始 / end 配得上");

        var rel = File.ReadAllText(Path.Combine(root, "scripts", "release.ps1"));
        var lib = File.ReadAllText(Path.Combine(root, "scripts", "release-lib.ps1"));
        Check(rel.Contains("[switch]$SkipInstaller") && rel.Contains("Find-Iscc $Iscc") && rel.Contains("installer\\Qisland.iss"), "release.ps1：检测 ISCC、支持 -SkipInstaller");
        Check(rel.Contains("Qisland.SelfTest.csproj") && rel.Contains("Qisland.SelfTest.exe") && rel.Contains("Qisland.App.Tests.csproj")
            && rel.Contains("Qisland.App.Tests.exe") && !rel.Contains("dotnet build Qisland.sln")
            && rel.Contains("throw \"缺少 Inno Setup 6（ISCC.exe）"), "release.ps1：只编译当前应用及两套测试，缺 ISCC 默认报错停止");
        Check(rel.Contains("$outFull") && rel.Contains("/DSourceDir=") && rel.Contains("Get-SetupFileName $Version"), "release.ps1：基于全量发布目录打 Setup.exe");
        Check(rel.Contains("Qisland-$Version-win-x64.zip") && rel.Contains("Qisland-$Version-full-x64.zip"), "release.ps1：两个 zip 照旧");
        Check(rel.Contains("SHA256SUMS-$Version.txt") && rel.Contains("Get-FileHash -Algorithm SHA256"), "release.ps1：输出并保存 SHA-256");
        Check(rel.Contains("if ($setupExe) { $assets += $setupExe }"), "release.ps1：Setup.exe 附到 Release");
        var portableDefine = rel.IndexOf("$portableName = \"Qisland-$Version-portable-x64.zip\"", StringComparison.Ordinal);
        var portableBuild = rel.IndexOf("& (Join-Path $PSScriptRoot \"Build-Portable.ps1\") @portableArgs", StringComparison.Ordinal);
        var portableStaged = rel.IndexOf("$stagedArtifacts += $stagePortableZip", StringComparison.Ordinal);
        var sumsLoop = rel.IndexOf("$lines = foreach ($f in $stagedArtifacts)", StringComparison.Ordinal);
        var portableAssets = rel.IndexOf("if ($portableZip) { $assets += $portableZip }", StringComparison.Ordinal);
        Check(portableDefine >= 0 && portableBuild > portableDefine && portableStaged > portableBuild
            && sumsLoop > portableStaged && portableAssets > sumsLoop,
            "release.ps1：独立便携包先构建再纳入 SHA256SUMS 与 Release 附件");
        var buildPortable = File.ReadAllText(Path.Combine(root, "scripts", "Build-Portable.ps1"));
        Check(!buildPortable.Contains("Qisland-5.3.1") && buildPortable.Contains("Qisland-$projectVersion") && buildPortable.Contains("Qisland.App.csproj"),
            "Build-Portable.ps1：输出目录读取项目版本");
        Check(buildPortable.Contains("'App.cs' = '5CAF515A3EF7508F086B4200738082C5D5201006F8ADFFAFCC6A838798E5BC98'")
            && buildPortable.Contains("'TrayControls.xaml' = 'B5AC47AB4271743AFF1BF9F89ACA78E505C268EB53970DD64FEF75259B88BF92'"),
            "Build-Portable.ps1：保留便携覆盖文件哈希保护");
        Check(rel.Contains("release-stage-") && rel.Contains("[IO.Directory]::Move($stageDirAbs, $candidateDir)")
            && rel.Contains("Join-Path $candidateDir $sumsName"), "release.ps1：整套生成后一次交付到新目录，保留已有候选");
        Check(lib.Contains("function Find-Iscc") && lib.Contains("Inno Setup 6\\ISCC.exe") && lib.Contains("function Get-SetupFileName") && lib.Contains("function Get-NumericVersion"), "release-lib.ps1：ISCC 探测与版本号工具");
        Check(buildPortable.Contains("PathMap") && buildPortable.Contains("Copy-ReleaseNotices") && buildPortable.Contains("Assert-ReleasePayloadClean"),
            "Build-Portable.ps1：PathMap 虚拟路径、随包许可和发布内容检查");
        Check(rel.Contains("ContinuousIntegrationBuild=true") && rel.Contains("PathMap")
            && rel.Contains("Set-ReleaseTimestamps -Path $out") && rel.Contains("Set-ReleaseTimestamps -Path $outFull")
            && rel.Contains("Set-ReleaseTimestamps -Path $portableOut")
            && rel.Contains("Copy-ReleaseNotices -SourceRoot $root -Destination $out")
            && rel.Contains("Copy-ReleaseNotices -SourceRoot $root -Destination $outFull")
            && rel.Contains("Copy-ReleaseNotices -SourceRoot $root -Destination $portableOut")
            && rel.Contains("Assert-ReleasePayloadClean -PayloadPath $out -SourceRoot $root")
            && rel.Contains("Assert-ReleasePayloadClean -PayloadPath $outFull -SourceRoot $root")
            && rel.Contains("Assert-ReleasePayloadClean -PayloadPath $portableOut -SourceRoot $root")
            && rel.Contains("Assert-ReleasePayloadClean -PayloadPath $stageSetupExe -SourceRoot $root"),
            "release.ps1：虚拟路径、固定时间戳、常规/完整/便携/安装器构建前纳入并检查许可与路径");
        var noticeFiles = new[] {
            "LICENSE", "THIRD_PARTY.md", "integrations/workbuddy-checkin/LICENSE",
            "licenses/README.md", "licenses/QRCoder-LICENSE.txt", "licenses/FluentIcons-LICENSE.txt",
            "licenses/CHINA-CITIES.md", "licenses/dotnet-LICENSE.txt", "licenses/dotnet-THIRD-PARTY-NOTICES.txt",
            "licenses/Windows-SDK-License.rtf"
        };
        var missingNotices = noticeFiles.Where(f => !File.Exists(Path.Combine(root, f)) || new FileInfo(Path.Combine(root, f)).Length == 0).ToList();
        Check(missingNotices.Count == 0, "随包许可/声明/归属文件齐全且非空：" + string.Join(",", missingNotices));
        Check(lib.Contains("function Copy-ReleaseNotices") && lib.Contains("function Assert-ReleasePayloadClean")
            && lib.Contains("function Set-ReleaseTimestamps")
            && lib.Contains("function Get-ReleaseForbiddenMarkers") && lib.Contains("function Get-ReleaseNoticeFiles")
            && lib.Contains("UTF-16LE") && lib.Contains("OrdinalIgnoreCase"), "release-lib.ps1：许可复制、固定时间戳与 UTF-8/UTF-16LE 路径/凭据检查函数");

        // 有 PowerShell 就做真正的语法解析（PC 上一定有 powershell.exe；没有就跳过这一项，不算通过）
        var ps = new[] { "pwsh", OperatingSystem.IsWindows() ? "powershell.exe" : "" }.FirstOrDefault(n => n.Length > 0 && Which(n));
        if (ps != null)
        {
            var files = string.Join(",", new[] { "release.ps1", "release-lib.ps1" }.Select(f => "'" + Path.Combine(root, "scripts", f).Replace("'", "''") + "'"));
            var cmd = $"$bad=0; foreach($f in @({files})){{ $t=$null;$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile($f,[ref]$t,[ref]$e); if($e.Count){{$bad++; $e|%{{ Write-Output \"$f $($_.Extent.StartLineNumber) $($_.Message)\" }} }} }}; exit $bad";
            var psi = new System.Diagnostics.ProcessStartInfo(ps) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", cmd }) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(60000);
            Check(p.ExitCode == 0, "release.ps1 / release-lib.ps1 PowerShell 语法解析通过 " + o.Trim());
        }
        else Console.WriteLine("SKIP  没有 PowerShell，跳过 release.ps1 语法解析");

        // 门面文件里不能出现本机路径（个人信息红线）
        var face = new[] { "README.md", "README_EN.md", "CHANGELOG.md" }.Select(f => Path.Combine(root, f))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.html", SearchOption.TopDirectoryOnly))
            .Append(Path.Combine(root, "plugins", "README.md"))
            .Append(Path.Combine(root, "scripts", "sync-plugin-snapshot.ps1"))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "plugins", "snapshot"), "*.*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".sig")))
            .Append(issPath);
        var leak = new System.Text.RegularExpressions.Regex(@"[A-Za-z]:\\Users\\(?!x\\|<|%|你)|[D-Zd-z]:\\[^\s""'<>|*?]+\\|/home/\w|/workspace/|/cursor/|\\\\wsl", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        foreach (var f in face)
        {
            var hit = leak.Match(File.ReadAllText(f));
            Check(!hit.Success, $"{Path.GetRelativePath(root, f)} 没有本机路径" + (hit.Success ? "：" + hit.Value : ""));
        }
    }

    static bool Which(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => { try { return File.Exists(Path.Combine(d, exe)) || File.Exists(Path.Combine(d, exe + ".exe")); } catch { return false; } });
}

// ───────────── WorkBuddy 每日签到状态机与防重复 ─────────────
{
    var cfg = WorkBuddyCheckinConfig.Parse("9:00");
    Eq(cfg.Serialize(), "09:00", "WorkBuddy 默认 / 补零时间解析");
    Check(WorkBuddyCheckinConfig.TryParseTime("08：30", out var tm) && tm == new TimeSpan(8, 30, 0), "WorkBuddy 支持全角冒号");
    Check(!WorkBuddyCheckinConfig.TryParseTime("25:00", out _), "WorkBuddy 拒绝非法时间");

    Eq(WorkBuddyCheckinEngine.ExtractExeFromCommand("\"C:\\Users\\x\\AppData\\Local\\Programs\\WorkBuddy\\WorkBuddy.exe\" \"%1\""),
        @"C:\Users\x\AppData\Local\Programs\WorkBuddy\WorkBuddy.exe", "提取带引号的注册表命令行 exe");
    Eq(WorkBuddyCheckinEngine.ExtractExeFromCommand("C:\\App\\WorkBuddy.exe %1"),
        @"C:\App\WorkBuddy.exe", "提取不带引号的命令行 exe");
    Check(WorkBuddyCheckinEngine.ExtractExeFromCommand("not-an-exe") == null, "无效命令行返回 null");

    // 文本信号：历史天数 / 昨天已领绝不能冒充今天已领；多按钮拒绝点击
    var sig1 = WorkBuddyUiSignals.Classify(["连续已领 6 天", "昨天已领"], ["立即领取"]);
    Eq(sig1.Status, WorkBuddyProbeStatus.Claimable, "已领 6 天 + 昨天已领 + 今日可领判为可领取");
    var sig2 = WorkBuddyUiSignals.Classify(["已领 6 天", "今日已领取 +100 积分"], ["明日再来"]);
    Eq(sig2.Status, WorkBuddyProbeStatus.AlreadyClaimed, "明确今日已领判为已领取");
    Eq(sig2.RewardPoints, 100, "从今日回执提取实际积分");
    Eq(WorkBuddyUiSignals.Classify(["活动已结束"], ["立即领取"]).Status, WorkBuddyProbeStatus.ActivityEnded, "活动结束压过按钮");
    Eq(WorkBuddyUiSignals.Classify(["Buddy 加油站"], ["立即领取", "立即领取"]).Status, WorkBuddyProbeStatus.Ambiguous, "多个领取按钮判为歧义");

    static WorkBuddyEnvironment Env(DateTime bjTime, bool enabled = true, bool demo = false, bool unlocked = true, bool net = true, bool idle = true, bool focus = false, bool fullscreen = false, bool manual = false)
        => new(DateTime.SpecifyKind(bjTime - WorkBuddyCheckinEngine.BeijingOffset, DateTimeKind.Utc), enabled, demo, unlocked, net, idle, focus, fullscreen, manual);

    // 1. 首次未签：不到 09:00 不跑；到点且空闲解锁 -> 查询 1 次 + 写待核实 + 提交 1 次 + 复查 1 次；同日重跑 0 次
    {
        var json = "";
        var client = new FakeWorkBuddyClient
        {
            Reads = [new(WorkBuddyProbeStatus.Claimable, "2026-11-29", null, "acct-a"), new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", 100, "acct-a")],
            ClaimResult = new(WorkBuddyClaimOutcome.SuccessConfirmed, Invoked: true),
        };
        WorkBuddyRunOutcome Run(WorkBuddyEnvironment e, bool canSave = true) =>
            WorkBuddyCheckinEngine.ExecuteOnce(cfg, e, () => WorkBuddyCheckinState.Parse(json),
                s => { if (!canSave) return false; json = s.Serialize(); return true; },
                act => act(), client);

        var rEarly = Run(Env(new(2026, 11, 29, 8, 59, 0)));
        Check(!rEarly.Executed && client.ReadCalls == 0 && client.ClaimCalls == 0, "未到 09:00 不触碰客户端");

        var rOk = Run(Env(new(2026, 11, 29, 9, 5, 0)));
        Check(rOk.Executed && rOk.Submitted, "到点满足条件执行签到");
        Eq(rOk.Phase, WorkBuddyCheckinPhase.ConfirmedSuccess, "复查确认后状态为今日签到成功");
        Eq(client.ReadCalls, 2, "查询 + 复查共读 2 次");
        Eq(client.ClaimCalls, 1, "同一活动日仅提交 1 次");
        Eq(WorkBuddyCheckinState.Parse(json).LastRewardPoints, 100, "落盘真实读到的奖励积分");
        Check(!json.Contains("acct-a", StringComparison.Ordinal), "账号标记不落盘");

        var rRepeat = Run(Env(new(2026, 11, 29, 10, 0, 0), manual: true));
        Check(!rRepeat.Executed && client.ReadCalls == 2 && client.ClaimCalls == 1, "同日重启 / 立即签到不重复查询和提交");
    }

    // 2. 同日已手动签 + 锁占用并发保护
    {
        var json = "";
        var client = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", null, "acct-a")] };
        var rManual = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 10, 0)),
            () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Eq(rManual.Phase, WorkBuddyCheckinPhase.ConfirmedAlready, "手动已签记录为今日已领取");
        Eq(client.ClaimCalls, 0, "手动已签点击次数为 0");
        Check(WorkBuddyCheckinState.Parse(json).LastRewardPoints == null, "没读到金额时不编造数值");

        var busyClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)] };
        var rBusy = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 10, 0), manual: true),
            () => new WorkBuddyCheckinState(), _ => true, _ => new(false, false, WorkBuddyCheckinPhase.None, "busy", 0, 0, 0), busyClient);
        Check(!rBusy.Executed && busyClient.ReadCalls == 0 && busyClient.ClaimCalls == 0, "独占锁被占用时不读不点");
    }

    // 3. 回执超时 & 写入待核实后点击前崩溃：恢复只复查，提交 0 次
    {
        // 3a. 同进程同账号（A 发起 -> 回执超时 -> 稍后 A 返回今日已领）：保持内存账号绑定，复查后确认
        var json = "";
        (string Date, string? Tag)? memAcct = null;
        WorkBuddyCheckinState LoadInProc()
        {
            var st = WorkBuddyCheckinState.Parse(json);
            if (st.Phase == WorkBuddyCheckinPhase.PendingVerify && memAcct is { } m && m.Date == st.ActivityDate)
                st.PendingAccountTag = m.Tag;
            return st;
        }
        bool SaveInProc(WorkBuddyCheckinState s)
        {
            json = s.Serialize();
            memAcct = s.Phase == WorkBuddyCheckinPhase.PendingVerify ? (s.ActivityDate, s.PendingAccountTag) : null;
            return true;
        }

        var client = new FakeWorkBuddyClient
        {
            Reads =
            [
                new(WorkBuddyProbeStatus.Claimable, "2026-11-29", null, "acct-a"),
                new(WorkBuddyProbeStatus.TransientError, Detail: "回执超时"),
                new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", 100, "acct-a"),
            ],
            ClaimResult = new(WorkBuddyClaimOutcome.UncertainAfterInvoke, Invoked: true),
        };
        var r1 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0)),
            LoadInProc, SaveInProc, a => a(), client);
        Eq(r1.Phase, WorkBuddyCheckinPhase.PendingVerify, "回执超时保留待核实");
        Eq(client.ClaimCalls, 1, "首次提交 1 次");

        var r2 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 6, 0)),
            LoadInProc, SaveInProc, a => a(), client);
        Eq(r2.Phase, WorkBuddyCheckinPhase.ConfirmedSuccess, "同进程原账号复查确认为成功");
        Eq(client.ClaimCalls, 1, "复查不再触发提交");
        Eq(r2.ReverifyCalls, 1, "复查计数 +1");

        // 3b. 对照测试：A 发起领取、A 返回当天已领 -> 确认成功
        var jsonAA = "";
        var clientAA = new FakeWorkBuddyClient
        {
            Reads = [new(WorkBuddyProbeStatus.Claimable, "2026-11-29", null, "acct-a"), new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", 100, "acct-a")],
            ClaimResult = new(WorkBuddyClaimOutcome.SuccessConfirmed, Invoked: true),
        };
        var rAA = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0)),
            () => WorkBuddyCheckinState.Parse(jsonAA), s => { jsonAA = s.Serialize(); return true; }, a => a(), clientAA);
        Eq(rAA.Phase, WorkBuddyCheckinPhase.ConfirmedSuccess, "对照 A->A：原账号回执确认成功");
        Check(WorkBuddyCheckinState.Parse(jsonAA).LastConfirmedAtUtc != null, "对照 A->A：写入上次确认时间");
        Eq(clientAA.ClaimCalls, 1, "对照 A->A：提交 1 次");

        // 3c. 对照测试：A 发起领取、B 返回当天已领 -> 保持待核实，后续只复查，重复提交 0
        var jsonAB = "";
        (string Date, string? Tag)? memAB = null;
        WorkBuddyCheckinState LoadAB()
        {
            var st = WorkBuddyCheckinState.Parse(jsonAB);
            if (st.Phase == WorkBuddyCheckinPhase.PendingVerify && memAB is { } m && m.Date == st.ActivityDate)
                st.PendingAccountTag = m.Tag;
            return st;
        }
        bool SaveAB(WorkBuddyCheckinState s)
        {
            jsonAB = s.Serialize();
            memAB = s.Phase == WorkBuddyCheckinPhase.PendingVerify ? (s.ActivityDate, s.PendingAccountTag) : null;
            return true;
        }
        var clientAB = new FakeWorkBuddyClient
        {
            Reads =
            [
                new(WorkBuddyProbeStatus.Claimable, "2026-11-29", null, "acct-a"),
                new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", 100, "acct-b"),
                new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", 100, "acct-b"),
            ],
            ClaimResult = new(WorkBuddyClaimOutcome.SuccessConfirmed, Invoked: true),
        };
        var rAB1 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0)),
            LoadAB, SaveAB, a => a(), clientAB);
        Eq(rAB1.Phase, WorkBuddyCheckinPhase.PendingVerify, "对照 A->B：切号回执必须保持待核实");
        Check(WorkBuddyCheckinState.Parse(jsonAB).LastConfirmedAtUtc == null, "对照 A->B：不得记为确认成功");
        Eq(clientAB.ClaimCalls, 1, "对照 A->B：首次提交 1 次");

        var rAB2 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 6, 0)),
            LoadAB, SaveAB, a => a(), clientAB);
        Eq(rAB2.Phase, WorkBuddyCheckinPhase.PendingVerify, "对照 A->B 后续复查：仍为 B 时继续保持待核实");
        Eq(rAB2.ReverifyCalls, 1, "对照 A->B 后续复查：仅执行复查");
        Eq(clientAB.ClaimCalls, 1, "对照 A->B 后续复查：重复提交为 0");
        Check(WorkBuddyCheckinState.Parse(jsonAB).LastConfirmedAtUtc == null, "对照 A->B 后续复查：仍不得记为确认成功");

        // 3d. 重启后（内存原账号标记已丢失，无法证明回执属于原账号）：即使返回今日已领也不得记为提交成功，且重复提交 0
        var restartClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29", 100, "acct-a")] };
        var rRestart = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 15, 0), manual: true),
            () => WorkBuddyCheckinState.Parse(jsonAB), s => { jsonAB = s.Serialize(); return true; }, a => a(), restartClient);
        Eq(rRestart.Phase, WorkBuddyCheckinPhase.PendingVerify, "重启后无法证明回执属于原账号，保持待核实");
        Check(WorkBuddyCheckinState.Parse(jsonAB).LastConfirmedAtUtc == null, "重启后不得把未证明归属的回执记为上次提交成功");
        Eq(rRestart.ReverifyCalls, 1, "重启后仅做复查");
        Eq(restartClient.ClaimCalls, 0, "重启后重复提交为 0");
        var withoutAccountId = WorkBuddyCheckinState.Parse(jsonAB);
        Check(!WorkBuddyCheckinEngine.ShouldRun(withoutAccountId, cfg, Env(new(2026, 11, 29, 9, 25, 0)), out _),
            "当前页面已领且无法核对账号时，当天不反复唤起 WorkBuddy");
        Check(WorkBuddyCheckinEngine.ShouldRun(withoutAccountId, cfg, Env(new(2026, 11, 29, 9, 25, 0), manual: true), out _),
            "允许手动复查页面回执");
        Check(WorkBuddyCheckinEngine.ShouldRun(withoutAccountId, cfg, Env(new(2026, 11, 30, 9, 25, 0)), out _),
            "前一天的页面回执不阻止次日定时签到");

        // 模拟写入待核实后、点击前崩溃重启
        var crashJson = new WorkBuddyCheckinState
        {
            ActivityDate = "2026-11-29",
            Phase = WorkBuddyCheckinPhase.PendingVerify,
            LastClaimActivityDate = "2026-11-29",
            NextRetryAtUtc = new DateTime(2026, 11, 29, 1, 5, 0, DateTimeKind.Utc),
        }.Serialize();
        var crashClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)] };
        var rCrash = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 10, 0), manual: true),
            () => WorkBuddyCheckinState.Parse(crashJson), s => { crashJson = s.Serialize(); return true; }, a => a(), crashClient);
        Eq(rCrash.Phase, WorkBuddyCheckinPhase.PendingVerify, "崩溃恢复后未见已领回执仍保留待核实");
        Eq(crashClient.ClaimCalls, 0, "写入待核实后崩溃恢复绝对不再提交");
    }

    // 4. 锁屏/离线/专注/全屏/非空闲不消耗重试；前置退避 5/30/120 分钟；跨日回执与时钟回拨保护
    {
        var json = "";
        var client = new FakeWorkBuddyClient
        {
            Reads = [new(WorkBuddyProbeStatus.TransientError), new(WorkBuddyProbeStatus.TransientError), new(WorkBuddyProbeStatus.TransientError), new(WorkBuddyProbeStatus.Claimable)],
        };
        var rWait = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0), idle: false, focus: true, fullscreen: true, unlocked: false, net: false),
            () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Check(!rWait.Executed && client.ReadCalls == 0, "未解锁/离线/专注/全屏/非空闲不操作");
        Eq(WorkBuddyCheckinState.Parse(json).PreSubmitFailures, 0, "等待环境条件不消耗重试次数");

        // 触发 3 档退避：5m, 30m, 120m
        var t0 = new DateTime(2026, 11, 29, 10, 0, 0);
        WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(t0), () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Eq(WorkBuddyCheckinState.Parse(json).PreSubmitFailures, 1, "第 1 次失败记录");
        var blocked4m = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(t0.AddMinutes(4)), () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Check(!blocked4m.Executed, "5 分钟退避期内不重试");
        WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(t0.AddMinutes(5)), () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Eq(WorkBuddyCheckinState.Parse(json).PreSubmitFailures, 2, "第 2 次失败记录（30m 档）");
        WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(t0.AddMinutes(35)), () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Eq(WorkBuddyCheckinState.Parse(json).PreSubmitFailures, 3, "第 3 次失败记录（120m 档）");
        var exhausted = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(t0.AddMinutes(156)), () => WorkBuddyCheckinState.Parse(json), s => { json = s.Serialize(); return true; }, a => a(), client);
        Check(!exhausted.Executed, "3 档用尽后当日停止自动重试");

        // 跨午夜迟到回执（昨天日期）不得算今天
        var crossClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.AlreadyClaimed, "2026-11-29")] };
        var crossJson = "";
        var rCross = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 30, 9, 0, 0)),
            () => WorkBuddyCheckinState.Parse(crossJson), s => { crossJson = s.Serialize(); return true; }, a => a(), crossClient);
        Check(rCross.Phase != WorkBuddyCheckinPhase.ConfirmedAlready && rCross.Phase != WorkBuddyCheckinPhase.ConfirmedSuccess, "昨日回执不得归入今日已领");

        // 时钟回拨保护
        var futureState = new WorkBuddyCheckinState { ActivityDate = "2026-11-30", LastClaimActivityDate = "2026-11-30" }.Serialize();
        var rbClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)] };
        var rRollback = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0), manual: true),
            () => WorkBuddyCheckinState.Parse(futureState), s => { futureState = s.Serialize(); return true; }, a => a(), rbClient);
        Check(!rRollback.Executed && rbClient.ClaimCalls == 0, "时钟回拨早于上次提交日期时暂停提交");
    }

    // 5. 运行中关开关、状态文件不可写、损坏只读、待验证适配器、演示/截图模式禁真跑
    {
        var unwriteClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)] };
        var rNoWrite = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0)),
            () => new WorkBuddyCheckinState(), _ => false, a => a(), unwriteClient);
        Check(unwriteClient.ClaimCalls == 0 && !rNoWrite.Submitted, "无法写提交前记录时点击次数为 0");

        var toggleOffClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)], DisableAfterRead = true };
        var rOff = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0)),
            () => new WorkBuddyCheckinState(), _ => true, a => a(), toggleOffClient);
        Eq(rOff.Phase, WorkBuddyCheckinPhase.PausedDisabled, "提交前关开关中止提交");
        Eq(toggleOffClient.ClaimCalls, 0, "开关关闭后点击次数为 0");

        var corruptState = WorkBuddyCheckinState.Parse("{bad json");
        Eq(corruptState.Phase, WorkBuddyCheckinPhase.CorruptReadOnly, "坏 JSON 进入只读核对模式");
        var savedAfterCorrupt = false;
        var roClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)] };
        var rCorrupt = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0), manual: true),
            () => corruptState, _ => { savedAfterCorrupt = true; return true; }, a => a(), roClient);
        Check(!savedAfterCorrupt && roClient.ClaimCalls == 0 && roClient.ReadCalls == 1, "损坏状态仅只读核对，不覆盖不点击");

        var unverifiedClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.UnverifiedClient)] };
        var rUnver = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0)),
            () => new WorkBuddyCheckinState(), _ => true, a => a(), unverifiedClient);
        Eq(rUnver.Phase, WorkBuddyCheckinPhase.PendingRuleVerification, "未验证客户端阻断自动领取");
        Eq(unverifiedClient.ClaimCalls, 0, "待验证状态点击次数为 0");

        var demoClient = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable)] };
        var rDemo = WorkBuddyCheckinEngine.ExecuteOnce(cfg, Env(new(2026, 11, 29, 9, 0, 0), demo: true, manual: true),
            () => new WorkBuddyCheckinState(), _ => true, a => a(), demoClient);
        Check(!rDemo.Executed && demoClient.ReadCalls == 0 && demoClient.ClaimCalls == 0, "演示/截图模式真实操作次数为 0");
    }

    // 6. 上游 OCR 规则复用与只读 IWorkBuddyClient.ReadToday 接入验证（收紧到 Buddy 加油站面板 + 反例回归）
    {
        // 6a. 去空白归一化：真实 Windows OCR 会在中文间插入空格；完整面板上下文才能判为今日已领
        Eq(WorkBuddyOcrSignals.NormalizeLine("今 日 已 领 取"), "今日已领取", "OCR 去空白归一化");
        var ocrDone = WorkBuddyOcrSignals.Classify(["Buddy 加 油 站", "已 领 6 天", "今 日 已 领 取"], "2026-11-29");
        Eq(ocrDone.Status, WorkBuddyProbeStatus.AlreadyClaimed, "加油站面板内明确识别到今日已领取");
        Check(!ocrDone.Detail!.Contains("已 领 6 天", StringComparison.Ordinal), "状态摘要不带出无关原始行");

        // 6b. 面板内同时有说明文字「连续7天领取1000积分」，也不得把今日已领取误判为待领
        var ocrDoneWithDesc = WorkBuddyOcrSignals.Classify(["Buddy 加 油 站", "连续 7 天 领 取 1000 积 分", "今 日 已 领 取"], "2026-11-29");
        Eq(ocrDoneWithDesc.Status, WorkBuddyProbeStatus.AlreadyClaimed, "今日已领取优先于套餐说明中的领取积分文案");

        // 6c. 保留关键负向回归：「已领 6 天」绝不能单独判定今天已领
        var ocrHistOnly = WorkBuddyOcrSignals.Classify(["Buddy 加 油 站", "已 领 6 天"], "2026-11-29");
        Check(ocrHistOnly.Status != WorkBuddyProbeStatus.AlreadyClaimed, "OCR「已领 6 天」不能单独判定今天已领");
        Eq(ocrHistOnly.Status, WorkBuddyProbeStatus.UnverifiedClient, "仅见「已领 6 天」时提示打开加油站重新检查");
        var ocrHistWithClaim = WorkBuddyOcrSignals.Classify(["Buddy 加 油 站", "已 领 6 天", "昨 天 已 领", "立 即 领 取"], "2026-11-29", readOnly: false);
        Eq(ocrHistWithClaim.Status, WorkBuddyProbeStatus.Claimable, "面板内「已领 6 天」+「立即领取」判为可领取");

        // 6d. 反例 1：普通 WorkBuddy 聊天出现「为什么页面显示“今日已领取”？」绝不能写入 ConfirmedAlready，且不带出整行聊天文字
        var chatSentence = "为什么页面显示“今日已领取”？";
        var chatJson = "";
        var chatClient = new WorkBuddyReadOnlyOcrClient(
            () => true,
            _ => ([new WorkBuddyOcrLine("WorkBuddy 对话"), new WorkBuddyOcrLine(chatSentence, 120, 420, 420, 32)], 1560, 1040, null),
            () => new DateTime(2026, 11, 29, 10, 34, 0, DateTimeKind.Utc));
        var spyChat = new SpyWorkBuddyClient(chatClient);
        var rChat = WorkBuddyCheckinEngine.ExecuteOnce(
            cfg,
            Env(new(2026, 11, 29, 18, 34, 0)),
            () => WorkBuddyCheckinState.Parse(chatJson),
            s => { chatJson = s.Serialize(); return true; },
            a => a(),
            spyChat);
        Check(rChat.Phase != WorkBuddyCheckinPhase.ConfirmedAlready && rChat.Phase != WorkBuddyCheckinPhase.ConfirmedSuccess, "反例1：聊天出现「今日已领取」不得写入已完成");
        Eq(rChat.Phase, WorkBuddyCheckinPhase.PendingRuleVerification, "反例1：聊天误触发时保持待确认状态");
        Check(rChat.Summary.Contains("请打开「Buddy 加油站」后重新检查", StringComparison.Ordinal), "反例1：提示打开加油站后重新检查");
        Check(!rChat.Summary.Contains("为什么页面显示", StringComparison.Ordinal) && !chatJson.Contains("为什么页面显示", StringComparison.Ordinal), "反例1：摘要与落盘不带出匹配到的整行聊天文字");
        Eq(spyChat.ClaimCount, 0, "反例1：ClaimOnce 调用次数为 0");

        // 6e. 反例 2：没有活动日期的「领取成功」（即使混在聊天或面板中）绝不能判成今天已领
        var undatedJson = "";
        var undatedClient = new WorkBuddyReadOnlyOcrClient(
            () => true,
            _ => ([new WorkBuddyOcrLine("Buddy 加 油 站", 500, 160, 180, 36), new WorkBuddyOcrLine("已 领 6 天", 520, 240, 120, 28), new WorkBuddyOcrLine("领 取 成 功", 520, 340, 140, 32)], 1560, 1040, null),
            () => new DateTime(2026, 11, 29, 10, 34, 0, DateTimeKind.Utc));
        var spyUndated = new SpyWorkBuddyClient(undatedClient);
        var rUndated = WorkBuddyCheckinEngine.ExecuteOnce(
            cfg,
            Env(new(2026, 11, 29, 18, 34, 0)),
            () => WorkBuddyCheckinState.Parse(undatedJson),
            s => { undatedJson = s.Serialize(); return true; },
            a => a(),
            spyUndated);
        Check(rUndated.Phase != WorkBuddyCheckinPhase.ConfirmedAlready && rUndated.Phase != WorkBuddyCheckinPhase.ConfirmedSuccess, "反例2：无活动日期的「领取成功」不得判成今天已领");
        Check(!rUndated.Summary.Contains("领取成功", StringComparison.Ordinal), "反例2：摘要不泄露无日期匹配行");
        Eq(spyUndated.ClaimCount, 0, "反例2：ClaimOnce 调用次数为 0");

        // 6f. 带今日日期的面板回执（11月29日领取成功）才可确认；昨日日期回执不得确认
        Eq(WorkBuddyOcrSignals.Classify(["Buddy 加 油 站", "已 领 6 天", "11月29日 领取成功"], "2026-11-29").Status, WorkBuddyProbeStatus.AlreadyClaimed, "明确今日日期的领取成功可确认");
        Check(WorkBuddyOcrSignals.Classify(["Buddy 加 油 站", "已 领 6 天", "11月28日 领取成功"], "2026-11-29").Status != WorkBuddyProbeStatus.AlreadyClaimed, "昨日日期的领取成功不得确认今日");

        // 6g. 空间隔离验证：聊天区域在面板范围外时，面板内正常状态仍准确识别且不串入聊天文本
        var scopedLines = new[]
        {
            new WorkBuddyOcrLine("为什么页面显示“今日已领取”？", 60, 920, 420, 30),
            new WorkBuddyOcrLine("Buddy 加 油 站", 620, 180, 180, 36),
            new WorkBuddyOcrLine("已 领 6 天", 640, 260, 120, 28),
            new WorkBuddyOcrLine("今 日 已 领 取", 640, 360, 160, 36),
        };
        var ocrJson = "";
        var roClient = new WorkBuddyReadOnlyOcrClient(
            () => true,
            _ => (scopedLines, 1560, 1040, null),
            () => new DateTime(2026, 11, 29, 10, 34, 0, DateTimeKind.Utc));
        var spyDone = new SpyWorkBuddyClient(roClient);
        var rOcrDone = WorkBuddyCheckinEngine.ExecuteOnce(
            cfg,
            Env(new(2026, 11, 29, 18, 34, 0)),
            () => WorkBuddyCheckinState.Parse(ocrJson),
            s => { ocrJson = s.Serialize(); return true; },
            a => a(),
            spyDone);
        Eq(rOcrDone.Phase, WorkBuddyCheckinPhase.ConfirmedAlready, "真实加油站面板读到「今日已领取」记为今日已领取");
        Eq(spyDone.ReadCount, 1, "只读 OCR 读取 1 次");
        Eq(spyDone.ClaimCount, 0, "读到「今日已领取」时 ClaimOnce 调用次数为 0");
        Check(!rOcrDone.Submitted, "只读 OCR 读到已领时 Submitted 为 false");
        Check(!ocrJson.Contains("为什么页面显示", StringComparison.Ordinal), "落盘记录不带出背景聊天文字");

        // 6h. 只读模式遇面板内「立即领取」同样不触发 ClaimOnce（调用次数为 0）
        var claimJson = "";
        var roClaimClient = new WorkBuddyReadOnlyOcrClient(
            () => true,
            _ => ([new WorkBuddyOcrLine("Buddy 加 油 站", 620, 180, 180, 36), new WorkBuddyOcrLine("已 领 6 天", 640, 260, 120, 28), new WorkBuddyOcrLine("立 即 领 取", 640, 360, 150, 36)], 1560, 1040, null),
            () => new DateTime(2026, 11, 29, 10, 34, 0, DateTimeKind.Utc));
        var spyClaim = new SpyWorkBuddyClient(roClaimClient);
        var rOcrClaim = WorkBuddyCheckinEngine.ExecuteOnce(
            cfg,
            Env(new(2026, 11, 29, 18, 34, 0)),
            () => WorkBuddyCheckinState.Parse(claimJson),
            s => { claimJson = s.Serialize(); return true; },
            a => a(),
            spyClaim);
        Eq(rOcrClaim.Phase, WorkBuddyCheckinPhase.PendingRuleVerification, "只读模式遇「立即领取」阻断自动点击");
        Eq(spyClaim.ClaimCount, 0, "只读模式遇「立即领取」ClaimOnce 调用次数为 0");

        // 6i. 面板标题旁含问号图标/关闭叉及同行合并状态、多窗口弹窗（Z-order 独立弹窗）与诊断计数验证
        var (obsWithIcon, diagWithIcon) = WorkBuddyOcrSignals.ClassifyWithDiagnostics(
        [
            new WorkBuddyOcrLine("Buddy 加油站 ? ×", 400, 120, 220, 34),
            new WorkBuddyOcrLine("今日已领取 · 明日再来", 420, 220, 210, 32),
        ], "2026-11-29", readOnly: true, windowWidth: 1600, windowHeight: 1000);
        Eq(obsWithIcon.Status, WorkBuddyProbeStatus.AlreadyClaimed, "带问号/关闭叉标题且同行含今日已领取时准确识别");
        Check(diagWithIcon.AnchorCount >= 1 && diagWithIcon.PanelLineCount >= 1 && diagWithIcon.Stage == "already_claimed", "结构诊断计数不含原文且准确统计");

        // 聊天里仅带问号提到加油站 + 引用已领文本，仍不得误判
        var chatWithQ = WorkBuddyOcrSignals.Classify(
        [
            new WorkBuddyOcrLine("Buddy 加油站？", 120, 360, 160, 32),
            new WorkBuddyOcrLine("为什么页面显示“今日已领取”？", 120, 410, 420, 32),
        ], "2026-11-29", readOnly: true, windowWidth: 1600, windowHeight: 1000);
        Eq(chatWithQ.Status, WorkBuddyProbeStatus.UnverifiedClient, "聊天中带问号提及加油站且无面板控件线索时拒绝误判");

        // 多窗口场景：主聊天窗在后，独立加油站弹窗在前时仍能命中已领取
        WorkBuddyOcrDiagnostics? recordedDiag = null;
        var multiWinClient = new WorkBuddyReadOnlyOcrClient(
            () => true,
            _ => (
            [
                new WorkBuddyOcrWindowCapture([new WorkBuddyOcrLine("Buddy 加油站", 40, 20, 160, 32), new WorkBuddyOcrLine("今日已领取", 60, 110, 140, 30)], 720, 560),
                new WorkBuddyOcrWindowCapture([new WorkBuddyOcrLine("WorkBuddy 对话", 40, 20, 180, 30), new WorkBuddyOcrLine(chatSentence, 60, 200, 420, 32)], 1920, 1080),
            ], null),
            () => new DateTime(2026, 11, 29, 10, 34, 0, DateTimeKind.Utc),
            (_, d, count) => { if (count == 2) recordedDiag = d; });
        var spyMulti = new SpyWorkBuddyClient(multiWinClient);
        var multiJson = "";
        var rMulti = WorkBuddyCheckinEngine.ExecuteOnce(
            cfg,
            Env(new(2026, 11, 29, 18, 34, 0)),
            () => WorkBuddyCheckinState.Parse(multiJson),
            s => { multiJson = s.Serialize(); return true; },
            a => a(),
            spyMulti);
        Eq(rMulti.Phase, WorkBuddyCheckinPhase.ConfirmedAlready, "多窗口含独立加油站弹窗时可准确识别今日已领取");
        Eq(spyMulti.ClaimCount, 0, "多窗口只读识别 ClaimOnce 调用次数为 0");
        Check(recordedDiag?.Stage == "already_claimed", "多窗口诊断记录命中状态");
    }

    // 7. WorkBuddy 静默签到：授权解析、脱敏、字段缺失、零提交、并发、超时、刷新、跨日、互斥
    {
        static string Jwt(string payloadJson)
        {
            static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return B64("{\"alg\":\"HS256\"}") + "." + B64(payloadJson) + ".sig";
        }
        static WorkBuddyEnvironment SilentEnv(DateTime bjTime, bool enabled = true, bool net = true, bool idle = false, bool focus = true, bool fullscreen = true, bool unlocked = false, bool manual = false)
            => new(DateTime.SpecifyKind(bjTime - WorkBuddyCheckinEngine.BeijingOffset, DateTimeKind.Utc), enabled, false, unlocked, net, idle, focus, fullscreen, manual, Silent: true);

        var t0Utc = new DateTime(2026, 11, 30, 1, 0, 0, DateTimeKind.Utc);
        var cnJwt = Jwt("{\"iss\":\"https://copilot.tencent.com\",\"uid\":\"user-cn-001\",\"nickname\":\"小岛测试\",\"exp\":1900000000}");
        var globalJwt = Jwt("{\"iss\":\"https://www.workbuddy.ai\",\"uid\":\"user-gl-001\",\"exp\":1900000000}");

        // 7a. 交互授权解析、国际版拦截、脱敏、不落盘原始 UID/Token
        var stOk = WorkBuddySilentProtocol.ParseAuthStateResponse(200, "{\"code\":0,\"data\":{\"state\":\"st-abc\",\"authUrl\":\"https://copilot.tencent.com/login?state=st-abc\"}}");
        Check(stOk.Success && stOk.State == "st-abc" && stOk.AuthUrl!.StartsWith("https://", StringComparison.Ordinal), "静默授权 state 与 https authUrl 解析");
        var stBadUrl = WorkBuddySilentProtocol.ParseAuthStateResponse(200, "{\"code\":0,\"data\":{\"state\":\"st-abc\",\"authUrl\":\"javascript:alert(1)\"}}");
        Check(!stBadUrl.Success, "拒绝非 HTTPS 授权链接");

        var pollWait = WorkBuddySilentProtocol.ParseAuthTokenPollResponse(200, "{\"code\":11217,\"msg\":\"waiting\"}", t0Utc);
        Check(!pollWait.Success && pollWait.Pending && !pollWait.Expired, "授权轮询 11217 视为等待中");
        var pollDead = WorkBuddySilentProtocol.ParseAuthTokenPollResponse(200, "{\"code\":12153,\"msg\":\"Offline user session not found\"}", t0Utc);
        Check(pollDead.Expired && !pollDead.Success, "授权轮询 12153 视为过期");
        var pollOk = WorkBuddySilentProtocol.ParseAuthTokenPollResponse(200, $"{{\"code\":0,\"data\":{{\"access_token\":\"{cnJwt}\",\"refresh_token\":\"rt-secret-xyz\",\"expires_in\":7200,\"domain\":\"codebuddy.cn\"}}}}", t0Utc);
        Check(pollOk.Success && pollOk.AccessToken == cnJwt && pollOk.RefreshToken == "rt-secret-xyz", "授权轮询成功提取令牌");

        var acct = WorkBuddySilentProtocol.ParseAccountInfo(200, "{\"code\":0,\"data\":{\"uid\":\"user-cn-001\",\"enterprise_id\":\"\",\"nickname\":\"小岛测试\"}}", cnJwt);
        Eq(acct.Uid, "user-cn-001", "账号信息解析 UID");
        var credCn = new WorkBuddySilentCredential { AccessToken = cnJwt, RefreshToken = "rt-secret-xyz", Uid = "user-cn-001", Domain = "codebuddy.cn" };
        var credGlobal = new WorkBuddySilentCredential { AccessToken = globalJwt, RefreshToken = "rt-g", Uid = "user-gl-001", Domain = "workbuddy.ai" };
        Check(!credCn.IsGlobal() && credGlobal.IsGlobal(), "正确区分国内账号与国际版账号");
        Check(!credCn.ToString().Contains("rt-secret", StringComparison.Ordinal) && !credCn.ToString().Contains(cnJwt, StringComparison.Ordinal), "凭据 ToString 不含敏感令牌");
        var sanitized = WorkBuddySilentProtocol.SanitizeMessage($"failed authUrl=https://x?state=secret123&token={cnJwt} Bearer rt_abcdefghijklmnopqrstuvwxyz123456");
        Check(!sanitized.Contains(cnJwt, StringComparison.Ordinal) && !sanitized.Contains("secret123", StringComparison.Ordinal) && !sanitized.Contains("rt_abcdefgh", StringComparison.Ordinal), "错误脱敏过滤 JWT / state / Bearer 令牌");

        // 7b. 状态字段缺失必须视为未知（绝不默认未签后去提交）
        foreach (var (payload, desc) in new[]
        {
            ("{\"code\":0,\"data\":{}}", "空 data 对象"),
            ("{\"code\":0,\"data\":{\"active\":true}}", "缺少 today_checked_in"),
            ("{\"code\":0,\"data\":{\"today_checked_in\":false}}", "缺少 active"),
            ("{\"code\":0,\"data\":{\"today_checked_in\":null,\"active\":true}}", "today_checked_in 为 null"),
            ("{\"code\":0,\"data\":{\"today_checked_in\":\"maybe\",\"active\":true}}", "today_checked_in 非法字符串"),
            ("{\"code\":0}", "缺少 data 字段"),
        })
        {
            var parsed = WorkBuddySilentProtocol.ParseCheckinStatusResponse(200, payload, "2026-12-01", credCn.AccountTag);
            Eq(parsed.Observation.Status, WorkBuddyProbeStatus.Ambiguous, "状态字段缺失视为未知: " + desc);
        }
        var inactiveParsed = WorkBuddySilentProtocol.ParseCheckinStatusResponse(200, "{\"code\":0,\"data\":{\"today_checked_in\":false,\"active\":false}}", "2026-12-01", credCn.AccountTag);
        Eq(inactiveParsed.Observation.Status, WorkBuddyProbeStatus.ActivityEnded, "明确 inactive 返回活动未开启");
        var doneNoActive = WorkBuddySilentProtocol.ParseCheckinStatusResponse(200, "{\"code\":0,\"data\":{\"today_checked_in\":true,\"today_credit\":100}}", "2026-12-01", credCn.AccountTag);
        Eq(doneNoActive.Observation.Status, WorkBuddyProbeStatus.AlreadyClaimed, "明确今日已领即判为已领取（即使缺 active）");
        Eq(doneNoActive.Observation.RewardPoints, 100, "从 today_credit 提取实际积分");

        // 7c. 缺失字段端到端零提交 + 互不回退 OCR + 切换模式中止
        {
            var store = new MemoryWorkBuddyCredentialStore(credCn);
            var handler = new StubSilentHttpHandler(_ => Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"active\":true}}")));
            using var silent = new WorkBuddySilentClient(() => true, () => true, store, handler, () => t0Utc);
            var desktop = new FakeWorkBuddyClient { Reads = [new(WorkBuddyProbeStatus.Claimable, "2026-12-01", null, "desk")] };
            var dispatch = new WorkBuddyDispatchClient(() => true, silent, desktop);
            var stateJson = "";
            var rMissing = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 1, 9, 5, 0)),
                () => WorkBuddyCheckinState.Parse(stateJson), s => { stateJson = s.Serialize(); return true; }, a => a(), dispatch);
            Eq(rMissing.Phase, WorkBuddyCheckinPhase.UnsupportedVersion, "端到端缺字段视为未知并停止");
            Eq(silent.ClaimRequests, 0, "端到端缺字段零提交");
            Eq(desktop.ReadCalls + desktop.ClaimCalls, 0, "静默模式失败绝不回退桌面 OCR/点击");

            // 模式在 ReadToday 与 ClaimOnce 之间切换时中止
            var mode = true;
            var okHandler = new StubSilentHttpHandler(_ => Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"active\":true,\"today_checked_in\":false}}")));
            using var silent2 = new WorkBuddySilentClient(() => true, () => true, store, okHandler, () => t0Utc);
            var dispatchFlip = new WorkBuddyDispatchClient(() => mode, silent2, desktop);
            _ = dispatchFlip.ReadToday(CancellationToken.None);
            mode = false;
            var aborted = dispatchFlip.ClaimOnce(credCn.AccountTag, CancellationToken.None);
            Check(!aborted.Invoked && aborted.Outcome == WorkBuddyClaimOutcome.AbortedBeforeInvoke, "模式切换后 ClaimOnce 中止不提交");
            Eq(silent2.ClaimRequests, 0, "模式切换后静默请求为 0");
        }

        // 7d. 当前活动日已有桌面端记录：绑定后真实查远端、零提交、保留现有记录、区分远端与本地缓存，次日才首次真实静默领取
        {
            var deskStateJson = new WorkBuddyCheckinState
            {
                ActivityDate = "2026-11-30",
                Phase = WorkBuddyCheckinPhase.PendingVerify,
                LastAttemptAtUtc = new DateTime(2026, 11, 30, 8, 45, 9, DateTimeKind.Utc),
                LastClaimSubmittedAtUtc = new DateTime(2026, 11, 30, 3, 10, 25, DateTimeKind.Utc),
                LastClaimActivityDate = "2026-11-30",
                ReasonCode = "account_unverified",
                Detail = "当前页面显示今日已领取，回执未提供可核对的账号标识",
            }.Serialize();
            var nowUtc = new DateTime(2026, 11, 30, 9, 50, 0, DateTimeKind.Utc); // BJ 17:50
            var claimedToday = true;
            var store = new MemoryWorkBuddyCredentialStore(credCn);
            var handler = new StubSilentHttpHandler(req =>
            {
                var p = req.RequestUri!.AbsolutePath;
                if (p == WorkBuddySilentConstants.EpCheckinStatus)
                    return Task.FromResult(StubSilentHttpHandler.Json(200, $"{{\"code\":0,\"data\":{{\"active\":true,\"today_checked_in\":{(claimedToday ? "true" : "false")},\"today_credit\":{(claimedToday ? 100 : 0)}}}}}"));
                if (p == WorkBuddySilentConstants.EpDailyCheckin)
                {
                    claimedToday = true;
                    return Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"message\":\"ok\"}}"));
                }
                return Task.FromResult(StubSilentHttpHandler.Json(404, "{}"));
            });
            using var silent = new WorkBuddySilentClient(() => true, () => true, store, handler, () => nowUtc);

            // 11-30 绑定后只读查状态 + 手动复查：均零提交，保留 03:10:25Z 原记录，记录远端查询源
            var sBind = WorkBuddyCheckinState.Parse(deskStateJson);
            var obsBind = silent.ReadToday(CancellationToken.None);
            WorkBuddyCheckinEngine.ApplyRemoteBindProbe(sBind, obsBind, "2026-11-30", nowUtc);
            deskStateJson = sBind.Serialize();
            Eq(silent.StatusQueries, 1, "11-30 绑定后远端查询 1 次");
            Eq(silent.ClaimRequests, 0, "11-30 绑定后零提交");
            Eq(sBind.LastSource, "remote_api", "11-30 标记来源为远端实查");
            Check(sBind.LastRemoteQueryAtUtc == nowUtc && sBind.LastClaimSubmittedAtUtc == new DateTime(2026, 11, 30, 3, 10, 25, DateTimeKind.Utc), "11-30 保留桌面端原提交时间且记录远端实查时间");
            Check(sBind.LastConfirmedAtUtc == null, "11-30 不得误记为静默首次提交成功");

            var rManual1130 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 11, 30, 17, 55, 0), manual: true),
                () => WorkBuddyCheckinState.Parse(deskStateJson), s => { deskStateJson = s.Serialize(); return true; }, a => a(), silent);
            Eq(rManual1130.ClaimCalls, 0, "11-30 手动复查仍零提交");
            Eq(silent.ClaimRequests, 0, "11-30 HTTP 领取请求仍为 0");
            Eq(WorkBuddyCheckinState.Parse(deskStateJson).LastClaimSubmittedAtUtc, new DateTime(2026, 11, 30, 3, 10, 25, DateTimeKind.Utc), "11-30 复查后仍保留原提交记录");

            // 次日 12-01（非空闲+全屏+专注+锁屏）：不用等空闲/退出全屏，首次静默领取成功
            claimedToday = false;
            nowUtc = new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc); // BJ 09:00
            var rNextDay = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 1, 9, 0, 0), idle: false, focus: true, fullscreen: true, unlocked: false),
                () => WorkBuddyCheckinState.Parse(deskStateJson), s => { deskStateJson = s.Serialize(); return true; }, a => a(), silent);
            Eq(rNextDay.Phase, WorkBuddyCheckinPhase.ConfirmedSuccess, "次日 12-01 在非空闲/全屏/专注/锁屏下静默领取成功");
            Eq(silent.ClaimRequests, 1, "次日 12-01 首次真实静默提交 1 次");
            var s1201 = WorkBuddyCheckinState.Parse(deskStateJson);
            Eq(s1201.LastClaimChannel, "silent", "12-01 记录静默渠道");
            Eq(s1201.LastClaimActivityDate, "2026-12-01", "12-01 更新领取活动日");
            Eq(s1201.LastRewardPoints, 100, "12-01 写入真实到账积分");

            // 同日 12-01 再次执行：命中本地缓存，零远端查询、零提交
            var preQ = silent.StatusQueries;
            var rCacheHit = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 1, 10, 0, 0), manual: true),
                () => WorkBuddyCheckinState.Parse(deskStateJson), s => { deskStateJson = s.Serialize(); return true; }, a => a(), silent);
            Check(!rCacheHit.Executed && silent.StatusQueries == preQ && silent.ClaimRequests == 1, "同日再次触发命中本地缓存，不请求服务端也不重提");
        }

        // 7e. 令牌预刷新 + 401 自动刷新 + 原子替换 + 12153 会话失效与跨日不重复打扰
        {
            var nowUtc = new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc);
            var expiringAt = new DateTimeOffset(nowUtc.AddDays(2)).ToUnixTimeSeconds(); // 5天阈值内
            var credExpiring = new WorkBuddySilentCredential
            {
                AccessToken = "old-access-token",
                RefreshToken = "old-refresh-token",
                ExpiresAtUnix = expiringAt,
                Uid = "user-cn-001",
                Domain = "codebuddy.cn",
            };
            var store = new MemoryWorkBuddyCredentialStore(credExpiring);
            var handler = new StubSilentHttpHandler(req =>
            {
                var p = req.RequestUri!.AbsolutePath;
                if (p == WorkBuddySilentConstants.EpTokenRefresh)
                {
                    Check(req.Headers.GetValues("X-Refresh-Token").FirstOrDefault() == "old-refresh-token", "刷新头携带旧 refreshToken");
                    return Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"accessToken\":\"new-access-token\",\"refreshToken\":\"new-refresh-token\",\"expiresIn\":864000,\"domain\":\"codebuddy.cn\"}}"));
                }
                if (p == WorkBuddySilentConstants.EpCheckinStatus)
                {
                    var auth = req.Headers.Authorization?.Parameter;
                    if (auth != "new-access-token")
                        return Task.FromResult(StubSilentHttpHandler.Json(401, "{\"code\":401,\"msg\":\"expired\"}"));
                    return Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"active\":true,\"today_checked_in\":true}}"));
                }
                return Task.FromResult(StubSilentHttpHandler.Json(404, "{}"));
            });
            using var silent = new WorkBuddySilentClient(() => true, () => true, store, handler, () => nowUtc);
            var obs = silent.ReadToday(CancellationToken.None);
            Eq(obs.Status, WorkBuddyProbeStatus.AlreadyClaimed, "预刷新后成功查询状态");
            Eq(silent.RefreshRequests, 1, "过期前 5 天内触发 1 次刷新");
            Eq(store.SaveCount, 1, "刷新后原子替换保存 1 次");
            Eq(store.Current!.AccessToken, "new-access-token", "新 accessToken 已替换");
            Eq(store.Current.RefreshToken, "new-refresh-token", "轮换 refreshToken 已原子替换");

            // 401 遇非 12153：自动刷新后重试 1 次成功
            var cred401 = new WorkBuddySilentCredential { AccessToken = "stale-token", RefreshToken = "rt-1", ExpiresAtUnix = 0, Uid = "u2", Domain = "codebuddy.cn" };
            var store401 = new MemoryWorkBuddyCredentialStore(cred401);
            var h401 = new StubSilentHttpHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath == WorkBuddySilentConstants.EpTokenRefresh)
                    return Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"accessToken\":\"fresh-token\",\"refreshToken\":\"rt-2\",\"expiresIn\":864000}}"));
                var auth = req.Headers.Authorization?.Parameter;
                if (auth == "stale-token")
                    return Task.FromResult(StubSilentHttpHandler.Json(401, "{\"code\":401,\"msg\":\"token invalid\"}"));
                return Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"active\":true,\"today_checked_in\":true}}"));
            });
            using var s401 = new WorkBuddySilentClient(() => true, () => true, store401, h401, () => nowUtc);
            Eq(s401.ReadToday(CancellationToken.None).Status, WorkBuddyProbeStatus.AlreadyClaimed, "401 后自动刷新重试成功");
            Eq(s401.RefreshRequests, 1, "401 自动刷新 1 次");

            // 12153 会话失效：标记 SessionExpired，进入 PausedLogin，跨日保持不重复请求
            var credDead = new WorkBuddySilentCredential { AccessToken = "dead-tok", RefreshToken = "dead-rt", ExpiresAtUnix = 0, Uid = "u3", Domain = "codebuddy.cn" };
            var storeDead = new MemoryWorkBuddyCredentialStore(credDead);
            var hDead = new StubSilentHttpHandler(_ => Task.FromResult(StubSilentHttpHandler.Json(401, "{\"code\":12153,\"msg\":\"Offline user session not found\"}")));
            using var sDead = new WorkBuddySilentClient(() => true, () => true, storeDead, hDead, () => nowUtc);
            var deadJson = "";
            var rDead = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 1, 9, 0, 0)),
                () => WorkBuddyCheckinState.Parse(deadJson), s => { deadJson = s.Serialize(); return true; }, a => a(), sDead);
            Eq(rDead.Phase, WorkBuddyCheckinPhase.PausedLogin, "12153 会话失效进入 PausedLogin");
            Check(storeDead.Current!.SessionExpired, "12153 持久化标记 SessionExpired");
            var qBefore = sDead.StatusQueries;
            var rNextDayDead = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 2, 9, 0, 0)),
                () => WorkBuddyCheckinState.Parse(deadJson), s => { deadJson = s.Serialize(); return true; }, a => a(), sDead);
            Check(!rNextDayDead.Executed && sDead.StatusQueries == qBefore, "静默授权失效跨日不再反复请求服务端");
        }

        // 7f. 提交后超时：只查结果，不再重提；以及离线补查
        {
            var nowUtc = new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc);
            var store = new MemoryWorkBuddyCredentialStore(credCn);
            var serverHasClaimed = false;
            var recheckShouldFail = true;
            var hTimeout = new StubSilentHttpHandler(async (req, ct) =>
            {
                var p = req.RequestUri!.AbsolutePath;
                if (p == WorkBuddySilentConstants.EpDailyCheckin)
                {
                    serverHasClaimed = true;
                    await Task.Delay(200, ct); // 触发 40ms 请求超时
                    return StubSilentHttpHandler.Json(200, "{\"code\":0}");
                }
                if (p == WorkBuddySilentConstants.EpCheckinStatus)
                {
                    if (recheckShouldFail)
                        return StubSilentHttpHandler.Json(503, "{\"code\":503,\"msg\":\"busy\"}");
                    return StubSilentHttpHandler.Json(200, $"{{\"code\":0,\"data\":{{\"active\":true,\"today_checked_in\":{(serverHasClaimed ? "true" : "false")},\"today_credit\":100}}}}");
                }
                return StubSilentHttpHandler.Json(404, "{}");
            });
            using var sTimeout = new WorkBuddySilentClient(() => true, () => true, store, hTimeout, () => nowUtc, requestTimeout: TimeSpan.FromMilliseconds(40));
            var toJson = "";
            (string Date, string? Tag)? memTag = null;
            WorkBuddyCheckinState LoadTo()
            {
                var st = WorkBuddyCheckinState.Parse(toJson);
                if (st.Phase == WorkBuddyCheckinPhase.PendingVerify && memTag is { } m && m.Date == st.ActivityDate) st.PendingAccountTag = m.Tag;
                return st;
            }
            bool SaveTo(WorkBuddyCheckinState st)
            {
                toJson = st.Serialize();
                memTag = st.Phase == WorkBuddyCheckinPhase.PendingVerify ? (st.ActivityDate, st.PendingAccountTag) : null;
                return true;
            }
            // 先允许首次状态查询成功（仅在 Claim 后模拟状态接口短暂 503）
            var preReadCount = 0;
            var hTimeoutSeq = new StubSilentHttpHandler(async (req, ct) =>
            {
                var p = req.RequestUri!.AbsolutePath;
                if (p == WorkBuddySilentConstants.EpDailyCheckin)
                {
                    serverHasClaimed = true;
                    await Task.Delay(200, ct);
                    return StubSilentHttpHandler.Json(200, "{\"code\":0}");
                }
                if (p == WorkBuddySilentConstants.EpCheckinStatus)
                {
                    preReadCount++;
                    if (preReadCount == 2 && recheckShouldFail)
                        return StubSilentHttpHandler.Json(503, "{\"code\":503,\"msg\":\"busy\"}");
                    return StubSilentHttpHandler.Json(200, $"{{\"code\":0,\"data\":{{\"active\":true,\"today_checked_in\":{(serverHasClaimed ? "true" : "false")},\"today_credit\":100}}}}");
                }
                return StubSilentHttpHandler.Json(404, "{}");
            });
            serverHasClaimed = false;
            using var sTo = new WorkBuddySilentClient(() => true, () => true, store, hTimeoutSeq, () => nowUtc, requestTimeout: TimeSpan.FromMilliseconds(40));
            var rTo1 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 2, 9, 0, 0)), LoadTo, SaveTo, a => a(), sTo);
            Eq(rTo1.Phase, WorkBuddyCheckinPhase.PendingVerify, "提交后超时且首次复查失败保留 PendingVerify");
            Eq(sTo.ClaimRequests, 1, "提交超时记录提交 1 次");

            recheckShouldFail = false;
            nowUtc = nowUtc.AddMinutes(6);
            var rTo2 = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 2, 9, 6, 0)), LoadTo, SaveTo, a => a(), sTo);
            Eq(rTo2.Phase, WorkBuddyCheckinPhase.ConfirmedSuccess, "提交超时后复查仅查询状态即确认成功");
            Eq(sTo.ClaimRequests, 1, "提交超时后复查不再二次提交");

            // 离线错过 09:00，当天恢复联网后补查领取
            var offJson = "";
            var offClaimed = false;
            var hOff = new StubSilentHttpHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath == WorkBuddySilentConstants.EpDailyCheckin) { offClaimed = true; return Task.FromResult(StubSilentHttpHandler.Json(200, "{\"code\":0}")); }
                return Task.FromResult(StubSilentHttpHandler.Json(200, $"{{\"code\":0,\"data\":{{\"active\":true,\"today_checked_in\":{(offClaimed ? "true" : "false")},\"today_credit\":100}}}}"));
            });
            using var sOff = new WorkBuddySilentClient(() => true, () => true, new MemoryWorkBuddyCredentialStore(credCn), hOff, () => new DateTime(2026, 12, 3, 6, 30, 0, DateTimeKind.Utc));
            var rOffline = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 3, 9, 5, 0), net: false),
                () => WorkBuddyCheckinState.Parse(offJson), s => { offJson = s.Serialize(); return true; }, a => a(), sOff);
            Check(!rOffline.Executed && sOff.StatusQueries == 0 && WorkBuddyCheckinState.Parse(offJson).PreSubmitFailures == 0, "离线不发请求也不消耗退避次数");
            var rOnline = WorkBuddyCheckinEngine.ExecuteOnce(cfg, SilentEnv(new(2026, 12, 3, 14, 30, 0), net: true),
                () => WorkBuddyCheckinState.Parse(offJson), s => { offJson = s.Serialize(); return true; }, a => a(), sOff);
            Eq(rOnline.Phase, WorkBuddyCheckinPhase.ConfirmedSuccess, "当天恢复联网后补查并领取成功");
            Eq(sOff.ClaimRequests, 1, "补查仅提交 1 次");
        }

        // 7g. 并发保护：8 路并发 ExecuteOnce 只提交 1 次；4 路并发 ReadToday 仅刷新 1 次
        {
            var nowUtc = new DateTime(2026, 12, 4, 1, 0, 0, DateTimeKind.Utc);
            var credExp = new WorkBuddySilentCredential
            {
                AccessToken = "exp-tok",
                RefreshToken = "exp-rt",
                ExpiresAtUnix = new DateTimeOffset(nowUtc.AddHours(12)).ToUnixTimeSeconds(),
                Uid = "u-conc",
                Domain = "codebuddy.cn",
            };
            var storeConc = new MemoryWorkBuddyCredentialStore(credExp);
            var claimedConc = false;
            var hConc = new StubSilentHttpHandler(async (req, ct) =>
            {
                var p = req.RequestUri!.AbsolutePath;
                if (p == WorkBuddySilentConstants.EpTokenRefresh)
                {
                    await Task.Delay(25, ct);
                    return StubSilentHttpHandler.Json(200, "{\"code\":0,\"data\":{\"accessToken\":\"conc-tok-2\",\"refreshToken\":\"conc-rt-2\",\"expiresIn\":864000}}");
                }
                if (p == WorkBuddySilentConstants.EpDailyCheckin)
                {
                    await Task.Delay(25, ct);
                    claimedConc = true;
                    return StubSilentHttpHandler.Json(200, "{\"code\":0}");
                }
                await Task.Delay(15, ct);
                return StubSilentHttpHandler.Json(200, $"{{\"code\":0,\"data\":{{\"active\":true,\"today_checked_in\":{(claimedConc ? "true" : "false")},\"today_credit\":100}}}}");
            });
            using var sConc = new WorkBuddySilentClient(() => true, () => true, storeConc, hConc, () => nowUtc);

            // 4 路并发 ReadToday 触发凭据门控，仅 1 次 refresh
            var readTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() => sConc.ReadToday(CancellationToken.None))).ToArray();
            var readResults = Task.WhenAll(readTasks).GetAwaiter().GetResult();
            Check(readResults.All(o => o.Status == WorkBuddyProbeStatus.Claimable), "并发状态读取全部成功");
            Eq(sConc.RefreshRequests, 1, "并发过期读取仅触发 1 次令牌刷新");

            // 8 路并发 ExecuteOnce（模拟互斥锁抢占）仅 1 次 Claim
            var stateJson = "";
            var gate = new object();
            var execTasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
                WorkBuddyCheckinEngine.ExecuteOnce(
                    cfg,
                    SilentEnv(new(2026, 12, 4, 9, 5, 0)),
                    () => { lock (gate) return WorkBuddyCheckinState.Parse(stateJson); },
                    st => { lock (gate) { stateJson = st.Serialize(); return true; } },
                    act =>
                    {
                        if (!Monitor.TryEnter(gate))
                            return new(false, false, WorkBuddyCheckinPhase.None, "busy", 0, 0, 0);
                        try { return act(); }
                        finally { Monitor.Exit(gate); }
                    },
                    sConc))).ToArray();
            var execResults = Task.WhenAll(execTasks).GetAwaiter().GetResult();
            Eq(sConc.ClaimRequests, 1, "8 路并发执行全天仅 1 次真实提交");
            Eq(execResults.Count(r => r.Submitted), 1, "8 路并发仅 1 路报告提交");
        }
    }
}

// ───────────── 5.1 插件工坊 / 模板来源 / 脱敏打包 / 首批 4 插件 & 样例包 ─────────────
{
    static string? FindSelfTestRoot()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Qisland.sln")) ? Directory.GetCurrentDirectory() : null;
    }

    var rootDir = FindSelfTestRoot();
    if (rootDir != null)
    {
        // 1. 首批 4 个新内容 + starter registry.json 校验（保留快照 registry.json 9 项签名不变）
        var starterDir = Path.Combine(rootDir, "plugins", "starter");
        var starterRegText = File.ReadAllText(Path.Combine(starterDir, "registry.json"));
        var starterReg = MarketRegistry.Parse(starterRegText);
        Check(starterReg.IsValid && starterReg.Items.Count == 4, $"starter/registry.json 解析正确（4 项，实得 {starterReg.Items.Count}）");

        var starterExpect = new (string Id, string Usage, bool IsTemplate)[]
        {
            ("my-days-countdown", "standalone", true),
            ("software-release-watch", "standalone", true),
            ("long-task-watch", "companion", false),
            ("ai-task-handoff", "companion", false),
        };
        foreach (var (id, usage, isTmpl) in starterExpect)
        {
            var raw = File.ReadAllBytes(Path.Combine(starterDir, id, "plugin.json"));
            var m = PluginManifest.Parse(Encoding.UTF8.GetString(raw));
            Check(m.IsValid, $"starter/{id}/plugin.json 合法");
            Eq(m.Origin, "official", $"starter/{id} 标为 official");
            Eq(m.UsageMode, usage, $"starter/{id} usage_mode={usage}");
            Check(m.IsTemplate == isTmpl, $"starter/{id} is_template={isTmpl}");
            var item = starterReg.Items.FirstOrDefault(x => x.Id == id);
            Check(item != null, $"starter/registry.json 包含 {id}");
            if (item != null)
            {
                Eq(item.Sha256, MarketTrust.PackageSha256(raw), $"starter/{id} SHA-256 一致");
                Eq(item.UsageMode, usage, $"starter registry {id} usage_mode 一致");
                Check(MarketGate.ManifestMismatch(item, m).Count == 0, $"starter/{id} 清单和索引一致");
            }
        }

        // 2. 若独立插件仓在同级或由 QISLAND_PLUGINS_REPO 指定，验证可直接试装样例 ZIP 包干净且保留溯源
        var pluginsRepoDir = Environment.GetEnvironmentVariable("QISLAND_PLUGINS_REPO");
        if (string.IsNullOrWhiteSpace(pluginsRepoDir))
        {
            var sib = Path.GetFullPath(Path.Combine(rootDir, "..", "qisland-plugins"));
            if (Directory.Exists(sib)) pluginsRepoDir = sib;
        }
        if (!string.IsNullOrWhiteSpace(pluginsRepoDir))
        {
            foreach (var sample in new[] { "my-days-countdown-diy-v1.0.0.zip", "software-release-watch-diy-v1.0.0.zip" })
            {
                var zp = Path.Combine(pluginsRepoDir, "samples", sample);
                Check(File.Exists(zp), $"独立插件仓存在可直接试装样例包 {sample}");
                if (File.Exists(zp))
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(zp);
                    Check(zip.Entries.Any(e => e.FullName == "plugin.json"), $"{sample} 含 plugin.json");
                    Check(zip.Entries.All(e => !e.FullName.Contains(".market.json") && !e.FullName.Contains("plugins-state.json")), $"{sample} 不含本机安装/配置状态");
                    var mfEntry = zip.Entries.First(e => e.FullName == "plugin.json");
                    using var sr = new StreamReader(mfEntry.Open(), Encoding.UTF8);
                    var sm = PluginManifest.Parse(sr.ReadToEnd());
                    Check(sm.IsValid && sm.DerivedFrom != null, $"{sample} 保留 derived_from 模板溯源");
                }
            }
        }
    }

    // 3. CloneAsNew / ApplyEdits / 导出脱敏与阻止私密信息 / MarketLinks
    var baseTmplJson = File.ReadAllText(Path.Combine(rootDir ?? FindSelfTestRoot()!, "plugins", "starter", "my-days-countdown", "plugin.json"));
    var reserved = new[] { "my-days-countdown", "countdown-milestone" };
    var clonedJson = PluginAuthoring.CloneAsNew(baseTmplJson, existingIds: ["my-days-countdown-diy"], reservedIds: reserved);
    var cloned = PluginManifest.Parse(clonedJson);
    Check(cloned.IsValid, "CloneAsNew 生成有效清单");
    Eq(cloned.Id, "my-days-countdown-diy-2", "CloneAsNew 避开已有与官方保留 ID");
    Eq(cloned.Origin, "community", "CloneAsNew 将 origin 设为 community");
    Check(cloned.DerivedFrom?.Id == "my-days-countdown", "CloneAsNew 保留 derived_from 来源");
    Check(!cloned.IsTemplate, "CloneAsNew 去掉原模板 is_template 标记");

    var editedJson = PluginAuthoring.ApplyEdits(clonedJson, new DraftMetadataEdits(
        "anniv-diy", "我们的周年", "1.2.0", "alice", "纪念日倒计时示例", "🎂", "#FF375F", "productivity",
        new Dictionary<string, string> { ["title"] = "一周年纪念", ["target"] = "2027-08-01" }));
    var edited = PluginManifest.Parse(editedJson);
    Eq(edited.Name, "我们的周年", "ApplyEdits 更新名称");
    Eq(edited.EffectiveConfig(null)["title"], "一周年纪念", "ApplyEdits 更新默认参数 title");

    // 导出审查排除 .market.json / plugins-state.json 并拦截私密路径/凭据
    var isoTmp = Path.Combine(Path.GetTempPath(), "qisland-selftest-export-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        Directory.CreateDirectory(isoTmp);
        File.WriteAllText(Path.Combine(isoTmp, "plugin.json"), editedJson, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(isoTmp, ".market.json"), """{"source_name":"leak","verified":true}""", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(isoTmp, "plugins-state.json"), """{"secret":"local-user"}""", new UTF8Encoding(false));
        var insp = PluginAuthoring.InspectDirectory(isoTmp, reserved);
        Check(insp.Ok, "干净目录 InspectDirectory 通过");
        Check(insp.ExcludedItems.Any(x => x.Name.Contains(".market.json")) && insp.ExcludedItems.Any(x => x.Name.Contains("plugins-state.json")),
            "InspectDirectory 自动排除 .market.json 和 plugins-state.json");
        var outZip = Path.Combine(isoTmp, "out.zip");
        var exp = PluginAuthoring.ExportZip(isoTmp, outZip, reserved);
        Check(exp.Ok && exp.Sha256.Length == 64 && File.Exists(outZip), "ExportZip 成功导出并生成 SHA-256");
        using (var zf = System.IO.Compression.ZipFile.OpenRead(outZip))
        {
            Check(zf.Entries.Count == 1 && zf.Entries[0].FullName == "anniv-diy/plugin.json", "ExportZip 包内只保留干净文件");
        }

        // 含私密令牌或个人路径时必须拦截
        var secretJson = editedJson.Replace("一周年纪念", "Bearer secret_token_123456789");
        File.WriteAllText(Path.Combine(isoTmp, "plugin.json"), secretJson, new UTF8Encoding(false));
        var badInsp = PluginAuthoring.InspectDirectory(isoTmp, reserved);
        Check(!badInsp.Ok && badInsp.Errors.Any(e => e.Contains("凭据") || e.Contains("敏感")), "InspectDirectory 拦截敏感凭据文本");
    }
    finally { try { Directory.Delete(isoTmp, true); } catch { } }

    // 4. 投稿与反馈 URL 分流校验
    var subUrl = MarketLinks.BuildSubmissionIssueUrl(MarketLinks.DefaultRepo, edited, new string('a', 64));
    Check(subUrl.Contains("template=plugin-submission.yml") && subUrl.Contains("plugin_id=anniv-diy") && subUrl.Contains("derived_from=my-days-countdown") && subUrl.Contains("usage_mode="), "投稿 Issue URL 带 ID、模板溯源与运行方式");
    var fbPlugin = MarketLinks.BuildFeedbackUrl(MarketLinks.DefaultRepo, FeedbackTopic.Plugin, "anniv-diy", "我们的周年", "1.2.0", "5.1.0", "社区制作 · 已审核", "alice");
    Check(fbPlugin.Contains("template=plugin-feedback.yml") && fbPlugin.Contains("anniv-diy") && fbPlugin.Contains("alice") && fbPlugin.Contains("topic="), "功能反馈 URL 带插件 ID、版本、分类与维护者");
    var fbSec = MarketLinks.BuildFeedbackUrl(MarketLinks.DefaultRepo, FeedbackTopic.Security, "anniv-diy", "我们的周年", "1.2.0", "5.1.0", "社区制作 · 已审核", "alice");
    Check(fbSec.EndsWith("/security/advisories/new", StringComparison.Ordinal), "安全问题走私密 Advisory 通道");

    // 5. 「官方制作」防伪与正式版/预览新版共存合并校验
    var spoofReg = MarketRegistry.Parse("""
    {
      "schema_version": 1,
      "updated_at": "2026-12-02T00:00:00Z",
      "items": [
        {
          "id": "spoof-by-author",
          "name": "伪装卡片",
          "version": "1.0.0",
          "tier": "declarative",
          "category": "info",
          "author": "Qisland 官方",
          "official": true,
          "description": "尝试通过 author 与 official:true 伪装官方制作",
          "download_url": "https://example.com/spoof/plugin.json",
          "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "permissions": { "domains": ["api.example.com"] }
        }
      ]
    }
    """);
    Eq(spoofReg.Items.Count, 1, "解析自声明测试条目");
    Check(!spoofReg.Items[0].IsOfficialOrigin, "不得凭 author=\"Qisland 官方\" 或 official:true 赋予官方制作身份");

    var officialSrc = MarketSources.Official;
    var previewSrc = MarketSources.OfficialPreview;
    var stableItem = new MarketItem("coexist-card", "共存卡片", "1.0.0", PluginTier.Declarative, "productivity", "alice", "正式版", "◆", "https://example.com/1.0.0.zip", new string('1', 64), MarketPermissions.None, "5.0.0", "", "community", "standalone", "", "alice", false, false, "");
    var previewNew = stableItem with { Version = "1.1.0", DownloadUrl = "https://example.com/1.1.0.zip", Sha256 = new string('2', 64), IsPreview = true };
    var previewOld = stableItem with { IsPreview = true };
    var unverifiedHijack = stableItem with { Version = "9.9.9", Origin = "official" };
    var mergedCoexist = MarketCatalog.Merge([
        new MarketListing(stableItem, officialSrc, Verified: true, Builtin: false),
        new MarketListing(previewNew, previewSrc, Verified: true, Builtin: false),
        new MarketListing(previewOld, previewSrc, Verified: true, Builtin: false),
        new MarketListing(unverifiedHijack, new MarketSource("第三方", "https://evil.example/reg.json", false), Verified: false, Builtin: false),
    ]);
    Eq(mergedCoexist.Count, 2, "已上架 v1.0.0 与已验签预览新版 v1.1.0 共存（重复旧版与第三方冒充被过滤）");
    Check(mergedCoexist.Any(x => x.Item.Version == "1.0.0" && !x.Item.IsPreview) && mergedCoexist.Any(x => x.Item.Version == "1.1.0" && x.Item.IsPreview), "正式版与预览新版均可被明确选择");
}

// ───────────── 崩溃诊断 / 自启去重（Qisland.Core/CrashDiagnostics.cs） ─────────────
{
    // 转储保留策略：留最新几份、总量封顶、0 字节清掉、别的文件不碰
    var dir = Path.Combine(Path.GetTempPath(), "qisland-selftest-dumps-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        var t0 = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 5; i++)
        {
            var f = Path.Combine(dir, $"qisland-crash-{i}.dmp");
            File.WriteAllBytes(f, new byte[1000 * (i + 1)]);
            File.SetLastWriteTimeUtc(f, t0.AddMinutes(i));
        }
        File.WriteAllBytes(Path.Combine(dir, "qisland-crash-empty.dmp"), []);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "qisland-crash-empty.dmp"), t0.AddMinutes(10));
        File.WriteAllBytes(Path.Combine(dir, "qisland-ui-0.dmp"), new byte[500]);
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "keep");
        var n = DumpRetention.Prune(dir, "qisland-crash-*.dmp", 3, long.MaxValue);
        Eq(n, 3, "转储保留：删掉 0 字节的 + 超出 3 份的最旧 2 份");
        Check(File.Exists(Path.Combine(dir, "qisland-crash-4.dmp")) && File.Exists(Path.Combine(dir, "qisland-crash-3.dmp")) && File.Exists(Path.Combine(dir, "qisland-crash-2.dmp")), "转储保留：留下最新 3 份");
        Check(!File.Exists(Path.Combine(dir, "qisland-crash-0.dmp")) && !File.Exists(Path.Combine(dir, "qisland-crash-1.dmp")) && !File.Exists(Path.Combine(dir, "qisland-crash-empty.dmp")), "转储保留：最旧的和空文件被删");
        Check(File.Exists(Path.Combine(dir, "qisland-ui-0.dmp")) && File.Exists(Path.Combine(dir, "notes.txt")), "转储保留：别的前缀 / 别的文件不碰");
        // 总量封顶：5000 + 4000 > 6000，只留最新的 5000（最新一份总是保留）
        Eq(DumpRetention.Prune(dir, "qisland-crash-*.dmp", 3, 6000), 2, "转储保留：总量封顶删旧的");
        Check(Directory.GetFiles(dir, "qisland-crash-*.dmp").Length == 1 && File.Exists(Path.Combine(dir, "qisland-crash-4.dmp")), "转储保留：封顶后只剩最新一份");
        Eq(DumpRetention.Prune(dir, "qisland-crash-*.dmp", 3, 1), 0, "转储保留：最新一份即使超过封顶也保留");
        Eq(DumpRetention.Prune(Path.Combine(dir, "nope"), "*.dmp", 3, 1), 0, "转储保留：目录不存在返回 0");
    }
    finally { try { Directory.Delete(dir, true); } catch { } }
    Eq(DumpRetention.SafeReason("unhandled"), "unhandled", "转储原因：普通字母原样");
    Eq(DumpRetention.SafeReason(@"..\..\evil path"), "evilpath", "转储原因：路径分隔符和空格被去掉");
    Eq(DumpRetention.SafeReason(""), "unknown", "转储原因：空给 unknown");

    // 运行标记
    var started = new DateTime(2026, 12, 2, 9, 11, 17, DateTimeKind.Local);
    var mk = RunMarker.Format(36304, started, "5.1.0");
    var pm = RunMarker.Parse(mk);
    Check(pm is { Pid: 36304, Version: "5.1.0" } && pm.Value.Started == started, "运行标记：写出再读回");
    Check(RunMarker.Parse(null) is null && RunMarker.Parse("") is null && RunMarker.Parse("garbage\nx=1") is null, "运行标记：空 / 损坏读不出");
    Check(RunMarker.Leftover(null, (_, _) => false, null) is null, "运行标记：没有标记不报");
    Check(RunMarker.Leftover("garbage", (_, _) => false, null) is null, "运行标记：损坏不报");
    Check(RunMarker.Leftover(mk, (_, _) => true, null) is null, "运行标记：进程还活着不报（重启竞争）");
    var left = RunMarker.Leftover(mk, (pid, st) => pid == 1, new DateTime(2026, 12, 2, 23, 30, 0));
    Check(left != null && left.Contains("pid 36304") && left.Contains("v5.1.0") && left.Contains("2026-12-02 23:30:00") && left.Contains("没有走完正常退出流程"), "运行标记：进程没了就说清上次异常退出");

    // Run 项 / 计划任务命令解析
    Eq(AutostartPolicy.ExePathOf("\"D:\\a b\\Qisland.exe\" --autostart"), "D:\\a b\\Qisland.exe", "Run 值：带引号的路径（含空格）");
    Eq(AutostartPolicy.ExePathOf("C:\\x\\Qisland.exe --autostart"), "C:\\x\\Qisland.exe", "Run 值：不带引号");
    Eq(AutostartPolicy.ExePathOf("C:\\my.exe.dir\\Qisland.exe --autostart"), "C:\\my.exe.dir\\Qisland.exe", "Run 值：上层目录名带 .exe 仍能取到真实 exe");
    Check(AutostartPolicy.ExePathOf("C:\\x\\Qisland.exe2 --autostart") is null, "Run 值：.exe 后紧跟非空白字符不误认");
    Check(AutostartPolicy.ExePathOf("") is null && AutostartPolicy.ExePathOf(null) is null && AutostartPolicy.ExePathOf("\"unterminated") is null && AutostartPolicy.ExePathOf("notanexe") is null, "Run 值：空 / 残缺返回 null");
    var xml = "<Task><Actions><Exec><Command>D:\\p &amp; q\\Qisland.exe</Command><Arguments>--autostart</Arguments></Exec></Actions></Task>";
    Eq(AutostartPolicy.TaskCommand(xml), "D:\\p & q\\Qisland.exe", "任务 XML：Command 解 XML 转义");
    Check(AutostartPolicy.TaskCommand("<Task/>") is null && AutostartPolicy.TaskCommand(null) is null, "任务 XML：没有 Command 返回 null");
    Check(AutostartPolicy.TaskCommand("<Task><Actions><Exec><Command>C:\\a\\Qisland.exe</Command></Exec><Exec><Command>C:\\b\\evil.exe</Command></Exec></Actions></Task>") is null, "任务 XML：多动作拒绝归属");
    Check(AutostartPolicy.TaskCommand("<Task><Actions><ComHandler><ClassId>{00000000-0000-0000-0000-000000000000}</ClassId></ComHandler></Actions></Task>") is null, "任务 XML：非 Exec 动作拒绝归属");
    Check(AutostartPolicy.TaskCommand("<Command>%SystemRoot%\\x.exe</Command>")!.EndsWith("\\x.exe") && !AutostartPolicy.TaskCommand("<Command>%SystemRoot%\\x.exe</Command>")!.Contains('%'), "任务 XML：展开环境变量");
    Check(AutostartPolicy.SamePath("D:\\A\\Qisland.exe", "d:\\a\\qisland.EXE") && !AutostartPolicy.SamePath("D:\\A\\Qisland.exe", "D:\\B\\Qisland.exe") && !AutostartPolicy.SamePath(null, "x"), "路径比较：忽略大小写、不同目录不等");

    const string cur = @"C:\Apps\Qisland\app\Qisland.exe";
    const string stale = @"C:\Dev\Qisland\bin\Verify\Qisland.exe";
    const string otherLive = @"C:\Apps\Qisland 2\Qisland.exe";
    string TaskXml(string exe) => $"<Task><Actions><Exec><Command>{exe}</Command></Exec></Actions></Task>";
    Eq(AutostartPolicy.ClassifyTask(TaskXml(cur), cur, _ => true), TaskTarget.Current, "任务：指向当前 exe");
    Eq(AutostartPolicy.ClassifyTask(TaskXml(stale), cur, p => p == stale), TaskTarget.OtherExisting, "任务：指向另一个还在的安装");
    Eq(AutostartPolicy.ClassifyTask(TaskXml(stale), cur, _ => false), TaskTarget.OtherMissing, "任务：指向已不存在的路径");
    Eq(AutostartPolicy.ClassifyTask("<Task/>", cur, _ => true), TaskTarget.Unknown, "任务：无法确认归属返回 Unknown");
    Eq(AutostartPolicy.ClassifyTask(null, cur, _ => true), TaskTarget.None, "任务：不存在");

    // Run 项决策矩阵（区分「旧构建已不存在」与「另一份仍在磁盘上的安装 B」）
    var staleRun = $"\"{stale}\" --autostart"; var curRun = $"\"{cur}\" --autostart"; var otherLiveRun = $"\"{otherLive}\" --autostart";
    Func<string, bool> onlyLive = p => AutostartPolicy.SamePath(p, cur) || AutostartPolicy.SamePath(p, otherLive);
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.Current, staleRun, cur, onlyLive), RunAction.Delete, "决策：任务正常 + Run 指向旧构建 → 清掉");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.Current, curRun, cur, onlyLive), RunAction.Delete, "决策：任务正常 + Run 指向当前（重复）→ 清掉");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.Current, null, cur, onlyLive), RunAction.Leave, "决策：任务正常 + 没有 Run → 不动");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.OtherExisting, curRun, cur, onlyLive), RunAction.Leave, "决策：任务属于另一个有效安装 B + 本安装已有 Run → 保留本安装的 Run");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.OtherExisting, null, cur, onlyLive), RunAction.Leave, "决策：任务属于另一个安装 + 没有 Run → 不抢（测试构建不改自启）");
    Check(SetupInfo.IsSetupAsset("Qisland-5.2.1-Setup.exe") && !SetupInfo.IsSetupAsset("Qisland-5.2.1-full-x64.zip"), "Setup 资产名识别");
    Check(SetupInfo.IsUninstallerFileName("unins000.exe") && SetupInfo.IsUninstallerFileName("unins001.exe")
        && !SetupInfo.IsUninstallerFileName("unins000.dat") && !SetupInfo.IsUninstallerFileName("other.exe"),
        "Setup 卸载器文件名校验（支持 unins000/unins001 等编号）");

    // 跨版本自启状态 autostart.state 与旧版 autostart.off 迁移
    Eq(AutostartOffPolicy.StateFileName, "autostart.state", "逐安装自启状态使用独立文件名 autostart.state");
    var (d1, p1, s1) = AutostartOffPolicy.EvaluateForCurrent(null, legacyOffExists: true, "", cur, hasActiveCurrentAutostart: true);
    Check(!d1 && p1 && s1 != null && AutostartOffPolicy.StateFor(s1, cur) == PerInstallAutostartFlag.Enabled,
        "旧版空 autostart.off：已有 Run/Task 的安装记为 Enabled 且不禁用");
    var (d2, p2, s2) = AutostartOffPolicy.EvaluateForCurrent(null, legacyOffExists: true, "", cur, hasActiveCurrentAutostart: false);
    Check(d2 && p2 && s2 != null && AutostartOffPolicy.StateFor(s2, cur) == PerInstallAutostartFlag.Disabled,
        "旧版空 autostart.off：无活动自启的单安装迁移为 Disabled 并记录路径");
    var reOn = AutostartOffPolicy.SetEntry(s2, cur, enabled: true);
    var (d3, p3, _) = AutostartOffPolicy.EvaluateForCurrent(reOn, legacyOffExists: true, "", cur, hasActiveCurrentAutostart: false);
    Check(!d3 && !p3, "即使保留着旧版 autostart.off，显式开启过当前安装后不再受旧标记禁用");
    var multiState = AutostartOffPolicy.SetEntry(reOn, otherLive, enabled: false);
    Check(AutostartOffPolicy.StateFor(multiState, cur) == PerInstallAutostartFlag.Enabled
        && AutostartOffPolicy.StateFor(multiState, otherLive) == PerInstallAutostartFlag.Disabled,
        "autostart.state 同时独立记录 A=on 与 B=off，互不覆盖");
    var (afterRem, delAll) = AutostartOffPolicy.RemoveEntry(AutostartOffPolicy.SetEntry(null, cur, false), cur);
    Check(delAll && afterRem == null, "最后一条逐安装记录移除后删除 autostart.state");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.None, staleRun, cur, onlyLive), RunAction.SetCurrent, "决策：没有任务 + Run 指向已不存在的旧构建 → 改成当前");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.None, null, cur, onlyLive), RunAction.SetCurrent, "决策：没有任务也没有 Run → 补上当前");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.None, curRun, cur, onlyLive), RunAction.Leave, "决策：没有任务 + Run 已是当前 → 不动");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.OtherMissing, staleRun, cur, onlyLive), RunAction.SetCurrent, "决策：任务指向的路径没了 + Run 过期 → 改成当前");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.OtherMissing, null, cur, onlyLive), RunAction.SetCurrent, "决策：任务指向的路径没了 → 补 Run");
    Eq(AutostartPolicy.DecideRun(true, TaskTarget.None, staleRun, cur, onlyLive), RunAction.Delete, "决策：自启关着 + 已失效 Run 残留 → 清掉");
    Eq(AutostartPolicy.DecideRun(true, TaskTarget.None, curRun, cur, onlyLive), RunAction.Delete, "决策：自启关着 + 本安装 Run 残留 → 清掉");
    Eq(AutostartPolicy.DecideRun(true, TaskTarget.None, null, cur, onlyLive), RunAction.Leave, "决策：自启关着 + 没有 Run → 不补");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.None, otherLiveRun, cur, onlyLive), RunAction.Leave, "决策：Run 指向另一份仍在磁盘上的安装 B → 绝不接管");
    Eq(AutostartPolicy.DecideRun(true, TaskTarget.None, otherLiveRun, cur, onlyLive), RunAction.Leave, "决策：自启关着但 Run 属于另一份有效安装 B → 绝不删除");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.Current, otherLiveRun, cur, onlyLive), RunAction.Leave, "决策：即使本安装有任务，Run 属于另一份有效安装 B → 绝不删除");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.Unknown, null, cur, onlyLive), RunAction.Leave, "决策：任务归属未知 → 保留现状");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.None, "\"C:\\Other\\NotMine.exe\" --x", cur, onlyLive), RunAction.Leave, "决策：名字叫 Qisland 但程序不是 Qisland.exe → 不碰");
    Eq(AutostartPolicy.DecideRun(true, TaskTarget.Current, "garbage", cur, onlyLive), RunAction.Leave, "决策：值解析不出程序 → 不碰");
    Eq(AutostartPolicy.DecideRun(false, TaskTarget.None, "\"c:\\APPS\\QISLAND\\APP\\QISLAND.EXE\"", cur, onlyLive), RunAction.Leave, "决策：大小写不同的同一路径视为当前");
}
// ───────────── 设置窗 200% DPI：布局取整 + 卡片阴影不再包住内容 ─────────────
{
    static string? FindRepoRoot()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Qisland.sln")) ? Directory.GetCurrentDirectory() : null;
    }

    var rootDir = FindRepoRoot();
    Check(rootDir != null, "DPI 自检找到仓库根");
    if (rootDir != null)
    {
        var dialogKit = File.ReadAllText(Path.Combine(rootDir, "src", "Qisland.App", "DialogKit.cs"));
        // SelfTest 不引 WPF，这里断言 DialogKit.Shell 的源码契约：窗口根取整、卡片不挂 Effect、阴影是独立兄弟层。
        Check(dialogKit.Contains("w.UseLayoutRounding = true;", StringComparison.Ordinal), "DialogKit.Shell 窗口根 UseLayoutRounding=true");
        Check(dialogKit.Contains("w.SnapsToDevicePixels = true;", StringComparison.Ordinal), "DialogKit.Shell 窗口根 SnapsToDevicePixels=true");
        // 注释里会提到 Effect 的名字：去掉整行 // / /// 注释和行尾 //，只对代码本身断言
        var dialogKitCode = string.Join("\n", dialogKit.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) return "";
            var at = line.IndexOf("//", StringComparison.Ordinal);
            return at >= 0 ? line[..at] : line;
        }));
        Check(!dialogKitCode.Contains("DropShadowEffect", StringComparison.Ordinal) &&
              !dialogKitCode.Contains("BlurEffect", StringComparison.Ordinal) &&
              !dialogKitCode.Contains("Effect =", StringComparison.Ordinal),
            "DialogKit 的代码里不再挂 DropShadowEffect / BlurEffect / 其他 Effect");
        var shadowAt = dialogKit.IndexOf("stage.Children.Add(shadow);", StringComparison.Ordinal);
        var cardAt = dialogKit.IndexOf("stage.Children.Add(card);", StringComparison.Ordinal);
        var shadowBuildAt = dialogKit.IndexOf("shadow = BuildShadow(Dark);", StringComparison.Ordinal);
        Check(shadowBuildAt >= 0 && shadowAt >= 0 && cardAt > shadowAt,
            "卡片阴影是独立兄弟层，不包住设置内容");
        // 源码契约：BuildShadow 在 Shell 里出现两次（首次建窗 + ApplyChrome 主题切换重建），
        // 重建之后再执行 stage.Children.Insert(...)，即阴影层被按主题浓度原位替换而不是新加一层。
        var shadowRebuildAt = shadowBuildAt < 0 ? -1 : dialogKit.IndexOf("shadow = BuildShadow(Dark);", shadowBuildAt + 1, StringComparison.Ordinal);
        var shadowInsertAt = dialogKit.IndexOf("stage.Children.Insert(", StringComparison.Ordinal);
        Check(shadowRebuildAt > shadowBuildAt && shadowInsertAt > shadowRebuildAt,
            "ApplyChrome 在主题切换时按主题浓度重建阴影并原位替换");
        // 开场动画已移到 Design/Motion.cs 的 Motion.Sheet：DialogKit 只负责调用，终值清理在 Sheet 里。
        var motionSrc = File.ReadAllText(Path.Combine(rootDir, "src", "Qisland.App", "Design", "Motion.cs"));
        var sheetAt = motionSrc.IndexOf("public static void Sheet(", StringComparison.Ordinal);
        var sheetEnd = sheetAt < 0 ? -1 : motionSrc.IndexOf("public static", sheetAt + 1, StringComparison.Ordinal);
        var sheetBody = sheetAt >= 0 && sheetEnd > sheetAt ? motionSrc[sheetAt..sheetEnd] : "";
        Check(dialogKitCode.Contains("Motion.Sheet(card, shadow)", StringComparison.Ordinal) &&
              sheetBody.Contains("el.Opacity = 1;", StringComparison.Ordinal) &&
              sheetBody.Contains("el.RenderTransform = null;", StringComparison.Ordinal),
            "开场动画结束后清掉临时变换并固定不透明");
    }
}
// ───────────── 设置窗信息架构 15 → 7 + 空卡片修复（源码契约） ─────────────
{
    static string? FindRepoRootSettings()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Qisland.sln")) ? Directory.GetCurrentDirectory() : null;
    }

    // 注释里会提到方法名：去掉整行 // / /// 注释和行尾 //，只对代码本身断言
    static string StripComments(string s) => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(line =>
    {
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) return "";
        var at = line.IndexOf("//", StringComparison.Ordinal);
        return at >= 0 ? line[..at] : line;
    }));

    var rootDir = FindRepoRootSettings();
    Check(rootDir != null, "设置信息架构自检找到仓库根");
    if (rootDir != null)
    {
        var appDir = Path.Combine(rootDir, "src", "Qisland.App");
        var appCode = string.Join("\n", Directory.GetFiles(appDir, "*.cs", SearchOption.TopDirectoryOnly)
            .Select(f => StripComments(File.ReadAllText(f))));
        Check(!appCode.Contains("OnDropDownOpening", StringComparison.Ordinal),
            "App 源码（去注释后）不再出现 OnDropDownOpening 反射");

        var settings = StripComments(File.ReadAllText(Path.Combine(appDir, "SettingsWindow.cs")));
        var catsAt = settings.IndexOf("_cats =", StringComparison.Ordinal);
        var catsEnd = catsAt >= 0 ? settings.IndexOf("];", catsAt, StringComparison.Ordinal) : -1;
        var catItems = catsAt >= 0 && catsEnd > catsAt
            ? Regex.Matches(settings[catsAt..catsEnd], "\\(\\s*\"[^\"]*\"\\s*,\\s*FluentIcon\\.\\w+\\s*,").Count
            : 0;
        Check(catItems is >= 6 and <= 8, $"设置导航项 6–8 个（实际 {catItems}）");

        var fluentIconsFile = Path.Combine(appDir, "Design", "FluentIcons.cs");
        Check(File.Exists(fluentIconsFile), "Design/FluentIcons.cs 存在");
        Check(File.Exists(fluentIconsFile) && File.ReadAllText(fluentIconsFile).Contains("MIT", StringComparison.Ordinal),
            "Design/FluentIcons.cs 文件头标注 MIT 许可证");
        var thirdParty = Path.Combine(rootDir, "THIRD_PARTY.md");
        Check(File.Exists(thirdParty) && File.ReadAllText(thirdParty).Contains("fluentui-system-icons", StringComparison.Ordinal),
            "THIRD_PARTY.md 登记 Fluent System Icons");

        var mirrorAt = settings.IndexOf("private void Mirror(", StringComparison.Ordinal);
        var mirrorEnd = mirrorAt >= 0 ? settings.IndexOf("private int MirrorItems(", mirrorAt, StringComparison.Ordinal) : -1;
        Check(mirrorAt >= 0 && mirrorEnd > mirrorAt && settings[mirrorAt..mirrorEnd].Contains("HasVisibleRows", StringComparison.Ordinal),
            "Mirror 渲染后调用 HasVisibleRows，空组不渲染标题和卡片");

        var mapAt = settings.IndexOf("OldCategoryMap =", StringComparison.Ordinal);
        var mapEnd = mapAt >= 0 ? settings.IndexOf("];", mapAt, StringComparison.Ordinal) : -1;
        var olds = mapAt >= 0 && mapEnd > mapAt
            ? Regex.Matches(settings[mapAt..mapEnd], "\\(\\s*(\\d+)\\s*,\\s*\\d+\\s*,\\s*\"")
                .Select(m => int.Parse(m.Groups[1].Value)).Distinct().OrderBy(x => x).ToList()
            : new List<int>();
        Check(olds.Count == 15 && olds[0] == 0 && olds[^1] == 14,
            "旧 index 映射表覆盖 0–14 共 15 项");

        // 形状垂直居中回归：固定高度后子元素默认 Stretch 会贴顶；
        // Apply / Rect 都走共用的 Shape 方法，兜底居中写在那里面 + 导航文字显式 Center。
        var capsule = StripComments(File.ReadAllText(Path.Combine(appDir, "Design", "Capsule.cs")));
        static string Slice(string src, string start, string end)
        {
            var from = src.IndexOf(start, StringComparison.Ordinal);
            if (from < 0) return "";
            var to = src.IndexOf(end, from + start.Length, StringComparison.Ordinal);
            return to < 0 ? src[from..] : src[from..to];
        }
        var applyBody = Slice(capsule, "public static Border Apply(", "public static Border Rect(");
        var rectBody = Slice(capsule, "public static Border Rect(", "private static Border Shape(");
        var shapeBody = Slice(capsule, "private static Border Shape(", "public static StackPanel IconLabel(");
        Check(applyBody.Contains("Shape(border", StringComparison.Ordinal) &&
              rectBody.Contains("Shape(border", StringComparison.Ordinal) &&
              shapeBody.Contains("VerticalAlignment.Stretch", StringComparison.Ordinal) &&
              shapeBody.Contains("child.VerticalAlignment = VerticalAlignment.Center", StringComparison.Ordinal),
            "Capsule.Apply / Rect 共用 Shape 方法，Stretch 子元素兜底设为 VerticalAlignment.Center");
        var navAt = settings.IndexOf("private void RenderNav(", StringComparison.Ordinal);
        var navEnd = navAt >= 0 ? settings.IndexOf("private void PaintNav(", navAt, StringComparison.Ordinal) : -1;
        Check(navAt >= 0 && navEnd > navAt &&
              settings[navAt..navEnd].Contains("t.VerticalAlignment = VerticalAlignment.Center", StringComparison.Ordinal),
            "设置导航项文字显式 VerticalAlignment.Center（固定在 32 高胶囊内居中）");

        var paintAt = settings.IndexOf("private void PaintNav(", StringComparison.Ordinal);
        var paintEnd = paintAt >= 0 ? settings.IndexOf("private void Render(", paintAt, StringComparison.Ordinal) : -1;
        var paintBody = paintAt >= 0 && paintEnd > paintAt ? settings[paintAt..paintEnd] : "";
        Check(paintBody.Length > 0 && paintBody.Contains("DialogKit.SubtleSelected", StringComparison.Ordinal) &&
              !paintBody.Contains("sel ? DialogKit.Accent", StringComparison.Ordinal),
            "PaintNav 选中态用 SubtleSelected，不再整块强调色");

        // 质感重设计第 2 步（设置页表面）：跳转条退场、卡片统一 CardFill + CardStroke、行间自动分隔线。
        Check(!settings.Contains("DialogKit.JumpBar", StringComparison.Ordinal),
            "设置页不再调用 DialogKit.JumpBar（分组标题本身即导航）");
        var cardBody = Slice(settings, "private static Border Card(", "private static void SeparateRows(");
        Check(cardBody.Contains("CardFill", StringComparison.Ordinal) &&
              cardBody.Contains("DialogKit.CardStroke", StringComparison.Ordinal) &&
              cardBody.Contains("DesignMetrics.Radius.Card", StringComparison.Ordinal),
            "Card 用 CardFill + CardStroke + Radius.Card（不再按玻璃模式分两套）");
        var sepBody = Slice(settings, "private static void SeparateRows(", "private Forms.ToolStripItem? Find(");
        Check(sepBody.Contains("IsRow(prev)", StringComparison.Ordinal) &&
              sepBody.Contains("Separator()", StringComparison.Ordinal) &&
              settings.Contains("ReferenceEquals(f.Tag, DialogKit.RowTag)", StringComparison.Ordinal) &&
              settings.Contains("Background = DialogKit.Divider", StringComparison.Ordinal),
            "卡片内相邻行之间自动插 Divider（RowTag 识别行，首尾不留线）");

        // 质感重设计第 3 步（基础控件）：按钮 R2、单选组整行、开关 40×20、分段不再整块强调色。
        var dialogKit = StripComments(File.ReadAllText(Path.Combine(appDir, "DialogKit.cs")));
        var buttonBody = Slice(dialogKit, "public static Border Button(", "public static Border TextButton(");
        Check(buttonBody.Contains("Capsule.Rect(", StringComparison.Ordinal) &&
              !buttonBody.Contains("Capsule.Apply(", StringComparison.Ordinal),
            "DialogKit.Button 用 Capsule.Rect（R2=6 圆角矩形），不再是胶囊");
        Check(DesignMetrics.Switch.Width == 40 && DesignMetrics.Switch.Height == 20 &&
              dialogKit.Contains("typeof(SwitchFace)", StringComparison.Ordinal),
            "DialogKit.Switch 通过共用 SwitchFace 采用 40×20 令牌");
        var segmentedBody = Slice(dialogKit, "public static Border Segmented(", "public static Border Actions(");
        Check(segmentedBody.Contains("SegmentThumb", StringComparison.Ordinal) &&
              !segmentedBody.Contains("on ? Accent", StringComparison.Ordinal),
            "DialogKit.Segmented 选中块用 SegmentThumb，不再整块强调色");
        var allSettings = string.Join("\n", Directory.GetFiles(appDir, "SettingsWindow*.cs", SearchOption.TopDirectoryOnly)
            .Select(f => StripComments(File.ReadAllText(f))));
        Check(!allSettings.Contains("\"选这个\"", StringComparison.Ordinal) &&
              !allSettings.Contains("\"✓ 当前\"", StringComparison.Ordinal),
            "SettingsWindow*.cs 去注释后不再含『选这个』/『✓ 当前』");
        var radioMarkBody = Slice(settings, "private static FrameworkElement RadioMark(", "private static FrameworkElement Chevron(");
        Check(radioMarkBody.Contains("FluentIcon.Checkmark", StringComparison.Ordinal),
            "单选组右侧用 Fluent Checkmark 路径图标，集中在 RadioMark 方法里");

        // 质感重设计第 6 步：其余分页手调 + 相邻单行卡片合并。
        Check(!allSettings.Contains("0x0A, 0x84", StringComparison.Ordinal) &&
              !allSettings.Contains("#0A84FF", StringComparison.Ordinal),
            "SettingsWindow*.cs（去注释后）不再写死 #0A84FF / 0x0A,0x84,0xFF");
        var renderAt = settings.IndexOf("private void Render(", StringComparison.Ordinal);
        var renderEnd = renderAt >= 0 ? settings.IndexOf("private void Group(", renderAt) : -1;
        var renderBody = renderAt >= 0 && renderEnd > renderAt ? settings[renderAt..renderEnd] : "";
        Check(renderBody.Contains("MergeAdjacentCards(", StringComparison.Ordinal),
            "设置页 Render 里合并相邻的单行卡片（不再一行一卡）");
    }
}
// ───────────── 岛上天气 ─────────────
{
    Check(!WeatherPresentation.ShowsRain(0) && !WeatherPresentation.ShowsRain(29), "天气降水低于 30% 时隐藏");
    Check(WeatherPresentation.ShowsRain(30) && WeatherPresentation.ShowsRain(100), "天气降水从 30% 起显示");

    var today = new DateTime(2026, 12, 10);
    var tomorrow = today.AddDays(1);
    DayWx[] days = [new(tomorrow, 2, 21, 12, 30, 4, "07:24", "18:07", 20)];
    var sunrise = WeatherPresentation.NextSunEvent(today.AddHours(6), today, "07:22", "18:06", days);
    Eq(sunrise!.Value, (true, today.AddHours(7).AddMinutes(22), false), "清晨显示下一次日出");
    var sunset = WeatherPresentation.NextSunEvent(today.AddHours(7).AddMinutes(22), today, "07:22", "18:06", days);
    Eq(sunset!.Value, (false, today.AddHours(18).AddMinutes(6), false), "日出时刻切换到下一次日落");
    var next = WeatherPresentation.NextSunEvent(today.AddHours(19), today, "07:22", "18:06", days);
    Eq(next!.Value, (true, tomorrow.AddHours(7).AddMinutes(24), false), "夜间优先用次日预报的日出");
    var estimated = WeatherPresentation.NextSunEvent(today.AddHours(19), today, "07:22", "18:06", []);
    Eq(estimated!.Value, (true, tomorrow.AddHours(7).AddMinutes(22), true), "只有当天数据时标记次日为估算");
    Check(WeatherPresentation.NextSunEvent(today, today, "缺失", "24:00", []) == null, "日出日落时间无效时隐藏");
    Check(WeatherPresentation.NextSunEvent(tomorrow.AddDays(1), today, "07:22", "18:06", []) == null,
        "过期的一日数据不持续推算");
    Check(WeatherPresentation.NextSunEvent(today.AddHours(19), today, "07:22", "18:06",
        [days[0] with { Sunrise = "", Sunset = "" }]) == null, "次日预报没有日出日落时不拿当天时间补");

    Eq(WeatherPresentation.TemperatureRange(-10, 10, -5, 5), (0.25, 0.75), "负温与正温共用区间");
    Eq(WeatherPresentation.TemperatureRange(0, 20, -6, 30), (0.0, 1.0), "温度条端点钳制在轨道内");
    Eq(WeatherPresentation.TemperatureRange(0, 20, 30, 35), (1.0, 1.0), "温度条完全超出上界时落在右端");
    Eq(WeatherPresentation.TemperatureRange(0, 20, 8, 2), (0.4, 0.4), "颠倒区间不会画出负宽度");
    Eq(WeatherPresentation.TemperatureRange(16, 16, 16, 16), (0.5, 0.5), "同温时温度条落在中点");
}

// ───────────── 设计 tokens：胶囊 / 图标 / 阴影公式（src/Qisland.Core/Design/DesignMetrics.cs） ─────────────
{
    Eq(DesignMetrics.Radius.Window, 8.0, "R0 窗口圆角 8");
    Eq(DesignMetrics.Radius.Card, 10.0, "R1 卡片圆角 10");
    Eq(DesignMetrics.Radius.Control, 6.0, "R2 控件圆角 6");
    Eq(DesignMetrics.Radius.Inner(10, 4), 6.0, "R3 同心内圆角 = 10 − 4");
    Eq(DesignMetrics.Radius.Inner(6, 4), 4.0, "R3 同心内圆角不小于 4");

    Eq(DesignMetrics.CapsulePadding(36, false), 14.0, "胶囊文字侧内边距 H=36 → 14");
    Eq(DesignMetrics.CapsulePadding(36, true), 11.0, "胶囊图标侧内边距 H=36 → 11");
    Eq(DesignMetrics.CapsulePadding(24, false), 10.0, "胶囊文字侧内边距 H=24 → 10");
    Eq(DesignMetrics.CapsulePadding(28, false), 11.0, "胶囊文字侧内边距 H=28 → 11");
    Eq(DesignMetrics.CapsulePadding(32, false), 13.0, "胶囊文字侧内边距 H=32 → 13");

    Eq(DesignMetrics.IconTextGap(13, false), 5.0, "字形图标与 13 号文字间距 → 5");
    Eq(DesignMetrics.IconTextGap(11, false), 4.0, "字形图标与 11 号文字间距 → 4");
    Eq(DesignMetrics.IconTextGap(13, true), 8.0, "方块图标与 13 号文字间距 → 8");
    Eq(DesignMetrics.IconSize(13), 14.0, "13 号文字 → 14 号图标");
    Eq(DesignMetrics.IconSize(12.5), 13.5, "12.5 号文字 → 13.5 号图标");
    Eq(DesignMetrics.IconSize(11), 12.0, "11 号文字 → 12 号图标");

    Eq(DesignMetrics.Get(Elevation.E0), new ElevationSpec(0, 0, 0, 0, 0), "E0 平铺规格");
    Eq(DesignMetrics.Get(Elevation.E1), new ElevationSpec(2, 2, 1, 0.16, 0.30), "E1 规格与文档 3.2 一致");
    Eq(DesignMetrics.Get(Elevation.E2), new ElevationSpec(4, 5, 1.5, 0.14, 0.28), "E2 规格与文档 3.2 一致");
    Eq(DesignMetrics.Get(Elevation.E3), new ElevationSpec(6, 14, 4, 0.14, 0.28), "E3 规格与文档 3.2 一致");
    Eq(DesignMetrics.Get(Elevation.E4), new ElevationSpec(8, 16, 4, 0.18, 0.36), "E4 规格与文档 3.2 一致");

    foreach (var level in new[] { Elevation.E1, Elevation.E2, Elevation.E3, Elevation.E4 })
    {
        var spec = DesignMetrics.Get(level);
        var light = DesignMetrics.LayerAlpha(level, false);
        var dark = DesignMetrics.LayerAlpha(level, true);
        Check(Math.Abs(1 - Math.Pow(1 - light, spec.N) - spec.ALight) < 0.01,
            $"{level} 浅色 {spec.N} 层叠加浓度 ≈ {spec.ALight}");
        Check(Math.Abs(1 - Math.Pow(1 - dark, spec.N) - spec.ADark) < 0.01,
            $"{level} 深色 {spec.N} 层叠加浓度 ≈ {spec.ADark}");
    }

    Eq(DesignMetrics.EffectiveLayers(Elevation.E3, 1.0), 6, "E3 @100% → 6 层");
    Eq(DesignMetrics.EffectiveLayers(Elevation.E2, 1.0), 3, "E2 @100% → 3 层");
    Eq(DesignMetrics.EffectiveLayers(Elevation.E1, 1.0), 2, "E1 @100% → 2 层");
    Eq(DesignMetrics.EffectiveLayers(Elevation.E0, 1.0), 0, "E0 → 0 层");

    Eq(DesignMetrics.Concentric(36, 24), (6.0, 12.0), "紧凑态 36 高内嵌 24：inset 6、内圆角 12");

    var e3 = DesignMetrics.Get(Elevation.E3);
    var layers = new List<(double spread, double drop)>();
    for (var i = 0; i < e3.N; i++) layers.Add(DesignMetrics.ShadowLayer(i, e3));
    Check(layers.Zip(layers.Skip(1)).All(p => p.First.spread < p.Second.spread && p.First.drop < p.Second.drop),
        "阴影层 spread / drop 随层号单调递增");
    Eq(layers[^1], (e3.S, e3.D), "最后一层正好扩展到 S、下移 D");

    Check(Math.Abs(DesignMetrics.TextNudge(13, false, 1.079, 0.700, 1.330) - (-0.832)) < 1e-9,
        "拉丁 13 号上移 0.064f");
    Check(Math.Abs(DesignMetrics.TextNudge(13, true) - (-0.442)) < 1e-9,
        "中文 13 号上移 0.034f");
    Check(Math.Abs(DesignMetrics.TextNudge(13, false) - (-0.832)) < 1e-9,
        "无字体度量时用文档实测常量 0.064");

    Eq(DesignMetrics.Snap(1.2, 2.0), 1.0, "Snap 吸附到物理像素（1.2 → 1.0）");
    Eq(DesignMetrics.Snap(1.25, 2.0), 1.5, "Snap 半像素四舍五入（2.5 → 3）");

    Check(DesignMetrics.Motion.PressResponse == 0.18 && DesignMetrics.Motion.PressDampingRatio == 0.80 &&
          DesignMetrics.Motion.ToggleDampingRatio == 0.78 && DesignMetrics.Motion.PageMilliseconds == 200 &&
          DesignMetrics.Motion.SheetMilliseconds == 260 && DesignMetrics.Motion.IslandResponse == 0.32 &&
          DesignMetrics.Motion.IslandDampingRatio == 0.72,
        "动效 tokens 与文档第 6 节一致");
}
// ───────────── 岛 / 卡片渲染源码契约（2a-3） ─────────────
{
    Eq(IslandLayout.CapsuleRadius(260, 36), 18.0, "岛紧凑态保持完整半圆");
    Eq(IslandLayout.CapsuleRadius(40, 96), 20.0, "侧停靠取短边一半");
    Eq(IslandLayout.ExpandedRadius(420), 28.0, "较窄的岛壳圆角");
    Eq(IslandLayout.ExpandedRadius(452), 30.0, "展开岛壳默认圆角");
    Eq(IslandLayout.ExpandedRadius(452, 44), 32.0, "主题的大圆角受岛壳上限约束");
    Eq(IslandLayout.InnerRadius(30, IslandLayout.ExpandedInset), 18.0, "一级卡片同心圆角");
    Eq(IslandLayout.InnerRadius(8, 12), 0.0, "内圆角最小为零");
    Eq(IslandLayout.WidgetViewportHeight(new double[] { 280, 168, 100 }, 480), 448.0, "视口在完整的并排组件行下方收边");
    Eq(IslandLayout.WidgetViewportHeight(new double[] { 100, 420 }, 480), 480.0, "预留足够视口让后面的高卡滚入");
    Eq(IslandLayout.WidgetViewportHeight(new double[] { 140, 168 }, 480), 308.0, "组件全放得下时视口不过度留白");

    var contact = IslandShadow.Contact(0);
    Eq((contact.S, contact.D, contact.ALight), (3.5, 2.0, 0.24), "收起只画紧贴岛底的接触影");
    Eq(IslandShadow.Ambient(0).ALight, 0.0, "收起没有环境影");
    Eq(IslandShadow.Contact(1).D, 3.5, "展开时接触影平滑下移");
    Eq(IslandShadow.Ambient(0.5).ALight, 0.10, "环境影随弹簧连续淡入");
    var ambient = IslandShadow.Ambient(1);
    Eq((ambient.S, ambient.D, ambient.ALight), (16.0, 12.0, 0.20), "展开环境影的扩展、偏移和浓度");
    Eq(IslandShadow.BottomExtent, ambient.S + ambient.D, "窗口底部预留完整环境影");
    foreach (var band in new[] { contact, ambient })
    {
        var transmission = 1.0;
        for (var i = 0; i < band.N; i++) transmission *= 1 - IslandShadow.ContourOpacity(i, band);
        Check(Math.Abs(1 - transmission - band.ALight) < 1e-9, "阴影轮廓的叠加浓度等于设计浓度");
        Check(IslandShadow.ContourOpacity(band.N - 1, band) < IslandShadow.ContourOpacity(0, band), "阴影外轮廓比内轮廓淡");
    }

    var now = new DateTime(2026, 12, 10, 12, 0, 0);
    Check(IslandNoticeText.RelativeTime(now.AddSeconds(-59), now) == null, "未满一分钟不显示相对时间");
    Check(IslandNoticeText.RelativeTime(now.AddSeconds(1), now) == null, "未来时间不显示相对时间");
    Eq(IslandNoticeText.RelativeTime(now.AddMinutes(-1), now), "1 分钟前", "满一分钟才显示相对时间");
    Eq(IslandNoticeText.RelativeTime(now.AddMinutes(-3), now), "3 分钟前", "分钟格式");
    Eq(IslandNoticeText.RelativeTime(now.AddHours(-2), now), "2 小时前", "小时格式");
    Eq(IslandNoticeText.RelativeTime(now.AddDays(-2), now), "2 天前", "日期格式");
    Eq(IslandNoticeText.SourceLabel("info-station", "信息站", "报名将截止"), "信息站", "用 Theme 提供的来源名");
    Check(IslandNoticeText.SourceLabel("wechat", "微信", "微信有新消息") == null, "省略标题中已出现的中文来源");
    Check(IslandNoticeText.SourceLabel("deepseek-harness", "DeepSeek", "DeepSeek 完成") == null, "省略标题中已出现的品牌名");
    Check(IslandNoticeText.SourceLabel("external", "通知", "报名将截止") == null, "无来源显示名时省略占位");
    Check(IslandNoticeText.SourceLabel("info-station", "info-station", "报名将截止") == null, "不显示原始英文来源键");
    Eq(IslandNoticeText.Subtitle("info-station", "信息站", "信息站简报", "info-station · 周五截止", 0), "周五截止", "移除重复来源并保留截止详情");
    Check(IslandNoticeText.MessageCount(1) == null, "单条消息不显示计数");
    Eq(IslandNoticeText.MessageCount(2), "2 条新消息", "多条消息显示自然文案");
    Eq(IslandNoticeText.MessengerDetails("[2 条] 示意内容"), (2, "示意内容"), "兼容已有消息计数格式");
    Eq(IslandNoticeText.MessengerDetails("[备注] 示意内容"), (0, "[备注] 示意内容"), "保留正文里的普通括号");
    Eq(IslandNoticeText.Subtitle("qq", "QQ", "会话", "示意内容", 2), "QQ · 2 条新消息 · 示意内容", "QQ 计数位于副标题");
}

{
    static string? FindRepoRootRender()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Qisland.sln")) ? Directory.GetCurrentDirectory() : null;
    }

    static string StripCommentsRender(string s) => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(line =>
    {
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) return "";
        var at = line.IndexOf("//", StringComparison.Ordinal);
        return at >= 0 ? line[..at] : line;
    }));

    var rootDir = FindRepoRootRender();
    Check(rootDir != null, "岛 / 卡片源码契约自检找到仓库根");
    if (rootDir != null)
    {
        var appDir = Path.Combine(rootDir, "src", "Qisland.App");
        var sourceFiles = Directory.GetFiles(appDir, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p is "bin" or "obj"))
            .ToList();
        var appCode = string.Join("\n", sourceFiles.Select(f => StripCommentsRender(File.ReadAllText(f))));
        Check(!appCode.Contains("DropShadowEffect", StringComparison.Ordinal),
            "App 源码（去注释后，含 .xaml）不再出现 DropShadowEffect");

        string ReadSource(string rel) => StripCommentsRender(File.ReadAllText(Path.Combine(appDir, rel)));
        bool UsesTokens(string src) =>
            src.Contains("DesignMetrics", StringComparison.Ordinal) ||
            src.Contains("Capsule.", StringComparison.Ordinal) ||
            src.Contains("Align.", StringComparison.Ordinal) ||
            src.Contains("Elevation.", StringComparison.Ordinal);

        Check(UsesTokens(ReadSource("DialogKit.cs")), "DialogKit 引用 DesignMetrics / Capsule / Align / Elevation");
        Check(UsesTokens(ReadSource("SettingsWindow.cs")), "SettingsWindow 引用 DesignMetrics / Capsule / Align / Elevation");
        Check(UsesTokens(ReadSource("IslandWindow.cs")), "IslandWindow 引用 DesignMetrics / Capsule / Align / Elevation");
        Check(UsesTokens(ReadSource("CardRenderer.cs")), "CardRenderer 引用 DesignMetrics / Capsule / Align / Elevation");
        Check(UsesTokens(ReadSource("TrayControls.xaml.cs")), "TrayControls.xaml.cs 引用 DesignMetrics / Capsule / Align / Elevation");

        Check(!ReadSource("IslandWindow.cs").Contains("new Thickness(10, 0, 10, 1)", StringComparison.Ordinal),
            "IslandWindow 不再含紧凑态 Margin(10,0,10,1) 补丁");
        Check(!ReadSource("SettingsWindow.Plugins.cs").Contains("new Thickness(0, 1, 5, 0)", StringComparison.Ordinal),
            "SettingsWindow.Plugins 不再含图标 Margin(0,1,5,0) 补丁");

        // 文案/按钮契约（3b）：设置页不再出现「执行」；镜像按钮必须由托盘登记动词，单选组必须显式登记。
        var settingsCode = string.Join("\n", Directory.GetFiles(appDir, "SettingsWindow*.cs", SearchOption.TopDirectoryOnly)
            .Select(f => StripCommentsRender(File.ReadAllText(f))));
        Check(!settingsCode.Contains("\"执行\"", StringComparison.Ordinal),
            "SettingsWindow*.cs（去注释后）不含按钮文案「执行」");
        var settingsWindowSrc = ReadSource("SettingsWindow.cs");
        var mirrorStart = settingsWindowSrc.IndexOf("private void MirrorOne", StringComparison.Ordinal);
        var mirrorEnd = mirrorStart >= 0 ? settingsWindowSrc.IndexOf("private static FrameworkElement Chevron", mirrorStart, StringComparison.Ordinal) : -1;
        var mirrorOneSrc = mirrorStart >= 0 && mirrorEnd > mirrorStart ? settingsWindowSrc[mirrorStart..mirrorEnd] : "";
        Check(mirrorOneSrc.Length > 0 && !mirrorOneSrc.Contains("\"执行\"", StringComparison.Ordinal) &&
              !mirrorOneSrc.Contains("已开 · 点击切换", StringComparison.Ordinal),
            "MirrorOne 不写默认按钮文案（「执行」/「已开 · 点击切换」）");
        var setVerbSites = appCode.Split("SetVerb(", StringSplitOptions.None).Length - 1;   // 含方法定义
        Check(setVerbSites - 1 >= 30, $"App 里显式登记按钮动词的调用点 ≥ 30（实际 {setVerbSites - 1}）");
        var setInfoSites = appCode.Split("SetInfo(", StringSplitOptions.None).Length - 1;   // 含方法定义
        Check(setInfoSites - 1 >= 4, $"App 里标记纯信息行的 SetInfo 调用点 ≥ 4（实际 {setInfoSites - 1}）");
        Check(appCode.Contains("SetRadioGroup(look)", StringComparison.Ordinal) &&
              appCode.Contains("SetRadioGroup(motion)", StringComparison.Ordinal) &&
              appCode.Contains("SetRadioGroup(m)", StringComparison.Ordinal),
            "外观 / 动效 / 天气城市显式登记为单选组");
    }
}
// ───────────── 液态玻璃源码契约（2b-1） ─────────────
{
    static string? FindRepoRootGlass()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Qisland.sln")) ? Directory.GetCurrentDirectory() : null;
    }

    static string StripCommentsGlass(string s) => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(line =>
    {
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) return "";
        var at = line.IndexOf("//", StringComparison.Ordinal);
        return at >= 0 ? line[..at] : line;
    }));

    var rootDir = FindRepoRootGlass();
    Check(rootDir != null, "液态玻璃源码契约自检找到仓库根");
    if (rootDir != null)
    {
        var appDir = Path.Combine(rootDir, "src", "Qisland.App");
        string ReadGlass(string rel) => StripCommentsGlass(File.ReadAllText(Path.Combine(appDir, rel)));

        Check(File.Exists(Path.Combine(appDir, "Design", "Glass.cs")),
            "Design/Glass.cs 存在（DWM Mica / Acrylic + 回退）");
        Check(ReadGlass("Design/Glass.cs").Contains("Mica = 2", StringComparison.Ordinal),
            "Glass.cs 含 DWMSBT_MAINWINDOW 常量 2（长驻窗口用 Mica）");
        Check(ReadGlass("DialogKit.cs").Contains("GlassKind.Mica", StringComparison.Ordinal),
            "DialogKit.Shell 的玻璃路径传 GlassKind.Mica（设置窗）");
        Check(ReadGlass("TrayControls.xaml.cs").Contains("Glass.TryApply(this, DialogKit.Dark)", StringComparison.Ordinal),
            "托盘继续走默认 Acrylic（Glass.TryApply 不传 kind）");
        Check(ReadGlass("SettingsWindow.cs").Contains("glass: true", StringComparison.Ordinal),
            "SettingsWindow 以 glass: true 打开玻璃候选");
        Check(!ReadGlass("DialogKit.cs").Contains("BlurEffect", StringComparison.Ordinal),
            "DialogKit 不挂 BlurEffect");
        var settingsFiles = Directory.GetFiles(appDir, "SettingsWindow*.cs", SearchOption.TopDirectoryOnly);
        Check(settingsFiles.All(f => !StripCommentsGlass(File.ReadAllText(f)).Contains("BlurEffect", StringComparison.Ordinal)),
            "SettingsWindow*.cs 不挂 BlurEffect");

        // 玻璃相关文件的内容层不做位图缓存；岛体动画层的 BitmapCache 属于动效步骤，不在本步范围。
        foreach (var rel in new[] { "Design/Glass.cs", "DialogKit.cs", "TrayControls.xaml.cs", "SettingsWindow.cs" })
        {
            var src = ReadGlass(rel);
            // 只匹配位图缓存本身：BitmapCacheOption.OnLoad 是图片解码选项，不算。
            var hasBitmapCache = src.Contains("new BitmapCache", StringComparison.Ordinal) ||
                                 src.Contains("CacheMode =", StringComparison.Ordinal) ||
                                 src.Contains("CacheMode=", StringComparison.Ordinal);
            Check(!hasBitmapCache,
                $"{rel} 不含 new BitmapCache / CacheMode（内容层不做位图缓存）");
        }

        var trayXaml = ReadGlass("TrayControls.xaml");
        Check(!trayXaml.Contains("x:Name=\"MorePage\"", StringComparison.Ordinal),
            "TrayControls.xaml 不再含「更多操作」二级页");
        Check(trayXaml.Contains("TextFormattingMode=\"Display\"", StringComparison.Ordinal),
            "TrayControls.xaml 用 Display 排版");
        Check(ReadGlass("TrayControls.xaml.cs").Contains("ok ? TextRenderingMode.Grayscale : TextRenderingMode.Auto", StringComparison.Ordinal) &&
              ReadGlass("TrayControls.xaml.cs").Contains("ApplyOpaqueTextSurface(card)", StringComparison.Ordinal),
            "托盘 Acrylic 区按灰阶绘制，实底卡片恢复 ClearType");
        Check(!trayXaml.Contains("CornerRadius=\"16\"", StringComparison.Ordinal),
            "TrayControls.xaml 不再含 R16 大胶囊（圆角层级 R0–R3）");
    }
}
// ───────────── 动效 tokens / Motion helper 源码契约（2b-2） ─────────────
{
    static string? FindRepoRootMotion()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Qisland.sln")) ? Directory.GetCurrentDirectory() : null;
    }

    static string StripCommentsMotion(string s) => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(line =>
    {
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) return "";
        var at = line.IndexOf("//", StringComparison.Ordinal);
        return at >= 0 ? line[..at] : line;
    }));

    var rootDir = FindRepoRootMotion();
    Check(rootDir != null, "动效源码契约自检找到仓库根");
    if (rootDir != null)
    {
        var appDir = Path.Combine(rootDir, "src", "Qisland.App");
        string ReadMotion(string rel) => StripCommentsMotion(File.ReadAllText(Path.Combine(appDir, rel)));

        Check(File.Exists(Path.Combine(appDir, "Design", "Motion.cs")),
            "Design/Motion.cs 存在（统一动效 helper）");
        var motion = ReadMotion("Design/Motion.cs");
        // 稳定标识：所有一次性动画只经 Run 启动，Snap 负责 BeginAnimation(prop, null)；文件里只允许这两处直接调用。
        Check(motion.Contains("private static void Run(DependencyObject", StringComparison.Ordinal) &&
              motion.Contains("private static void Snap(DependencyObject", StringComparison.Ordinal) &&
              motion.Contains("Completed +=", StringComparison.Ordinal),
            "Motion.cs 每次动画都在 Completed 里清时钟并写回终值（Run/Snap 成对）");
        Check(motion.Split("BeginAnimation(", StringSplitOptions.None).Length - 1 == 2,
            "Motion.cs 只在 Run/Snap 两处直接调用 BeginAnimation，没有漏清理的动画");
        Check(motion.Contains("DesignMetrics.Motion.PressResponse", StringComparison.Ordinal) &&
              motion.Contains("DesignMetrics.Motion.ToggleResponse", StringComparison.Ordinal) &&
              motion.Contains("DesignMetrics.Motion.PageMilliseconds", StringComparison.Ordinal) &&
              motion.Contains("DesignMetrics.Motion.SheetResponse", StringComparison.Ordinal) &&
              motion.Contains("DesignMetrics.Motion.HoverMilliseconds", StringComparison.Ordinal),
            "Motion.cs 的时长/弹簧参数引用 DesignMetrics.Motion token，不另写数字");
        Check(ReadMotion("DialogKit.cs").Contains("Motion.Sheet(", StringComparison.Ordinal) &&
              ReadMotion("DialogKit.cs").Contains("Motion.Toggle(", StringComparison.Ordinal),
            "DialogKit 的弹窗浮起和开关/分段选中走 Motion helper");
        Check(ReadMotion("SettingsWindow.cs").Contains("ApplyOpaqueTextSurface(_body)", StringComparison.Ordinal) &&
              !ReadMotion("SettingsWindow.cs").Contains("Motion.PageIn(", StringComparison.Ordinal),
            "SettingsWindow 内容区切页保持实底与像素对齐");

        // Press 的两次按下：松开拆 Transform 后要能重新挂回；回弹不能写 Opacity（否则覆盖禁用态的 0.4）。
        var pressStart = motion.IndexOf("public static T Press", StringComparison.Ordinal);
        var pressEnd = pressStart >= 0 ? motion.IndexOf("public static void Hover", pressStart, StringComparison.Ordinal) : -1;
        var press = pressStart >= 0 && pressEnd > pressStart ? motion[pressStart..pressEnd] : "";
        Check(press.Split("el.RenderTransform = st;", StringSplitOptions.None).Length - 1 >= 2,
            "Motion.Press 拆掉 Transform 后再次按下会重新挂回（第二次按下仍有缩放）");
        Check(press.Length > 0 && !press.Contains("Opacity", StringComparison.Ordinal),
            "Motion.Press 不写 Opacity（松手回弹不覆盖禁用按钮的 0.4）");

        // 动效层同样不做内容层位图缓存；TrayControls 同步纳入（TrayControls.xaml 无 CacheMode，这里查 .cs）。
        foreach (var rel in new[]
                 {
                     "Design/Motion.cs", "DialogKit.cs", "TrayControls.xaml.cs",
                     "SettingsWindow.cs", "SettingsWindow.Capsule.cs", "SettingsWindow.Devices.cs",
                     "SettingsWindow.Diy.cs", "SettingsWindow.Mail.cs", "SettingsWindow.Market.cs",
                     "SettingsWindow.Plugins.cs", "SettingsWindow.Quota.cs", "SettingsWindow.WorkBuddy.cs",
                 })
        {
            var src = ReadMotion(rel);
            var hasBitmapCache = src.Contains("new BitmapCache", StringComparison.Ordinal) ||
                                 src.Contains("CacheMode =", StringComparison.Ordinal) ||
                                 src.Contains("CacheMode=", StringComparison.Ordinal);
            Check(!hasBitmapCache, $"{rel} 不含 new BitmapCache / CacheMode（内容层不做位图缓存）");
        }
    }
}
// ───────────── 内存保护 / 剪贴板预检 / 限量流（M1–M4） ─────────────
{
    var ctrl = new MemoryPressureController();
    Eq(ctrl.Stage, 0, "内存压力初始为 Stage 0");
    var t0 = ctrl.Evaluate(new MemoryStatusSnapshot(2048, 16384, 50));
    Check(!t0.Changed && !t0.ShouldReleaseCaches && ctrl.Stage == 0, "充足提交余量保持正常");

    var tLow = ctrl.Evaluate(new MemoryStatusSnapshot(300, 16384, 92));
    Check(tLow.Changed && tLow.ShouldReleaseCaches && ctrl.Stage == 2 && ctrl.LowMemory && ctrl.PauseHeavyTasks, "低提交余量立即进入 Stage 2 并要求释放缓存");
    var tLow2 = ctrl.Evaluate(new MemoryStatusSnapshot(280, 16384, 93));
    Check(!tLow2.Changed && !tLow2.ShouldReleaseCaches && ctrl.Stage == 2, "持续低压不重复触发缓存释放风暴");
    Eq(ctrl.GlassMinIntervalMs(false, false, 50), 1000, "高压期间玻璃截屏降至 1000ms");

    var tRec1 = ctrl.Evaluate(new MemoryStatusSnapshot(4096, 16384, 60));
    Check(tRec1.Changed && ctrl.Stage == 1 && !ctrl.LowMemory && ctrl.PauseHeavyTasks, "压力解除先进入 Stage 1 恢复过渡");
    Check(ctrl.GlassMinIntervalMs(false, false, 50) >= 400, "恢复过渡期保持玻璃降频");

    var tRec1Hold = ctrl.Evaluate(new MemoryStatusSnapshot(4096, 16384, 60));
    Check(!tRec1Hold.Changed && ctrl.Stage == 1, "Stage 1 需连续满足恢复采样");
    var tRec0 = ctrl.Evaluate(new MemoryStatusSnapshot(4096, 16384, 60));
    Check(tRec0.Changed && ctrl.Stage == 0 && !ctrl.PauseHeavyTasks, "连续恢复采样后回到 Stage 0");
    Eq(ctrl.GlassMinIntervalMs(false, false, 50), 50, "恢复后玻璃刷新回到正常");

    var tInject = ctrl.Evaluate(new MemoryStatusSnapshot(4096, 16384, 30), injectedLowSignal: true);
    Check(tInject.ShouldReleaseCaches && ctrl.Stage == 2 && ctrl.LowMemory, "注入低内存信号立即进入高压");
    ctrl.Reset();
    Eq(ctrl.Stage, 0, "Reset 归零内存压力状态");

    // DIB 预检
    static byte[] MakeDibHeader(int w, int h, ushort bpp = 32, uint comp = 0)
    {
        var hdr = new byte[40];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0, 4), 40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(4, 4), w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(8, 4), h);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(14, 2), bpp);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(16, 4), comp);
        return hdr;
    }
    Check(ClipImageBudget.PrecheckDib(MakeDibHeader(3840, 2160), 3840L * 2160 * 4 + 40).Allowed, "DIB 预检允许 4K");
    Check(!ClipImageBudget.PrecheckDib(MakeDibHeader(3840, 2160), 40).Allowed, "DIB 预检拒绝声明 4K 但实际仅 40 字节的截断流");
    Check(ClipImageBudget.PrecheckDib(MakeDibHeader(3840, -2160), 3840L * 2160 * 4 + 40).Allowed, "DIB 预检支持负高度 top-down");
    Check(!ClipImageBudget.PrecheckDib(MakeDibHeader(5000, 4000), 1000).Allowed, "DIB 预检拒绝超 1600 万像素");
    Check(!ClipImageBudget.PrecheckDib(MakeDibHeader(100, int.MinValue), 1000).Allowed, "DIB 预检拒绝 int.MinValue 高度");
    Check(!ClipImageBudget.PrecheckDib(MakeDibHeader(100, 100), ClipImageBudget.MaxRawBitmapBytes + 1).Allowed, "DIB 预检拒绝超限字节数");
    Check(!ClipImageBudget.PrecheckDib(new byte[10], 10).Allowed, "DIB 预检拒绝截断头部");

    // PNG IHDR 预检
    static byte[] MakePngHeader(uint w, uint h)
    {
        var hdr = new byte[24];
        byte[] sig = [137, 80, 78, 71, 13, 10, 26, 10];
        sig.CopyTo(hdr, 0);
        hdr[12] = (byte)'I'; hdr[13] = (byte)'H'; hdr[14] = (byte)'D'; hdr[15] = (byte)'R';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(hdr.AsSpan(16, 4), w);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(hdr.AsSpan(20, 4), h);
        return hdr;
    }
    Check(ClipImageBudget.PrecheckPng(MakePngHeader(1920, 1080), 50_000).Allowed, "PNG IHDR 预检允许 1080p");
    Check(!ClipImageBudget.PrecheckPng(MakePngHeader(4500, 4000), 50_000).Allowed, "PNG IHDR 预检拒绝超 1600 万像素");
    Check(!ClipImageBudget.PrecheckPng(new byte[24], 100).Allowed, "PNG IHDR 预检拒绝无效签名");
    Check(!ClipImageBudget.PrecheckPng(MakePngHeader(100, 100), ClipImageBudget.MaxPrecheckPngBytes + 1).Allowed, "PNG IHDR 预检拒绝超限字节数");
    Check(!ClipImageBudget.CanSafelyPrecheck(false, false), "无 DIB/PNG 头不可安全预检");

    // BoundedWriteStream
    using (var bs = new BoundedWriteStream(16))
    {
        bs.Write(new byte[16], 0, 16);
        Check(!bs.Exceeded && bs.ToBoundedArray()?.Length == 16, "BoundedWriteStream 恰好达上限允许");
        var threw = false;
        try { bs.Write(new byte[1], 0, 1); } catch (IOException) { threw = true; }
        Check(threw && bs.Exceeded && bs.ToBoundedArray() == null, "BoundedWriteStream 超限中止并拒返回");
    }

    // BoundedStreamReader (8 MiB cover cap)
    {
        var under = new MemoryStream(new byte[1024]);
        var okBytes = BoundedStreamReader.ReadStreamAsync(under, ClipImageBudget.MaxCoverBytes, knownLength: 1024).GetAwaiter().GetResult();
        Eq(okBytes?.Length, 1024, "BoundedStreamReader 读取上限内流成功");
        var overKnown = new MemoryStream(new byte[1024]);
        Check(BoundedStreamReader.ReadStreamAsync(overKnown, ClipImageBudget.MaxCoverBytes, knownLength: ClipImageBudget.MaxCoverBytes + 1).GetAwaiter().GetResult() == null,
            "BoundedStreamReader 已知超限直接返回 null");
        var overActual = new MemoryStream(new byte[1025]);
        Check(BoundedStreamReader.ReadStreamAsync(overActual, 1024, knownLength: -1).GetAwaiter().GetResult() == null,
            "BoundedStreamReader 未知长度超限截断返回 null");
    }

    // ClipEncodeQueue: ≤1 encoding, ≤1 pending keeping latest, clear drops late completion, 64 MiB budget
    {
        var q = new ClipEncodeQueue(1024);
        var id1 = q.AllocateId();
        var r1 = q.Enqueue(id1, paused: false);
        Check(r1.Accepted && r1.StartNow && q.InFlightCount == 1 && q.PendingCount == 0, "首个编码任务立即开始");
        long lastId = id1;
        for (int i = 2; i <= 50; i++)
        {
            var next = q.AllocateId();
            var ri = q.Enqueue(next, paused: false);
            Check(ri.Accepted && !ri.StartNow && q.InFlightCount == 1 && q.PendingCount == 1, $"连续第 {i} 张仍满足编码中≤1、等待中≤1");
            if (i >= 3) Eq(ri.SupersededId, lastId, "新等待项替换旧等待项");
            lastId = next;
        }
        var d1 = q.Complete(id1, 600, paused: false, out _);
        Check(d1.Store && d1.NextId == lastId && q.TotalPngBytes == 600 && q.InFlightCount == 1 && q.PendingCount == 0, "完成后启动最新等待项");
        Check(q.BytesToEvictFor(600) == 176, "64 MiB/自定义预算正确计算需驱逐字节");
        q.ClearAll();
        var late = q.Complete(lastId, 500, paused: false, out _);
        Check(!late.Store && q.TotalPngBytes == 0 && !q.IsLive(lastId), "清空后迟到异步编码结果被丢弃");
        var pausedEnq = q.Enqueue(q.AllocateId(), paused: true);
        Check(!pausedEnq.Accepted, "低内存暂停时拒绝新增编码任务");
        var idA = q.AllocateId();
        var idB = q.AllocateId();
        q.Enqueue(idA, paused: false);
        q.Enqueue(idB, paused: false);
        q.Complete(idA, 100, paused: true, out var cancelledPending);
        Eq(cancelledPending, idB, "低压暂停在完成回调中取消等待项");

        // M3: 两次完成各 40 MiB -> 提交前淘汰旧项，TotalPngBytes 始终 <= 64 MiB
        var q64 = new ClipEncodeQueue(ClipImageBudget.MaxPngCacheBytes);
        var m40 = 40L * 1024 * 1024;
        var q1 = q64.AllocateId();
        q64.Enqueue(q1, paused: false);
        var rQ1 = q64.Complete(q1, m40, paused: false, out _, out var ev1);
        Check(rQ1.Store && ev1.Length == 0 && q64.TotalPngBytes == m40, "M3 首张 40MiB 入缓存");
        var q2 = q64.AllocateId();
        q64.Enqueue(q2, paused: false);
        var rQ2 = q64.Complete(q2, m40, paused: false, out _, out var ev2);
        Check(rQ2.Store && ev2.Contains(q1) && q64.TotalPngBytes == m40 && q64.TotalPngBytes <= q64.MaxCacheBytes,
            "M3 第二张 40MiB 入缓存前同步淘汰首张，总量不超过 64MiB");

        // M3: 确定性回放 — Enqueue(1); Enqueue(2); Complete(1)提升2; Remove(2); Enqueue(3); ReleaseInFlight(2) -> 必须原子提升3，不得丢失唤醒
        var qr = new ClipEncodeQueue(ClipImageBudget.MaxPngCacheBytes);
        qr.Enqueue(1, false);
        qr.Enqueue(2, false);
        var rp1 = qr.Complete(1, 10, false, out _, out _);
        Eq(rp1.NextId, 2L, "M3 回放：Complete(1) 提升 2");
        qr.Remove(2);
        var rq3 = qr.Enqueue(3, false);
        Check(rq3.Accepted && !rq3.StartNow && qr.InFlightCount == 1 && qr.PendingCount == 1, "M3 回放：3 进入等待槽");
        var promoted3 = qr.ReleaseInFlight(2);
        Eq(promoted3, 3L, "M3 回放：ReleaseInFlight(2) 必须返回并提升 3");
        Check(qr.InFlightCount == 1 && qr.PendingCount == 0, "M3 回放：无丢失唤醒，3 已在途");
        var rp3 = qr.Complete(3, 10, false, out _, out _);
        Check(rp3.Store && qr.InFlightCount == 0 && qr.PendingCount == 0, "M3 回放：3 完成后队列归零");
        // 若暂停态下 ReleaseInFlight(x) 则取消等待项并返回 null
        qr.Enqueue(4, false);
        qr.Enqueue(5, false);
        var p4 = qr.ReleaseInFlight(4, paused: true, out var c5);
        Check(p4 == null && c5 == 5 && qr.InFlightCount == 0 && qr.PendingCount == 0, "M3 回放：暂停态 ReleaseInFlight 取消等待项不泄漏");

        // 回归：低压暂停期间完成的编码结果不得入缓存，也不得累计到 PNG 预算
        var qp = new ClipEncodeQueue(1024);
        var pA = qp.AllocateId();
        var pB = qp.AllocateId();
        qp.Enqueue(pA, paused: false);
        qp.Enqueue(pB, paused: false);
        var pausedDone = qp.Complete(pA, 256, paused: true, out var pausedPending);
        Check(!pausedDone.Store && pausedPending == pB && qp.TotalPngBytes == 0 && qp.InFlightCount == 0 && qp.PendingCount == 0,
            "M3 低压完成丢弃结果并取消等待项");

        // 回归：重复完成同一 ID 不重复累计字节/不重复挂链
        var qd = new ClipEncodeQueue(1024);
        var dId = qd.AllocateId();
        qd.Enqueue(dId, paused: false);
        var dd1 = qd.Complete(dId, 100, paused: false, out _);
        var dd2 = qd.Complete(dId, 100, paused: false, out _);
        Check(dd1.Store && !dd2.Store && qd.TotalPngBytes == 100, "M3 重复完成不重复累计缓存字节");

        // 回归：清空后迟到完成不复活，且不影响清空后的新任务
        var qc = new ClipEncodeQueue(1024);
        var c1 = qc.AllocateId();
        var c2 = qc.AllocateId();
        qc.Enqueue(c1, paused: false);
        qc.Enqueue(c2, paused: false);
        qc.ClearAll();
        var c3 = qc.AllocateId();
        var enq3 = qc.Enqueue(c3, paused: false);
        var late1 = qc.Complete(c1, 200, paused: false, out _);
        Check(!late1.Store && late1.NextId == c3 && qc.InFlightCount == 1 && qc.PendingCount == 0 && qc.TotalPngBytes == 0,
            "M3 清空后迟到完成丢弃并唤醒新等待项");
    }
}

// ───────────── 便携版开机自启（S1–S4，假启动目录） ─────────────
{
    var dir1 = @"C:\便携 测试\Qisland 副本A";
    var exe1 = dir1 + @"\Qisland.exe";
    var env1 = new FakePortableStartupEnv(exe1, dir1 + @"\PortableData", @"C:\Users\Test\Startup");
    env1.Files.Add(exe1);
    var mgr1 = new PortableAutostartManager(env1);

    // S1: 默认关，开启两次只生成一个有效入口，关闭生效，手动再开不恢复
    Eq(mgr1.Inspect().Status, PortableAutostartStatus.Off, "S1 新目录默认关闭");
    Eq(env1.Shortcuts.Count, 0, "S1 默认不创建任何启动项");
    var on1 = mgr1.SetEnabled(true);
    Check(on1.Ok && on1.Snapshot.Status == PortableAutostartStatus.Enabled && env1.Shortcuts.Count == 1, "S1 开启生成一个有效入口");
    var sc1 = env1.Shortcuts.Values.Single();
    Check(sc1.Arguments == "--autostart" && sc1.WorkingDirectory == dir1 && PortableAutostartPolicy.SamePath(sc1.TargetPath, exe1),
        "S1 快捷方式含目标路径、工作目录与 --autostart 参数");
    var on2 = mgr1.SetEnabled(true);
    Check(on2.Ok && env1.Shortcuts.Count == 1, "S1 再次开启幂等不重复生成");
    Check(!mgr1.ShouldSuppressAutostartLaunch(["--autostart"]), "S1 已开启时允许 --autostart 启动");
    Check(!mgr1.ShouldSuppressAutostartLaunch(["--autostart", "--no-autostart"]), "S2 --no-autostart 优先");
    Check(PortableAutostartPolicy.HasConflictingFlags(["--autostart", "--no-autostart"]), "S2 冲突参数可识别");
    var off1 = mgr1.SetEnabled(false);
    Check(off1.Ok && off1.Snapshot.Status == PortableAutostartStatus.Off && env1.Shortcuts.Count == 0, "S1 关闭删除本副本入口");
    Check(mgr1.ShouldSuppressAutostartLaunch(["--autostart"]), "S1 关闭后忽略 --autostart");

    // S3: 中文/空格目录移动后（原 EXE 不再存在）提示路径已变，手动修复后恢复
    mgr1.SetEnabled(true);
    var movedDir = @"D:\移动后 目录\Qisland 新位置";
    var movedExe = movedDir + @"\Qisland.exe";
    var movedEnv = env1.WithNewLocation(movedExe, movedDir + @"\PortableData");
    movedEnv.Files.Remove(exe1); // 真移动：旧路径已不存在
    movedEnv.Files.Add(movedExe);
    movedEnv.CopyConfigFrom(env1);
    var movedMgr = new PortableAutostartManager(movedEnv);
    var changedSnap = movedMgr.Inspect();
    Check(changedSnap.Status == PortableAutostartStatus.PathChanged && changedSnap.CanRepairPath, "S3 移动目录后显示路径已变并可修复");
    var rep = movedMgr.RepairPath();
    Check(rep.Ok && rep.Snapshot.Status == PortableAutostartStatus.Enabled && PortableAutostartPolicy.SamePath(movedEnv.Shortcuts.Values.Single().TargetPath, movedExe),
        "S3 显式修复路径后生效");

    // 拒绝写入
    var deniedEnv = new FakePortableStartupEnv(@"C:\便携\拒绝写入\Qisland.exe", @"C:\便携\拒绝写入\PortableData", @"C:\Users\Test\Startup")
    { DenyShortcutWrite = true };
    deniedEnv.Files.Add(deniedEnv.ExePath);
    var deniedRes = new PortableAutostartManager(deniedEnv).SetEnabled(true);
    Check(!deniedRes.Ok && deniedRes.Snapshot.Status == PortableAutostartStatus.NeedsVerification && deniedEnv.Shortcuts.Count == 0,
        "S3 拒绝写入时不报成功、不偷偷另建入口");

    // 系统禁用
    var lnkName = Path.GetFileName(movedEnv.Shortcuts.Values.Single().ShortcutPath);
    movedEnv.StartupApproved[lnkName] = [0x03, 0, 0, 0];
    Eq(movedMgr.Inspect().Status, PortableAutostartStatus.DisabledBySystem, "S3 StartupApproved 奇数识别为被系统禁用");
    Check(!movedMgr.SetEnabled(true).Ok, "S3 被系统禁用时开启不谎报成功");
    movedEnv.StartupApproved.Remove(lnkName);

    // 同名无关快捷方式
    var foreignEnv = new FakePortableStartupEnv(@"C:\便携\冲突\Qisland.exe", @"C:\便携\冲突\PortableData", @"C:\Users\Test\Startup");
    foreignEnv.Files.Add(foreignEnv.ExePath);
    var foreignMgr = new PortableAutostartManager(foreignEnv);
    foreignEnv.WriteFile(Path.Combine(foreignEnv.DataDir, PortableAutostartPolicy.InstanceIdFileName), "fixedid123");
    var foreignLnk = Path.Combine(foreignEnv.StartupFolderPath!, PortableAutostartPolicy.ShortcutFileName("fixedid123"));
    foreignEnv.Shortcuts[foreignLnk] = new PortableShortcutInfo(foreignLnk, @"C:\Other\App.exe", "", @"C:\Other", "Unrelated");
    Eq(foreignMgr.Inspect().Status, PortableAutostartStatus.UnknownOwner, "S3 同名无关快捷方式识别为归属不明");
    Check(!foreignMgr.SetEnabled(true).Ok && foreignEnv.Shortcuts.Count == 1 && foreignEnv.Shortcuts[foreignLnk].TargetPath == @"C:\Other\App.exe",
        "S3 归属不明时不覆盖也不另建第二入口");
    Check(!foreignMgr.SetEnabled(false).Ok && foreignEnv.Shortcuts.ContainsKey(foreignLnk), "S3 归属不明时拒绝删除");

    // S4: 两份便携副本独立共存
    var env2 = new FakePortableStartupEnv(@"E:\Copy2\Qisland.exe", @"E:\Copy2\PortableData", @"C:\Users\Test\Startup");
    env2.Files.Add(env2.ExePath);
    var mgr2 = new PortableAutostartManager(env2);
    Check(mgr2.SetEnabled(true).Ok && env2.Shortcuts.Count == 1, "S4 便携副本 B 独立创建");
    Check(mgr2.SetEnabled(false).Ok && env2.Shortcuts.Count == 0 && movedEnv.Shortcuts.Count == 1, "S4 关闭 B 不影响 A");

    // 回归 S3/S4-1: 参数同时含 --autostart --no-autostart 不认作开启
    {
        var curLnkPath = movedEnv.Shortcuts.Values.Single().ShortcutPath;
        var orig = movedEnv.Shortcuts[curLnkPath];
        movedEnv.Shortcuts[curLnkPath] = orig with { Arguments = "--autostart --no-autostart" };
        Check(movedMgr.Inspect().Status != PortableAutostartStatus.Enabled, "S3 快捷方式含冲突参数不得认作开启");
        movedEnv.Shortcuts[curLnkPath] = orig;
    }

    // 回归 S3/S4-1b: 读配置抛 UnauthorizedAccessException 时 Inspect 不抛出且返回 NeedsVerification
    {
        movedEnv.DenyConfigRead = true;
        var s = movedMgr.Inspect();
        movedEnv.DenyConfigRead = false;
        Eq(s.Status, PortableAutostartStatus.NeedsVerification, "S3 读配置异常返回 NeedsVerification 且不抛出");
    }

    // 回归 S3/S4-1c: 系统禁用状态查询抛异常时不显示已开启
    {
        movedEnv.DenyApprovedRead = true;
        var s = movedMgr.Inspect();
        movedEnv.DenyApprovedRead = false;
        Eq(s.Status, PortableAutostartStatus.NeedsVerification, "S3 查询系统禁用状态异常不得显示已开启");
    }

    // 回归 S3/S4-2: 写快捷方式成功但保存 JSON 失败时必须回滚
    {
        var rbEnv = new FakePortableStartupEnv(@"C:\RB\Qisland.exe", @"C:\RB\PortableData", @"C:\Users\Test\Startup");
        rbEnv.Files.Add(rbEnv.ExePath);
        var rbMgr = new PortableAutostartManager(rbEnv);
        rbEnv.DenyConfigWrite = true;
        var resOn = rbMgr.SetEnabled(true);
        rbEnv.DenyConfigWrite = false;
        Check(!resOn.Ok && rbEnv.Shortcuts.Count == 0, "S3 开启写配置失败必须回滚删除新建快捷方式");

        Check(rbMgr.SetEnabled(true).Ok && rbEnv.Shortcuts.Count == 1, "S3 恢复可写后开启成功");
        rbEnv.DenyConfigWrite = true;
        var resOff = rbMgr.SetEnabled(false);
        rbEnv.DenyConfigWrite = false;
        Check(!resOff.Ok && rbEnv.Shortcuts.Count == 1, "S3 关闭写配置失败必须回滚恢复原快捷方式");
    }

    // 回归 S3/S4-3: 整目录复制且旧 EXE 仍存在时，新副本不得接管、覆盖或误删旧副本启动项
    {
        var copiedDir = @"F:\复制副本\Qisland";
        var copiedExe = copiedDir + @"\Qisland.exe";
        var copiedEnv = movedEnv.WithNewLocation(copiedExe, copiedDir + @"\PortableData");
        copiedEnv.Files.Add(copiedExe);
        copiedEnv.CopyConfigFrom(movedEnv);
        // 旧 EXE (movedExe) 仍在 copiedEnv.Files 中！
        var copiedMgr = new PortableAutostartManager(copiedEnv);
        var snap = copiedMgr.Inspect();
        Check(snap.Status == PortableAutostartStatus.UnknownOwner && !snap.CanRepairPath, "S4 复制副本且旧 EXE 存活时禁止接管");
        var delAttempt = copiedMgr.SetEnabled(false);
        Check(!delAttempt.Ok && copiedEnv.Shortcuts.Count == 1, "S4 复制副本关闭时不得误删旧副本启动项");
        var onAttempt = copiedMgr.SetEnabled(true);
        Check(!onAttempt.Ok && PortableAutostartPolicy.SamePath(copiedEnv.Shortcuts.Values.Single().TargetPath, movedExe),
            "S4 复制副本开启时不得覆盖旧副本启动项");
        var repAttempt = copiedMgr.RepairPath();
        Check(!repAttempt.Ok && PortableAutostartPolicy.SamePath(copiedEnv.Shortcuts.Values.Single().TargetPath, movedExe),
            "S4 复制副本不得修复存活旧副本的启动项");
    }

    // 回归 S3/S4-4: 篡改 LastShortcutName 为外部绝对路径时不得读写无关位置
    {
        var tamperEnv = new FakePortableStartupEnv(@"C:\Tamper\Qisland.exe", @"C:\Tamper\PortableData", @"C:\Users\Test\Startup");
        tamperEnv.Files.Add(tamperEnv.ExePath);
        tamperEnv.WriteFile(Path.Combine(tamperEnv.DataDir, PortableAutostartPolicy.ConfigFileName),
            """{"InstanceId":"abc12345","DesiredEnabled":true,"LastShortcutName":"C:\\Evil\\outside.lnk"}""");
        var tamperMgr = new PortableAutostartManager(tamperEnv);
        tamperMgr.SetEnabled(true);
        Check(!tamperEnv.Shortcuts.Keys.Any(k => k.Contains("Evil", StringComparison.OrdinalIgnoreCase)),
            "S3 篡改 LastShortcutName 不得写入启动目录之外的路径");
        Check(tamperEnv.Shortcuts.Keys.All(k => k.StartsWith(@"C:\Users\Test\Startup\", StringComparison.OrdinalIgnoreCase)),
            "S3 快捷方式路径必须严格限制在启动目录内");
    }

    // 回归 S3: 配置文件损坏（非 JSON）应显示状态待核实且不偷偷新建/覆盖启动项
    {
        var corruptEnv = new FakePortableStartupEnv(@"C:\Corrupt\Qisland.exe", @"C:\Corrupt\PortableData", @"C:\Users\Test\Startup");
        corruptEnv.Files.Add(corruptEnv.ExePath);
        corruptEnv.TextFiles[Path.Combine(corruptEnv.DataDir, PortableAutostartPolicy.ConfigFileName)] = "{not valid json";
        var corruptMgr = new PortableAutostartManager(corruptEnv);
        Eq(corruptMgr.Inspect().Status, PortableAutostartStatus.NeedsVerification, "S3 配置损坏显示状态待核实");
        Check(!corruptMgr.SetEnabled(true).Ok && corruptEnv.Shortcuts.Count == 0, "S3 配置损坏时不偷偷新建启动项");
        Check(!corruptMgr.SetEnabled(false).Ok && corruptEnv.Shortcuts.Count == 0, "S3 配置损坏时不删除未知状态入口");
    }

    // 回归 S3: 移动目录后开关（Enable）不得静默接管路径已变的自有入口，必须显式 RepairPath
    {
        var mvBase = new FakePortableStartupEnv(@"G:\移动前\Qisland.exe", @"G:\移动前\PortableData", @"C:\Users\Test\Startup");
        mvBase.Files.Add(mvBase.ExePath);
        var mvBaseMgr = new PortableAutostartManager(mvBase);
        Check(mvBaseMgr.SetEnabled(true).Ok && mvBase.Shortcuts.Count == 1, "S3 移动前先开启成功");
        var oldLnk = mvBase.Shortcuts.Values.Single();
        var mvAfter = mvBase.WithNewLocation(@"G:\移动 后\Qisland.exe", @"G:\移动 后\PortableData");
        mvAfter.Files.Remove(mvBase.ExePath);
        mvAfter.Files.Add(@"G:\移动 后\Qisland.exe");
        mvAfter.CopyConfigFrom(mvBase);
        var mvMgr = new PortableAutostartManager(mvAfter);
        Check(mvMgr.Inspect().Status == PortableAutostartStatus.PathChanged, "S3 移动后状态为路径已变");
        var onMoved = mvMgr.SetEnabled(true);
        Check(!onMoved.Ok && mvAfter.Shortcuts.Values.Single() == oldLnk, "S3 移动后开启开关不得静默接管旧入口");
        var fixedMoved = mvMgr.RepairPath();
        Check(fixedMoved.Ok && PortableAutostartPolicy.SamePath(mvAfter.Shortcuts.Values.Single().TargetPath, @"G:\移动 后\Qisland.exe"),
            "S3 显式修复路径才更新入口");
    }

    // 回归 S3: 系统禁用记录存在但尚无快捷方式时，开启必须拒绝且如实报告被系统禁用
    {
        var sdEnv = new FakePortableStartupEnv(@"C:\SysDisable\Qisland.exe", @"C:\SysDisable\PortableData", @"C:\Users\Test\Startup");
        sdEnv.Files.Add(sdEnv.ExePath);
        sdEnv.WriteFile(Path.Combine(sdEnv.DataDir, PortableAutostartPolicy.InstanceIdFileName), "sdtestid");
        sdEnv.StartupApproved[PortableAutostartPolicy.ShortcutFileName("sdtestid")] = [0x03, 0, 0, 0];
        var sdMgr = new PortableAutostartManager(sdEnv);
        var sdRes = sdMgr.SetEnabled(true);
        Check(!sdRes.Ok && sdRes.Snapshot.Status == PortableAutostartStatus.DisabledBySystem && sdEnv.Shortcuts.Count == 0,
            "S3 被系统禁用且无入口时拒绝开启并报告被系统禁用");
    }

    // 回归 S3: 创建后校验失败（读回目标不一致）必须同时回滚快捷方式与配置文件
    {
        var vfEnv = new FakePortableStartupEnv(@"C:\VerifyFail\Qisland.exe", @"C:\VerifyFail\PortableData", @"C:\Users\Test\Startup");
        vfEnv.Files.Add(vfEnv.ExePath);
        vfEnv.OnWriteShortcut = s => s with { TargetPath = @"C:\WrongTarget\Qisland.exe" };
        var vfMgr = new PortableAutostartManager(vfEnv);
        var vfRes = vfMgr.SetEnabled(true);
        vfEnv.OnWriteShortcut = null;
        var cfgPath = Path.Combine(vfEnv.DataDir, PortableAutostartPolicy.ConfigFileName);
        Check(!vfRes.Ok && vfEnv.Shortcuts.Count == 0 && !vfEnv.TextFiles.ContainsKey(cfgPath),
            "S3 创建后校验失败同时回滚快捷方式与配置");
    }

    // 回归 S3: 关闭后校验失败（删除未生效）必须恢复配置并保留原入口
    {
        var dfEnv = new FakePortableStartupEnv(@"C:\DelVerify\Qisland.exe", @"C:\DelVerify\PortableData", @"C:\Users\Test\Startup");
        dfEnv.Files.Add(dfEnv.ExePath);
        var dfMgr = new PortableAutostartManager(dfEnv);
        Check(dfMgr.SetEnabled(true).Ok && dfEnv.Shortcuts.Count == 1, "S3 关闭校验测试前先开启");
        dfEnv.IgnoreShortcutDelete = true;
        var dfRes = dfMgr.SetEnabled(false);
        dfEnv.IgnoreShortcutDelete = false;
        var cfgPath2 = Path.Combine(dfEnv.DataDir, PortableAutostartPolicy.ConfigFileName);
        var cfgText = dfEnv.TextFiles.TryGetValue(cfgPath2, out var ct) ? ct : "";
        Check(!dfRes.Ok && dfEnv.Shortcuts.Count == 1 && cfgText.Contains("\"DesiredEnabled\": true", StringComparison.Ordinal),
            "S3 关闭后校验失败恢复配置且不谎报关闭成功");
    }

    // 回归 S3: 配置与实例标识文件不一致 / 配置缺必要字段 -> 待核实；阻止自动启动，开关与修复零改动
    {
        Check(PortableAutostartPolicy.ParseConfig("{}") == null, "S3 ParseConfig 拒绝空对象");
        Check(PortableAutostartPolicy.ParseConfig("{\"InstanceId\":\"x\"}") == null, "S3 ParseConfig 拒绝缺 DesiredEnabled");
        Check(PortableAutostartPolicy.ParseConfig("{\"DesiredEnabled\":true}") == null, "S3 ParseConfig 拒绝缺 InstanceId");
        Check(PortableAutostartPolicy.ParseConfig("{\"InstanceId\":\"x\",\"DesiredEnabled\":\"false\"}") == null, "S3 ParseConfig 拒绝错误类型");
        var conflictEnv = new FakePortableStartupEnv(@"C:\Conflict\Qisland.exe", @"C:\Conflict\PortableData", @"C:\Users\Test\Startup");
        conflictEnv.Files.Add(conflictEnv.ExePath);
        var conflictMgr = new PortableAutostartManager(conflictEnv);
        Check(conflictMgr.SetEnabled(true).Ok && conflictEnv.Shortcuts.Count == 1, "S3 冲突测试前先合法开启");
        var originalLink = conflictEnv.Shortcuts.Values.Single();
        var conflictCfgPath = Path.Combine(conflictEnv.DataDir, PortableAutostartPolicy.ConfigFileName);
        var conflictIdPath = Path.Combine(conflictEnv.DataDir, PortableAutostartPolicy.InstanceIdFileName);
        var originalIdText = conflictEnv.TextFiles[conflictIdPath];
        // 换成另一副本 B 的合法关闭配置（InstanceId 不同）
        conflictEnv.TextFiles[conflictCfgPath] = "{\"InstanceId\":\"otherinstanceB\",\"DesiredEnabled\":false,\"LastShortcutName\":\"\"}";
        var conflictRaw = conflictEnv.TextFiles[conflictCfgPath];
        var cs = conflictMgr.Inspect();
        Check(cs.Status == PortableAutostartStatus.NeedsVerification && !cs.Enabled && !cs.CanRepairPath,
            "S3 配置与实例标识文件不一致显示状态待核实");
        Check(conflictMgr.ShouldSuppressAutostartLaunch(["--autostart"]), "S3 标识冲突时阻止 --autostart 自动启动");
        var ceOn = conflictMgr.SetEnabled(true);
        var ceOff = conflictMgr.SetEnabled(false);
        var ceRepair = conflictMgr.RepairPath();
        Check(!ceOn.Ok && !ceOff.Ok && !ceRepair.Ok && conflictEnv.Shortcuts.Count == 1
              && conflictEnv.Shortcuts.Values.Single() == originalLink
              && conflictEnv.TextFiles[conflictCfgPath] == conflictRaw
              && conflictEnv.TextFiles[conflictIdPath] == originalIdText,
            "S3 标识冲突时开关/修复不增删改入口且不覆盖配置");
        // 配置损坏（{}）同样阻塞且零改动
        conflictEnv.TextFiles[conflictCfgPath] = "{}";
        var emptySnap = conflictMgr.Inspect();
        Check(emptySnap.Status == PortableAutostartStatus.NeedsVerification && conflictMgr.ShouldSuppressAutostartLaunch(["--autostart"]),
            "S3 不完整配置显示状态待核实并阻止自动启动");
        var emptyOff = conflictMgr.SetEnabled(false);
        Check(!emptyOff.Ok && conflictEnv.Shortcuts.Count == 1 && conflictEnv.Shortcuts.Values.Single() == originalLink
              && conflictEnv.TextFiles[conflictCfgPath] == "{}",
            "S3 配置损坏时关闭不删除入口也不覆盖配置");
    }

    // 回归 S3: 合法迁移（配置含 InstanceId/DesiredEnabled，但尚无实例标识文件）仍可识别/关闭
    {
        var migEnv = new FakePortableStartupEnv(@"C:\Migrate\Qisland.exe", @"C:\Migrate\PortableData", @"C:\Users\Test\Startup");
        migEnv.Files.Add(migEnv.ExePath);
        const string migId = "migratedinstance1";
        var migLnk = Path.Combine(migEnv.StartupFolderPath!, PortableAutostartPolicy.ShortcutFileName(migId));
        migEnv.Shortcuts[migLnk] = new PortableShortcutInfo(migLnk, migEnv.ExePath, "--autostart", @"C:\Migrate", PortableAutostartPolicy.MarkerFor(migId));
        migEnv.TextFiles[Path.Combine(migEnv.DataDir, PortableAutostartPolicy.ConfigFileName)] =
            "{\"InstanceId\":\"" + migId + "\",\"DesiredEnabled\":true}";
        var migMgr = new PortableAutostartManager(migEnv);
        Check(migMgr.Inspect().Status == PortableAutostartStatus.Enabled && !migMgr.ShouldSuppressAutostartLaunch(["--autostart"]),
            "S3 合法迁移：缺实例标识文件时仍按一致配置识别为已开启");
        Check(migMgr.SetEnabled(false).Ok && migEnv.Shortcuts.Count == 0, "S3 合法迁移后可正常关闭");
    }
}

// ───────────── 扩大自动隐藏范围（F1–F5） ─────────────
{
    var def = new AutoHideSettings();
    Check(def.Enabled && def.Mode == AutoHideMode.Compat && def.Scope == AutoHideScope.IslandScreen && def.Placement == DisplayPlacementMode.FollowForeground,
        "F 升级默认：开启、兼容模式、仅岛所在屏、跟随前台");
    Check(def.HideOnSplit && !def.HideOnMaximized && !def.HideOnNearFullscreen && !def.HideOnSmallWindowOcclusion,
        "F 兼容模式默认只开分屏、不开最大化/近全屏/局部遮挡");
    var smart = def.WithModePreset(AutoHideMode.Smart);
    Check(smart.HideOnSplit && smart.HideOnMaximized && smart.HideOnNearFullscreen && smart.HideOnSmallWindowOcclusion,
        "F 智能避让预设开启全部避让场景");
    var strict = def.WithModePreset(AutoHideMode.Strict);

    var monA = new MonitorSample(1, @"\\.\DISPLAY1", new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), IsPrimary: true);
    var monB = new MonitorSample(2, @"\\.\DISPLAY2", new Box(-1000, 0, 0, 1000), new Box(-1000, 0, 0, 1000), IsPrimary: false);
    var allMons = new Dictionary<long, MonitorSample> { [1] = monA, [2] = monB };
    var capA = new Box(400, 10, 600, 110); // 200x100 = 20,000 px

    // F2: 94% vs 96% 工作区覆盖，与胶囊相交 10%（200x10=2,000 px -> 占胶囊10%）
    var win94 = new WindowSample(10, 100, new Box(0, 100, 1000, 1000), new Box(0, 100, 1000, 1000), "App", true, false, false, false, true, false, 1);
    // Construct exact 94% work-area with 10% capsule intersection:
    // Cap is [400..600, 10..110]; bottom 10px of cap is [100..110], wait let's use [0..1000, 100..1000] = 900,000 (90%) -> use 60..1000!
    // Even simpler: Box(0, 60, 1000, 1000) = 94% of 1000x1000; intersection with cap(400,10,600,110) = 200x50 = 10000 (50% of cap, test near-fs with non-occluding cap y=0..100!)
    var capNear = new Box(400, 0, 600, 100); // top 0..100
    var w94 = new WindowSample(11, 100, new Box(0, 60, 1000, 1000), new Box(0, 60, 1000, 1000), "App", true, false, false, false, true, false, 1);
    var w96 = new WindowSample(12, 100, new Box(0, 40, 1000, 1000), new Box(0, 40, 1000, 1000), "App", true, false, false, false, true, false, 1);
    var ev94 = AutoHideGeometry.EvaluateWindows(monA, capNear, w94, [], false, 0, allMons);
    var ev96 = AutoHideGeometry.EvaluateWindows(monA, capNear, w96, [], false, 0, allMons);
    Check(!ev94.NearFullscreenOnScreen, "F2 94% 工作区不判为近全屏");
    Check(ev96.NearFullscreenOnScreen, "F2 96% 工作区且相交判为近全屏");

    // 小窗遮挡 49% vs 51% + 200ms 持续
    var w49 = new WindowSample(13, 100, new Box(400, 10, 498, 110), new Box(400, 10, 498, 110), "Float", true, false, false, false, true, false, 1);
    var w51 = new WindowSample(14, 100, new Box(400, 10, 502, 110), new Box(400, 10, 502, 110), "Float", true, false, false, false, true, false, 1);
    var ev49 = AutoHideGeometry.EvaluateWindows(monA, capA, w49, [], false, 0, allMons);
    var ev51 = AutoHideGeometry.EvaluateWindows(monA, capA, w51, [], false, 0, allMons);
    Check(!ev49.SmallWindowOccludesCapsule, "F2 小窗覆盖 49% 不触发");
    Check(ev51.SmallWindowOccludesCapsule, "F2 小窗覆盖 51% 满足面积阈值");
    var dwell = new OcclusionDwellTracker(200);
    Check(!dwell.Update(true, 1000, out _), "F2 小窗遮挡 0ms 尚未隐藏");
    Check(!dwell.Update(true, 1150, out _), "F2 小窗遮挡 150ms 尚未隐藏");
    Check(dwell.Update(true, 1200, out _), "F2 小窗遮挡满 200ms 触发隐藏");
    Check(!dwell.Update(false, 1250, out _), "F2 移开后重置计时");

    // 普通最大化：兼容模式不藏，智能模式藏；独立开关可覆盖
    var maxWin = new WindowSample(15, 100, new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), "Editor", true, false, false, Zoomed: true, Captioned: true, false, 1);
    var evMax = AutoHideGeometry.EvaluateWindows(monA, capA, maxWin, [], false, 0, allMons);
    Check(!AutoHideDecisionEngine.Decide(def, false, false, false, 15, 0, evMax, false).ShouldHide, "F2 兼容模式普通最大化不误藏");
    Check(AutoHideDecisionEngine.Decide(smart, false, false, false, 15, 0, evMax, false).ShouldHide, "F2 智能模式普通最大化隐藏");
    Check(AutoHideDecisionEngine.Decide(def with { HideOnMaximized = true }, false, false, false, 15, 0, evMax, false).ShouldHide, "独立开关可单独开启最大化隐藏");
    Check(!AutoHideDecisionEngine.Decide(smart with { HideOnSmallWindowOcclusion = false }, false, false, false, 14, 0, ev51, true).ShouldHide, "独立开关可单独关闭小窗遮挡");
    Check(!AutoHideDecisionEngine.Decide(smart with { Enabled = false }, false, false, false, 15, 0, evMax, true).ShouldHide, "F2 关闭总开关后场景不自动隐藏");
    Check(AutoHideDecisionEngine.Decide(smart with { Enabled = false }, false, inHideList: true, false, 15, 0, evMax, true).ShouldHide, "F2 关闭总开关后程序隐藏名单仍有效");

    // 排除桌面、任务栏、菜单、提示框、最小化、不可见、遮挡和自身
    foreach (var bad in new[]
    {
        new WindowSample(20, 1, new Box(0,0,1000,1000), null, "Progman", true, false, false, false, false, false, 1),
        new WindowSample(21, 1, new Box(0,0,1000,1000), null, "WorkerW", true, false, false, false, false, false, 1),
        new WindowSample(22, 1, new Box(0,0,1000,1000), null, "Shell_TrayWnd", true, false, false, false, false, false, 1),
        new WindowSample(23, 1, new Box(0,0,1000,1000), null, "#32768", true, false, false, false, false, false, 1),
        new WindowSample(24, 1, new Box(0,0,1000,1000), null, "tooltips_class32", true, false, false, false, false, false, 1),
        new WindowSample(25, 1, new Box(0,0,1000,1000), null, "App", true, Iconic: true, false, false, true, false, 1),
        new WindowSample(26, 1, new Box(0,0,1000,1000), null, "App", Visible: false, false, false, false, true, false, 1),
        new WindowSample(27, 1, new Box(0,0,1000,1000), null, "App", true, false, Cloaked: true, false, true, false, 1),
        new WindowSample(28, 1, new Box(0,0,1000,1000), null, "App", true, false, false, false, true, IsSelf: true, 1),
    })
    {
        Check(AutoHideGeometry.IsExcluded(bad), $"F2 排除窗口 {bad.ClassName}#{bad.Handle}");
    }

    // F3: 固定 A 屏时 B 屏全屏不隐藏 A；切到任意屏隐藏；全局演示信号同屏需窗口证据
    var fsB = new WindowSample(30, 200, monB.MonitorRect, monB.MonitorRect, "Game", true, false, false, false, false, false, 2);
    var evFsB = AutoHideGeometry.EvaluateWindows(monA, capA, fsB, [], false, notifyState: 0, allMons);
    Check(!AutoHideDecisionEngine.Decide(smart, false, false, false, 30, 0, evFsB, false).ShouldHide, "F3 仅 B 屏全屏不影响 A 屏");
    Check(AutoHideDecisionEngine.Decide(smart with { Scope = AutoHideScope.AnyScreen }, false, false, false, 30, 0, evFsB, false).ShouldHide, "F3 任意屏模式下 B 屏全屏隐藏 A");
    var evPresentNoA = AutoHideGeometry.EvaluateWindows(monA, capA, null, [], false, notifyState: 3, allMons);
    Check(!AutoHideDecisionEngine.Decide(smart, false, false, false, 0, 0, evPresentNoA, false).ShouldHide, "F3 同屏模式下全局演示信号无本屏证据不误藏");
    Check(AutoHideDecisionEngine.Decide(smart with { Scope = AutoHideScope.AnyScreen }, false, false, false, 0, 0, evPresentNoA, false).ShouldHide, "F3 任意屏模式下全局演示信号隐藏");
    var unplugged = AutoHideGeometry.ResolveMonitor([monA, monB], DisplayPlacementMode.FixedMonitor, @"\\.\DISPLAY9", 2);
    Eq(unplugged?.Handle, 1L, "F3 固定屏拔出时回退主屏");
    var negCap = AutoHideGeometry.CollapsedCapsuleRectPx(monB, 1.5, false, false, 132, 34, 10);
    Check(negCap.Left < 0 && negCap.Right > negCap.Left && negCap.Bottom > negCap.Top, "F3 负坐标 150% DPI 收起胶囊矩形正确");

    // F4: 优先级链 + 名单冲突隐藏优先 + 临时呼出生命周期 + 严格模式强制禁止唤醒
    var conflicts = AutoHideDecisionEngine.FindConflicts(["Chrome", "PotPlayer"], ["chrome", "Game"]);
    Check(conflicts.Count == 1 && conflicts[0].Equals("Chrome", StringComparison.OrdinalIgnoreCase), "F4 检测大小写无关名单冲突");
    var dConflict = AutoHideDecisionEngine.Decide(smart, false, inHideList: true, inShowList: true, 15, overrideHandle: 15, evMax, true);
    Check(dConflict.ShouldHide && dConflict.Reason == HideReason.HideList, "F4 隐藏名单优先于显示名单与临时呼出");
    var dManual = AutoHideDecisionEngine.Decide(smart, manualHide: true, false, inShowList: true, 15, overrideHandle: 15, evMax, true);
    Check(dManual.ShouldHide && dManual.Reason == HideReason.Manual && dManual.ClearOverride, "F4 手动隐藏优先级最高");
    var dOverride = AutoHideDecisionEngine.Decide(smart, false, false, false, 15, overrideHandle: 15, evMax, true);
    Check(!dOverride.ShouldHide && !dOverride.ClearOverride, "F4 临时呼出有效期内显示");
    var dOverrideLeave = AutoHideDecisionEngine.Decide(smart, false, false, false, 15, overrideHandle: 15, new SceneEvidence(false, false, false, false, false, false, 0, false), false);
    Check(!dOverrideLeave.ShouldHide && dOverrideLeave.ClearOverride, "F4 离开隐藏场景时清除临时呼出");
    var dOverrideSwitch = AutoHideDecisionEngine.Decide(smart, false, false, false, 16, overrideHandle: 15, evMax, true);
    Check(dOverrideSwitch.ShouldHide && dOverrideSwitch.ClearOverride, "F4 切换窗口后清除临时呼出");

    var strictWithOptOn = strict with
    {
        AllowVolumeOsdWhenHidden = true,
        AllowBrightnessOsdWhenHidden = true,
        AllowNotificationWhenHidden = true,
        AllowEdgeHoverWhenHidden = true,
        AllowToolTipWhenHidden = true,
    };
    foreach (var src in new[] { WakeSource.VolumeOsd, WakeSource.BrightnessOsd, WakeSource.LockOsd, WakeSource.Notification, WakeSource.EdgeHover, WakeSource.ToolTip })
        Check(!AutoHideDecisionEngine.CanWake(strictWithOptOn, isHidden: true, manualHide: false, src), $"F4 严格模式强制禁止 {src}");
    Check(AutoHideDecisionEngine.CanWake(strictWithOptOn, isHidden: true, manualHide: false, WakeSource.Hotkey), "F4 严格模式仍允许热键");
    Check(!AutoHideDecisionEngine.CanWake(smart with { AllowVolumeOsdWhenHidden = false }, isHidden: true, manualHide: false, WakeSource.VolumeOsd), "F4 智能模式可独立关闭隐藏时音量浮窗");
    Check(AutoHideDecisionEngine.CanWake(smart with { AllowNotificationWhenHidden = true }, isHidden: true, manualHide: false, WakeSource.Notification), "F4 智能模式可独立开启隐藏时通知唤醒");

    // 回归 F2: 互斥分类 — 关闭最大化不得被近全屏/局部遮挡重新命中；关闭近全屏不得被小窗抢回
    var evMaxOnly = AutoHideGeometry.EvaluateWindows(monA, capA, maxWin, [], false, 0, allMons);
    Check(evMaxOnly.MaximizedOnScreen && !evMaxOnly.NearFullscreenOnScreen && !evMaxOnly.SmallWindowOccludesCapsule,
        "F2 最大化窗口互斥分类，不重复标为近全屏/小窗遮挡");
    Check(!AutoHideDecisionEngine.Decide(smart with { HideOnMaximized = false }, false, false, false, 15, 0, evMaxOnly, true).ShouldHide,
        "F2 关闭最大化后不被近全屏或局部遮挡重新命中");
    var evNearOnly = AutoHideGeometry.EvaluateWindows(monA, capA, w96, [], false, 0, allMons);
    Check(evNearOnly.NearFullscreenOnScreen && !evNearOnly.SmallWindowOccludesCapsule,
        "F2 近全屏窗口互斥分类，不重复标为小窗遮挡");
    Check(!AutoHideDecisionEngine.Decide(smart with { HideOnNearFullscreen = false }, false, false, false, 12, 0, evNearOnly, true).ShouldHide,
        "F2 关闭近全屏后不被小窗规则抢回");

    // 回归 F3: 固定 A 屏兼容模式，B 全屏 + 演示信号 4，A 仅普通小窗覆盖胶囊 -> A 不误藏
    var evPresentSmallA = AutoHideGeometry.EvaluateWindows(monA, capA, w51, [fsB], false, notifyState: 4, allMons);
    Check(!evPresentSmallA.HasWindowEvidenceOnIslandScreen, "F3 仅小窗遮挡胶囊不算同屏全屏演示证据");
    Check(!AutoHideDecisionEngine.Decide(def, false, false, false, 14, 0, evPresentSmallA, true).ShouldHide,
        "F3 兼容模式 A 仅小窗+B 全屏演示信号 4 时 A 不误藏");

    // 回归 F2: 桌面/菜单/切窗浮层在前台时，背景最大化/全屏窗口不触发隐藏
    var desktopFg = new WindowSample(99, 1, monA.MonitorRect, monA.MonitorRect, "Progman", true, false, false, false, false, false, 1);
    var evDeskBgMax = AutoHideGeometry.EvaluateWindows(monA, capA, desktopFg, [maxWin], false, 0, allMons);
    Check(!evDeskBgMax.MaximizedOnScreen && !evDeskBgMax.FullscreenOnScreen, "F2 桌面在前台时不将背景最大化窗口误判为活动窗口");
    var fsA = new WindowSample(21, 2, monA.MonitorRect, monA.MonitorRect, "Chrome_WidgetWin_1", true, false, false, false, false, false, 1);
    var evFsAFg = AutoHideGeometry.EvaluateWindows(monA, capA, fsA, [], false, 0, allMons);
    Check(evFsAFg.FullscreenOnScreen, "F2 普通全屏前台识别为同屏全屏");
    var switcherFg = new WindowSample(98, 1, monA.MonitorRect, monA.MonitorRect, "XamlExplorerHostIslandWindow", true, false, false, false, false, false, 1);
    var evSwitchBgFs = AutoHideGeometry.EvaluateWindows(monA, capA, switcherFg, [fsA], false, 0, allMons);
    Check(!evSwitchBgFs.FullscreenOnScreen && !evSwitchBgFs.MaximizedOnScreen && !evSwitchBgFs.NearFullscreenOnScreen && !evSwitchBgFs.SmallWindowOccludesCapsule,
        "F2 切窗浮层在前台时不将背景全屏/最大化窗口当作活动窗口");

    // 回归 F2: 遮挡窗口直接切换为新窗口时重置 dwell 计时
    var dwellSwitch = new OcclusionDwellTracker(200);
    Check(!dwellSwitch.Update(true, 100, 1000, out _), "F2 窗口 100 开始遮挡");
    Check(!dwellSwitch.Update(true, 100, 1150, out _), "F2 窗口 100 遮挡 150ms");
    Check(!dwellSwitch.Update(true, 200, 1200, out _), "F2 切换至新窗口 200 时重置 dwell 计时");
    Check(dwellSwitch.Update(true, 200, 1400, out _), "F2 新窗口 200 遮挡满 200ms 后触发");
}

Console.WriteLine($"{passed} 项通过，{failed} 项失败");
if (failed > 0) return 1;
Console.WriteLine("SELFTEST_OK");
return 0;

/// <summary>按命令回放的假 IMAP 服务器（内存流）。</summary>
sealed class FakeImap : Stream
{
    private readonly MemoryStream _out = new();
    private readonly StringBuilder _in = new();
    public readonly List<string> Commands = [];
    public bool NewMail, RejectLogin;

    public FakeImap() => Emit("* OK [CAPABILITY IMAP4rev1 ID] ready\r\n");

    private void Emit(string s)
    {
        var pos = _out.Position;
        _out.Seek(0, SeekOrigin.End);
        var b = Encoding.Latin1.GetBytes(s);
        _out.Write(b);
        _out.Position = pos;
    }

    private void Handle(string line)
    {
        var sp = line.IndexOf(' ');
        var tag = line[..sp]; var cmd = line[(sp + 1)..];
        Commands.Add(cmd);
        if (cmd.StartsWith("LOGIN"))
        {
            Emit(RejectLogin ? $"{tag} NO [AUTHENTICATIONFAILED] Invalid credentials\r\n" : $"{tag} OK LOGIN completed\r\n");
        }
        else if (cmd == "CAPABILITY") Emit($"* CAPABILITY IMAP4rev1 ID IDLE\r\n{tag} OK done\r\n");
        else if (cmd.StartsWith("ID ")) Emit($"* ID NIL\r\n{tag} OK ID completed\r\n");
        else if (cmd == "EXAMINE INBOX") Emit($"* 41 EXISTS\r\n* OK [UIDVALIDITY 1711] UIDs valid\r\n{tag} OK [READ-ONLY] EXAMINE completed\r\n");
        else if (cmd == "UID SEARCH ALL") Emit($"* SEARCH 1 2 3 40 41\r\n{tag} OK done\r\n");
        else if (cmd.StartsWith("UID SEARCH UID ")) Emit((NewMail ? "* SEARCH 42\r\n" : "* SEARCH 41\r\n") + $"{tag} OK done\r\n");
        else if (cmd == "NOOP") Emit((NewMail ? "* 42 EXISTS\r\n" : "") + $"{tag} OK NOOP\r\n");
        else if (cmd.StartsWith("UID FETCH 42"))
        {
            var head = "From: =?UTF-8?B?5p+Q5bmz5Y+w?= <no-reply@example.com>\r\nSubject: =?UTF-8?B?44CQ5p+Q5bmz5Y+w44CR55m75b2V6aqM6K+B?=\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n";
            var body = Convert.ToBase64String(Encoding.UTF8.GetBytes("您正在登录，验证码：730144，10 分钟内有效。如非本人操作请忽略。")) + "\r\n";
            Emit($"* 42 FETCH (UID 42 INTERNALDATE \"26-Nov-2026 20:30:05 +0800\" BODY[HEADER] {{{Encoding.Latin1.GetByteCount(head)}}}\r\n{head} BODY[TEXT]<0> {{{body.Length}}}\r\n{body})\r\n{tag} OK FETCH completed\r\n");
        }
        else if (cmd == "LOGOUT") Emit($"* BYE\r\n{tag} OK LOGOUT\r\n");
        else Emit($"{tag} BAD unknown\r\n");
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        _in.Append(Encoding.UTF8.GetString(buffer, offset, count));
        int nl;
        while ((nl = _in.ToString().IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
        {
            var line = _in.ToString(0, nl);
            _in.Remove(0, nl + 2);
            Handle(line);
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => _out.Read(buffer, offset, count);
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

sealed class FakeWorkBuddyClient : IWorkBuddyClient
{
    public List<WorkBuddyObservation> Reads { get; init; } = [];
    public WorkBuddyClaimResult ClaimResult { get; init; } = new(WorkBuddyClaimOutcome.SuccessConfirmed, true);
    public bool Enabled { get; set; } = true;
    public bool DisableAfterRead { get; init; }
    public int ReadCalls { get; private set; }
    public int ClaimCalls { get; private set; }
    private int _idx;

    public bool IsEnabled() => Enabled;

    public WorkBuddyObservation ReadToday(CancellationToken ct)
    {
        ReadCalls++;
        if (DisableAfterRead) Enabled = false;
        if (Reads.Count == 0) return new(WorkBuddyProbeStatus.Ambiguous);
        return Reads[Math.Min(_idx++, Reads.Count - 1)];
    }

    public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct)
    {
        if (ClaimResult.Invoked) ClaimCalls++;
        return ClaimResult;
    }
}

sealed class SpyWorkBuddyClient(IWorkBuddyClient inner) : IWorkBuddyClient
{
    public int ReadCount { get; private set; }
    public int ClaimCount { get; private set; }
    public bool IsEnabled() => inner.IsEnabled();
    public WorkBuddyObservation ReadToday(CancellationToken ct) { ReadCount++; return inner.ReadToday(ct); }
    public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct) { ClaimCount++; return inner.ClaimOnce(expectedAccountTag, ct); }
}

sealed class MemoryWorkBuddyCredentialStore(WorkBuddySilentCredential? initial = null) : IWorkBuddyCredentialStore
{
    private readonly object _gate = new();
    private WorkBuddySilentCredential? _cred = initial?.Clone();
    public int SaveCount { get; private set; }

    public WorkBuddySilentCredential? Current { get { lock (_gate) return _cred?.Clone(); } }

    public WorkBuddyCredentialLoadResult Load()
    {
        lock (_gate)
        {
            return _cred == null
                ? new(WorkBuddyCredentialLoadStatus.None, null)
                : new(WorkBuddyCredentialLoadStatus.Ok, _cred.Clone());
        }
    }

    public bool TrySave(WorkBuddySilentCredential credential, out string? error)
    {
        lock (_gate)
        {
            error = null;
            _cred = credential.Clone();
            SaveCount++;
            return true;
        }
    }

    public LogoutOutcome Clear(IEnumerable<string> knownCredentialIds)
    {
        lock (_gate)
        {
            _cred = null;
            return LogoutOutcome.Removed;
        }
    }
}

sealed class StubSilentHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _fn;

    public StubSilentHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> fn)
        => _fn = (req, _) => fn(req);

    public StubSilentHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn)
        => _fn = fn;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => _fn(request, cancellationToken);

    public static HttpResponseMessage Json(int status, string json) =>
        new((System.Net.HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

sealed class FakePortableStartupEnv(string exePath, string dataDir, string startupDir) : IPortableStartupEnv
{
    public string ExePath { get; } = exePath;
    public string DataDir { get; } = dataDir;
    public string? StartupFolderPath { get; set; } = startupDir;
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> TextFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PortableShortcutInfo> Shortcuts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, byte[]> StartupApproved { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DenyShortcutWrite { get; set; }
    public bool DenyShortcutRead { get; set; }
    public bool DenyConfigRead { get; set; }
    public bool DenyConfigWrite { get; set; }
    public bool DenyApprovedRead { get; set; }
    public bool IgnoreShortcutDelete { get; set; }
    public Func<PortableShortcutInfo, PortableShortcutInfo>? OnWriteShortcut { get; set; }

    public FakePortableStartupEnv WithNewLocation(string newExe, string newDataDir) => new FakePortableStartupEnv(newExe, newDataDir, StartupFolderPath!)
    {
        Files = { },
    }.Also(f =>
    {
        foreach (var file in Files) f.Files.Add(file);
        foreach (var kv in Shortcuts) f.Shortcuts[kv.Key] = kv.Value;
        foreach (var kv in StartupApproved) f.StartupApproved[kv.Key] = kv.Value;
    });

    public void CopyConfigFrom(FakePortableStartupEnv other)
    {
        foreach (var kv in other.TextFiles)
        {
            if (kv.Key.StartsWith(other.DataDir, StringComparison.OrdinalIgnoreCase))
            {
                var rel = kv.Key[other.DataDir.Length..].TrimStart('\\', '/');
                TextFiles[Path.Combine(DataDir, rel)] = kv.Value;
            }
        }
    }

    public bool FileExists(string path) => Files.Contains(path);
    public bool DirectoryExists(string path) => true;
    public string? ReadFile(string path)
    {
        if (DenyConfigRead && path.EndsWith(PortableAutostartPolicy.ConfigFileName, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("simulated config read denied");
        return TextFiles.TryGetValue(path, out var v) ? v : null;
    }
    public void WriteFile(string path, string content)
    {
        if (DenyConfigWrite && path.EndsWith(PortableAutostartPolicy.ConfigFileName, StringComparison.OrdinalIgnoreCase))
            throw new IOException("simulated config write denied");
        TextFiles[path] = content;
    }
    public void DeleteFile(string path)
    {
        TextFiles.Remove(path);
        if (!(IgnoreShortcutDelete && Shortcuts.ContainsKey(path))) Shortcuts.Remove(path);
    }
    public PortableShortcutInfo? ReadShortcut(string shortcutPath)
    {
        if (DenyShortcutRead) throw new UnauthorizedAccessException("simulated read denied");
        return Shortcuts.TryGetValue(shortcutPath, out var v) ? v : null;
    }
    public void WriteShortcut(PortableShortcutInfo info)
    {
        if (DenyShortcutWrite) throw new UnauthorizedAccessException("simulated write denied");
        Shortcuts[info.ShortcutPath] = OnWriteShortcut?.Invoke(info) ?? info;
    }
    public bool? IsSystemDisabled(string shortcutFileName)
    {
        if (DenyApprovedRead) throw new UnauthorizedAccessException("simulated StartupApproved read denied");
        return StartupApproved.TryGetValue(shortcutFileName, out var b) ? PortableAutostartPolicy.ParseStartupApproved(b) : null;
    }
    public void Log(string msg) { }
}

static class FakeEnvExt
{
    public static T Also<T>(this T obj, Action<T> action) { action(obj); return obj; }
}

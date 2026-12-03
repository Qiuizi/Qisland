using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Qisland.Core;

public enum FeedbackTopic { Plugin, Install, Security }

public sealed record PackageFileEntry(string RelativePath, long SizeBytes, string Sha256, string Role);

public sealed record ExcludedPackageItem(string Name, string Reason);

public sealed record ExportInspection(
    bool Ok,
    PluginManifest Manifest,
    IReadOnlyList<PackageFileEntry> IncludedFiles,
    IReadOnlyList<ExcludedPackageItem> ExcludedItems,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> PermissionsSummary,
    string SanitizedManifestJson);

public sealed record ExportResult(bool Ok, string Message, string ZipPath, string Sha256, ExportInspection Inspection);

public sealed record DraftMetadataEdits(
    string Id,
    string Name,
    string Version,
    string Author,
    string Description,
    string Icon,
    string Accent,
    string Category,
    IReadOnlyDictionary<string, string>? ConfigDefaults = null);

/// <summary>
/// 插件工坊核心逻辑（不依赖 WPF）：
/// · 从已有 L2 卡片 / 模板复制派生，生成新 ID 并保留 derived_from 模板来源；
/// · 可视化修改名称、版本、作者、简介、图标、颜色与参数默认值；
/// · 导出前审查包内容：自动排除个人配置、.market.json、凭据和本机绝对路径，生成可复现 ZIP 与 SHA-256；
/// · 构造中文投稿表单与带 ID / 版本的反馈分流链接。
/// </summary>
public static class PluginAuthoring
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions LenientDoc = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = CardLimits.MaxJsonDepth,
    };

    private static readonly Regex LocalPathRx = new(
        @"[A-Za-z]:\\Users\\(?!x\\|<|%|你)|[D-Zd-z]:\\[^\s""'<>|*?]+\\|/home/[A-Za-z0-9_.-]+/|/Users/[A-Za-z0-9_.-]+/|\\\\wsl",
        RegexOptions.CultureInvariant);

    private static readonly (Regex Rx, string Label)[] SecretPatterns =
    [
        (new(@"ghp_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant), "GitHub PAT (ghp_)"),
        (new(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant), "GitHub Fine-Grained Token"),
        (new(@"sk-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant), "API Key (sk-...)"),
        (new(@"AKIA[0-9A-Z]{16}", RegexOptions.CultureInvariant), "AWS Access Key"),
        (new(@"(?i)\bBearer\s+[A-Za-z0-9._\-]{12,}", RegexOptions.CultureInvariant), "Bearer 令牌"),
        (new(@"(?i)api-token\.txt", RegexOptions.CultureInvariant), "api-token.txt 引用"),
        (new(@"(?i)""?(?:authorization|cookie|set-cookie|x-qisland-token|x-winislands-token|api[_-]?key|secret|password)""?\s*[:=]\s*""[^""\r\n]{4,}""", RegexOptions.CultureInvariant), "敏感请求头或凭据字段"),
    ];

    private static readonly string[] IgnoredDirNames = [".git", "fixtures", "node_modules", "__pycache__", ".vs", "bin", "obj"];
    private static readonly string[] IgnoredExtensions = [".bak", ".tmp", ".user", ".pyc", ".log"];
    private static readonly HashSet<string> ReviewableSourceExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".cmd", ".bat", ".py", ".cs", ".rs", ".js", ".ts", ".mjs", ".cjs", ".sh"
    };
    private static readonly HashSet<string> TextInspectExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".md", ".txt", ".ps1", ".cmd", ".bat", ".py", ".cs", ".rs", ".js", ".ts", ".mjs", ".cjs", ".yml", ".yaml", ".sh", ""
    };

    public static string SuggestCloneId(string sourceId, IReadOnlyCollection<string>? existingIds = null, IReadOnlyCollection<string>? reservedIds = null)
    {
        var stem = new string(sourceId.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-').ToArray()).Trim('.', '-', '_');
        if (stem.Length == 0 || !char.IsLetterOrDigit(stem[0])) stem = "my-card";
        if (stem.Length > 48) stem = stem[..48].TrimEnd('.', '-', '_');
        var baseId = stem.EndsWith("-diy", StringComparison.OrdinalIgnoreCase) ? stem : stem + "-diy";
        bool Taken(string cand) =>
            (existingIds != null && existingIds.Contains(cand, StringComparer.OrdinalIgnoreCase))
            || (reservedIds != null && reservedIds.Contains(cand, StringComparer.OrdinalIgnoreCase));
        if (!Taken(baseId)) return baseId;
        for (var i = 2; i < 1000; i++)
        {
            var cand = $"{baseId}-{i}";
            if (cand.Length <= 64 && !Taken(cand)) return cand;
        }
        return "diy-" + Guid.NewGuid().ToString("N")[..8];
    }

    /// <summary>从已有 L2 卡片 / 模板复制派生出新草稿：赋予新 ID 并保留 derived_from 模板来源。</summary>
    public static string CloneAsNew(
        string sourceManifestJson,
        string? newId = null,
        string? newName = null,
        string? newAuthor = null,
        IReadOnlyCollection<string>? existingIds = null,
        IReadOnlyCollection<string>? reservedIds = null)
    {
        var src = PluginManifest.Parse(sourceManifestJson);
        if (!src.IsValid) throw new InvalidOperationException("原插件清单无效：" + string.Join("；", src.Errors));
        if (src.Tier != PluginTier.Declarative) throw new InvalidOperationException("只有 L2 安全卡片支持一键复制修改");

        var root = JsonNode.Parse(sourceManifestJson, documentOptions: LenientDoc)?.AsObject()
            ?? throw new InvalidOperationException("plugin.json 根节点必须是对象");

        var id = string.IsNullOrWhiteSpace(newId) ? SuggestCloneId(src.Id, existingIds, reservedIds) : newId.Trim();
        if (!PluginManifest.IdRx.IsMatch(id)) throw new InvalidOperationException("新插件 ID 格式不合法");
        if (reservedIds != null && reservedIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"不能使用官方保留 ID：{id}");

        var name = string.IsNullOrWhiteSpace(newName) ? PluginManifest.Clean(src.Name + "（自定义）", 40) : PluginManifest.Clean(newName, 40);
        if (name.Length == 0) name = id;
        var author = string.IsNullOrWhiteSpace(newAuthor) ? "社区作者" : PluginManifest.Clean(newAuthor, 40);

        root["id"] = id;
        root["name"] = name;
        root["version"] = "1.0.0";
        root["author"] = author;
        root["origin"] = "community";
        root.Remove("is_template");
        root.Remove("template");
        root.Remove("maintainer");

        var prov = new JsonObject { ["id"] = src.Id };
        if (src.Version.Length > 0) prov["version"] = src.Version;
        if (src.Name.Length > 0) prov["name"] = src.Name;
        root["derived_from"] = prov;

        return root.ToJsonString(PrettyJson).Replace("\r\n", "\n") + "\n";
    }

    /// <summary>可视化修改基础信息与 config_schema 参数默认值，不破坏 sources 和 card。</summary>
    public static string ApplyEdits(string manifestJson, DraftMetadataEdits edits)
    {
        var root = JsonNode.Parse(manifestJson, documentOptions: LenientDoc)?.AsObject()
            ?? throw new InvalidOperationException("plugin.json 根节点必须是对象");

        root["id"] = edits.Id.Trim();
        root["name"] = PluginManifest.Clean(edits.Name, 40);
        root["version"] = PluginManifest.Clean(edits.Version, 24);
        root["author"] = PluginManifest.Clean(edits.Author, 40);
        root["description"] = PluginManifest.Clean(edits.Description, 200);
        if (!string.IsNullOrWhiteSpace(edits.Icon)) root["icon"] = PluginManifest.Clean(edits.Icon, 8);
        if (!string.IsNullOrWhiteSpace(edits.Accent)) root["accent"] = edits.Accent.Trim();
        if (!string.IsNullOrWhiteSpace(edits.Category)) root["category"] = edits.Category.Trim().ToLowerInvariant();

        if (edits.ConfigDefaults != null && root["config_schema"] is JsonArray schema)
        {
            foreach (var item in schema)
            {
                if (item is not JsonObject obj) continue;
                var key = obj["key"]?.GetValue<string>();
                if (key == null || !edits.ConfigDefaults.TryGetValue(key, out var val)) continue;
                var type = (obj["type"]?.GetValue<string>() ?? "text").ToLowerInvariant();
                if (type == "number" && double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num))
                    obj["default"] = num;
                else
                    obj["default"] = val;
            }
        }
        return root.ToJsonString(PrettyJson).Replace("\r\n", "\n") + "\n";
    }

    /// <summary>安全检查单段文本是否泄露本机绝对路径或凭据。</summary>
    public static void ScanSensitiveText(string label, string text, List<string> errors)
    {
        var clean = text ?? "";
        var pathMatch = LocalPathRx.Match(clean);
        if (pathMatch.Success) errors.Add($"{label} 包含本机绝对路径（{pathMatch.Value}），导出前请改成相对路径或占位符");
        foreach (var (rx, what) in SecretPatterns)
        {
            if (rx.IsMatch(clean)) errors.Add($"{label} 疑似包含凭据或敏感信息（{what}），已阻止导出");
        }
    }

    /// <summary>从磁盘插件目录审查打包内容（不执行任何 L3 程序），返回详细审查报告。</summary>
    public static ExportInspection InspectDirectory(string dir, IReadOnlyCollection<string>? forbiddenIds = null)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var included = new List<PackageFileEntry>();
        var excluded = new List<ExcludedPackageItem>
        {
            new("plugins-state.json（用户个人配置与本机数据源授权）", "仅保存在本机，永不写入导出包"),
            new(".market.json（市场安装回执）", "本机安装记录，自动排除"),
        };

        var manifestPath = Path.Combine(dir, "plugin.json");
        if (!File.Exists(manifestPath))
        {
            errors.Add("找不到 plugin.json");
            return new ExportInspection(false, PluginManifest.Parse(""), included, excluded, errors, warnings, [], "");
        }

        var rawBytes = File.ReadAllBytes(manifestPath);
        if (rawBytes.Length > CardLimits.MaxManifestBytes) errors.Add("plugin.json 超过 64 KiB");
        var rawText = Encoding.UTF8.GetString(MarketTrust.Canonical(rawBytes));
        var manifest = PluginManifest.Parse(rawText);
        if (!manifest.IsValid) errors.AddRange(manifest.Errors);
        if (forbiddenIds != null && forbiddenIds.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase))
            errors.Add($"不能占用官方插件 ID「{manifest.Id}」，请先在「复制并修改」中更换新 ID");
        if (manifest.Version.Length == 0 || !SemVer.IsValid(manifest.Version))
            errors.Add("version 必填且需为语义化版本号（如 1.0.0）");
        if (manifest.Author.Length == 0) warnings.Add("建议填写 author（作者名）");
        if (manifest.Description.Length == 0) warnings.Add("建议填写 description（一句话介绍功能和数据来源）");

        var sanitizedManifest = NormalizeJsonText(rawText);
        ScanSensitiveText("plugin.json", sanitizedManifest, errors);

        var rootFull = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var hasReviewableSource = false;
        long totalBytes = 0;

        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = full[rootFull.Length..].Replace('\\', '/');
            var parts = rel.Split('/');

            if (rel.Equals(".market.json", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.Equals("plugins-state.json", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("market-sources.json", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("ai-settings.json", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("api-token.txt", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("approval-key.txt", StringComparison.OrdinalIgnoreCase))
            {
                excluded.Add(new ExcludedPackageItem(rel, "本机运行状态或本地凭据文件，自动排除"));
                continue;
            }
            if (rel.Equals("TESTING.md", StringComparison.OrdinalIgnoreCase)) { excluded.Add(new ExcludedPackageItem(rel, "本地测试文档，自动排除")); continue; }
            if (parts.Any(p => IgnoredDirNames.Contains(p, StringComparer.OrdinalIgnoreCase) || p.StartsWith('.')))
            {
                excluded.Add(new ExcludedPackageItem(rel, "开发/隐藏目录文件，自动排除"));
                continue;
            }
            var ext = Path.GetExtension(rel);
            var fileName = Path.GetFileName(rel);
            if (IgnoredExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) || fileName.EndsWith(".user.json", StringComparison.OrdinalIgnoreCase) || fileName.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase))
            {
                excluded.Add(new ExcludedPackageItem(rel, "本机临时/个人文件，自动排除"));
                continue;
            }

            if (manifest.Tier == PluginTier.Declarative && !rel.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)
                && !rel.Equals("README.md", StringComparison.OrdinalIgnoreCase)
                && !rel.Equals("LICENSE", StringComparison.OrdinalIgnoreCase)
                && !rel.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase))
            {
                if (ReviewableSourceExt.Contains(ext) || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"L2 安全卡片不允许附带代码或可执行文件：{rel}");
                    continue;
                }
            }

            var bytes = rel.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)
                ? Encoding.UTF8.GetBytes(sanitizedManifest)
                : File.ReadAllBytes(full);

            totalBytes += bytes.Length;
            if (included.Count >= 200) { errors.Add("打包文件数超过 200 个上限"); break; }
            if (totalBytes > 64L * 1024 * 1024) { errors.Add("打包文件总大小超过 64 MB 上限"); break; }

            var role = rel.Equals("plugin.json", StringComparison.OrdinalIgnoreCase) ? "清单"
                : rel.Equals(manifest.Entry.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) ? "L3 入口程序"
                : rel.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) ? "许可协议"
                : rel.Equals("README.md", StringComparison.OrdinalIgnoreCase) ? "说明文档"
                : ReviewableSourceExt.Contains(ext) ? "可审查源码"
                : "资源文件";

            if (ReviewableSourceExt.Contains(ext)) hasReviewableSource = true;
            if (!rel.Equals("plugin.json", StringComparison.OrdinalIgnoreCase) && TextInspectExt.Contains(ext) && bytes.Length <= 512 * 1024)
            {
                try
                {
                    var content = Encoding.UTF8.GetString(bytes);
                    ScanSensitiveText(rel, content, errors);
                }
                catch { /* 非文本跳过扫描 */ }
            }

            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            included.Add(new PackageFileEntry(rel, bytes.Length, sha, role));
        }

        if (manifest.Tier == PluginTier.Process)
        {
            var entryRel = manifest.Entry.Replace('\\', '/');
            var entryItem = included.FirstOrDefault(f => f.RelativePath.Equals(entryRel, StringComparison.OrdinalIgnoreCase));
            if (entryItem == null) errors.Add($"L3 高级插件缺少入口文件：{manifest.Entry}");
            else
            {
                if (manifest.Sha256.Length > 0 && !string.Equals(manifest.Sha256, entryItem.Sha256, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"入口文件 {entryRel} 的 SHA-256 与 plugin.json 中声明的不一致");
                if (!hasReviewableSource)
                    errors.Add("L3 高级插件投稿必须包含可审查源码（如 .ps1/.py/.cs/.rs 等，不能只提交无源码的二进制）");
            }
        }

        if (manifest.LocalSources.Count > 0)
            warnings.Add("插件声明了本机数据源，投稿社区市场时请确保配套程序源码或使用说明清晰可复现");

        var perms = BuildPermissionsSummary(manifest);
        return new ExportInspection(errors.Count == 0, manifest, included, excluded, errors, warnings, perms, sanitizedManifest);
    }

    public static ExportResult ExportZip(string dir, string destZipPath, IReadOnlyCollection<string>? forbiddenIds = null)
    {
        var report = InspectDirectory(dir, forbiddenIds);
        if (!report.Ok)
            return new ExportResult(false, "导出检查未通过：\n· " + string.Join("\n· ", report.Errors), destZipPath, "", report);

        var id = report.Manifest.Id;
        var outDir = Path.GetDirectoryName(Path.GetFullPath(destZipPath));
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        var tmp = destZipPath + ".tmp-" + Guid.NewGuid().ToString("N")[..6];
        try
        {
            using (var fs = File.Create(tmp))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var item in report.IncludedFiles)
                {
                    var entryName = $"{id}/{item.RelativePath}";
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    var bytes = item.RelativePath.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)
                        ? Encoding.UTF8.GetBytes(report.SanitizedManifestJson)
                        : File.ReadAllBytes(Path.Combine(dir, item.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    using var w = entry.Open();
                    w.Write(bytes);
                }
            }
            File.Move(tmp, destZipPath, overwrite: true);
            var sha = MarketTrust.PackageSha256(File.ReadAllBytes(destZipPath));
            return new ExportResult(true, $"已导出安全 ZIP 包（{report.IncludedFiles.Count} 个文件，SHA-256 {sha[..12]}…）", destZipPath, sha, report);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return new ExportResult(false, "打包失败：" + ex.Message, destZipPath, "", report);
        }
    }

    public static IReadOnlyList<string> BuildPermissionsSummary(PluginManifest m)
    {
        var list = new List<string>();
        if (m.Tier == PluginTier.Process)
            list.Add($"L3 高级插件 · 运行本机入口 {m.Entry}（未沙箱）");
        else
            list.Add("L2 安全卡片 · 纯 JSON（不执行代码）");
        if (m.Domains.Count == 0 && m.LocalSources.Count == 0 && m.Tier == PluginTier.Declarative)
            list.Add("不联网（完全本机计算）");
        foreach (var d in m.Domains) list.Add("HTTPS 只读域名：" + d);
        foreach (var l in m.LocalSources) list.Add("本机数据源（需用户逐项授权）：" + l);
        if (m.DerivedFrom is { } df) list.Add($"派生自模板：{df.Id}" + (df.Version.Length > 0 ? $" v{df.Version}" : ""));
        return list;
    }

    private static string NormalizeJsonText(string text)
    {
        try
        {
            var node = JsonNode.Parse(text, documentOptions: LenientDoc);
            return node != null ? node.ToJsonString(PrettyJson).Replace("\r\n", "\n") + "\n" : text.Replace("\r\n", "\n");
        }
        catch
        {
            return text.Replace("\r\n", "\n");
        }
    }
}

/// <summary>中文投稿与带 ID / 版本的反馈分流链接生成器。</summary>
public static class MarketLinks
{
    public const string DefaultRepo = MarketSources.OfficialRepo;

    public static string BuildSubmissionSummary(PluginManifest m, string packageSha256, ExportInspection? inspection = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"插件 ID：{m.Id}");
        sb.AppendLine($"插件名称：{m.Name}");
        sb.AppendLine($"插件版本：{m.Version}");
        sb.AppendLine($"插件分级：{(m.Tier == PluginTier.Process ? "L3 高级插件（含可审查源码）" : "L2 安全卡片（纯 JSON）")}");
        sb.AppendLine($"所属分类：{(string.IsNullOrEmpty(m.Category) ? "productivity" : m.Category)}");
        sb.AppendLine($"运行方式：{(m.UsageMode == "companion" ? "需要配套程序产生事件" : "安装即可用")}");
        if (m.DerivedFrom is { } df) sb.AppendLine($"模板来源：{df.Id}{(df.Version.Length > 0 ? " v" + df.Version : "")}");
        sb.AppendLine($"压缩包 SHA-256：{packageSha256}");
        sb.AppendLine($"权限清单：{string.Join("；", PluginAuthoring.BuildPermissionsSummary(m))}");
        if (inspection != null)
            sb.AppendLine($"包内文件：{string.Join("、", inspection.IncludedFiles.Select(f => f.RelativePath))}");
        return sb.ToString().TrimEnd();
    }

    public static string BuildSubmissionIssueUrl(string repo, PluginManifest m, string packageSha256)
    {
        repo = string.IsNullOrWhiteSpace(repo) ? DefaultRepo : repo.Trim().Trim('/');
        var title = $"[插件投稿] {m.Name} ({m.Id} v{m.Version})";
        var perms = string.Join("；", PluginAuthoring.BuildPermissionsSummary(m));
        var cat = string.IsNullOrEmpty(m.Category) ? "productivity" : m.Category;
        var tierOption = m.Tier == PluginTier.Process
            ? "process (L3 高级插件，含可审查源码与入口程序)"
            : "declarative (L2 安全卡片，纯 JSON)";
        var usageOption = string.Equals(m.UsageMode, "companion", StringComparison.OrdinalIgnoreCase)
            ? "companion (需要配套程序产生事件)"
            : "standalone (安装即可用)";
        var q = new List<string>
        {
            "template=plugin-submission.yml",
            "title=" + Uri.EscapeDataString(title),
            "plugin_id=" + Uri.EscapeDataString(m.Id),
            "plugin_version=" + Uri.EscapeDataString(m.Version),
            "plugin_tier=" + Uri.EscapeDataString(tierOption),
            "plugin_category=" + Uri.EscapeDataString(cat),
            "usage_mode=" + Uri.EscapeDataString(usageOption),
            "derived_from=" + Uri.EscapeDataString(m.DerivedFrom?.Id ?? "无（原创）"),
            "package_sha256=" + Uri.EscapeDataString(packageSha256),
            "permissions=" + Uri.EscapeDataString(perms),
            "description=" + Uri.EscapeDataString(m.Description),
        };
        return $"https://github.com/{repo}/issues/new?{string.Join("&", q)}";
    }

    public static string BuildPrGuideUrl(string repo)
    {
        repo = string.IsNullOrWhiteSpace(repo) ? DefaultRepo : repo.Trim().Trim('/');
        return $"https://github.com/{repo}/blob/main/README.md";
    }

    public static string BuildFeedbackDraft(
        FeedbackTopic topic,
        string pluginId,
        string pluginName,
        string pluginVersion,
        string appVersion,
        string originLabel,
        string? maintainer = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"插件：{pluginName}");
        sb.AppendLine($"插件 ID：{pluginId}");
        sb.AppendLine($"插件版本：{pluginVersion}");
        sb.AppendLine($"插件来源：{originLabel}");
        if (!string.IsNullOrWhiteSpace(maintainer)) sb.AppendLine($"登记维护者：@{maintainer}");
        sb.AppendLine($"Qisland 版本：{appVersion}");
        sb.AppendLine();
        if (topic == FeedbackTopic.Security)
        {
            sb.AppendLine("## 安全或隐私问题");
            sb.AppendLine("- 问题现象与涉及的域名/数据：");
            sb.AppendLine("- 复现步骤：");
        }
        else if (topic == FeedbackTopic.Install)
        {
            sb.AppendLine("## 安装 / 更新异常说明");
            sb.AppendLine("- 操作步骤（市场安装 / 更新 / 导入）：");
            sb.AppendLine("- 报错文案或现象：");
        }
        else
        {
            sb.AppendLine("## 问题描述或建议");
            sb.AppendLine("- 期望效果：");
            sb.AppendLine("- 实际效果 / 复现步骤：");
        }
        return sb.ToString().TrimEnd();
    }

    public static string BuildFeedbackUrl(
        string repo,
        FeedbackTopic topic,
        string pluginId,
        string pluginName,
        string pluginVersion,
        string appVersion,
        string originLabel,
        string? maintainer = null)
    {
        repo = string.IsNullOrWhiteSpace(repo) ? DefaultRepo : repo.Trim().Trim('/');
        if (topic == FeedbackTopic.Security)
            return $"https://github.com/{repo}/security/advisories/new";

        var prefix = topic == FeedbackTopic.Install ? "[安装与更新]" : "[功能反馈]";
        var title = $"{prefix} {pluginName} ({pluginId} v{pluginVersion})";
        var draft = BuildFeedbackDraft(topic, pluginId, pluginName, pluginVersion, appVersion, originLabel, maintainer);
        var topicOption = topic == FeedbackTopic.Install
            ? "市场下载 / 安装 / 索引更新异常（联系平台仓库维护者）"
            : "功能问题或建议（转插件维护者）";
        return $"https://github.com/{repo}/issues/new?template=plugin-feedback.yml&title={Uri.EscapeDataString(title)}&plugin_id={Uri.EscapeDataString(pluginId)}&plugin_version={Uri.EscapeDataString(pluginVersion)}&topic={Uri.EscapeDataString(topicOption)}&body={Uri.EscapeDataString(draft)}";
    }
}

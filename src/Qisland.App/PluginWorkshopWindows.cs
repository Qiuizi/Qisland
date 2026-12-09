using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Qisland.App.Design;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 插件创作工坊：可视化选择模板 / 复制 L2 卡片、修改名称与参数默认配置、实时预览效果、试拉真实数据、仅自用保存或打开导出投稿窗。
/// </summary>
internal sealed class PluginWorkshopWindow : Window
{
    private readonly PluginHost _host;
    private readonly string[] _existingIds;
    private readonly Action? _onSaved;
    private string? _editingExistingId;
    private string? _assetSourceDir;
    private string _manifestJson;
    private bool _showRawJson;
    private string _status = "";
    private bool _statusBad;
    private bool _fetching;
    private readonly Dictionary<string, string> _configDraft = new(StringComparer.OrdinalIgnoreCase);

    private TextBox _idBox = null!;
    private TextBox _nameBox = null!;
    private TextBox _verBox = null!;
    private TextBox _authorBox = null!;
    private TextBox _descBox = null!;
    private TextBox _iconBox = null!;
    private TextBox _accentBox = null!;
    private ComboBox _catBox = null!;
    private TextBox? _rawBox;
    private StackPanel _configHost = null!;
    private Border _previewFrame = null!;
    private TextBlock _previewMeta = null!;
    private TextBlock _statusText = null!;
    private Border _provenanceBar = null!;
    private WrapPanel _permBar = null!;
    private bool _suppressUiEvents;

    private CardView? _liveView;

    internal PluginWorkshopWindow(
        PluginHost host,
        string initialManifestJson,
        bool isCloningFromExisting,
        Window? owner = null,
        Action? onSaved = null,
        string? editingExistingId = null,
        string? assetSourceDir = null)
    {
        _host = host;
        _onSaved = onSaved;
        if (owner is { IsVisible: true }) Owner = owner;
        _existingIds = host.All.Select(e => e.Id).ToArray();
        var reserved = PluginHost.OfficialIds.Concat(PluginHost.StarterIds).ToArray();
        if (isCloningFromExisting)
        {
            _editingExistingId = null;
            _assetSourceDir = null;
            _manifestJson = PluginAuthoring.CloneAsNew(initialManifestJson, existingIds: _existingIds, reservedIds: reserved);
        }
        else
        {
            var parsed = PluginManifest.Parse(initialManifestJson);
            _editingExistingId = !string.IsNullOrWhiteSpace(editingExistingId) ? editingExistingId : parsed.Id;
            _assetSourceDir = assetSourceDir;
            _manifestJson = initialManifestJson;
        }

        var body = BuildBody();
        DialogKit.Shell(this, "插件创作工坊 · 零代码 / L2 声明式卡片", body, 860);
        LoadDraftIntoUi(_manifestJson);
        RefreshPreviewLocal();
        Action onTheme = () => Dispatcher.BeginInvoke(() => { if (IsLoaded) RefreshThemeVisuals(); });
        Theme.ThemeChanged += onTheme;
        Closed += (_, _) => Theme.ThemeChanged -= onTheme;
    }

    private void RefreshThemeVisuals()
    {
        if (_rawBox != null)
        {
            _rawBox.Background = DialogKit.Faint;
            _rawBox.Foreground = DialogKit.Fg;
            _rawBox.BorderBrush = DialogKit.Line;
            _rawBox.CaretBrush = DialogKit.Fg;
        }
        RefreshPreviewLocal();
    }

    internal static PluginWorkshopWindow ForNewFromTemplate(PluginHost host, Window? owner = null, Action? onSaved = null)
    {
        var starter = PluginHost.ReadEmbeddedManifest("my-days-countdown") ?? DefaultBlankTemplate();
        return new PluginWorkshopWindow(host, starter, isCloningFromExisting: true, owner, onSaved);
    }

    private static string DefaultBlankTemplate() => """
        {
          "id": "my-custom-card",
          "name": "我的卡片",
          "version": "1.0.0",
          "author": "社区作者",
          "origin": "community",
          "category": "productivity",
          "usage_mode": "standalone",
          "description": "纯 JSON 声明式安全卡片，零代码即可展示自定义文本与倒计时。",
          "icon": "✦",
          "accent": "#40C8E0",
          "tier": "declarative",
          "permissions": { "domains": [] },
          "config_schema": [
            { "key": "title", "label": "标题", "type": "text", "default": "今日专注" },
            { "key": "note", "label": "副标题", "type": "text", "default": "保持节奏，一次推进一件关键事项" }
          ],
          "sources": {
            "static_info": { "type": "static", "data": { "badge": "L2 纯配置", "tip": "不联网 · 安装即可用" } }
          },
          "card": [
            { "type": "header", "title": "{{config.title}}", "subtitle": "{{now.weekday}}", "status": "ok" },
            { "type": "metric", "value": "{{config.note}}", "label": "{{static_info.tip}}" },
            { "type": "badge_row", "badges": [ { "text": "{{static_info.badge}}", "tone": "green" } ] }
          ]
        }
        """;

    private UIElement BuildBody()
    {
        var outer = new StackPanel();

        // 顶部模板切换 & 导入条
        var tmplBar = new WrapPanel { Margin = new Thickness(-8, 0, 0, 10) };
        void AddTemplateBtn(string label, string? id, bool clone = true) =>
            tmplBar.Children.Add(DialogKit.Button(label, () =>
            {
                var raw = id != null ? PluginHost.ReadEmbeddedManifest(id) : DefaultBlankTemplate();
                if (raw == null) { SetStatus("未找到内置模板 " + id, true); return; }
                var reserved = PluginHost.OfficialIds.Concat(PluginHost.StarterIds).ToArray();
                _manifestJson = clone ? PluginAuthoring.CloneAsNew(raw, existingIds: _existingIds, reservedIds: reserved) : raw;
                _liveView = null;
                LoadDraftIntoUi(_manifestJson);
                RefreshPreviewLocal();
                SetStatus($"已载入模板「{label}」，并自动分配新 ID（含模板来源追溯）。", false);
            }));
        AddTemplateBtn("模板：我的日子", "my-days-countdown");
        AddTemplateBtn("模板：软件新版本", "software-release-watch");
        AddTemplateBtn("模板：常用入口", "quick-dev-links");
        AddTemplateBtn("空白零权限卡", null);
        tmplBar.Children.Add(DialogKit.Button("导入 plugin.json / ZIP…", ImportExistingIntoWorkshop));
        outer.Children.Add(tmplBar);

        _provenanceBar = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x0A, 0x84, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x0A, 0x84, 0xFF)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
        };
        outer.Children.Add(_provenanceBar);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.18, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        // 左列：表单 + 参数 + 可选 JSON
        var form = new StackPanel();
        _idBox = MakeField("插件 ID", "唯一英文标识，不能与官方插件重名", out var r1, 210);
        _nameBox = MakeField("显示名称", "市场与卡片标题显示的名称", out var r2, 210);
        _verBox = MakeField("版本号", "语义化版本号，例如 1.0.0", out var r3, 120);
        _authorBox = MakeField("作者名", "社区作者名或 GitHub 用户名", out var r4, 180);
        _descBox = MakeField("一句话简介", "说明功能与数据来源", out var r5, 240);
        _iconBox = MakeField("图标", "单个符号或 Emoji，例如 ★", out var r6, 90);
        _accentBox = MakeField("强调色", "#RRGGBB，例如 #40C8E0", out var r7, 120);

        _catBox = DialogKit.Combo(["productivity", "dev", "info"], "productivity", _ => OnFormChanged(), 170);
        var r8 = DialogKit.Row("分类", "productivity / dev / info", _catBox);

        foreach (var row in new UIElement[] { r1, r2, r3, r4, r5, r6, r7, r8 }) form.Children.Add(row);

        var cfgHeader = DialogKit.Label("可配置参数（config_schema 默认值）");
        form.Children.Add(cfgHeader);
        _configHost = new StackPanel();
        form.Children.Add(_configHost);

        var rawToggle = DialogKit.Button("展开 / 收起原始 plugin.json", () =>
        {
            _showRawJson = !_showRawJson;
            RebuildRawVisibility();
        });
        rawToggle.HorizontalAlignment = HorizontalAlignment.Left;
        rawToggle.Margin = new Thickness(0, 10, 0, 6);
        form.Children.Add(rawToggle);

        var leftHost = new StackPanel();
        leftHost.Children.Add(form);
        _rawBox = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 200,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            Background = DialogKit.Faint,
            Foreground = DialogKit.Fg,
            BorderBrush = DialogKit.Line,
            CaretBrush = DialogKit.Fg,
            Visibility = Visibility.Collapsed,
        };
        leftHost.Children.Add(_rawBox);
        var applyRaw = DialogKit.Button("将右侧/下方原始 JSON 应用到预览", () =>
        {
            if (_rawBox == null) return;
            var m = PluginManifest.Parse(_rawBox.Text);
            if (!m.IsValid) { SetStatus("JSON 校验未通过：\n· " + string.Join("\n· ", m.Errors.Take(4)), true); return; }
            if (m.Tier != PluginTier.Declarative) { SetStatus("创作工坊仅支持 L2 声明式卡片。", true); return; }
            _manifestJson = _rawBox.Text;
            _liveView = null;
            LoadDraftIntoUi(_manifestJson);
            RefreshPreviewLocal();
            SetStatus("已应用原始 JSON 更新预览。", false);
        });
        applyRaw.Tag = "raw-apply";
        applyRaw.HorizontalAlignment = HorizontalAlignment.Left;
        applyRaw.Margin = new Thickness(0, 6, 0, 0);
        applyRaw.Visibility = Visibility.Collapsed;
        leftHost.Children.Add(applyRaw);

        split.Children.Add(leftHost);

        // 右列：本机实时渲染预览 + 权限 + 试拉真实数据
        var right = new StackPanel();
        right.Children.Add(DialogKit.Label("本机卡片实时预览（使用真实 CardRenderer）"));
        _previewFrame = new Border { HorizontalAlignment = HorizontalAlignment.Left };
        right.Children.Add(_previewFrame);
        _previewMeta = DialogKit.Text("", 11.5, FontWeights.Normal, DialogKit.Sub);
        _previewMeta.Margin = new Thickness(2, 6, 0, 6);
        right.Children.Add(_previewMeta);

        right.Children.Add(DialogKit.Label("自动识别的能力与权限"));
        _permBar = new WrapPanel();
        right.Children.Add(_permBar);

        var previewBtns = new WrapPanel { Margin = new Thickness(-8, 10, 0, 0) };
        previewBtns.Children.Add(DialogKit.Button("试拉真实数据并刷新预览", async () => await FetchLivePreviewAsync()));
        right.Children.Add(previewBtns);

        var tipBox = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 12, 0, 0),
            Background = DialogKit.Faint,
            Child = DialogKit.Text("说明：\n1. 在这里修改名称与默认参数即可实时看效果。\n2. 仅自用会写入本机插件目录，不对外发布。\n3. 选择「导出投稿」前会检查包内容并剥离个人配置、凭据与本机路径。", 11.5, FontWeights.Normal, DialogKit.Sub),
        };
        right.Children.Add(tipBox);

        Grid.SetColumn(right, 2);
        split.Children.Add(right);

        var scroll = new ScrollViewer
        {
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = split,
        };
        outer.Children.Add(scroll);

        _statusText = DialogKit.Text("", 12, FontWeights.Normal, DialogKit.Sub);
        _statusText.Margin = new Thickness(0, 10, 0, 4);
        outer.Children.Add(_statusText);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(DialogKit.Button("取消", Close));
        footer.Children.Add(DialogKit.Button("仅自用（保存并启用到本机）", () => SaveDraftToLocal(enableImmediately: true)));
        footer.Children.Add(DialogKit.Button("检查并导出 / 去投稿", ExportAndSubmit, primary: true));
        outer.Children.Add(footer);
        return outer;
    }

    private TextBox MakeField(string label, string hint, out UIElement row, double width)
    {
        var tb = DialogKit.Box("", width);
        tb.TextChanged += (_, _) => OnFormChanged();
        row = DialogKit.Row(label, hint, tb);
        return tb;
    }

    private void RebuildRawVisibility()
    {
        if (_rawBox == null) return;
        _rawBox.Visibility = _showRawJson ? Visibility.Visible : Visibility.Collapsed;
        if (_rawBox.Parent is StackPanel sp)
        {
            foreach (var child in sp.Children.OfType<Border>())
                if (Equals(child.Tag, "raw-apply"))
                    child.Visibility = _showRawJson ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ImportExistingIntoWorkshop()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Qisland 插件 (*.zip;plugin.json;*.json)|*.zip;*.json",
            Title = "导入已有 plugin.json 或插件 ZIP 到工坊",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            string raw;
            if (Path.GetExtension(dlg.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(dlg.FileName);
                var entry = zip.Entries.FirstOrDefault(x => x.FullName.Equals("plugin.json", StringComparison.OrdinalIgnoreCase))
                    ?? zip.Entries.Where(x => x.FullName.EndsWith("/plugin.json", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.FullName.Length).FirstOrDefault();
                if (entry == null) { SetStatus("ZIP 中没有找到 plugin.json。", true); return; }
                using var s = entry.Open();
                using var sr = new StreamReader(s);
                raw = sr.ReadToEnd();
            }
            else
            {
                raw = File.ReadAllText(dlg.FileName);
            }
            var m = PluginManifest.Parse(raw);
            if (!m.IsValid) { SetStatus("无法导入：\n· " + string.Join("\n· ", m.Errors.Take(4)), true); return; }
            if (m.Tier != PluginTier.Declarative) { SetStatus("该插件为 L3 程序插件，可直接在「已安装 → 导入 ZIP」加载后使用导出审查。", true); return; }
            var reserved = PluginHost.OfficialIds.Concat(PluginHost.StarterIds).ToArray();
            var liveExisting = _host.All.Select(e => e.Id).ToArray();
            _editingExistingId = null;
            _assetSourceDir = null;
            _manifestJson = reserved.Contains(m.Id, StringComparer.OrdinalIgnoreCase) || liveExisting.Contains(m.Id, StringComparer.OrdinalIgnoreCase)
                ? PluginAuthoring.CloneAsNew(raw, existingIds: liveExisting, reservedIds: reserved)
                : raw;
            _liveView = null;
            LoadDraftIntoUi(_manifestJson);
            RefreshPreviewLocal();
            SetStatus("已导入 plugin.json 到工坊，可继续修改并实时预览。", false);
        }
        catch (Exception ex)
        {
            SetStatus("导入失败：" + ex.Message, true);
        }
    }

    private void LoadDraftIntoUi(string json)
    {
        _suppressUiEvents = true;
        try
        {
            var m = PluginManifest.Parse(json);
            _idBox.Text = m.Id;
            _nameBox.Text = m.Name;
            _verBox.Text = m.Version.Length > 0 ? m.Version : "1.0.0";
            _authorBox.Text = m.Author;
            _descBox.Text = m.Description;
            _iconBox.Text = m.Icon;
            _accentBox.Text = m.Accent.Length > 0 ? m.Accent : "#40C8E0";
            _catBox.SelectedItem = string.IsNullOrEmpty(m.Category) ? "productivity" : m.Category;
            if (_catBox.SelectedItem == null) _catBox.SelectedIndex = 0;

            _configDraft.Clear();
            _configHost.Children.Clear();
            if (m.ConfigFields.Count == 0)
            {
                _configHost.Children.Add(DialogKit.Text("该模板没有需要填写的额外参数。", 11.5, FontWeights.Normal, DialogKit.Sub));
            }
            else
            {
                foreach (var f in m.ConfigFields)
                {
                    _configDraft[f.Key] = f.Default;
                    FrameworkElement input;
                    if (f.Type == "select")
                    {
                        input = DialogKit.Combo(f.Options, f.Default, v =>
                        {
                            _configDraft[f.Key] = v;
                            OnFormChanged();
                        }, 200);
                    }
                    else
                    {
                        var tb = DialogKit.Box(f.Default, 210);
                        tb.TextChanged += (_, _) =>
                        {
                            _configDraft[f.Key] = tb.Text;
                            OnFormChanged();
                        };
                        input = tb;
                    }
                    _configHost.Children.Add(DialogKit.Row(f.Label, f.Type == "date" ? "YYYY-MM-DD" : f.Placeholder, input));
                }
            }
            if (_rawBox != null) _rawBox.Text = json;

            if (m.DerivedFrom is { } df)
            {
                _provenanceBar.Visibility = Visibility.Visible;
                _provenanceBar.Child = DialogKit.Text(
                    $"模板溯源：当前作品派生自 `{df.Id}`" + (df.Version.Length > 0 ? $" v{df.Version}" : "") + "，使用独立 ID，不会覆盖原模板或官方卡片。",
                    12, FontWeights.SemiBold, DialogKit.Accent);
            }
            else
            {
                _provenanceBar.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void OnFormChanged()
    {
        if (_suppressUiEvents) return;
        try
        {
            _manifestJson = PluginAuthoring.ApplyEdits(_manifestJson, new DraftMetadataEdits(
                _idBox.Text.Trim(),
                _nameBox.Text,
                _verBox.Text.Trim(),
                _authorBox.Text,
                _descBox.Text,
                _iconBox.Text,
                _accentBox.Text.Trim(),
                _catBox.SelectedItem as string ?? "productivity",
                _configDraft));
            if (_rawBox != null) _rawBox.Text = _manifestJson;
            _liveView = null;
            RefreshPreviewLocal();
        }
        catch (Exception ex)
        {
            SetStatus("更新草稿失败：" + ex.Message, true);
        }
    }

    private void RefreshPreviewLocal()
    {
        var m = PluginManifest.Parse(_manifestJson);
        _permBar.Children.Clear();
        foreach (var p in PluginAuthoring.BuildPermissionsSummary(m))
        {
            var pt = DialogKit.Text(p, 11, FontWeights.Medium, DialogKit.Sub);
            pt.VerticalAlignment = VerticalAlignment.Center;
            Align.Text(pt);
            var chip = new Border
            {
                Margin = new Thickness(0, 0, 6, 4),
                Background = DialogKit.Faint,
                Child = pt,
            };
            Capsule.Apply(chip, DesignMetrics.ControlHeight.XS, leadingIcon: false);
            _permBar.Children.Add(chip);
        }

        if (!m.IsValid)
        {
            _previewMeta.Text = "清单存在待修正项：" + string.Join("；", m.Errors.Take(3));
            _previewMeta.Foreground = DialogKit.Danger;
            return;
        }
        if (PluginHost.IsReservedOfficialId(m.Id))
        {
            _previewMeta.Text = $"警告：「{m.Id}」是官方保留 ID，请改为其他自定义 ID。";
            _previewMeta.Foreground = DialogKit.Danger;
        }
        else
        {
            _previewMeta.Text = $"实时效果 · {(m.UsageMode == "companion" ? "需要配套程序产生事件" : "安装即可用")} · 本地日期与静态数据实时计算";
            _previewMeta.Foreground = DialogKit.Sub;
        }

        var view = _liveView ?? CardEvaluator.Evaluate(m, m.EffectiveConfig(_configDraft), new Dictionary<string, SourceState>(), DateTime.Now);
        _previewFrame.Child = CardRenderer.WrapPreview(CardRenderer.Build(view, a =>
        {
            if (a.Kind == "refresh") _ = FetchLivePreviewAsync();
            else CardRenderer.Open(a);
        }));
    }

    private async Task FetchLivePreviewAsync()
    {
        if (_fetching) return;
        var m = PluginManifest.Parse(_manifestJson);
        if (!m.IsValid) { SetStatus("清单尚未合法，无法试拉预览。", true); return; }
        _fetching = true;
        SetStatus("正在安全试拉数据源（仅 HTTPS 白名单 / 已同意的本机源）…", false);
        try
        {
            var (view, err, usedLive) = await _host.PreviewEvaluateAsync(
                m,
                _configDraft,
                fetchLive: true,
                confirmLocalSource: auth =>
                {
                    var ans = MessageBox.Show(this, $"是否允许在工坊预览时读取本机接口 {auth}？", "Qisland 预览授权", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                    return ans == MessageBoxResult.OK;
                });
            _liveView = view;
            RefreshPreviewLocal();
            if (err != null) SetStatus("部分数据源未能返回：" + err + "（离线模板部分仍正常预览）", true);
            else SetStatus(usedLive ? "已成功获取真实数据并刷新预览。" : "当前卡片为纯本地计算，预览已是最新。", false);
        }
        finally
        {
            _fetching = false;
        }
    }

    private (bool Ok, PluginEntry? Entry) SaveDraftToLocal(bool enableImmediately, bool showMessage = true)
    {
        var parsed = PluginManifest.Parse(_manifestJson);
        var allowOverwrite = !string.IsNullOrWhiteSpace(_editingExistingId)
            && string.Equals(parsed.Id, _editingExistingId, StringComparison.OrdinalIgnoreCase);
        if (!allowOverwrite && parsed.Id.Length > 0 && _host.Find(parsed.Id) != null)
        {
            if (IsLoaded)
            {
                var confirm = MessageBox.Show(
                    this,
                    $"本机已存在插件「{parsed.Id}」，确定要覆盖保存吗？（如需保留原作品请点「取消」并在左侧更换新 ID）",
                    "Qisland 确认覆盖",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.OK)
                {
                    SetStatus("已取消保存，原插件未作任何修改。", false);
                    return (false, null);
                }
                allowOverwrite = true;
            }
        }
        var (ok, err, entry) = _host.SaveCustomPlugin(_manifestJson, enableImmediately, allowOverwrite);
        if (!ok || entry == null)
        {
            SetStatus(err ?? "保存失败", true);
            return (false, null);
        }
        _editingExistingId = entry.Id;
        _assetSourceDir = entry.Dir;
        _onSaved?.Invoke();
        if (showMessage)
            SetStatus(enableImmediately ? $"已保存并启用「{entry.Manifest.Name}」（仅在本机使用）。" : $"已保存草稿「{entry.Manifest.Name}」。", false);
        return (true, entry);
    }

    private void ExportAndSubmit()
    {
        var m = PluginManifest.Parse(_manifestJson);
        if (!m.IsValid)
        {
            SetStatus("请先修正清单错误后再检查导出：\n· " + string.Join("；", m.Errors.Take(4)), true);
            return;
        }
        // 检查、预览与导出投稿均在内存/临时草稿完成，绝不改写本机已安装作品或其 .market.json / 启用状态
        new PluginExportWindow(_host, _manifestJson, _assetSourceDir, this).ShowDialog();
    }

    private void SetStatus(string text, bool bad)
    {
        _status = text;
        _statusBad = bad;
        _statusText.Text = _status;
        _statusText.Foreground = _statusBad ? DialogKit.Danger : DialogKit.Sub;
    }
}

/// <summary>
/// 导出与投稿窗口：从草稿内容直接在临时工作区检验文件清单、排除个人数据与脱敏规则；取消或关闭不会对本机插件目录产生任何覆盖副作用。
/// </summary>
internal sealed class PluginExportWindow : Window
{
    private readonly PluginHost _host;
    private readonly string _manifestJson;
    private readonly string? _assetSourceDir;
    private readonly PluginManifest _manifest;
    private readonly ExportInspection _inspection;
    private string _exportedZip = "";
    private string _exportedSha = "";
    private TextBlock _resultText = null!;
    private Border _postExportPanel = null!;

    internal PluginExportWindow(PluginHost host, PluginEntry entry, Window? owner = null)
        : this(host, host.GetManifestJson(entry) ?? "", entry.Dir, owner)
    {
    }

    internal PluginExportWindow(PluginHost host, string manifestJson, string? assetSourceDir, Window? owner = null)
    {
        _host = host;
        _manifestJson = manifestJson;
        _assetSourceDir = assetSourceDir;
        _manifest = PluginManifest.Parse(manifestJson);
        if (owner is { IsVisible: true }) Owner = owner;
        _inspection = host.InspectDraft(manifestJson, assetSourceDir);
        var titleName = _manifest.Name.Length > 0 ? _manifest.Name : (_manifest.Id.Length > 0 ? _manifest.Id : "草稿");
        DialogKit.Shell(this, $"检查导出与投稿 · {titleName}", BuildBody(), 640);
    }

    private UIElement BuildBody()
    {
        var root = new StackPanel();
        var scroll = new ScrollViewer { MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var sp = new StackPanel();

        // 基本信息 + 状态
        sp.Children.Add(DialogKit.Text($"{_manifest.Name}（{_manifest.Id} v{_manifest.Version}）", 15, FontWeights.SemiBold, DialogKit.Fg));
        if (_manifest.DerivedFrom is { } df)
        {
            var dt = DialogKit.Text($"模板来源：{df.Id}" + (df.Version.Length > 0 ? $" v{df.Version}" : ""), 11.5, FontWeights.Normal, DialogKit.Accent);
            dt.Margin = new Thickness(0, 3, 0, 0);
            sp.Children.Add(dt);
        }

        if (_inspection.Errors.Count > 0)
        {
            var errBox = new StackPanel();
            errBox.Children.Add(DialogKit.Text("导出前检查未通过，请先修正以下问题：", 12.5, FontWeights.SemiBold, DialogKit.Danger));
            foreach (var e in _inspection.Errors)
                errBox.Children.Add(DialogKit.Text("· " + e, 12, FontWeights.Normal, DialogKit.Danger));
            sp.Children.Add(new Border { Child = errBox, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 8, 0, 4), Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0x45, 0x3A)) });
        }
        else if (_inspection.Warnings.Count > 0)
        {
            var warnText = string.Join("；", _inspection.Warnings);
            var wb = DialogKit.Text("提醒：" + warnText, 11.5, FontWeights.Normal, new SolidColorBrush(SettingsWindow.L3Color));
            wb.Margin = new Thickness(0, 6, 0, 2);
            sp.Children.Add(wb);
        }

        // 将打进压缩包的文件
        sp.Children.Add(DialogKit.Label($"将打进发布包的文件（共 {_inspection.IncludedFiles.Count} 个）"));
        var incBox = new StackPanel();
        foreach (var f in _inspection.IncludedFiles)
            incBox.Children.Add(DialogKit.Text($"· {f.RelativePath}  [{f.Role}]  {f.SizeBytes} B  (SHA256 {f.Sha256[..12]}…)", 11.5, FontWeights.Normal, DialogKit.Fg));
        if (_inspection.IncludedFiles.Count == 0)
            incBox.Children.Add(DialogKit.Text("（无可打包文件）", 11.5, FontWeights.Normal, DialogKit.Sub));
        sp.Children.Add(new Border { Child = incBox, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 8, 10, 8), Background = DialogKit.Faint });

        // 自动排除项目
        sp.Children.Add(DialogKit.Label("已自动排除（不带出个人配置、凭据与本机路径）"));
        var excBox = new StackPanel();
        foreach (var ex in _inspection.ExcludedItems)
            excBox.Children.Add(DialogKit.Text($"· {ex.Name} —— {ex.Reason}", 11.5, FontWeights.Normal, DialogKit.Sub));
        sp.Children.Add(new Border { Child = excBox, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 8, 10, 8), Background = DialogKit.Faint });

        // 权限与运行方式
        sp.Children.Add(DialogKit.Label("权限清单（审核页与市场卡片将公开展示）"));
        sp.Children.Add(DialogKit.Text(string.Join("；", _inspection.PermissionsSummary), 12, FontWeights.Normal, DialogKit.Fg));

        // 导出后的结果区与投稿指引
        _postExportPanel = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 10, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x16, 0x0A, 0x84, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x0A, 0x84, 0xFF)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
        };
        var peStack = new StackPanel();
        _resultText = DialogKit.Text("", 11.5, FontWeights.Normal, DialogKit.Fg);
        peStack.Children.Add(_resultText);
        var notice = DialogKit.Text(
            "普通用户投稿说明：\n" +
            "1. 无需 Fork 仓库或手动修改索引。\n" +
            "2. 点击下方「打开中文投稿表单」需在浏览器登录 GitHub，然后把导出的 ZIP 拖入正文框作为公开附件上传（公开仓库所有人可见，请确认不含个人数据）。\n" +
            "3. 开发者也可直接在仓库 plugins/<plugin_id>/ 提交 Pull Request；两条入口进入同一审核流。\n" +
            "4. 提交后可随时跟踪状态：已投稿待审 → 退回修改 → 已批准 → 预览可试装 → 已发布；同一版本号不可覆盖，更新请升级版本号。",
            11.5, FontWeights.Normal, DialogKit.Sub);
        notice.Margin = new Thickness(0, 8, 0, 8);
        notice.LineHeight = 17;
        peStack.Children.Add(notice);

        var submitBtns = new WrapPanel { Margin = new Thickness(-8, 2, 0, 0) };
        submitBtns.Children.Add(DialogKit.Button("打开中文投稿表单（Issue Form）", () =>
        {
            var url = MarketLinks.BuildSubmissionIssueUrl(MarketLinks.DefaultRepo, _manifest, _exportedSha);
            OpenBrowser(url);
        }, primary: true));
        submitBtns.Children.Add(DialogKit.Button("复制投稿摘要", () =>
        {
            try { Clipboard.SetText(MarketLinks.BuildSubmissionSummary(_manifest, _exportedSha, _inspection)); } catch { }
        }));
        submitBtns.Children.Add(DialogKit.Button("查看开发者 PR 投稿指引", () => OpenBrowser(MarketLinks.BuildPrGuideUrl(MarketLinks.DefaultRepo))));
        peStack.Children.Add(submitBtns);
        _postExportPanel.Child = peStack;
        sp.Children.Add(_postExportPanel);

        scroll.Content = sp;
        root.Children.Add(scroll);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(DialogKit.Button("关闭", Close));
        var exportBtn = DialogKit.Button("导出规范 ZIP 包…", ExportZipInteractive, primary: true);
        exportBtn.IsEnabled = _inspection.Ok;
        bottom.Children.Add(exportBtn);
        root.Children.Add(bottom);
        return root;
    }

    private void ExportZipInteractive()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Qisland 插件包 (*.zip)|*.zip",
            FileName = $"{_manifest.Id}-v{_manifest.Version}.zip",
            Title = "导出 Qisland 插件包",
        };
        if (dlg.ShowDialog(this) != true) return;
        var res = _host.ExportDraftZip(_manifestJson, dlg.FileName, _assetSourceDir);
        if (!res.Ok)
        {
            MessageBox.Show(this, res.Message, "Qisland 导出检查", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _exportedZip = res.ZipPath;
        _exportedSha = res.Sha256;
        _resultText.Text = $"已导出 ZIP：{_exportedZip}\nSHA-256：{_exportedSha}";
        _postExportPanel.Visibility = Visibility.Visible;
    }

    internal static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { App.Log("打开链接失败: " + ex.Message); }
    }
}

/// <summary>
/// 插件详情、运行前提与反馈分流窗：展示「官方制作 / 社区制作 · 已审核」、使用前提、维护者信息，并按插件 ID 和版本预填反馈入口。
/// </summary>
internal sealed class PluginMarketDetailWindow : Window
{
    private readonly MarketListing _listing;
    private readonly string _appVersion;

    internal PluginMarketDetailWindow(MarketListing listing, MarketService.ItemState state, string appVersion, Window? owner = null)
    {
        _listing = listing;
        _appVersion = appVersion;
        if (owner is { IsVisible: true }) Owner = owner;
        DialogKit.Shell(this, $"{listing.Item.Name} · 详情与反馈", BuildBody(state), 560);
    }

    private UIElement BuildBody(MarketService.ItemState state)
    {
        var item = _listing.Item;
        var sp = new StackPanel();
        var originLabel = OriginLabelOf(_listing);
        var usageLabel = item.Kind == MarketKind.Theme ? "主题外观包 · 应用即可生效"
            : item.RequiresCompanion ? "需要配套程序产生事件" : "安装即可用";

        sp.Children.Add(DialogKit.Text($"{item.Name}  v{item.Version}", 15, FontWeights.SemiBold, DialogKit.Fg));
        sp.Children.Add(DialogKit.Text($"来源：{originLabel} · {usageLabel}", 12, FontWeights.SemiBold, DialogKit.Accent));
        if (item.Description.Length > 0)
        {
            var d = DialogKit.Text(item.Description, 12, FontWeights.Normal, DialogKit.Fg);
            d.Margin = new Thickness(0, 6, 0, 6);
            sp.Children.Add(d);
        }

        if (item.CompanionNote.Length > 0)
        {
            var compBox = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 4, 0, 8),
                Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0x9F, 0x0A)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0x9F, 0x0A)),
                BorderThickness = new Thickness(1),
                Child = DialogKit.Text("配套运行说明：\n" + item.CompanionNote, 11.5, FontWeights.Normal, DialogKit.Fg),
            };
            sp.Children.Add(compBox);
        }

        sp.Children.Add(DialogKit.Row("插件 ID", null, DialogKit.Text(item.Id, 12, FontWeights.Medium, DialogKit.Fg)));
        if (item.Author.Length > 0)
            sp.Children.Add(DialogKit.Row("作者", null, DialogKit.Text(item.Author, 12, FontWeights.Medium, DialogKit.Fg)));
        if (item.Maintainer.Length > 0)
            sp.Children.Add(DialogKit.Row("登记维护者", "功能问题将优先分流到维护者", DialogKit.Text("@" + item.Maintainer, 12, FontWeights.SemiBold, DialogKit.Accent)));
        if (item.DerivedFromId.Length > 0)
            sp.Children.Add(DialogKit.Row("模板来源", null, DialogKit.Text(item.DerivedFromId, 12, FontWeights.Medium, DialogKit.Fg)));
        if (state.InstalledVersion is { Length: > 0 } iv)
            sp.Children.Add(DialogKit.Row("本机已装版本", null, DialogKit.Text("v" + iv, 12, FontWeights.Medium, DialogKit.Fg)));
        sp.Children.Add(DialogKit.Row("包 SHA-256", null, DialogKit.Text(item.Sha256.Length > 16 ? item.Sha256[..16] + "…" : item.Sha256, 11.5, FontWeights.Normal, DialogKit.Sub)));

        sp.Children.Add(DialogKit.Label("反馈分流（自动带上插件 ID 与版本）"));
        var fbDesc = DialogKit.Text("· 功能异常或建议：转交该插件登记维护者\n· 市场下载/安装/索引失败：由平台仓库维护者处理\n· 安全或隐私漏洞：使用 GitHub Security 私密提交", 11.5, FontWeights.Normal, DialogKit.Sub);
        sp.Children.Add(fbDesc);

        var ver = state.InstalledVersion ?? item.Version;
        var m = item.Maintainer.Length > 0 ? item.Maintainer : item.Author;
        var btns = new WrapPanel { Margin = new Thickness(-8, 8, 0, 0) };
        btns.Children.Add(DialogKit.Button("功能问题 / 建议（转维护者）", () =>
            PluginExportWindow.OpenBrowser(MarketLinks.BuildFeedbackUrl(MarketLinks.DefaultRepo, FeedbackTopic.Plugin, item.Id, item.Name, ver, _appVersion, originLabel, m)), primary: true));
        btns.Children.Add(DialogKit.Button("下载 / 安装异常", () =>
            PluginExportWindow.OpenBrowser(MarketLinks.BuildFeedbackUrl(MarketLinks.DefaultRepo, FeedbackTopic.Install, item.Id, item.Name, ver, _appVersion, originLabel, m))));
        btns.Children.Add(DialogKit.Button("安全 / 隐私报告（私密）", () =>
            PluginExportWindow.OpenBrowser(MarketLinks.BuildFeedbackUrl(MarketLinks.DefaultRepo, FeedbackTopic.Security, item.Id, item.Name, ver, _appVersion, originLabel, m)), danger: true));
        btns.Children.Add(DialogKit.Button("复制反馈草稿", () =>
        {
            try { Clipboard.SetText(MarketLinks.BuildFeedbackDraft(FeedbackTopic.Plugin, item.Id, item.Name, ver, _appVersion, originLabel, m)); } catch { }
        }));
        sp.Children.Add(btns);

        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foot.Children.Add(DialogKit.Button("关闭", Close));
        sp.Children.Add(foot);
        return sp;
    }

    internal static string OriginLabelOf(MarketListing l)
    {
        if ((l.Source.Preview || l.Item.IsPreview) && l.Verified && l.Source.Official) return "官方预览目录 · 试装验证中";
        if (l.Verified && l.Source.Official && l.Item.IsOfficialOrigin) return "官方制作";
        if (l.Verified && l.Source.Official) return "社区制作 · 已审核";
        if (l.Verified) return l.Source.Name + " · 已验签";
        return "第三方源 · 未验签";
    }
}

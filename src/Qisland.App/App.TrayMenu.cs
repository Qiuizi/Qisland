using System.Runtime.CompilerServices;
using Forms = System.Windows.Forms;

namespace Qisland.App;

/// <summary>
/// 托盘里的懒加载子菜单：构造时只放一个「…」，真正的内容由同一个填充方法在打开前（或设置页镜像时）生成。
/// 这里登记「菜单项 → 填充方法」，不占用菜单项自己的 Tag（skip 存版本号、hints 子项存 feature key 等）。
/// </summary>
public sealed partial class App
{
    private static readonly ConditionalWeakTable<Forms.ToolStripItem, Action> MenuFillers = new();

    internal static void SetFiller(Forms.ToolStripItem item, Action fill) => MenuFillers.AddOrUpdate(item, fill);

    internal static void FillMenu(Forms.ToolStripItem item)
    {
        if (MenuFillers.TryGetValue(item, out var fill)) fill();
    }

    // ───────────── 设置页镜像用的菜单项提示 ─────────────
    // 设置页不猜菜单结构：按钮动词、单选组、开关、镜像标题都由托盘菜单在构建时显式登记。

    private static readonly ConditionalWeakTable<Forms.ToolStripMenuItem, string> MenuVerbs = new();
    private static readonly ConditionalWeakTable<Forms.ToolStripMenuItem, string> MenuTitles = new();
    private static readonly ConditionalWeakTable<Forms.ToolStripMenuItem, object> RadioGroups = new();
    private static readonly ConditionalWeakTable<Forms.ToolStripMenuItem, object> ToggleItems = new();
    private static readonly ConditionalWeakTable<Forms.ToolStripMenuItem, object> SkippedItems = new();
    private static readonly ConditionalWeakTable<Forms.ToolStripMenuItem, object> InfoItems = new();

    /// <summary>镜像成按钮时的动词（开始 / 取消 / 编辑 …），不读默认值。</summary>
    internal static void SetVerb(Forms.ToolStripMenuItem item, string verb) => MenuVerbs.AddOrUpdate(item, verb);

    internal static string? VerbOf(Forms.ToolStripMenuItem item) => MenuVerbs.TryGetValue(item, out var verb) ? verb : null;

    /// <summary>镜像时换一个短标题（例如额度行标题只留「额度」，状态进副标题）。</summary>
    internal static void SetMirrorTitle(Forms.ToolStripMenuItem item, string title) => MenuTitles.AddOrUpdate(item, title);

    internal static string? MirrorTitleOf(Forms.ToolStripMenuItem item) => MenuTitles.TryGetValue(item, out var title) ? title : null;

    /// <summary>这个子菜单里的叶子项按单选组镜像（外观、动效、天气城市）。</summary>
    internal static void SetRadioGroup(Forms.ToolStripMenuItem menu) => RadioGroups.AddOrUpdate(menu, new object());

    internal static bool IsRadioGroup(Forms.ToolStripMenuItem menu) => RadioGroups.TryGetValue(menu, out _);

    /// <summary>不是 CheckOnClick、但镜像时应画成开关的项（Codex 审批）。</summary>
    internal static void SetToggle(Forms.ToolStripMenuItem item) => ToggleItems.AddOrUpdate(item, new object());

    internal static bool IsToggle(Forms.ToolStripMenuItem item) => ToggleItems.TryGetValue(item, out _);

    /// <summary>只给托盘看、设置页已经有原生一行的项，镜像时跳过。</summary>
    internal static void SkipMirror(Forms.ToolStripMenuItem item) => SkippedItems.AddOrUpdate(item, new object());

    internal static bool IsMirrorSkipped(Forms.ToolStripMenuItem item) => SkippedItems.TryGetValue(item, out _);

    /// <summary>只说明事实、没有可点动作的项：设置页镜像成「标题 + 说明」一行，右侧不放控件、不降透明度。</summary>
    internal static void SetInfo(Forms.ToolStripMenuItem item) => InfoItems.AddOrUpdate(item, new object());

    internal static bool IsInfo(Forms.ToolStripMenuItem item) => InfoItems.TryGetValue(item, out _);
}

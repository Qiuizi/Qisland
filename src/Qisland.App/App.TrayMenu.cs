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
}

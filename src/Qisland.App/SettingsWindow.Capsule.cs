using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Qisland.App.Design;
using Qisland.Core;

namespace Qisland.App;

/// <summary>4.3 设置「设备与状态」页里的收起胶囊系统状态。</summary>
public sealed partial class SettingsWindow
{
    // ───────────── 设备与状态 → 收起时的系统状态 ─────────────

    private void CapsuleSection(StackPanel p)
    {
        p.Children.Add(Section("收起时的系统状态"));
        var b = new StackPanel();
        b.Children.Add(DialogKit.Row("收起时显示系统状态", "收起时中间显示 CPU、内存和网速；有倒计时时让位",
            DialogKit.Switch(Features.On(Features.CapsuleStats), v =>
            {
                Features.Set(Features.CapsuleStats, v);
                // 5.0：打开时如果收起胶囊编排里把它藏起来了，顺手放回空闲胶囊（位置沿用编排里的）
                if (v && !CapsuleStore.Current.IsOn(CapsuleState.Idle, "stats") && !CapsuleStore.Current.IsOn(CapsuleState.Playing, "stats"))
                { var l = CapsuleStore.Current.Clone(); l.Set(CapsuleState.Idle, "stats", on: true); CapsuleStore.Save(l); }
                RenderSoon();
            })));
        if (Features.On(Features.CapsuleStats))
        {
            var items = IslandWindow.CapsuleItems;
            var pills = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (flag, label) in new[] { (CompactStats.Items.Cpu, "CPU"), (CompactStats.Items.Mem, "内存"), (CompactStats.Items.Net, "下载网速") })
            {
                var f = flag;
                pills.Children.Add(Pill(label, items.HasFlag(f), v =>
                {
                    var cur = IslandWindow.CapsuleItems;
                    cur = v ? cur | f : cur & ~f;
                    if (cur == CompactStats.Items.None) { RenderSoon(); return; }   // 至少留一项
                    IslandWindow.CapsuleItems = cur;
                    _app.Island?.UpdateIdleExtras();
                }));
            }
            b.Children.Add(DialogKit.Row("显示哪几项", "至少留一项；项越多胶囊越宽", pills));
        }
        p.Children.Add(Card(b));
    }

    /// <summary>可多选的文字胶囊（H=28、R=14）：未选控件填充 + 描边，选中强调色 12% 底 + 强调色文字。</summary>
    private static Border Pill(string text, bool on, Action<bool> changed)
    {
        var t = DialogKit.Text(text, 12.5, FontWeights.Normal, on ? DialogKit.Accent : DialogKit.Fg);
        t.TextWrapping = TextWrapping.NoWrap;
        t.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(t);
        var b = new Border
        {
            Child = t, Margin = new Thickness(6, 0, 0, 0), Tag = on, Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
            Background = on ? DialogKit.AccentSoft : DialogKit.ControlFill, BorderBrush = on ? DialogKit.AccentSoft : DialogKit.ControlStroke,
        };
        Capsule.Apply(b, DesignMetrics.ControlHeight.S, leadingIcon: false);
        void Paint(bool v)
        {
            b.Tag = v;
            b.Background = v ? DialogKit.AccentSoft : DialogKit.ControlFill;
            b.BorderBrush = v ? DialogKit.AccentSoft : DialogKit.ControlStroke;
            t.Foreground = v ? DialogKit.Accent : DialogKit.Fg;
        }
        b.MouseEnter += (_, _) => { if (!(bool)b.Tag) Motion.Tint(b, DialogKit.ControlFillHover); };
        b.MouseLeave += (_, _) => { if (!(bool)b.Tag) Motion.Tint(b, DialogKit.ControlFill); };
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var v = !(bool)b.Tag;
            Paint(v);
            changed(v);
        };
        return b;
    }
}

using Qisland.Core;

namespace Qisland.App.Tests;

internal static class SplitTests
{
    public static int Run()
    {
        int count = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
            count++;
        }
        var mon = new Box(0, 0, 3840, 2160);
        var work = mon with { Bottom = 2064 };
        var left = work with { Right = 1920 };
        var right = work with { Left = 1920 };
        Check(!FullscreenRule.IsFullscreen(left, mon, false, true, "App", visible: left), "legacy half is not fullscreen");
        Check(!FullscreenRule.IsFullscreen(work, mon, true, true, "App", visible: work), "legacy visible taskbar");
        Check(FullscreenRule.IsFullscreen(mon, mon, true, true, "App", visible: mon), "conservative busy check without work area");
        // The authorization browser was a normal maximized window on a
        // 3120x2080 monitor whose auto-hidden taskbar left rcWork == rcMonitor.
        var panel = new Box(0, 0, 3120, 2080);
        var frame = new Box(-11, -11, 3131, 2091);
        Check(!FullscreenRule.IsFullscreen(frame, panel, true, true, "Browser", 5, panel, panel), "maximized browser hid the island");
        Check(!FullscreenRule.IsFullscreen(frame, panel, true, true, "Browser", 5, null, panel), "no DWM fallback");
        Check(!FullscreenRule.IsFullscreen(panel, panel, true, true, "App", 5, panel, panel with { Bottom = 2078 }), "taskbar reveal strip");
        Check(FullscreenRule.IsFullscreen(panel, panel, true, false, "App", 5, panel, panel), "borderless zoomed fullscreen");
        Check(FullscreenRule.IsFullscreen(panel, panel, false, false, "App", 5, panel, panel), "borderless F11");
        Check(FullscreenRule.IsFullscreen(panel, panel, false, true, "App", 5, panel, panel), "non-maximized fullscreen");
        Check(FullscreenRule.IsFullscreen(mon, mon, true, true, "App", 5, mon, work), "window covers even the visible taskbar");
        foreach (var state in new[] { 3, 4 })
            Check(FullscreenRule.IsFullscreen(frame, panel, true, true, "App", state, panel, panel), "exclusive or presentation");
        Check(!FullscreenRule.IsFullscreen(panel, panel, false, false, "WorkerW", 5, panel, panel), "desktop");
        var secondary = new Box(-3120, -300, 0, 1780);
        Check(!FullscreenRule.IsFullscreen(secondary, secondary, true, true, "App", 5, secondary, secondary), "secondary screen maximized");
        Check(FullscreenRule.IsFullscreen(secondary, secondary, false, false, "App", 5, secondary, secondary), "secondary screen fullscreen");
        Check(TileCoverage.Candidate(work, left, false, out _), "manual left");
        Check(!TileCoverage.Candidate(work, work, true, out _), "single maximized background");
        Check(!TileCoverage.Candidate(work, new(20, 20, 1600, 1700), false, out _), "floating window");
        Check(!TileCoverage.Candidate(work, new(-1500, 0, 1200, 2064), true, out _), "spanning displays");
        Check(!TileCoverage.Candidate(work, new(3840, 0, 5760, 2064), true, out _), "other display");
        Check(!TileCoverage.Fills(work, [left]), "one window");
        Check(TileCoverage.Fills(work, [left, right]), "halves");
        Check(!TileCoverage.Fills(work, [left, right with { Left = 1921 }]), "one-pixel vertical gap");
        Check(!TileCoverage.Fills(work, [left, right with { Bottom = 2063 }]), "one-pixel bottom gap");
        Check(!TileCoverage.Fills(work, [left, left, right with { Top = 10 }]), "overlap cannot mask a hole");
        Check(TileCoverage.Fills(work, [left, right with { Left = 1880 }]), "overlap and no hole");
        Check(TileCoverage.Fills(work, [left, right with { Top = 1032 }, right with { Bottom = 1032 }]), "three-pane");
        Check(TileCoverage.Fills(work, [work with { Bottom = 800 }, work with { Top = 800 }]), "vertical split");
        Check(!TileCoverage.Fills(work, [work with { Bottom = 800 }, work with { Top = 801 }]), "horizontal gap");
        var negative = new Box(-2560, -440, 0, 1000);
        Check(TileCoverage.Fills(negative, [negative with { Right = -1000 }, negative with { Left = -1000 }]), "negative origin");
        Check(TileCoverage.Fills(work, [left with { Bottom = 800 }, left with { Top = 800 },
            right with { Bottom = 1250 }, right with { Top = 1250 }]), "quarter layout");
        var random = new Random(530);
        var fixture = new Box(-2, -1, 9, 6);
        var sets = new Box[12];
        int yes = 0;
        for (int k = 0; k < 10000; k++)
        {
            var rows = sets.AsSpan(0, random.Next(2, sets.Length + 1));
            for (int i = 0; i < rows.Length; i++)
            {
                int x = random.Next(-3, 9), y = random.Next(-2, 6);
                rows[i] = new(x, y, random.Next(x + 1, 11), random.Next(y + 1, 8));
            }
            bool covered = true;
            for (int x = fixture.Left; x < fixture.Right && covered; x++)
            for (int y = fixture.Top; y < fixture.Bottom && covered; y++)
            {
                covered = false;
                foreach (var b in rows)
                    if (b.Left <= x && x < b.Right && b.Top <= y && y < b.Bottom) { covered = true; break; }
            }
            if (covered) yes++;
            Check(TileCoverage.Fills(fixture, rows) == covered, "pixel oracle");
        }
        Check(yes > 0 && yes < 10000, "oracle variation");
        Console.WriteLine($"PASS split-530: {count} checks including 10000 pixel-oracle layouts ({yes} full); no desktop access.");
        return 0;
    }
}

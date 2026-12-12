using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private static readonly Page[] InitialWarmPages =
        [Page.Home, Page.Widgets, Page.Todo, Page.Clip, Page.Shelf, Page.Agents];
    private sealed class InitialWarmState
    {
        internal int Next;
        internal bool CurrentPrepared;
    }
    private enum InitialWarmResult { Wait, Worked, Complete }

    private void SetupInitialPageWarmup()
    {
        var state = new InitialWarmState();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            if (SnapshotMode) { timer.Stop(); return; }
            switch (RunInitialWarmSlice(state))
            {
                case InitialWarmResult.Complete: timer.Stop(); break;
                case InitialWarmResult.Wait: timer.Interval = TimeSpan.FromSeconds(1); break;
                default: timer.Interval = TimeSpan.FromMilliseconds(60); break;
            }
        };
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private InitialWarmResult RunInitialWarmSlice(InitialWarmState state)
    {
        // Warming must yield to the user's real navigation, editing, page flip and file drag.
        if (_mode == Mode.Expanded || _animating || _flipping || _swiping || _editing || _widgetEdit ||
            _dragging || _pendingPageFlip != null || _hoverSince != DateTime.MaxValue || _rebuildingExpanded)
            return InitialWarmResult.Wait;
        if (!state.CurrentPrepared)
        {
            state.CurrentPrepared = true;
            if (_expStack == null || _expDirty)
            {
                RebuildExpanded(track: false);
                _expanded.UpdateLayout();
                return InitialWarmResult.Worked;
            }
        }
        // A real data update controls invalidation and the rebuild on navigation. Do not
        // publish a detached visual tree into the cache on top of an already-dirty page.
        if (_expDirty) return InitialWarmResult.Complete;
        while (state.Next < InitialWarmPages.Length)
        {
            var target = InitialWarmPages[state.Next++];
            if (target == _page || _pageCache.ContainsKey(target)) continue;
            // A previously built widget tree may still back settings/editing. The widget
            // page is always built fresh when entered, so only warm an uninitialized one.
            if (target == Page.Widgets && _wView != null) continue;
            WarmDetachedStartupPage(target);
            return InitialWarmResult.Worked;
        }
        return InitialWarmResult.Complete;
    }

    private void WarmDetachedStartupPage(Page target)
    {
        var clock = Stopwatch.StartNew();
        var keepPage = _page;
        var keep = (_mediaFill, _mediaTime, _gaugeHost, _timerHost, _dropZone);
        try
        {
            // Match the adjacent-page builder, but do not use SetPage: a prewarm is not
            // user navigation, must not clear a queued flip, and never attaches this tree.
            _page = target;
            _mediaFill = null;
            _mediaTime = null;
            var stack = NewExpandedStack();
            BuildPage(stack);
            var height = MeasureExpanded(stack);
            stack.Arrange(new Rect(0, 0, ExpandedW, height));
            if (target != Page.Widgets && !_expDirty)
            {
                _pageCache[target] = (stack, height, _mediaFill, _mediaTime);
                _pageHosts[target] = (_gaugeHost, _timerHost, _dropZone);
            }
        }
        finally
        {
            _page = keepPage;
            (_mediaFill, _mediaTime, _gaugeHost, _timerHost, _dropZone) = keep;
        }
        App.Log($"warm {target}: {clock.Elapsed.TotalMilliseconds:0.0} ms");
    }
}

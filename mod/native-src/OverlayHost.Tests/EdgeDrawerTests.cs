using Xunit;
using YxDraw;

public sealed class EdgeDrawerTests
{
    static readonly Box FullHd = new(0, 0, 1920, 1080);
    static readonly Box WorkHd = new(0, 0, 1920, 1040);

    static DrawerInput MakeInput(
        long nowMs,
        Box game,
        bool dockLeft = false,
        int cursorX = 960,
        int cursorY = 540,
        bool mouseDown = false,
        bool pinned = false,
        bool inputLocked = false,
        double scale = 1.0,
        bool standalone = false) =>
        new(nowMs, standalone, FullHd, WorkHd, game, scale, dockLeft, cursorX, cursorY, mouseDown, pinned, inputLocked);

    [Fact]
    public void Windowed_With_Side_Space_Stays_Docked_Normally()
    {
        var drawer = new EdgeDrawer();
        var game = new Box(100, 100, 1380, 820);
        var frame = drawer.Step(MakeInput(1000, game));
        Assert.False(frame.DrawerMode);
        Assert.True(frame.PanelVisible);
        Assert.False(frame.TabVisible);
        Assert.Equal(1382, frame.PanelX);
        Assert.Equal(376, frame.PanelWidth);
    }

    [Fact]
    public void Fullscreen_Starts_Collapsed_Into_Slim_Edge_Tab()
    {
        var drawer = new EdgeDrawer();
        var frame = drawer.Step(MakeInput(1000, FullHd));
        Assert.True(frame.DrawerMode);
        Assert.False(frame.PanelVisible);
        Assert.True(frame.TabVisible);
        Assert.Equal(1908, frame.TabBox.L);
        Assert.Equal(1920, frame.TabBox.R);
        Assert.Equal(12, frame.TabBox.Width);
    }

    [Fact]
    public void Fullscreen_Near_Right_Edge_Does_Not_Accidentally_Trigger()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));
        // 16 px away from edge — must remain collapsed
        var f1 = drawer.Step(MakeInput(1100, FullHd, cursorX: 1904));
        var f2 = drawer.Step(MakeInput(1500, FullHd, cursorX: 1904));
        Assert.False(f1.PanelVisible);
        Assert.False(f2.PanelVisible);
        Assert.True(f2.TabVisible);
    }

    [Fact]
    public void Right_Edge_Dwell_Slides_In_Without_Second_Monitor_Bleed_And_Auto_Collapses()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));

        // Touch right screen edge at 1060ms -> dwell not yet reached
        var touch = drawer.Step(MakeInput(1060, FullHd, cursorX: 1919));
        Assert.False(touch.PanelVisible);

        // At 1110ms (50ms dwell) -> starts sliding in; must clip at area.R (1920)
        var mid = drawer.Step(MakeInput(1110, FullHd, cursorX: 1919));
        Assert.True(mid.PanelVisible);
        Assert.True(mid.Animating);
        Assert.False(mid.TabVisible);
        Assert.Equal(1920, mid.PanelX + mid.ClipR);
        Assert.Equal(0, mid.ClipL);

        // Advance past 110ms animation -> fully open
        var open = drawer.Step(MakeInput(1260, FullHd, cursorX: 1800));
        Assert.True(open.PanelVisible);
        Assert.True(open.Expanded);
        Assert.False(open.Animating);
        Assert.Equal(1920 - 376, open.PanelX);
        Assert.Equal(0, open.ClipL);
        Assert.Equal(376, open.ClipR);

        // Move mouse back onto game board -> still open before 350ms leave delay
        var leaving = drawer.Step(MakeInput(1500, FullHd, cursorX: 900));
        Assert.True(leaving.PanelVisible);
        Assert.True(leaving.Expanded);

        // Past 350ms leave delay -> starts collapsing
        var collapsing = drawer.Step(MakeInput(1860, FullHd, cursorX: 900));
        Assert.True(collapsing.Animating);
        Assert.Equal(1920, collapsing.PanelX + collapsing.ClipR);

        // Finish collapse -> completely hidden, slim edge tab back
        var closed = drawer.Step(MakeInput(2000, FullHd, cursorX: 900));
        Assert.False(closed.PanelVisible);
        Assert.True(closed.TabVisible);
    }

    [Fact]
    public void Left_Edge_Mode_Triggers_On_Left_Edge_And_Clips_At_Zero()
    {
        var drawer = new EdgeDrawer();
        var collapsed = drawer.Step(MakeInput(1000, FullHd, dockLeft: true, cursorX: 960));
        Assert.True(collapsed.TabVisible);
        Assert.Equal(0, collapsed.TabBox.L);
        Assert.Equal(12, collapsed.TabBox.R);

        // Touch right edge while docked left -> must NOT trigger
        var wrongEdge = drawer.Step(MakeInput(1200, FullHd, dockLeft: true, cursorX: 1919));
        Assert.False(wrongEdge.PanelVisible);

        // Touch left edge (X = 0) and dwell 50ms -> slides in from left, clipped at X = 0
        drawer.Step(MakeInput(1260, FullHd, dockLeft: true, cursorX: 0));
        var mid = drawer.Step(MakeInput(1310, FullHd, dockLeft: true, cursorX: 0));
        Assert.True(mid.PanelVisible);
        Assert.True(mid.Animating);
        Assert.Equal(0, mid.PanelX + mid.ClipL);
        Assert.Equal(376, mid.ClipR);

        var open = drawer.Step(MakeInput(1460, FullHd, dockLeft: true, cursorX: 120));
        Assert.True(open.Expanded);
        Assert.Equal(0, open.PanelX);
    }

    [Fact]
    public void Multi_Monitor_Overshoot_Does_Not_Trigger_Right_Edge()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));
        // Cursor is on monitor 2 (X = 1925) -> must NOT open monitor 1's drawer
        var f1 = drawer.Step(MakeInput(1100, FullHd, cursorX: 1925));
        var f2 = drawer.Step(MakeInput(1400, FullHd, cursorX: 1925));
        Assert.False(f1.PanelVisible);
        Assert.False(f2.PanelVisible);
    }

    [Fact]
    public void Pin_InputLock_And_MouseDown_Prevent_Collapse()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, pinned: true, cursorX: 960));
        var pinnedOpen = drawer.Step(MakeInput(2000, FullHd, pinned: true, cursorX: 960));
        Assert.True(pinnedOpen.Expanded);

        // Unpin while typing -> inputLocked keeps it open
        var locked = drawer.Step(MakeInput(3000, FullHd, pinned: false, inputLocked: true, cursorX: 960));
        Assert.True(locked.Expanded);

        // Release inputLock while dragging scrollbar (mouseDown) -> still open
        var dragging = drawer.Step(MakeInput(4000, FullHd, pinned: false, mouseDown: true, cursorX: 960));
        Assert.True(dragging.Expanded);

        // Release mouseDown -> collapses after 350ms + 110ms animation
        drawer.Step(MakeInput(4100, FullHd, cursorX: 960));
        drawer.Step(MakeInput(4500, FullHd, cursorX: 960));
        var closed = drawer.Step(MakeInput(4700, FullHd, cursorX: 960));
        Assert.False(closed.PanelVisible);
        Assert.True(closed.TabVisible);
    }

    [Fact]
    public void Switching_Dock_Side_While_Expanded_Grants_Grace_Period()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, dockLeft: false, pinned: true));
        // Unpin and hover on right panel, then switch to left dock (cursor is still on right side)
        drawer.Step(MakeInput(1100, FullHd, dockLeft: false, cursorX: 1800));
        var hopped = drawer.Step(MakeInput(1200, FullHd, dockLeft: true, cursorX: 1800));
        Assert.True(hopped.PanelVisible);
        Assert.Equal(0, hopped.PanelX);

        // Still open 500ms later (within 900ms grace period)
        var grace = drawer.Step(MakeInput(1700, FullHd, dockLeft: true, cursorX: 1800));
        Assert.True(grace.Expanded);
    }

    [Fact]
    public void Click_Tab_And_F9_ForceToggle_Work_Immediately()
    {
        var drawer = new EdgeDrawer();
        var collapsed = drawer.Step(MakeInput(1000, FullHd, cursorX: 960));
        Assert.False(collapsed.PanelVisible);

        // Clicking edge tab expands immediately without waiting for dwell
        drawer.ForceExpand(1050);
        var expanding = drawer.Step(MakeInput(1066, FullHd, cursorX: 960));
        Assert.True(expanding.PanelVisible);

        var open = drawer.Step(MakeInput(1200, FullHd, cursorX: 960));
        Assert.True(open.Expanded);

        // F9 toggles closed immediately
        drawer.ForceToggle(1250);
        drawer.Step(MakeInput(1266, FullHd, cursorX: 960));
        var closed = drawer.Step(MakeInput(1400, FullHd, cursorX: 960));
        Assert.False(closed.PanelVisible);
        Assert.True(closed.TabVisible);

        // F9 toggles open again with grace period
        drawer.ForceToggle(1500);
        var reopened = drawer.Step(MakeInput(1650, FullHd, cursorX: 960));
        Assert.True(reopened.Expanded);
    }
}

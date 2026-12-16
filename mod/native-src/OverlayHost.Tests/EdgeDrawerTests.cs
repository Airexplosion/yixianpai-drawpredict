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
    public void Fullscreen_Starts_Collapsed_Into_Bookmark_Tab()
    {
        var drawer = new EdgeDrawer();
        var frame = drawer.Step(MakeInput(1000, FullHd));
        Assert.True(frame.DrawerMode);
        Assert.False(frame.PanelVisible);
        Assert.True(frame.TabVisible);
        Assert.Equal(1898, frame.TabBox.L);
        Assert.Equal(1920, frame.TabBox.R);
        Assert.Equal(22, frame.TabBox.Width);
    }

    [Fact]
    public void Windowed_To_Maximized_Glides_Into_Bookmark_Tab_Instead_Of_Snapping_Gone()
    {
        var drawer = new EdgeDrawer();
        var windowed = new Box(100, 100, 1380, 820);
        var fWin = drawer.Step(MakeInput(1000, windowed));
        Assert.False(fWin.DrawerMode);

        // User maximizes the window -> enters drawer mode and glides smoothly into the edge tab
        var maximized = new Box(-8, -8, 1928, 1048);
        var glide = drawer.Step(MakeInput(1040, maximized, cursorX: 900));
        Assert.True(glide.DrawerMode);
        Assert.True(glide.PanelVisible);
        Assert.True(glide.Animating);

        var tucked = drawer.Step(MakeInput(1200, maximized, cursorX: 900));
        Assert.False(tucked.PanelVisible);
        Assert.True(tucked.TabVisible);
        Assert.Equal(1898, tucked.TabBox.L);
        Assert.Equal(1920, tucked.TabBox.R);
    }

    [Fact]
    public void Large_Inset_Window_Anchors_Bookmark_To_Game_Edge()
    {
        var drawer = new EdgeDrawer();
        // Centered 1600x900 windowed game on 1920x1080 -> no room outside (160px < 376px), anchors tab to game's R=1760
        var inset = new Box(160, 70, 1760, 970);
        var frame = drawer.Step(MakeInput(1000, inset, cursorX: 900));
        Assert.True(frame.DrawerMode);
        Assert.True(frame.TabVisible);
        Assert.Equal(1760, frame.TabBox.R);
        Assert.Equal(1738, frame.TabBox.L);
    }

    [Fact]
    public void Fullscreen_Away_From_Edge_Does_Not_Accidentally_Trigger()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));
        var f1 = drawer.Step(MakeInput(1100, FullHd, cursorX: 1850));
        var f2 = drawer.Step(MakeInput(1500, FullHd, cursorX: 1850));
        Assert.False(f1.PanelVisible);
        Assert.False(f2.PanelVisible);
        Assert.True(f2.TabVisible);
    }

    [Fact]
    public void Right_Edge_Dwell_Slides_In_Without_Second_Monitor_Bleed_And_Collapses_Snappily()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));

        // Touch right screen edge at 1050ms -> dwell not yet reached
        var touch = drawer.Step(MakeInput(1050, FullHd, cursorX: 1919));
        Assert.False(touch.PanelVisible);

        // At 1100ms (50ms >= 45ms dwell) -> starts sliding in; clipped at area.R (1920)
        var mid = drawer.Step(MakeInput(1100, FullHd, cursorX: 1919));
        Assert.True(mid.PanelVisible);
        Assert.True(mid.Animating);
        Assert.False(mid.TabVisible);
        Assert.Equal(1920, mid.PanelX + mid.ClipR);
        Assert.Equal(0, mid.ClipL);

        // Advance past 85ms animation -> fully open
        var open = drawer.Step(MakeInput(1220, FullHd, cursorX: 1800));
        Assert.True(open.PanelVisible);
        Assert.True(open.Expanded);
        Assert.False(open.Animating);
        Assert.Equal(1920 - 376, open.PanelX);

        // Move mouse back onto game board -> starts collapsing right after 120ms leave delay
        var leaving = drawer.Step(MakeInput(1270, FullHd, cursorX: 900));
        Assert.True(leaving.Expanded);

        var collapsing = drawer.Step(MakeInput(1400, FullHd, cursorX: 900));
        Assert.True(collapsing.Animating);
        Assert.Equal(1920, collapsing.PanelX + collapsing.ClipR);

        // Completely hidden within ~210ms total after leaving!
        var closed = drawer.Step(MakeInput(1510, FullHd, cursorX: 900));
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
        Assert.Equal(22, collapsed.TabBox.R);

        var wrongEdge = drawer.Step(MakeInput(1200, FullHd, dockLeft: true, cursorX: 1919));
        Assert.False(wrongEdge.PanelVisible);

        drawer.Step(MakeInput(1260, FullHd, dockLeft: true, cursorX: 0));
        var mid = drawer.Step(MakeInput(1310, FullHd, dockLeft: true, cursorX: 0));
        Assert.True(mid.PanelVisible);
        Assert.True(mid.Animating);
        Assert.Equal(0, mid.PanelX + mid.ClipL);
        Assert.Equal(376, mid.ClipR);

        var open = drawer.Step(MakeInput(1420, FullHd, dockLeft: true, cursorX: 120));
        Assert.True(open.Expanded);
        Assert.Equal(0, open.PanelX);
    }

    [Fact]
    public void Multi_Monitor_Overshoot_Does_Not_Trigger_Right_Edge()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));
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

        var locked = drawer.Step(MakeInput(3000, FullHd, pinned: false, inputLocked: true, cursorX: 960));
        Assert.True(locked.Expanded);

        var dragging = drawer.Step(MakeInput(4000, FullHd, pinned: false, mouseDown: true, cursorX: 960));
        Assert.True(dragging.Expanded);

        drawer.Step(MakeInput(4100, FullHd, cursorX: 960));
        drawer.Step(MakeInput(4250, FullHd, cursorX: 960));
        var closed = drawer.Step(MakeInput(4360, FullHd, cursorX: 960));
        Assert.False(closed.PanelVisible);
        Assert.True(closed.TabVisible);
    }

    [Fact]
    public void Grace_Clears_Once_Cursor_Enters_Panel_So_Leaving_Collapses_Immediately()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, cursorX: 960));

        // Click tab (sets 400ms grace), then cursor immediately enters panel, then leaves at 1120ms
        drawer.ForceExpand(1020);
        drawer.Step(MakeInput(1080, FullHd, cursorX: 1800));
        var open = drawer.Step(MakeInput(1110, FullHd, cursorX: 1800));
        Assert.True(open.Expanded);

        // Leave panel at 1120ms -> grace was cleared on visit, so it collapses by 1350ms (NOT waiting for 1420+120!)
        drawer.Step(MakeInput(1120, FullHd, cursorX: 900));
        drawer.Step(MakeInput(1250, FullHd, cursorX: 900));
        var closed = drawer.Step(MakeInput(1360, FullHd, cursorX: 900));
        Assert.False(closed.PanelVisible);
        Assert.True(closed.TabVisible);
    }

    [Fact]
    public void Switching_Dock_Side_While_Expanded_Grants_Brief_Grace()
    {
        var drawer = new EdgeDrawer();
        drawer.Step(MakeInput(1000, FullHd, dockLeft: false, pinned: true));
        drawer.Step(MakeInput(1100, FullHd, dockLeft: false, cursorX: 1800));
        var hopped = drawer.Step(MakeInput(1200, FullHd, dockLeft: true, cursorX: 1800));
        Assert.True(hopped.PanelVisible);
        Assert.Equal(0, hopped.PanelX);

        var grace = drawer.Step(MakeInput(1500, FullHd, dockLeft: true, cursorX: 1800));
        Assert.True(grace.Expanded);
    }
}

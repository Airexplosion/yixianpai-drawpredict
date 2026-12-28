using Xunit;
using YxDraw;

public sealed class DrawOrderTests
{
    static readonly Dictionary<int,Card> Cards = new()
    {
        [1] = new(1, "A", 3, "sect", 4),
        [2] = new(2, "B", 1, "sect", 4),
        [3] = new(3, "C", 3, "sect", 1),
        [4] = new(4, "J", 3, "side", 3)
    };

    static Deck Pile(Dictionary<int,int> counts)
    {
        var deck = new Deck { Cumulative = counts.Values.Sum() };
        deck.Reset(counts);
        return deck;
    }

    [Fact]
    public void Cuts_Of_Two_Names_Share_The_Same_Shuffle()
    {
        Deck[] decks = [Pile(new() { [1]=4, [2]=4, [3]=1 }), new()];
        var order = new DrawOrder();
        order.Change(decks, 0, 1, 3, "cut");
        decks[0].Change(1, -3);
        // Of the 630 shuffles of AAAABBBBC, 91 have the fourth A before
        // both the fourth B and C. Project the B payment without consuming it.
        Deck[] projected = [decks[0].Project(2,3), decks[1]];
        var options = new DrawOptions(Cards, 3, Top:true);
        var odds = order.Predict(projected, options, payment:(0,2,3));
        Assert.Equal(91d / 630, odds[1], 12);
        Assert.Equal(91d / 630, odds[2], 12);
        Assert.Equal(4, decks[0].Remaining[2]);
        order.Change(decks, 0, 2, 3, "cut");
        decks[0].Change(2, -3);
        Assert.Equal(odds[3], order.Predict(decks, options)[3], 12);
    }

    [Theory]
    [InlineData(true, 4d / 14)]
    [InlineData(false, 3d / 15)]
    public void Receiving_The_Top_And_Removing_A_Random_Copy_Are_Different(bool top, double expected)
    {
        Deck[] decks = [Pile(new() { [1]=4, [2]=2 }), new()];
        var order = new DrawOrder();
        var options = new DrawOptions(Cards, 3, Top:true);
        order.Change(decks, 0, 1, 3, "cut");
        decks[0].Change(1, -3);
        // Cutting the first three As leaves ABB, BAB, BBA in ratio 1:4:10.
        if (top) Assert.True(order.Observe(decks, options, 0, 2));
        else order.Change(decks, 0, 2, 1, "random");
        decks[0].Change(2, -1);
        Assert.Equal(expected, order.Predict(decks, options)[1], 12);
    }

    [Fact]
    public void Long_Histories_Keep_The_Last_Surviving_Copy()
    {
        Deck[] decks = [Pile(new() { [1]=7, [2]=36 }), new()];
        var order = new DrawOrder();
        order.Change(decks, 0, 1, 3, "cut");
        decks[0].Change(1, -3);
        order.Change(decks, 0, 2, 1, "random");
        decks[0].Change(2, -1);
        order.Change(decks, 0, 2, 35, "retire");
        decks[0].Change(2, -35);
        // All six cuts must be skipped before any live copy reaches the front.
        var odds = order.Predict([decks[0].Project(1,3), decks[1]], new(Cards,3), payment:(0,1,3));
        Assert.Equal(1, odds[1], 12);
    }

    [Fact]
    public void CheckA_Stays_In_Same_Pile_And_Moves_Rejected_Low_Card_To_Bottom()
    {
        Deck[] decks = [Pile(new() { [1]=4, [2]=2 }), Pile(new() { [4]=3 })];
        var order = new DrawOrder();
        order.Change(decks, 0, 1, 3, "cut");
        decks[0].Change(1, -3);
        // Remaining sect states: ABB(1), BAB(4), BBA(10). v48 weights at phase 3: 288/(288+72) = 0.8 sect, 0.2 side.
        // Unheld B (phase 1) triggers Check 甲 -> moves B to bottom of SAME pile:
        // ABB -> A, BAB -> ABB -> A, BBA -> BAB -> B. So P(A|sect) = 5/15 = 1/3, P(B|sect) = 2/3, P(J) = 0.2.
        var firstUnheld = new DrawOptions(Cards, 3, First:true);
        var odds = order.Predict(decks, firstUnheld);
        Assert.Equal(0.2, odds[4], 12);
        Assert.Equal(0.8 / 3, odds[1], 12);
        Assert.Equal(1.6 / 3, odds[2], 12);

        // If player holds B in hand/board, Check 甲 does NOT trigger: P(A|sect) = 1/15.
        var firstHeld = new DrawOptions(Cards, 3, First:true, HeldIds:new HashSet<int> { 2 });
        Assert.Equal(0.8 / 15, order.Predict(decks, firstHeld)[1], 12);

        // Observing B under Check 甲 forces state BBA -> first B moved to bottom, second B drawn -> [A, B].
        Assert.True(order.Observe(decks, firstUnheld, 0, 2));
        decks[0].Change(2, -1);
        var top = new DrawOptions(Cards, 3, Top:true);
        Assert.Equal(0.8, order.Predict(decks, top)[1], 12);
    }

    [Fact]
    public void CheckB_Moves_Same_Name_Card_To_Bottom_Once()
    {
        // Uniform pile [A, A, C]: AAC -> A (after moving top A to bottom), ACA -> C, CAA -> C.
        Deck[] decks = [Pile(new() { [1]=2, [3]=1 }), new()];
        var order = new DrawOrder();
        var opts = new DrawOptions(Cards, 3, OutId:1);
        var odds = order.Predict(decks, opts);
        Assert.Equal(1d / 3, odds[1], 12);
        Assert.Equal(2d / 3, odds[3], 12);
    }

    [Fact]
    public void Breakthrough_Priority_Window_Boosts_New_Realm_Cards()
    {
        var deck = Pile(new() { [1]=8, [2]=32 });
        deck.InitBreakthroughPriority(2, false, [1]);
        var order = new DrawOrder();
        var odds = order.Predict([deck, new()], new DrawOptions(Cards, 2, Top:true));
        Assert.True(odds[1] > 8d / 40);
        deck.ConsumeTopWindow(29);
        var afterWindow = order.Predict([deck, new()], new DrawOptions(Cards, 2, Top:true));
        Assert.Equal(8d / 40, afterWindow[1], 12);
    }
}

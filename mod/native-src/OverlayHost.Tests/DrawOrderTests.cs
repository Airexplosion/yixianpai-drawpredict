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
    public void Reselecting_The_Pile_Changes_Both_Histories()
    {
        Deck[] decks = [Pile(new() { [1]=4, [2]=2 }), Pile(new() { [4]=3 })];
        var order = new DrawOrder();
        order.Change(decks, 0, 1, 3, "cut");
        decks[0].Change(1, -3);
        var first = new DrawOptions(Cards, 3, First:true);
        // J is either drawn directly (1/3) or after a rejected B (2/3 * 14/15 * 1/3).
        Assert.Equal(73d / 135, order.Predict(decks, first)[4], 12);
        Assert.True(order.Observe(decks, first, 1, 4));
        decks[1].Change(4, -1);
        // A leads after a direct J from ABB, or if B from BAB missed the first gap.
        var top = new DrawOptions(Cards, 3, Top:true);
        Assert.Equal(25d / 219, order.Predict(decks, top)[1] / (2d / 3), 12);
    }
}

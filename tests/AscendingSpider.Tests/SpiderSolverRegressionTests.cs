using AscendingSpider.Domain;
using AscendingSpider.Solver;

namespace AscendingSpider.Tests;

public sealed class SpiderSolverRegressionTests
{
    [Fact]
    public void SolverFindsAscendingAceToKingTableauWin()
    {
        var state = new GameState()
        {
            CompletedSequences = 7,
            TotalCompletedSequences = 7
        };

        for (int rank = 1; rank <= 12; rank++)
            state.Tableau[0].AddFaceUp(new Card(Suit.Spades, (Rank)rank, rank));

        state.Tableau[1].AddFaceUp(new Card(Suit.Spades, Rank.King, 13));

        SolverSearchResult result = new SpiderSolver().SolveDetailed(
            state,
            maxStatesToCheck: 10_000,
            allowStockDeals: true);

        Assert.Equal(SolvabilityStatus.Solvable, result.Status);
        Assert.Single(result.Solution);
        Assert.Equal(new Move(1, 0, 0), result.Solution[0]);
    }

    [Fact]
    public void WinningHintCanRecommendStockDealWhenItCompletesAceToKing()
    {
        var state = new GameState()
        {
            CompletedSequences = 7,
            TotalCompletedSequences = 7
        };

        for (int rank = 1; rank <= 12; rank++)
            state.Tableau[0].AddFaceUp(new Card(Suit.Spades, (Rank)rank, rank));

        for (int column = 1; column < 10; column++)
            state.Tableau[column].AddFaceUp(new Card(Suit.Spades, (Rank)(column + 1), 100 + column));

        for (int i = 0; i < 9; i++)
            state.Stock.Add(new Card(Suit.Spades, (Rank)(i + 2), 200 + i));
        // Stock[^1] is dealt to column zero first and completes A..K.
        state.Stock.Add(new Card(Suit.Spades, Rank.King, 299));

        HintSearchResult hint = new SpiderSolver().FindWinningHintOrStock(state);

        Assert.True(hint.HasHint);
        Assert.True(hint.IsStockDeal);
    }

    [Fact]
    public void InstantHintsPreferStockOverNeutralCardShuffles()
    {
        GameState state = CreateNeutralMoveState(stockAvailable: true);

        IReadOnlyList<HintSearchResult> hints = new SpiderSolver()
            .FindInstantHintCandidates(state);

        Assert.Single(hints);
        Assert.True(hints[0].IsStockDeal);
    }

    [Fact]
    public void InstantHintsCollapseEquivalentDestinations()
    {
        GameState state = CreateNeutralMoveState(stockAvailable: false);

        IReadOnlyList<HintSearchResult> hints = new SpiderSolver()
            .FindInstantHintCandidates(state);

        Assert.Equal(2, hints.Count);
        Assert.Equal(2, hints.Select(hint => hint.Move.FromColumn).Distinct().Count());
        Assert.All(hints, hint => Assert.True(hint.Move.FromColumn is 0 or 1));
    }

    private static GameState CreateNeutralMoveState(bool stockAvailable)
    {
        var state = new GameState();
        int nextId = 1;

        for (int column = 0; column < 2; column++)
        {
            state.Tableau[column].AddFaceUp(new Card(Suit.Spades, Rank.Five, nextId++));
            state.Tableau[column].AddFaceUp(new Card(Suit.Spades, Rank.Six, nextId++));
        }

        for (int column = 2; column < 4; column++)
            state.Tableau[column].AddFaceUp(new Card(Suit.Spades, Rank.Five, nextId++));

        for (int column = 4; column < 10; column++)
            state.Tableau[column].AddFaceUp(new Card(Suit.Spades, Rank.King, nextId++));

        if (stockAvailable)
        {
            for (int i = 0; i < 10; i++)
                state.Stock.Add(new Card(Suit.Spades, Rank.Ace, nextId++));
        }

        return state;
    }
}

using System;
using System.Linq;
using System.Threading;
using AscendingSpider.Domain;
using AscendingSpider.Solver;
using Xunit;

namespace AscendingSpider.Tests;

public sealed class SpiderDealGeneratorTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CandidateDealUsesAStandardShuffledSpiderLayout(int suitCount)
    {
        GameState state = SpiderDealGenerator.CreateCandidateDeal(
            suitCount,
            faceDownPerColumn: 5,
            seed: 12345,
            selectedSuit: Suit.Clubs);
        Card[] cards = state.Tableau.SelectMany(pile => pile.Cards)
            .Concat(state.Stock)
            .ToArray();

        Assert.Equal(104, cards.Length);
        Assert.Equal(104, cards.Select(card => card.Id).Distinct().Count());
        Assert.Equal(suitCount, cards.Select(card => card.Suit).Distinct().Count());
        Assert.Equal(54, state.Tableau.Sum(pile => pile.Count));
        Assert.Equal(50, state.Stock.Count);
        Assert.Equal(44, state.Tableau.Sum(pile => pile.FaceDownCount));
        Assert.All(state.Tableau, pile => Assert.True(pile.FaceDownCount < pile.Count));

        int copiesPerSuit = 8 / suitCount;
        foreach (Suit suit in cards.Select(card => card.Suit).Distinct())
        foreach (Rank rank in Enum.GetValues<Rank>())
            Assert.Equal(copiesPerSuit, cards.Count(card => card.Suit == suit && card.Rank == rank));
    }

    [Theory]
    [InlineData(1, 5, 123, GameMode.Standard, Suit.Spades)]
    [InlineData(2, 2, 123, GameMode.Standard, Suit.Clubs)]
    [InlineData(2, 3, 123, GameMode.Standard, Suit.Spades)]
    [InlineData(2, 5, 123, GameMode.Standard, Suit.Hearts)]
    [InlineData(1, 5, 123, GameMode.Endless, Suit.Diamonds)]
    public void GeneratedDealComesWithAReplayableWinningCertificate(
        int suitCount,
        int faceDownPerColumn,
        int seed,
        GameMode mode,
        Suit selectedSuit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        CertifiedSpiderDeal generated = SpiderDealGenerator.GenerateCertifiedDeal(
            suitCount,
            faceDownPerColumn,
            mode,
            selectedSuit,
            timeout.Token,
            initialSeed: seed);

        Assert.Equal(mode, generated.Deal.Mode);
        Assert.Equal(suitCount, generated.Deal.SuitCount);
        Assert.Equal(faceDownPerColumn, generated.Deal.FaceDownPerColumn);
        AssertStandardComposition(generated.Deal, suitCount, faceDownPerColumn);

        GameState replay = generated.Deal.Clone();
        foreach (Move move in generated.Solution)
        {
            bool applied = move.FromColumn < 0
                ? GameEngine.TryDealFromStock(replay)
                : GameEngine.TryMove(replay, move.FromColumn, move.FromIndex, move.ToColumn);
            Assert.True(applied);
        }

        if (mode == GameMode.Endless)
        {
            Assert.Equal(1, replay.EndlessLoops);
            Assert.True(replay.TotalCompletedSequences >= 8);
        }
        else
        {
            Assert.True(replay.IsWon);
        }
    }

    private static void AssertStandardComposition(GameState deal, int suitCount, int faceDownPerColumn)
    {
        Card[] cards = deal.Tableau.SelectMany(pile => pile.Cards)
            .Concat(deal.Stock)
            .ToArray();

        Assert.Equal(104, cards.Length);
        Assert.Equal(104, cards.Select(card => card.Id).Distinct().Count());
        Assert.Equal(suitCount, cards.Select(card => card.Suit).Distinct().Count());
        Assert.Equal(54, deal.Tableau.Sum(pile => pile.Count));
        Assert.Equal(50, deal.Stock.Count);
        Assert.Equal(deal.Tableau.Sum(pile => Math.Min(faceDownPerColumn, pile.Count - 1)),
            deal.Tableau.Sum(pile => pile.FaceDownCount));

        int copiesPerSuit = 8 / suitCount;
        foreach (Suit suit in cards.Select(card => card.Suit).Distinct())
        foreach (Rank rank in Enum.GetValues<Rank>())
            Assert.Equal(copiesPerSuit, cards.Count(card => card.Suit == suit && card.Rank == rank));
    }
}

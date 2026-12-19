using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using AscendingSpider.Domain;

namespace AscendingSpider.Solver;

public sealed record DealGenerationResult(
    SolvabilityStatus Status,
    GameState? Deal,
    IReadOnlyList<Move> Solution,
    int CandidatesChecked,
    long StatesChecked,
    TimeSpan Elapsed)
{
    public bool HasCertifiedDeal => Status == SolvabilityStatus.Solvable && Deal != null;
}

public sealed record CertifiedSpiderDeal(GameState Deal, IReadOnlyList<Move> Solution);

/// <summary>
/// Generates standard shuffled Spider deals and returns only solver-certified deals.
/// </summary>
public static class SpiderDealGenerator
{
    private const int MaxColoringSearchNodes = 100_000;
    private static readonly Suit[] AllSuits = Enum.GetValues<Suit>();

    public static DealGenerationResult TryGenerate(
        int suitCount,
        int faceDownPerColumn,
        int seed,
        int maxCandidates = 8,
        int maxStatesPerCandidate = 50_000,
        int maxMillisecondsPerCandidate = 1_000,
        CancellationToken cancellationToken = default,
        GameMode mode = GameMode.Standard,
        Suit selectedSuit = Suit.Spades)
    {
        ValidateInputs(
            suitCount,
            faceDownPerColumn,
            maxCandidates,
            maxStatesPerCandidate,
            maxMillisecondsPerCandidate);

        var stopwatch = Stopwatch.StartNew();
        var random = new Random(seed);
        var solver = new SpiderSolver();
        bool sawUnknown = false;
        long statesChecked = 0;

        for (int candidateIndex = 0; candidateIndex < maxCandidates; candidateIndex++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return CreateResult(
                    SolvabilityStatus.Unknown,
                    null,
                    Array.Empty<Move>(),
                    candidateIndex,
                    statesChecked,
                    stopwatch.Elapsed);
            }

            bool recolorProof = suitCount > 1 && candidateIndex % 2 == 0;
            int candidateSuitCount = recolorProof ? 1 : suitCount;
            GameState candidate = CreateCandidateDeal(
                candidateSuitCount,
                faceDownPerColumn,
                random.Next(),
                mode,
                selectedSuit);

            SolverSearchResult search = solver.SolveDetailed(
                candidate,
                maxStatesPerCandidate,
                cancellationToken,
                maxMillisecondsPerCandidate,
                allowStockDeals: true);

            statesChecked += search.StatesChecked;

            if (search.Status == SolvabilityStatus.Solvable)
            {
                if (recolorProof)
                {
                    if (!TryRecolorCertifiedDeal(
                            candidate,
                            search.Solution,
                            suitCount,
                            selectedSuit,
                            mode,
                            out GameState? recolored))
                    {
                        sawUnknown = true;
                        continue;
                    }

                    candidate = recolored!;
                }

                return CreateResult(
                    SolvabilityStatus.Solvable,
                    candidate,
                    search.Solution,
                    candidateIndex + 1,
                    statesChecked,
                    stopwatch.Elapsed);
            }

            if (search.Status == SolvabilityStatus.Unknown)
                sawUnknown = true;
        }

        return CreateResult(
            sawUnknown ? SolvabilityStatus.Unknown : SolvabilityStatus.Unsolvable,
            null,
            Array.Empty<Move>(),
            maxCandidates,
            statesChecked,
            stopwatch.Elapsed);
    }

    public static GameState CreateCandidateDeal(
        int suitCount,
        int faceDownPerColumn,
        int seed,
        GameMode mode = GameMode.Standard,
        Suit selectedSuit = Suit.Spades)
    {
        ValidateInputs(suitCount, faceDownPerColumn, 1, 1, 1);

        Suit[] selectedSuits = GetSuitPalette(suitCount, selectedSuit);
        int copiesPerSuit = 8 / suitCount;
        var deck = new List<Card>(104);
        int nextId = 1;

        foreach (Suit suit in selectedSuits)
        {
            for (int copy = 0; copy < copiesPerSuit; copy++)
            {
                for (int rank = 1; rank <= 13; rank++)
                    deck.Add(new Card(suit, (Rank)rank, nextId++));
            }
        }

        DeckFactory.Shuffle(deck, new Random(seed));
        var state = new GameState(mode, selectedSuit)
        {
            FaceDownPerColumn = faceDownPerColumn,
            SuitCount = suitCount,
            DealSeed = seed,
            NextCardId = nextId
        };

        int index = 0;
        for (int column = 0; column < 10; column++)
        {
            int cardCount = column < 4 ? 6 : 5;
            int faceDown = Math.Min(faceDownPerColumn, cardCount - 1);

            for (int cardIndex = 0; cardIndex < cardCount; cardIndex++)
            {
                Card card = deck[index++];
                if (cardIndex < faceDown)
                    state.Tableau[column].AddFaceDown(card);
                else
                    state.Tableau[column].AddFaceUp(card);
            }
        }

        for (; index < deck.Count; index++)
            state.Stock.Add(deck[index]);

        return state;
    }

    private static bool TryRecolorCertifiedDeal(
        GameState oneSuitDeal,
        IReadOnlyList<Move> solution,
        int suitCount,
        Suit selectedSuit,
        GameMode mode,
        out GameState? recoloredDeal)
    {
        recoloredDeal = null;
        var sets = new DisjointSet();
        foreach (Card card in oneSuitDeal.Tableau.SelectMany(pile => pile.Cards)
                     .Concat(oneSuitDeal.Stock))
        {
            sets.Add(card.Id);
        }

        GameState simulation = oneSuitDeal.Clone();
        foreach (Move move in solution)
        {
            if (move.FromColumn < 0)
            {
                List<Card>[] predictedPiles = simulation.Tableau
                    .Select(pile => pile.Cards.ToList())
                    .ToArray();
                var predictedStock = simulation.Stock.ToList();

                for (int column = 0; column < predictedPiles.Length; column++)
                {
                    Card dealtCard = predictedStock[^1];
                    predictedStock.RemoveAt(predictedStock.Count - 1);
                    predictedPiles[column].Add(dealtCard);
                    UnionCollectedRun(predictedPiles[column], sets);
                }

                if (!GameEngine.TryDealFromStock(simulation))
                    return false;
                continue;
            }

            Pile source = simulation.Tableau[move.FromColumn];
            int sequenceEnd = GameRules.GetSequenceEnd(source, move.FromIndex);
            for (int index = move.FromIndex + 1; index <= sequenceEnd; index++)
                sets.Union(source.Cards[index - 1].Id, source.Cards[index].Id);

            List<Card>[] movedPiles = simulation.Tableau
                .Select(pile => pile.Cards.ToList())
                .ToArray();
            List<Card> movingCards = movedPiles[move.FromColumn]
                .Skip(move.FromIndex)
                .ToList();
            movedPiles[move.FromColumn].RemoveRange(move.FromIndex, movingCards.Count);
            movedPiles[move.ToColumn].AddRange(movingCards);
            UnionCollectedRun(movedPiles[move.FromColumn], sets);
            UnionCollectedRun(movedPiles[move.ToColumn], sets);

            if (!GameEngine.TryMove(
                    simulation,
                    move.FromColumn,
                    move.FromIndex,
                    move.ToColumn))
            {
                return false;
            }
        }

        if (!simulation.IsWon
            || !TryAssignSuits(
                oneSuitDeal,
                sets,
                GetSuitPalette(suitCount, selectedSuit),
                out Dictionary<int, Suit>? assignments))
        {
            return false;
        }

        var result = new GameState(mode, selectedSuit)
        {
            CompletedSequences = oneSuitDeal.CompletedSequences,
            TotalCompletedSequences = oneSuitDeal.TotalCompletedSequences,
            NextCardId = oneSuitDeal.NextCardId,
            FaceDownPerColumn = oneSuitDeal.FaceDownPerColumn,
            SuitCount = suitCount,
            DealSeed = oneSuitDeal.DealSeed
        };

        for (int column = 0; column < oneSuitDeal.Tableau.Count; column++)
        {
            Pile sourcePile = oneSuitDeal.Tableau[column];
            Pile targetPile = result.Tableau[column];
            for (int index = 0; index < sourcePile.Count; index++)
            {
                Card card = sourcePile.Cards[index];
                var recolored = new Card(assignments![card.Id], card.Rank, card.Id);
                if (index < sourcePile.FaceDownCount)
                    targetPile.AddFaceDown(recolored);
                else
                    targetPile.AddFaceUp(recolored);
            }
        }

        foreach (Card card in oneSuitDeal.Stock)
            result.Stock.Add(new Card(assignments![card.Id], card.Rank, card.Id));

        GameState replay = result.Clone();
        foreach (Move move in solution)
        {
            bool applied = move.FromColumn < 0
                ? GameEngine.TryDealFromStock(replay)
                : GameEngine.TryMove(replay, move.FromColumn, move.FromIndex, move.ToColumn);

            if (!applied)
                return false;
        }

        if (!replay.IsWon)
            return false;

        recoloredDeal = result;
        return true;
    }

    private static void UnionCollectedRun(List<Card> pile, DisjointSet sets)
    {
        if (pile.Count < 13)
            return;

        int start = pile.Count - 13;
        Suit suit = pile[start].Suit;
        for (int index = 0; index < 13; index++)
        {
            Card card = pile[start + index];
            if (card.Suit != suit || (int)card.Rank != index + 1)
                return;
        }

        for (int index = start + 1; index < pile.Count; index++)
            sets.Union(pile[index - 1].Id, pile[index].Id);
    }

    private static bool TryAssignSuits(
        GameState state,
        DisjointSet sets,
        Suit[] suits,
        out Dictionary<int, Suit>? assignments)
    {
        assignments = null;
        int suitCount = suits.Length;
        int cardsPerSuitRank = 8 / suitCount;
        Card[] cards = state.Tableau.SelectMany(pile => pile.Cards)
            .Concat(state.Stock)
            .ToArray();
        var ranksById = cards.ToDictionary(card => card.Id, card => (int)card.Rank);

        List<ColorComponent> components = cards
            .GroupBy(card => sets.Find(card.Id))
            .Select(group =>
            {
                var rankCounts = new int[14];
                List<int> ids = group.Select(card => card.Id).ToList();
                foreach (Card card in group)
                    rankCounts[(int)card.Rank]++;
                return new ColorComponent(group.Key, ids, rankCounts);
            })
            .ToList();

        List<ColorComponent> constrained = components
            .Where(component => component.CardIds.Count > 1)
            .OrderByDescending(component => component.CardIds.Count)
            .ToList();

        if (constrained.Any(component =>
                component.RankCounts.Skip(1).Any(count => count > cardsPerSuitRank)))
        {
            return false;
        }

        var used = Enumerable.Range(0, suitCount)
            .Select(_ => new int[14])
            .ToArray();
        var rootSuit = new Dictionary<int, int>();
        int searchNodes = 0;

        bool AssignConstrained(int componentIndex)
        {
            if (++searchNodes > MaxColoringSearchNodes)
                return false;
            if (componentIndex >= constrained.Count)
                return true;

            ColorComponent component = constrained[componentIndex];
            var equivalentBuckets = new HashSet<string>(StringComparer.Ordinal);

            for (int suitIndex = 0; suitIndex < suitCount; suitIndex++)
            {
                if (!equivalentBuckets.Add(string.Join(",", used[suitIndex])))
                    continue;

                bool fits = true;
                for (int rank = 1; rank <= 13; rank++)
                {
                    if (used[suitIndex][rank] + component.RankCounts[rank] > cardsPerSuitRank)
                    {
                        fits = false;
                        break;
                    }
                }

                if (!fits)
                    continue;

                for (int rank = 1; rank <= 13; rank++)
                    used[suitIndex][rank] += component.RankCounts[rank];
                rootSuit[component.Root] = suitIndex;

                if (AssignConstrained(componentIndex + 1))
                    return true;

                rootSuit.Remove(component.Root);
                for (int rank = 1; rank <= 13; rank++)
                    used[suitIndex][rank] -= component.RankCounts[rank];
            }

            return false;
        }

        if (!AssignConstrained(0))
            return false;

        List<ColorComponent> singletons = components
            .Where(component => component.CardIds.Count == 1)
            .ToList();

        for (int rank = 1; rank <= 13; rank++)
        {
            List<ColorComponent> rankSingletons = singletons
                .Where(component => ranksById[component.CardIds[0]] == rank)
                .ToList();
            int singletonIndex = 0;

            for (int suitIndex = 0; suitIndex < suitCount; suitIndex++)
            {
                int needed = cardsPerSuitRank - used[suitIndex][rank];
                for (int count = 0; count < needed; count++)
                {
                    if (singletonIndex >= rankSingletons.Count)
                        return false;
                    rootSuit[rankSingletons[singletonIndex++].Root] = suitIndex;
                }
            }

            if (singletonIndex != rankSingletons.Count)
                return false;
        }

        assignments = new Dictionary<int, Suit>();
        foreach (ColorComponent component in components)
        {
            Suit suit = suits[rootSuit[component.Root]];
            foreach (int cardId in component.CardIds)
                assignments[cardId] = suit;
        }

        return true;
    }

    public static CertifiedSpiderDeal GenerateCertifiedDeal(
        int suitCount,
        int faceDownPerColumn,
        GameMode mode,
        Suit selectedSuit,
        CancellationToken cancellationToken,
        int? initialSeed = null)
    {
        ValidateInputs(suitCount, faceDownPerColumn, 1, 1, 1);
        int seed = initialSeed ?? 123;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GameMode proofMode = mode == GameMode.Endless ? GameMode.Standard : mode;

            DealGenerationResult attempt = TryGenerate(
                suitCount,
                faceDownPerColumn,
                seed,
                maxCandidates: 1,
                maxStatesPerCandidate: 500_000,
                maxMillisecondsPerCandidate: 8_000,
                cancellationToken,
                proofMode,
                selectedSuit);

            if (attempt.HasCertifiedDeal)
            {
                GameState certified = attempt.Deal!;
                if (mode != proofMode)
                    certified = ChangeMode(certified, mode);

                CertifiedSpiderDeal randomized = RandomizeCertifiedDeal(certified, attempt.Solution);
                if (ReplaysWinningPath(randomized.Deal, randomized.Solution))
                {
                    randomized.Deal.CertifiedSolution = randomized.Solution;
                    randomized.Deal.CertifiedSolutionIndex = 0;
                    return randomized;
                }
            }

            seed = unchecked(seed + 1);
        }
    }

    private static bool ReplaysWinningPath(GameState deal, IReadOnlyList<Move> solution)
    {
        GameState replay = deal.Clone();
        foreach (Move move in solution)
        {
            bool applied = move.FromColumn < 0
                ? GameEngine.TryDealFromStock(replay)
                : GameEngine.TryMove(replay, move.FromColumn, move.FromIndex, move.ToColumn);
            if (!applied)
                return false;
        }

        return deal.Mode == GameMode.Endless
            ? replay.EndlessLoops > 0 && replay.TotalCompletedSequences >= 8
            : replay.IsWon;
    }

    private static GameState ChangeMode(GameState source, GameMode mode)
    {
        var result = new GameState(mode, source.SelectedSuit)
        {
            CompletedSequences = source.CompletedSequences,
            TotalCompletedSequences = source.TotalCompletedSequences,
            NextCardId = source.NextCardId,
            FaceDownPerColumn = source.FaceDownPerColumn,
            EndlessLoops = source.EndlessLoops,
            SuitCount = source.SuitCount,
            DealSeed = source.DealSeed
        };

        for (int column = 0; column < source.Tableau.Count; column++)
        {
            Pile pile = source.Tableau[column];
            for (int index = 0; index < pile.Count; index++)
            {
                if (index < pile.FaceDownCount)
                    result.Tableau[column].AddFaceDown(pile.Cards[index]);
                else
                    result.Tableau[column].AddFaceUp(pile.Cards[index]);
            }
        }

        result.Stock.AddRange(source.Stock);
        return result;
    }

    private static CertifiedSpiderDeal RandomizeCertifiedDeal(
        GameState source,
        IReadOnlyList<Move> solution)
    {
        int[] columnMap = Enumerable.Range(0, source.Tableau.Count).ToArray();
        ShuffleRange(columnMap, 0, 4);
        ShuffleRange(columnMap, 4, columnMap.Length);

        Suit[] suitPalette = GetSuitPalette(source.SuitCount, source.SelectedSuit);
        Suit[] randomizedPalette = suitPalette.ToArray();
        DeckFactory.Shuffle(randomizedPalette, Random.Shared);
        var suitMap = suitPalette.Zip(randomizedPalette).ToDictionary(pair => pair.First, pair => pair.Second);

        var deal = new GameState(source.Mode, source.SelectedSuit)
        {
            CompletedSequences = source.CompletedSequences,
            TotalCompletedSequences = source.TotalCompletedSequences,
            NextCardId = source.NextCardId,
            FaceDownPerColumn = source.FaceDownPerColumn,
            EndlessLoops = source.EndlessLoops,
            SuitCount = source.SuitCount,
            DealSeed = source.DealSeed
        };

        for (int sourceColumn = 0; sourceColumn < source.Tableau.Count; sourceColumn++)
        {
            Pile sourcePile = source.Tableau[sourceColumn];
            Pile targetPile = deal.Tableau[columnMap[sourceColumn]];
            for (int index = 0; index < sourcePile.Count; index++)
            {
                Card card = sourcePile.Cards[index];
                var randomizedCard = new Card(suitMap[card.Suit], card.Rank, card.Id);
                if (index < sourcePile.FaceDownCount)
                    targetPile.AddFaceDown(randomizedCard);
                else
                    targetPile.AddFaceUp(randomizedCard);
            }
        }

        Card[] sourceDrawOrder = source.Stock.AsEnumerable().Reverse().ToArray();
        var randomizedDrawOrder = new Card[sourceDrawOrder.Length];
        for (int index = 0; index < sourceDrawOrder.Length; index++)
        {
            int round = index / 10;
            int sourceColumn = index % 10;
            Card card = sourceDrawOrder[index];
            randomizedDrawOrder[round * 10 + columnMap[sourceColumn]] =
                new Card(suitMap[card.Suit], card.Rank, card.Id);
        }

        for (int index = randomizedDrawOrder.Length - 1; index >= 0; index--)
            deal.Stock.Add(randomizedDrawOrder[index]);

        Move[] randomizedSolution = solution
            .Select(move => move.FromColumn < 0
                ? move
                : new Move(columnMap[move.FromColumn], move.FromIndex, columnMap[move.ToColumn]))
            .ToArray();

        return new CertifiedSpiderDeal(deal, randomizedSolution);
    }

    private static void ShuffleRange(int[] values, int start, int endExclusive)
    {
        for (int index = endExclusive - 1; index > start; index--)
        {
            int swapIndex = Random.Shared.Next(start, index + 1);
            (values[index], values[swapIndex]) = (values[swapIndex], values[index]);
        }
    }

    private static Suit[] GetSuitPalette(int suitCount, Suit selectedSuit)
    {
        int start = Array.IndexOf(AllSuits, selectedSuit);
        if (start < 0)
            start = Array.IndexOf(AllSuits, Suit.Spades);

        return Enumerable.Range(0, suitCount)
            .Select(offset => AllSuits[(start + offset) % AllSuits.Length])
            .ToArray();
    }

    private static DealGenerationResult CreateResult(
        SolvabilityStatus status,
        GameState? deal,
        IReadOnlyList<Move> solution,
        int candidatesChecked,
        long statesChecked,
        TimeSpan elapsed)
        => new(status, deal, solution, candidatesChecked, statesChecked, elapsed);

    private static void ValidateInputs(
        int suitCount,
        int faceDownPerColumn,
        int maxCandidates,
        int maxStatesPerCandidate,
        int maxMillisecondsPerCandidate)
    {
        if (suitCount is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(suitCount), "Use 1 or 2 suits.");
        if (faceDownPerColumn is not (2 or 3 or 5))
            throw new ArgumentOutOfRangeException(nameof(faceDownPerColumn), "Use 2, 3, or 5 face-down cards.");
        if (maxCandidates < 1)
            throw new ArgumentOutOfRangeException(nameof(maxCandidates));
        if (maxStatesPerCandidate < 1)
            throw new ArgumentOutOfRangeException(nameof(maxStatesPerCandidate));
        if (maxMillisecondsPerCandidate < 0)
            throw new ArgumentOutOfRangeException(nameof(maxMillisecondsPerCandidate));
    }

    private sealed record ColorComponent(int Root, List<int> CardIds, int[] RankCounts);

    private sealed class DisjointSet
    {
        private readonly Dictionary<int, int> _parents = new();

        public void Add(int item) => _parents.TryAdd(item, item);

        public int Find(int item)
        {
            int parent = _parents[item];
            if (parent != item)
                _parents[item] = Find(parent);
            return _parents[item];
        }

        public void Union(int first, int second)
        {
            int firstRoot = Find(first);
            int secondRoot = Find(second);
            if (firstRoot != secondRoot)
                _parents[secondRoot] = firstRoot;
        }
    }
}

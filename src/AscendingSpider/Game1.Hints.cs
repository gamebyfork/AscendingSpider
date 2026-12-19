using System;
#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using AscendingSpider.Domain;
using AscendingSpider.Solver;

namespace AscendingSpider;

public partial class Game1
{
    private const double SpeedrunnerTimeLimitSeconds = 180.0;

    private void ClearHintState(bool clearMessage = true)
    {
        _hintState = HintState.None;
        _hintTimer = 0f;
        _isHintStock = false;
        _hintCandidates.Clear();
        _hintBoardFingerprint = string.Empty;
        _hintCandidateIndex = -1;

        if (clearMessage)
        {
            _hintMessageKey = string.Empty;
            _hintMessageTimer = 0f;
        }
    }

    private void TriggerHint()
    {
        if (_gameState == null || _currentScreen != GameScreen.Playing
            || !_isGameActive || _showTutorial || _gameState.IsWon)
            return;

        _usedHintThisGame = true;
        // Persist the achievement eligibility flag immediately, even if the
        // player closes the game before making another move.
        SaveGame();
        string fingerprint = GetHintBoardFingerprint(_gameState);
        if (!string.Equals(fingerprint, _hintBoardFingerprint, StringComparison.Ordinal))
        {
            BuildHintCandidates(_gameState);
            _hintBoardFingerprint = fingerprint;
            _hintCandidateIndex = -1;
        }

        if (_hintCandidates.Count == 0)
        {
            _hintState = HintState.None;
            _hintMessageKey = string.Empty;
            _hintMessageTimer = 0f;
            return;
        }

        _hintCandidateIndex = (_hintCandidateIndex + 1) % _hintCandidates.Count;
        HintCandidate candidate = _hintCandidates[_hintCandidateIndex];
        _hintMove = candidate.Move;
        _isHintStock = candidate.IsStockDeal;
        _hintTimer = 0f;
        _hintState = HintState.ShowTarget;

        // Hint feedback is purely visual: do not display informational text
        // in the top HUD when suggesting a stock deal or when no move is found.
        _hintMessageKey = string.Empty;
        _hintMessageTimer = 0f;
    }

    private void BuildHintCandidates(GameState state)
    {
        _hintCandidates.Clear();

        if (state.CertifiedSolutionIndex >= 0
            && state.CertifiedSolutionIndex < state.CertifiedSolution.Count)
        {
            Move nextMove = state.CertifiedSolution[state.CertifiedSolutionIndex];
            GameState check = state.Clone();
            bool isLegal = nextMove.FromColumn < 0
                ? GameEngine.TryDealFromStock(check)
                : GameEngine.TryMove(check, nextMove.FromColumn, nextMove.FromIndex, nextMove.ToColumn);

            if (isLegal)
            {
                _hintCandidates.Add(new HintCandidate(nextMove, nextMove.FromColumn < 0, 0));
                return;
            }

            state.CertifiedSolution = Array.Empty<Move>();
            state.CertifiedSolutionIndex = 0;
        }

        var solver = new SpiderSolver();
        foreach (HintSearchResult result in solver.FindInstantHintCandidates(state))
        {
            _hintCandidates.Add(new HintCandidate(
                result.Move,
                result.IsStockDeal,
                -result.Score));
        }
    }

    private void AdvanceCertifiedSolution(Move playedMove)
    {
        if (_gameState.CertifiedSolutionIndex >= _gameState.CertifiedSolution.Count)
            return;

        if (_gameState.CertifiedSolution[_gameState.CertifiedSolutionIndex] == playedMove)
        {
            _gameState.CertifiedSolutionIndex++;
            return;
        }

        _gameState.CertifiedSolution = Array.Empty<Move>();
        _gameState.CertifiedSolutionIndex = 0;
    }

    private string GetHintBoardFingerprint(GameState state)
    {
        // Preserve physical column order: Move stores concrete column indexes.
        string orderedColumns = string.Join(";", state.Tableau.Select(pile =>
            pile.FaceDownCount + ":" + string.Join(",", pile.Cards.Select(card =>
                $"{(int)card.Suit}:{(int)card.Rank}"))));
        string stock = string.Join(",", state.Stock.Select(card =>
            $"{(int)card.Suit}:{(int)card.Rank}"));

        return state.Mode + "#" + state.CompletedSequences
            + "#" + state.TotalCompletedSequences + "#" + state.EndlessLoops
            + "#" + stock + "#" + orderedColumns;
    }

    private double GetElapsedGameTimeSeconds()
        => _gameState.Mode == GameMode.Blitz ? Math.Max(0, 180.0 - _gameTimeSeconds) : _gameTimeSeconds;

    private void CheckAchievements()
    {
        bool wasEmpty = !HasAnyAchievement();
        bool unlockedNewCardBack = false;

        // Speedrunner is time-sensitive and was previously queued behind several
        // first-win achievements. If multiple achievements unlock together, its
        // notification could be delayed long enough to be missed on the result screen.
        // Queue it first so the player sees the Speedrunner toast immediately.
        if (!SaveManager.Settings.AchSpeedrun && GetElapsedGameTimeSeconds() < SpeedrunnerTimeLimitSeconds)
        {
            SaveManager.Settings.AchSpeedrun = true;
            _achievementQueue.Enqueue("AchSpeedrun");
        }

        if (!SaveManager.Settings.AchFirstWin) { SaveManager.Settings.AchFirstWin = true; _achievementQueue.Enqueue("AchFirstWin"); unlockedNewCardBack = true; }
        if (!SaveManager.Settings.AchNoUndo && !_usedUndoThisGame) { SaveManager.Settings.AchNoUndo = true; _achievementQueue.Enqueue("AchNoUndo"); unlockedNewCardBack = true; }
        if (!SaveManager.Settings.AchNoHint && !_usedHintThisGame) { SaveManager.Settings.AchNoHint = true; _achievementQueue.Enqueue("AchNoHint"); }
        if (!SaveManager.Settings.AchHardMode && _currentDifficulty == 2) { SaveManager.Settings.AchHardMode = true; _achievementQueue.Enqueue("AchHardMode"); unlockedNewCardBack = true; }
        if (!SaveManager.Settings.AchDedicated && SaveManager.Settings.Wins >= 10) { SaveManager.Settings.AchDedicated = true; _achievementQueue.Enqueue("AchDedicated"); }
        
        SaveManager.SaveSettings(); 
        if (wasEmpty && HasAnyAchievement()) RecalcMainMenuButtons();
        if (unlockedNewCardBack) RefreshCardBackSelector();
    }


}

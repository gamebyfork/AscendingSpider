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
    private void UpdateContinueButton() => _btnContinue.IsEnabled = SaveManager.HasSave();

    private void UpdateSuitCountControl()
    {
        bool supportsMultipleSuits = _selectorMode.SelectedIndex != (int)GameMode.Endless;
        _selectorSuitCount.IsEnabled = supportsMultipleSuits;
        if (!supportsMultipleSuits)
            _selectorSuitCount.SelectedIndex = 0;
    }

    private int GetSelectedSuitCount()
        => _selectorMode.SelectedIndex == (int)GameMode.Endless
            ? 1
            : _selectorSuitCount.SelectedIndex == 1 ? 2 : 1;

    private void ContinueFromNewGameSetup()
    {
        _generationErrorKey = string.Empty;
        if (GetSelectedSuitCount() == 1)
        {
            _hoveredSuitChoice = -1;
            Array.Clear(_suitChoiceHover, 0, _suitChoiceHover.Length);
            _currentScreen = GameScreen.SuitChoice;
            return;
        }

        StartNewGame(Suit.Spades);
    }

    private void StartNewGame(Suit selectedSuit)
    {
        CancelDealGeneration();
        ClearHintState();
        SaveManager.DeleteSave();
        UpdateContinueButton();
        _generationErrorKey = string.Empty;
        _currentSuit = selectedSuit;
        _currentDifficulty = _selectorDifficulty.SelectedIndex;
        _faceDownPerColumn = _currentDifficulty switch { 0 => 2, 1 => 3, 2 => 5, _ => 3 };
        _currentMode = (GameMode)_selectorMode.SelectedIndex;
        int suitCount = GetSelectedSuitCount();

        _usedUndoThisGame = false;
        _usedHintThisGame = false;
        _currentScreen = GameScreen.Generating;
        int faceDown = _faceDownPerColumn;
        GameMode mode = _currentMode;
        Suit dealSuit = _currentSuit;
        _dealGenerationCancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = _dealGenerationCancellation.Token;
        _dealGenerationTask = Task.Run(() => SpiderDealGenerator.GenerateCertifiedDeal(
            suitCount,
            faceDown,
            mode,
            dealSuit,
            cancellationToken).Deal);
    }

    private void UpdateSuitChoice(GameTime gameTime, MouseState mouseState)
    {
        _btnBackSuitChoice.Update(mouseState, _previousMouseState, _clickSound, _hoverButtonSound);
        if (_currentScreen != GameScreen.SuitChoice)
            return;

        int hoveredSuit = GetHoveredSuitChoice(mouseState.Position);
        if (hoveredSuit != _hoveredSuitChoice)
        {
            if (hoveredSuit >= 0)
                _hoverCardSound.Play();
            _hoveredSuitChoice = hoveredSuit;
        }

        float deltaTime = (float)gameTime.ElapsedGameTime.TotalSeconds;
        float blend = 1f - MathF.Exp(-deltaTime * 14f);
        for (int suitIndex = 0; suitIndex < _suitChoiceHover.Length; suitIndex++)
        {
            float target = suitIndex == _hoveredSuitChoice ? 1f : 0f;
            _suitChoiceHover[suitIndex] = MathHelper.Lerp(_suitChoiceHover[suitIndex], target, blend);
        }

        if (_hoveredSuitChoice >= 0
            && mouseState.LeftButton == ButtonState.Released
            && _previousMouseState.LeftButton == ButtonState.Pressed)
        {
            _clickSound.Play();
            StartNewGame((Suit)_hoveredSuitChoice);
        }
    }

    private void CancelDealGeneration()
    {
        CancellationTokenSource? cancellation = _dealGenerationCancellation;
        Task<GameState>? task = _dealGenerationTask;
        cancellation?.Cancel();
        _dealGenerationCancellation = null;
        _dealGenerationTask = null;

        if (cancellation == null)
            return;
        if (task == null || task.IsCompleted)
        {
            cancellation.Dispose();
            return;
        }

        _ = task.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
                cancellation.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void RestartCurrentDeal() => StartNewGame(_currentSuit);
    private void ApplyGeneratedDeal(GameState generated)
    {
        _gameState = generated;
        MarkProgressCheckDirty();

        GameEngine.Reset();
        _undoStack.Clear();
        _animations.Clear();
        _hiddenCards.Clear();
        _flipAnims.Clear();
        _particles.Clear();
        _hintState = HintState.None;
        _isDragging = false;
        _stuckSoundPlayed = false;
       

        if (_gameState.Mode == GameMode.Blitz)
            _gameTimeSeconds = 180.0;
        else
            _gameTimeSeconds = 0;

        _isGameActive = true;
        _winHandled = false;
        _winConfettiTimer = 0f;
        SaveManager.Settings.CurrentGameTime = 0;
        _currentScreen = GameScreen.Playing;
        if (!SaveManager.Settings.HasSeenTutorial)
            _showTutorial = true;

        _dealDistSoundInstance?.Stop();
        _dealDistSoundStarted = false;

        for (int col = 0; col < 10; col++)
        {
            var pile = _gameState.Tableau[col];
            for (int i = 0; i < pile.Count; i++)
            {
                var targetPos = GetCardPosition(col, i, _gameState);
                var startPos = new Vector2(StockX, StockY);
                _animations.Add(new CardAnimation
                {
                    Card = pile.Cards[i],
                    StartPos = startPos,
                    EndPos = new Vector2(targetPos.X, targetPos.Y),
                    Duration = 0.4f,
                    Time = 0,
                    Delay = (col * 5 + i) * 0.04f,
                    IsFaceDown = i < pile.FaceDownCount,
                    IsArc = true,
                    TargetCol = col,
                    TargetIndex = i
                });
                _hiddenCards.Add((col, i));
            }
        }
    }

    private void LoadGame()
    {
        var loaded = SaveManager.Load();
        if (loaded.HasValue) {
            // Resume the dealt board directly and avoid replaying the deal sound.
            _dealDistSoundInstance?.Stop();
            _dealDistSoundStarted = true;

            _gameState = loaded.Value.State;
            MarkProgressCheckDirty();
            _currentSuit = _gameState.SelectedSuit;
            _currentMode = _gameState.Mode;
            _selectorMode.SelectedIndex = (int)_currentMode;
            _faceDownPerColumn = loaded.Value.FaceDownPerColumn;
            _selectorSuitCount.SelectedIndex = _gameState.SuitCount == 2 ? 1 : 0;
            UpdateSuitCountControl();
            _currentDifficulty = _faceDownPerColumn switch { 2 => 0, 3 => 1, _ => 2 };
            _selectorDifficulty.SelectedIndex = _currentDifficulty;
            GameEngine.Reset(); _undoStack.Clear(); _animations.Clear(); _hiddenCards.Clear(); _flipAnims.Clear(); _particles.Clear();
            _hintState = HintState.None; _isDragging = false; _stuckSoundPlayed = false; _currentScreen = GameScreen.Playing;
            double savedGameTime = loaded.Value.CurrentGameTime
                ?? SaveManager.Settings.CurrentGameTime;

            if (_gameState.Mode == GameMode.Blitz)
            {
                // New saves preserve the exact remaining time in save.json.
                // Older saves fall back to settings; when that value was never
                // written, avoid incorrectly resuming an in-progress game at zero.
                _gameTimeSeconds = loaded.Value.CurrentGameTime.HasValue
                    ? Math.Clamp(savedGameTime, 0.0, 180.0)
                    : (savedGameTime > 0.0
                        ? Math.Clamp(savedGameTime, 0.0, 180.0)
                        : 180.0);
            }
            else
            {
                _gameTimeSeconds = Math.Max(0.0, savedGameTime);
            }

            _isGameActive = true;
            _winHandled = false;
            _winConfettiTimer = 0f;
            _usedUndoThisGame = loaded.Value.UsedUndoThisGame;
            _usedHintThisGame = loaded.Value.UsedHintThisGame;
            // Legacy saves lack enough history to preserve achievement eligibility.
            RefreshCardBackSelector();
        }
    }

    private void SaveGame()
    {
        if (_gameState != null && !_gameState.IsWon)
        {
            SaveManager.Settings.CurrentGameTime = Math.Max(0.0, _gameTimeSeconds);
            SaveManager.Save(
                _gameState,
                _faceDownPerColumn,
                _gameTimeSeconds,
                _usedUndoThisGame,
                _usedHintThisGame);
            // Keep the legacy settings field up to date for compatibility with
            // save files created by older versions of the game.
            SaveManager.SaveSettings();
            UpdateContinueButton();
        }
        else if (_gameState?.IsWon == true)
        {
            // Never leave a pre-win checkpoint available to the Continue button.
            SaveManager.DeleteSave();
            UpdateContinueButton();
        }
    }
}

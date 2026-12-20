using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace imgsaver
{
    public enum SnakeDirection
    {
        Up,
        Down,
        Left,
        Right
    }

    public enum BonusType
    {
        None,
        GoldenGem,
        SlowMo
    }

    public readonly struct GridPoint : IEquatable<GridPoint>
    {
        public int X { get; }
        public int Y { get; }

        [JsonConstructor]
        public GridPoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public bool Equals(GridPoint other) => X == other.X && Y == other.Y;
        public override bool Equals(object? obj) => obj is GridPoint other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public static bool operator ==(GridPoint left, GridPoint right) => left.Equals(right);
        public static bool operator !=(GridPoint left, GridPoint right) => !left.Equals(right);
    }

    public class MovingTrap
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Dx { get; set; }
        public int Dy { get; set; }
        public int MinBound { get; set; }
        public int MaxBound { get; set; }
        public int TickCounter { get; set; }
        public int MoveEveryTicks { get; set; } = 2;
    }

    public class PortalPair
    {
        public GridPoint A { get; set; }
        public GridPoint B { get; set; }
        public int ColorIndex { get; set; }
    }

    public class SnakeSessionSnapshot
    {
        public int Score { get; set; }
        public int Level { get; set; }
        public int CoinsInLevel { get; set; }
        public int CoinsTarget { get; set; }
        public int SlowMoTicksRemaining { get; set; }
        public SnakeDirection Direction { get; set; }
        public List<GridPoint> Snake { get; set; } = new();
        public GridPoint Coin { get; set; }
        public BonusType ActiveBonusType { get; set; }
        public GridPoint BonusPoint { get; set; }
        public int BonusTicksRemaining { get; set; }
        public List<MovingTrap> MovingTraps { get; set; } = new();
        public bool IsGameOver { get; set; }
    }

    public class SnakeSavedData
    {
        public int HighScore { get; set; }
        public int HighestLevel { get; set; } = 1;
        public double Opacity { get; set; } = 0.78;
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        public SnakeSessionSnapshot? SavedSession { get; set; }
    }

    public static class SnakeGameStorage
    {
        private static string FilePath => DataPathManager.GetSettingsFilePath("snake_game_state.json");

        public static SnakeSavedData Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    var data = JsonConvert.DeserializeObject<SnakeSavedData>(json);
                    if (data != null)
                    {
                        data.Opacity = Math.Clamp(data.Opacity, 0.30, 0.98);
                        if (data.HighestLevel < 1) data.HighestLevel = 1;
                        return data;
                    }
                }
            }
            catch
            {
                // Ignore corrupt state and return defaults.
            }

            return new SnakeSavedData();
        }

        public static void Save(SnakeSavedData data)
        {
            try
            {
                string? dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonConvert.SerializeObject(data, Formatting.Indented);
                File.WriteAllText(FilePath, json);
            }
            catch
            {
                // Non-critical persistence; avoid crashing UI.
            }
        }
    }

    public class SnakeStepResult
    {
        public bool AteCoin { get; set; }
        public bool AteBonus { get; set; }
        public bool LeveledUp { get; set; }
        public bool GameOver { get; set; }
        public bool HighScoreBeaten { get; set; }
    }

    public class SnakeGameEngine
    {
        public const int GridSize = 24;

        private readonly Random _rng = new();
        private readonly Queue<SnakeDirection> _inputQueue = new(2);
        private readonly HashSet<GridPoint> _wallSet = new();

        public List<GridPoint> Snake { get; } = new();
        public IReadOnlyCollection<GridPoint> Walls => _wallSet;
        public List<PortalPair> Portals { get; } = new();
        public List<MovingTrap> MovingTraps { get; } = new();

        public GridPoint Coin { get; private set; }
        public BonusType ActiveBonusType { get; private set; } = BonusType.None;
        public GridPoint BonusPoint { get; private set; }
        public int BonusTicksRemaining { get; private set; }
        public int SlowMoTicksRemaining { get; private set; }

        public SnakeDirection CurrentDirection { get; private set; } = SnakeDirection.Right;
        public int Score { get; private set; }
        public int HighScore { get; private set; }
        public int HighestLevel { get; private set; } = 1;
        public int Level { get; private set; } = 1;
        public int CoinsInLevel { get; private set; }
        public int CoinsTarget { get; private set; } = 5;
        public bool IsGameOver { get; private set; }
        public int LevelUpBannerTicks { get; private set; }

        public int CurrentTickIntervalMs
        {
            get
            {
                int baseMs = Math.Max(58, 152 - (Level - 1) * 9);
                if (SlowMoTicksRemaining > 0)
                    baseMs = (int)(baseMs * 1.38);
                return baseMs;
            }
        }

        public void SetRecords(int highScore, int highestLevel)
        {
            HighScore = Math.Max(0, highScore);
            HighestLevel = Math.Max(1, highestLevel);
        }

        public void StartNewGame()
        {
            Score = 0;
            Level = 1;
            CoinsInLevel = 0;
            CoinsTarget = GetCoinsTargetForLevel(1);
            IsGameOver = false;
            SlowMoTicksRemaining = 0;
            ActiveBonusType = BonusType.None;
            BonusTicksRemaining = 0;
            LevelUpBannerTicks = 0;
            _inputQueue.Clear();

            BuildLevelEnvironment(Level);
            ResetSnakeToSafeSpawn(initialLength: 4);
            SpawnCoin();
        }

        public bool RestoreFromSnapshot(SnakeSessionSnapshot? snapshot, int highScore, int highestLevel)
        {
            SetRecords(highScore, highestLevel);
            if (snapshot == null || snapshot.Snake == null || snapshot.Snake.Count < 2 || snapshot.IsGameOver)
                return false;

            Score = Math.Max(0, snapshot.Score);
            Level = Math.Max(1, snapshot.Level);
            CoinsInLevel = Math.Max(0, snapshot.CoinsInLevel);
            CoinsTarget = snapshot.CoinsTarget > 0 ? snapshot.CoinsTarget : GetCoinsTargetForLevel(Level);
            SlowMoTicksRemaining = Math.Max(0, snapshot.SlowMoTicksRemaining);
            CurrentDirection = snapshot.Direction;
            IsGameOver = false;
            LevelUpBannerTicks = 0;
            _inputQueue.Clear();

            BuildLevelEnvironment(Level);

            Snake.Clear();
            Snake.AddRange(snapshot.Snake);

            if (snapshot.MovingTraps != null && snapshot.MovingTraps.Count == MovingTraps.Count)
            {
                MovingTraps.Clear();
                MovingTraps.AddRange(snapshot.MovingTraps);
            }

            Coin = snapshot.Coin;
            if (IsCellBlockedForCoin(Coin))
                SpawnCoin();

            ActiveBonusType = snapshot.ActiveBonusType;
            BonusPoint = snapshot.BonusPoint;
            BonusTicksRemaining = snapshot.BonusTicksRemaining;
            if (ActiveBonusType != BonusType.None && (BonusTicksRemaining <= 0 || IsCellBlockedForCoin(BonusPoint)))
            {
                ActiveBonusType = BonusType.None;
                BonusTicksRemaining = 0;
            }

            return true;
        }

        public SnakeSessionSnapshot CreateSnapshot()
        {
            return new SnakeSessionSnapshot
            {
                Score = Score,
                Level = Level,
                CoinsInLevel = CoinsInLevel,
                CoinsTarget = CoinsTarget,
                SlowMoTicksRemaining = SlowMoTicksRemaining,
                Direction = CurrentDirection,
                Snake = new List<GridPoint>(Snake),
                Coin = Coin,
                ActiveBonusType = ActiveBonusType,
                BonusPoint = BonusPoint,
                BonusTicksRemaining = BonusTicksRemaining,
                MovingTraps = new List<MovingTrap>(MovingTraps),
                IsGameOver = IsGameOver
            };
        }

        public void EnqueueDirection(SnakeDirection dir)
        {
            if (IsGameOver) return;

            SnakeDirection lastPlanned = _inputQueue.Count > 0 ? GetLastQueuedDirection() : CurrentDirection;
            if (dir == lastPlanned || IsOpposite(dir, lastPlanned))
                return;

            if (_inputQueue.Count < 2)
                _inputQueue.Enqueue(dir);
        }

        private SnakeDirection GetLastQueuedDirection()
        {
            SnakeDirection last = CurrentDirection;
            foreach (var d in _inputQueue)
                last = d;
            return last;
        }

        private static bool IsOpposite(SnakeDirection a, SnakeDirection b)
        {
            return (a == SnakeDirection.Up && b == SnakeDirection.Down) ||
                   (a == SnakeDirection.Down && b == SnakeDirection.Up) ||
                   (a == SnakeDirection.Left && b == SnakeDirection.Right) ||
                   (a == SnakeDirection.Right && b == SnakeDirection.Left);
        }

        public SnakeStepResult Step()
        {
            var result = new SnakeStepResult();
            if (IsGameOver || Snake.Count == 0)
            {
                result.GameOver = true;
                return result;
            }

            if (LevelUpBannerTicks > 0)
                LevelUpBannerTicks--;

            if (SlowMoTicksRemaining > 0)
                SlowMoTicksRemaining--;

            if (ActiveBonusType != BonusType.None)
            {
                BonusTicksRemaining--;
                if (BonusTicksRemaining <= 0)
                    ActiveBonusType = BonusType.None;
            }

            if (_inputQueue.Count > 0)
                CurrentDirection = _inputQueue.Dequeue();

            // Advance moving traps first and check if they hit the snake.
            AdvanceMovingTraps();

            GridPoint head = Snake[0];
            GridPoint next = CurrentDirection switch
            {
                SnakeDirection.Up => new GridPoint(head.X, head.Y - 1),
                SnakeDirection.Down => new GridPoint(head.X, head.Y + 1),
                SnakeDirection.Left => new GridPoint(head.X - 1, head.Y),
                SnakeDirection.Right => new GridPoint(head.X + 1, head.Y),
                _ => head
            };

            // Check portal teleportation before wall/bounds check.
            foreach (var portal in Portals)
            {
                if (next == portal.A)
                {
                    next = StepOneFrom(portal.B, CurrentDirection);
                    break;
                }
                if (next == portal.B)
                {
                    next = StepOneFrom(portal.A, CurrentDirection);
                    break;
                }
            }

            // Bounds or static wall collision.
            if (next.X < 0 || next.X >= GridSize || next.Y < 0 || next.Y >= GridSize || _wallSet.Contains(next))
            {
                IsGameOver = true;
                result.GameOver = true;
                return result;
            }

            // Moving trap collision.
            foreach (var trap in MovingTraps)
            {
                if (trap.X == next.X && trap.Y == next.Y)
                {
                    IsGameOver = true;
                    result.GameOver = true;
                    return result;
                }
            }

            bool willEatCoin = next == Coin;
            bool willEatBonus = ActiveBonusType != BonusType.None && next == BonusPoint;

            // Self-collision check (tail vacates unless growing).
            int bodyCheckCount = (willEatCoin || willEatBonus) ? Snake.Count : Snake.Count - 1;
            for (int i = 0; i < bodyCheckCount; i++)
            {
                if (Snake[i] == next)
                {
                    IsGameOver = true;
                    result.GameOver = true;
                    return result;
                }
            }

            Snake.Insert(0, next);
            if (!willEatCoin && !willEatBonus)
                Snake.RemoveAt(Snake.Count - 1);

            // Check if a moving trap moved onto any snake segment.
            foreach (var trap in MovingTraps)
            {
                for (int i = 0; i < Snake.Count; i++)
                {
                    if (Snake[i].X == trap.X && Snake[i].Y == trap.Y)
                    {
                        IsGameOver = true;
                        result.GameOver = true;
                        return result;
                    }
                }
            }

            if (willEatCoin)
            {
                result.AteCoin = true;
                Score += 10 * Level;
                CoinsInLevel++;

                if (Score > HighScore)
                {
                    HighScore = Score;
                    result.HighScoreBeaten = true;
                }

                if (CoinsInLevel >= CoinsTarget)
                {
                    Level++;
                    if (Level > HighestLevel)
                        HighestLevel = Level;

                    CoinsInLevel = 0;
                    CoinsTarget = GetCoinsTargetForLevel(Level);
                    ActiveBonusType = BonusType.None;
                    BonusTicksRemaining = 0;
                    LevelUpBannerTicks = 14;
                    result.LeveledUp = true;

                    int keepLength = Math.Min(Snake.Count, 18);
                    BuildLevelEnvironment(Level);
                    ResetSnakeToSafeSpawn(keepLength);
                    SpawnCoin();
                }
                else
                {
                    SpawnCoin();
                    MaybeSpawnBonus();
                }
            }
            else if (willEatBonus)
            {
                result.AteBonus = true;
                if (ActiveBonusType == BonusType.GoldenGem)
                {
                    Score += 35 * Level;
                }
                else if (ActiveBonusType == BonusType.SlowMo)
                {
                    Score += 20 * Level;
                    SlowMoTicksRemaining = 32;
                }

                if (Score > HighScore)
                {
                    HighScore = Score;
                    result.HighScoreBeaten = true;
                }

                ActiveBonusType = BonusType.None;
                BonusTicksRemaining = 0;
            }

            return result;
        }

        private static GridPoint StepOneFrom(GridPoint origin, SnakeDirection dir)
        {
            return dir switch
            {
                SnakeDirection.Up => new GridPoint(origin.X, origin.Y - 1),
                SnakeDirection.Down => new GridPoint(origin.X, origin.Y + 1),
                SnakeDirection.Left => new GridPoint(origin.X - 1, origin.Y),
                SnakeDirection.Right => new GridPoint(origin.X + 1, origin.Y),
                _ => origin
            };
        }

        private void AdvanceMovingTraps()
        {
            foreach (var trap in MovingTraps)
            {
                trap.TickCounter++;
                if (trap.TickCounter < trap.MoveEveryTicks)
                    continue;

                trap.TickCounter = 0;
                int nextX = trap.X + trap.Dx;
                int nextY = trap.Y + trap.Dy;

                if (trap.Dx != 0)
                {
                    if (nextX < trap.MinBound || nextX > trap.MaxBound)
                    {
                        trap.Dx = -trap.Dx;
                        nextX = trap.X + trap.Dx;
                    }
                    trap.X = nextX;
                }
                else if (trap.Dy != 0)
                {
                    if (nextY < trap.MinBound || nextY > trap.MaxBound)
                    {
                        trap.Dy = -trap.Dy;
                        nextY = trap.Y + trap.Dy;
                    }
                    trap.Y = nextY;
                }
            }
        }

        private static int GetCoinsTargetForLevel(int level) => Math.Min(15, 5 + (level - 1) * 2);

        private void ResetSnakeToSafeSpawn(int initialLength)
        {
            Snake.Clear();
            _inputQueue.Clear();
            CurrentDirection = SnakeDirection.Right;

            int spawnY = GridSize / 2;
            int headX = 6;
            for (int i = 0; i < initialLength; i++)
            {
                int x = Math.Max(0, headX - i);
                Snake.Add(new GridPoint(x, spawnY));
            }
        }

        private void BuildLevelEnvironment(int level)
        {
            _wallSet.Clear();
            Portals.Clear();
            MovingTraps.Clear();

            if (level == 1)
                return; // Open arena for Level 1.

            int pattern = (level - 2) % 5;

            switch (pattern)
            {
                case 0: // Corner pillars + center cross-gates
                    AddBoxWalls(3, 3, 5, 4);
                    AddBoxWalls(18, 3, 20, 4);
                    AddBoxWalls(3, 19, 5, 20);
                    AddBoxWalls(18, 19, 20, 20);
                    AddVerticalWall(12, 6, 9);
                    AddVerticalWall(12, 14, 17);
                    break;

                case 1: // Horizontal corridors + 1 Portal pair
                    AddHorizontalWall(5, 4, 10);
                    AddHorizontalWall(5, 14, 19);
                    AddHorizontalWall(18, 4, 10);
                    AddHorizontalWall(18, 14, 19);
                    Portals.Add(new PortalPair
                    {
                        A = new GridPoint(2, 2),
                        B = new GridPoint(21, 21),
                        ColorIndex = 0
                    });
                    break;

                case 2: // Spiral chambers + Moving Trap
                    AddHorizontalWall(7, 4, 16);
                    AddHorizontalWall(16, 7, 19);
                    AddVerticalWall(16, 7, 10);
                    AddVerticalWall(7, 14, 16);
                    MovingTraps.Add(new MovingTrap
                    {
                        X = 11, Y = 4, Dx = 1, Dy = 0,
                        MinBound = 5, MaxBound = 18, MoveEveryTicks = 2
                    });
                    break;

                case 3: // Checkerboard pillars + 2 Portals + 2 Moving Traps
                    for (int x = 5; x <= 19; x += 4)
                    {
                        for (int y = 5; y <= 19; y += 4)
                        {
                            if (y == GridSize / 2 && x <= 8) continue;
                            _wallSet.Add(new GridPoint(x, y));
                        }
                    }
                    Portals.Add(new PortalPair { A = new GridPoint(2, 2), B = new GridPoint(21, 21), ColorIndex = 0 });
                    Portals.Add(new PortalPair { A = new GridPoint(21, 2), B = new GridPoint(2, 21), ColorIndex = 1 });
                    MovingTraps.Add(new MovingTrap { X = 10, Y = 3, Dx = 1, Dy = 0, MinBound = 4, MaxBound = 19, MoveEveryTicks = 2 });
                    MovingTraps.Add(new MovingTrap { X = 14, Y = 20, Dx = -1, Dy = 0, MinBound = 4, MaxBound = 19, MoveEveryTicks = 2 });
                    break;

                case 4: // Fortress + vertical & horizontal traps + 2 Portals
                    AddVerticalWall(9, 4, 9);
                    AddVerticalWall(9, 15, 19);
                    AddVerticalWall(15, 4, 9);
                    AddVerticalWall(15, 15, 19);
                    AddHorizontalWall(4, 10, 14);
                    AddHorizontalWall(19, 10, 14);
                    Portals.Add(new PortalPair { A = new GridPoint(1, 12), B = new GridPoint(22, 12), ColorIndex = 0 });
                    Portals.Add(new PortalPair { A = new GridPoint(12, 1), B = new GridPoint(12, 22), ColorIndex = 1 });
                    MovingTraps.Add(new MovingTrap { X = 12, Y = 7, Dx = 0, Dy = 1, MinBound = 6, MaxBound = 17, MoveEveryTicks = 2 });
                    MovingTraps.Add(new MovingTrap { X = 4, Y = 8, Dx = 0, Dy = 1, MinBound = 4, MaxBound = 19, MoveEveryTicks = 2 });
                    break;
            }

            // Add extra procedural obstacles on higher levels (Level 7+).
            if (level >= 7)
            {
                int extraWalls = Math.Min(16, (level - 6) * 2);
                var levelRng = new Random(level * 7919);
                for (int i = 0; i < extraWalls; i++)
                {
                    int wx = levelRng.Next(2, GridSize - 2);
                    int wy = levelRng.Next(2, GridSize - 2);
                    var candidate = new GridPoint(wx, wy);
                    if (!IsInSafeSpawnZone(candidate) && !IsPortalCell(candidate))
                        _wallSet.Add(candidate);
                }
            }

            // Ensure spawn corridor is always free of walls.
            for (int x = 0; x <= 9; x++)
                _wallSet.Remove(new GridPoint(x, GridSize / 2));
        }

        private void AddHorizontalWall(int y, int xStart, int xEnd)
        {
            for (int x = xStart; x <= xEnd; x++)
            {
                var p = new GridPoint(x, y);
                if (!IsInSafeSpawnZone(p))
                    _wallSet.Add(p);
            }
        }

        private void AddVerticalWall(int x, int yStart, int yEnd)
        {
            for (int y = yStart; y <= yEnd; y++)
            {
                var p = new GridPoint(x, y);
                if (!IsInSafeSpawnZone(p))
                    _wallSet.Add(p);
            }
        }

        private void AddBoxWalls(int x1, int y1, int x2, int y2)
        {
            for (int x = x1; x <= x2; x++)
                for (int y = y1; y <= y2; y++)
                {
                    var p = new GridPoint(x, y);
                    if (!IsInSafeSpawnZone(p))
                        _wallSet.Add(p);
                }
        }

        private static bool IsInSafeSpawnZone(GridPoint p) => p.Y == GridSize / 2 && p.X >= 0 && p.X <= 9;

        private bool IsPortalCell(GridPoint p)
        {
            foreach (var portal in Portals)
                if (portal.A == p || portal.B == p)
                    return true;
            return false;
        }

        private bool IsCellBlockedForCoin(GridPoint p)
        {
            if (_wallSet.Contains(p) || IsPortalCell(p))
                return true;

            foreach (var s in Snake)
                if (s == p) return true;

            foreach (var t in MovingTraps)
                if (t.X == p.X && t.Y == p.Y) return true;

            return false;
        }

        private void SpawnCoin()
        {
            for (int attempt = 0; attempt < 250; attempt++)
            {
                var candidate = new GridPoint(_rng.Next(0, GridSize), _rng.Next(0, GridSize));
                if (!IsCellBlockedForCoin(candidate))
                {
                    Coin = candidate;
                    return;
                }
            }

            // Fallback linear scan.
            for (int y = 0; y < GridSize; y++)
            {
                for (int x = 0; x < GridSize; x++)
                {
                    var candidate = new GridPoint(x, y);
                    if (!IsCellBlockedForCoin(candidate))
                    {
                        Coin = candidate;
                        return;
                    }
                }
            }
        }

        private void MaybeSpawnBonus()
        {
            if (ActiveBonusType != BonusType.None || Level < 2)
                return;

            if (_rng.NextDouble() > 0.24)
                return;

            for (int attempt = 0; attempt < 120; attempt++)
            {
                var candidate = new GridPoint(_rng.Next(0, GridSize), _rng.Next(0, GridSize));
                if (candidate != Coin && !IsCellBlockedForCoin(candidate))
                {
                    BonusPoint = candidate;
                    ActiveBonusType = _rng.NextDouble() < 0.55 ? BonusType.GoldenGem : BonusType.SlowMo;
                    BonusTicksRemaining = 48;
                    return;
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;

namespace Hajimi
{
    // Seconds and logical playfield coordinates. No clock or rendering dependency.
    internal sealed class StarRound
    {
        internal const double Duration = 20, Width = 432, CatchY = 396, Radius = 40;
        private const double StartY = 70, Speed = 660, Epsilon = 1e-9;
        private const int Count = 30, GoldCount = 4, GoldValue = 3, Streak = 5, Bonus = 2;
        internal const int MaxScore = Count + GoldCount * (GoldValue - 1) + Count / Streak * Bonus;
        private readonly Drop[] pattern = new Drop[Count];
        private int next;

        internal sealed class Drop
        {
            internal readonly double X, Start, Arrival;
            internal readonly bool Gold;
            internal double Y = StartY;

            internal Drop(int index, double x, bool gold)
            {
                X = x;
                Gold = gold;
                // Gaps shrink by 10 ms each time, from 0.76 s to 0.48 s.
                Arrival = 1.75 + index * (0.76 - 0.005 * (index - 1));
                Start = Arrival - (1.75 - 0.015 * index);
            }
        }

        internal readonly List<Drop> Drops = new List<Drop>(4);
        internal double PlayerX { get; private set; }
        internal double Elapsed { get; private set; }
        internal int Score { get; private set; }
        internal int Combo { get; private set; }
        internal int BestCombo { get; private set; }
        internal int Caught { get; private set; }
        internal int Missed { get; private set; }
        internal bool Finished { get { return Elapsed >= Duration; } }

        internal StarRound(int seed)
        {
            var rng = new Random(seed);
            const int group = Count / GoldCount;
            int lane = 3, gold = 0;
            for (int i = 0; i < pattern.Length; ++i)
            {
                // Four gold stars every round, with a different rhythm per seed.
                if (i % group == 0 && i / group < GoldCount) gold = i + rng.Next(3, group);
                if (i > 0)
                {
                    // Skip the previous lane. Even the widest jump takes under
                    // 0.27 seconds, leaving time to react at the fastest pace.
                    int pick = rng.Next(Math.Max(0, lane - 3), Math.Min(6, lane + 3));
                    lane = pick < lane ? pick : pick + 1;
                }
                pattern[i] = new Drop(i, (lane + 1) * Width / 8, i == gold);
            }
            PlayerX = Width / 2;
            Advance(0, PlayerX);
        }

        private void Advance(double time, double target)
        {
            double reach = Speed * (time - Elapsed);
            PlayerX = Math.Max(PlayerX - reach, Math.Min(PlayerX + reach, target));
            Elapsed = time;
            while (next < pattern.Length && pattern[next].Start <= time + Epsilon)
                Drops.Add(pattern[next++]);
            foreach (var star in Drops)
            {
                double t = Math.Max(0, time - star.Start) / (star.Arrival - star.Start);
                star.Y = StartY + (CatchY - StartY) * t * (0.55 + 0.45 * t);
            }
        }

        internal void Step(double seconds, double targetX, Action<double, bool, int> onCatch)
        {
            if (Finished || !(seconds > 0) || double.IsInfinity(seconds)) return;
            double end = Elapsed + seconds;
            if (end >= Duration - Epsilon) end = Duration;
            double target = double.IsNaN(targetX) || double.IsInfinity(targetX)
                ? PlayerX : Math.Max(Radius, Math.Min(Width - Radius, targetX));

            // Resolve each crossing at its exact time, even after a slow frame.
            while (Caught + Missed < pattern.Length)
            {
                var star = pattern[Caught + Missed];
                if (star.Arrival > end + Epsilon) break;
                Advance(star.Arrival, target);
                Drops.RemoveAt(0);
                if (Math.Abs(PlayerX - star.X) > Radius + Epsilon)
                {
                    Missed++;
                    Combo = 0;
                    continue;
                }
                Caught++;
                Combo++;
                BestCombo = Math.Max(BestCombo, Combo);
                int points = (star.Gold ? GoldValue : 1) + (Combo % Streak == 0 ? Bonus : 0);
                Score += points;
                if (onCatch != null) onCatch(star.X, star.Gold, points);
            }
            Advance(Math.Max(end, Elapsed), target);
        }
    }
}

// M5: the rules of one round, and nothing else. A plain class (no MonoBehaviour, no Unity objects)
// so it is unit-tested directly; MonsterGameController feeds it time and kills and shows what it
// says. For a shared (multiplayer) round this is the state a server owns and every phone mirrors:
// total, killed, elapsed time, phase.
//
//   Idle     no map on the floor.
//   Running  Begin(n) was called: n monsters are out, the timer runs, there is no respawn.
//            RegisterKill() counts one down; the last one ends the round.
//   Won      the timer has stopped at the winning time. Begin(n) again starts the next round
//            ("Play again"); Reset() goes back to Idle (the map left the floor).
// There is no way to lose. An area change does not touch the round: count and timer carry on.
// The best time is kept across rounds and across Reset for as long as the object lives (a session).
using UnityEngine;

namespace ArMap.Game
{
    public enum RoundPhase { Idle, Running, Won }

    public sealed class MonsterRound
    {
        public RoundPhase Phase { get; private set; }
        /// <summary>Monsters this round started with.</summary>
        public int Total { get; private set; }
        public int Killed { get; private set; }
        public int Left => Total - Killed;
        /// <summary>Seconds since the round began; frozen at the winning time once won.</summary>
        public float ElapsedSeconds { get; private set; }
        /// <summary>False until a round has been won.</summary>
        public bool HasBest { get; private set; }
        /// <summary>Fastest win since this object was made.</summary>
        public float BestSeconds { get; private set; }
        /// <summary>True when the round just won set (or equalled) the best time.</summary>
        public bool LastWinWasBest { get; private set; }
        public bool IsRunning => Phase == RoundPhase.Running;

        /// <summary>Starts a round with <paramref name="monsterCount"/> monsters. A count below 1
        /// starts nothing (Idle). Whatever round was on is dropped.</summary>
        public void Begin(int monsterCount)
        {
            Total = Mathf.Max(0, monsterCount);
            Killed = 0;
            ElapsedSeconds = 0f;
            LastWinWasBest = false;
            Phase = Total > 0 ? RoundPhase.Running : RoundPhase.Idle;
        }

        /// <summary>Advances the timer. Only a running round keeps time.</summary>
        public void Tick(float deltaSeconds)
        {
            if (Phase != RoundPhase.Running || !(deltaSeconds > 0f)) return;
            ElapsedSeconds += deltaSeconds;
        }

        /// <summary>One monster of the round died. Returns true when it was the last one: the round
        /// is then Won and the best time is updated. Ignored outside a running round.</summary>
        public bool RegisterKill()
        {
            if (Phase != RoundPhase.Running) return false;
            Killed++;
            if (Killed < Total) return false;
            Killed = Total;
            Phase = RoundPhase.Won;
            LastWinWasBest = !HasBest || ElapsedSeconds <= BestSeconds;
            if (LastWinWasBest)
            {
                HasBest = true;
                BestSeconds = ElapsedSeconds;
            }
            return true;
        }

        /// <summary>The map left the floor: no round. The best time stays.</summary>
        public void Reset()
        {
            Phase = RoundPhase.Idle;
            Total = 0;
            Killed = 0;
            ElapsedSeconds = 0f;
            LastWinWasBest = false;
        }

        // ---- What the HUD shows ---------------------------------------------------------------

        /// <summary>Whole seconds as shown on the clock (rounded down), never negative.</summary>
        public static int WholeSeconds(float seconds) => seconds > 0f ? Mathf.FloorToInt(seconds) : 0;

        /// <summary>m:ss, e.g. 0:07, 1:05, 12:00.</summary>
        public static string FormatTime(int wholeSeconds)
        {
            if (wholeSeconds < 0) wholeSeconds = 0;
            int seconds = wholeSeconds % 60;
            return (wholeSeconds / 60) + (seconds < 10 ? ":0" : ":") + seconds;
        }

        public static string FormatTime(float seconds) => FormatTime(WholeSeconds(seconds));

        public static string HudText(int left, int total, int wholeSeconds)
            => "Monsters left: " + left + " / " + total + "   " + FormatTime(wholeSeconds);

        public const string WinTitle = "City saved!";

        public static string WinBody(float seconds, float bestSeconds, bool isNewBest)
            => "Time " + FormatTime(seconds) + "\n"
                + (isNewBest ? "New best time!" : "Best " + FormatTime(bestSeconds));

        public static string KillText(int left)
            => left == 1 ? "Got one! 1 monster to go" : "Got one! " + left + " monsters to go";
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>One judge's card for one round, 10-point must system: the winner gets 10.</summary>
    public readonly struct JudgeScore
    {
        public readonly int player, opponent;

        public JudgeScore(int player, int opponent)
        {
            this.player = player;
            this.opponent = opponent;
        }
    }

    public sealed class RoundScorecard
    {
        public int round;
        public JudgeScore[] judges = new JudgeScore[BoxingJudges.Count];
    }

    /// <summary>How the three judges split after the last round.</summary>
    public readonly struct JudgeDecision
    {
        public readonly BoxingMatch.Result result;
        public readonly string description; // "Unanimous decision", "Split decision", ...
        public readonly int judgesForPlayer, judgesForOpponent, judgesEven;

        public JudgeDecision(BoxingMatch.Result result, string description, int forPlayer, int forOpponent, int even)
        {
            this.result = result;
            this.description = description;
            judgesForPlayer = forPlayer;
            judgesForOpponent = forOpponent;
            judgesEven = even;
        }
    }

    /// <summary>
    /// Three judges score each round with the professional 10-point must system.
    ///
    /// - The round's winner gets 10, the loser 9.
    /// - A knockdown takes one more point off the loser (10-8). Two knockdowns, or a knockdown in a round the winner
    ///   clearly dominated, make it 10-7. 10-7 is the lowest score.
    /// - A clearly dominant round without a knockdown is 10-8.
    /// - A round with no action at all is 10-10 (rare).
    ///
    /// Each judge rates the same round from what happened (clean punching and damage, counters, effective aggression, defense,
    /// knockdowns), but weights it a little differently and has a small personal error, so the cards can differ in close rounds.
    /// Judges' weights: 0 = values damage and power, 1 = balanced, 2 = values accuracy and defense.
    /// </summary>
    public static class BoxingJudges
    {
        public const int Count = 3;

        public static readonly string[] Names = { "Judge 1", "Judge 2", "Judge 3" };

        private struct Weights
        {
            public float damage, landed, counter, aggression, defense;
        }

        private static readonly Weights[] Profiles =
        {
            new Weights { damage = 1.25f, landed = 0.8f, counter = 1.5f, aggression = 0.10f, defense = 0.15f },
            new Weights { damage = 1.00f, landed = 1.0f, counter = 1.5f, aggression = 0.15f, defense = 0.35f },
            new Weights { damage = 0.80f, landed = 1.2f, counter = 1.5f, aggression = 0.08f, defense = 0.60f },
        };

        private const float KnockdownValue = 14f;
        private const float DominantShare = 0.85f; // winner has at least this share of the round's points...
        private const float DominantActivity = 25f; // ...and the round had at least this much action
        private const float PersonalError = 0.06f;  // each judge's score is off by up to +-6%

        /// <summary>Scores one round from what happened in it (<paramref name="round"/> is a difference of two stat snapshots).</summary>
        public static RoundScorecard ScoreRound(int roundNumber, BoxingStats round, int seed)
        {
            var card = new RoundScorecard { round = roundNumber };
            for (var judge = 0; judge < Count; judge++)
            {
                card.judges[judge] = ScoreFor(Profiles[judge], round, new System.Random(seed * 31 + judge * 7919 + 13));
            }
            return card;
        }

        private static JudgeScore ScoreFor(Weights w, BoxingStats s, System.Random random)
        {
            // What the player did: punches that landed, how hard, counters, throwing punches, and defending.
            var playerScore = s.damageDealt * w.damage + s.punchesLanded * w.landed + s.counters * w.counter
                              + s.punchesThrown * w.aggression
                              + (s.dodges * 0.8f + s.blocks * 0.5f + s.partialBlocks * 0.2f) * w.defense * 4f
                              + s.knockdownsScored * KnockdownValue;

            // What the robot did: its hits on the player (a partial block still lets some through), and its defense
            // (the player's punches that missed or were blocked).
            var opponentLanded = s.timesHit + s.partialBlocks * 0.5f;
            var opponentScore = s.damageTaken * w.damage + opponentLanded * w.landed
                                + (s.timesHit + s.partialBlocks + s.blocks + s.dodges) * w.aggression
                                + (s.punchesMissed * 0.3f + s.punchesBlockedByOpponent * 0.6f) * w.defense * 4f
                                + s.knockdownsTaken * KnockdownValue;

            playerScore *= 1f + ((float)random.NextDouble() * 2f - 1f) * PersonalError;
            opponentScore *= 1f + ((float)random.NextDouble() * 2f - 1f) * PersonalError;

            var total = playerScore + opponentScore;
            if (total < 1f) return new JudgeScore(10, 10); // nothing happened

            var playerWins = playerScore >= opponentScore;
            var winnerShare = Mathf.Max(playerScore, opponentScore) / total;
            var loserKnockdowns = playerWins ? s.knockdownsTaken : s.knockdownsScored;

            var loserPoints = 9 - loserKnockdowns;
            if (winnerShare >= DominantShare && total >= DominantActivity) loserPoints -= 1;
            loserPoints = Mathf.Clamp(loserPoints, 7, 9);

            return playerWins ? new JudgeScore(10, loserPoints) : new JudgeScore(loserPoints, 10);
        }

        /// <summary>One judge's total over all scored rounds.</summary>
        public static void Total(IReadOnlyList<RoundScorecard> cards, int judge, out int player, out int opponent)
        {
            player = opponent = 0;
            foreach (var card in cards)
            {
                player += card.judges[judge].player;
                opponent += card.judges[judge].opponent;
            }
        }

        /// <summary>The fight's result from the judges' totals, named like a real decision.</summary>
        public static JudgeDecision Decide(IReadOnlyList<RoundScorecard> cards)
        {
            int forPlayer = 0, forOpponent = 0, even = 0;
            for (var judge = 0; judge < Count; judge++)
            {
                Total(cards, judge, out var p, out var o);
                if (p > o) forPlayer++;
                else if (o > p) forOpponent++;
                else even++;
            }

            var winner = forPlayer > forOpponent ? 1 : forOpponent > forPlayer ? -1 : 0;
            var lead = Math.Max(forPlayer, forOpponent);
            var trail = Math.Min(forPlayer, forOpponent);

            if (winner != 0 && !(lead == 1 && trail == 0)) // one judge for a boxer and two even is a majority draw
            {
                var description = lead == 3 ? "Unanimous decision" : trail == 1 ? "Split decision" : "Majority decision";
                return new JudgeDecision(winner > 0 ? BoxingMatch.Result.Win : BoxingMatch.Result.Loss, description, forPlayer, forOpponent, even);
            }
            return new JudgeDecision(BoxingMatch.Result.Draw, even == 3 ? "Draw" : "Majority draw", forPlayer, forOpponent, even);
        }
    }
}

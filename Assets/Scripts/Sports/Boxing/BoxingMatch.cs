using System;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// Boxing rules: pick a difficulty, 3 rounds of 60 s, health, knockdowns (3 = KO), points decision.
    /// Uses scaled time, so the tracking-lost pause (Time.timeScale = 0) also stops the match.
    /// </summary>
    public sealed class BoxingMatch : MonoBehaviour
    {
        public enum Phase { WaitingForCalibration, ChoosingDifficulty, Countdown, Fighting, Knockdown, RoundBreak, MatchOver }

        public enum Result { None, Win, Loss, Draw }

        public enum DefenseOutcome { Dodged, Blocked, PartialBlock, Hit }

        [SerializeField] private CalibrationController calibration;
        [SerializeField] private PunchDetector punches;
        [SerializeField] private DefenseDetector defense;
        [SerializeField] private BoxingOpponent opponent;
        [SerializeField] private BlockResolver blocks;
        [Tooltip("Checks that the punch's glove actually reached the opponent's head or body hitbox.")]
        [SerializeField] private PunchContact contact;

        [Header("Rules")]
        [SerializeField] private int rounds = 3;
        [SerializeField] private float roundSeconds = 60f;
        [SerializeField] private float breakSeconds = 6f;
        [SerializeField] private float countdownSeconds = 3f;
        [SerializeField] private float knockdownSeconds = 3.5f;
        [SerializeField] private int knockdownsForKO = 3;
        [SerializeField] private float maxHealth = 100f;
        [Tooltip("Health given back after getting up from a knockdown.")]
        [SerializeField] private float healthAfterKnockdown = 45f;
        [Tooltip("Health both boxers recover between rounds.")]
        [SerializeField] private float healthBetweenRounds = 20f;
        [Header("Blocking")]
        [Tooltip("Fraction of damage that gets through a clean block (guarding glove in the punch's path).")]
        [Range(0f, 1f)] [SerializeField] private float cleanBlockLeak = 0.05f;
        [Tooltip("Fraction of damage that gets through when guarding but no glove is in the punch's path.")]
        [Range(0f, 1f)] [SerializeField] private float partialBlockLeak = 0.5f;
        [Tooltip("Seconds before impact during which a guard still counts (tracking can flicker at impact).")]
        [SerializeField] private float guardGraceWindow = 0.3f;

        [Header("Stamina")]
        [SerializeField] private PunchStamina stamina = new PunchStamina();

        public Phase CurrentPhase { get; private set; } = Phase.WaitingForCalibration;
        public Difficulty Difficulty { get; private set; } = Difficulty.Normal;
        public Result MatchResult { get; private set; }
        public string ResultReason { get; private set; }
        public int Round { get; private set; } = 1;
        public int Rounds => rounds;
        public float PhaseTimeLeft { get; private set; }
        public float RoundTimeLeft { get; private set; }
        public float MaxHealth => maxHealth;
        public float PlayerHealth { get; private set; }
        public float OpponentHealth { get; private set; }
        public bool PlayerIsDown { get; private set; }
        public BoxingOpponent Opponent => opponent;
        public DefenseDetector Defense => defense;
        public PunchStamina Stamina => stamina;
        public BoxingStats Stats { get; } = new BoxingStats();

        public event Action<Punch, HitResult> PlayerPunchResolved;
        public event Action<OpponentAttack, DefenseOutcome, float> OpponentAttackResolved;
        public event Action<bool> Knockdown; // true = opponent went down
        public event Action RoundStarted;
        public event Action RoundEnded;
        public event Action MatchEnded;

        private void OnEnable()
        {
            if (punches != null) punches.PunchThrown += HandlePunch;
            if (opponent != null) opponent.AttackLanded += HandleOpponentAttack;
        }

        private void OnDisable()
        {
            if (punches != null) punches.PunchThrown -= HandlePunch;
            if (opponent != null) opponent.AttackLanded -= HandleOpponentAttack;
        }

        private void Update()
        {
            var dt = Time.deltaTime;
            switch (CurrentPhase)
            {
                case Phase.WaitingForCalibration:
                    if (calibration == null || calibration.CurrentState == CalibrationController.State.Playing)
                    {
                        CurrentPhase = Phase.ChoosingDifficulty;
                    }
                    break;

                case Phase.Countdown:
                    PhaseTimeLeft -= dt;
                    if (PhaseTimeLeft <= 0f) StartFighting();
                    break;

                case Phase.Fighting:
                    RoundTimeLeft -= dt;
                    stamina.Tick(Time.time, dt);
                    if (RoundTimeLeft <= 0f) EndRound();
                    break;

                case Phase.Knockdown:
                    PhaseTimeLeft -= dt;
                    if (PhaseTimeLeft <= 0f) GetUpFromKnockdown();
                    break;

                case Phase.RoundBreak:
                    PhaseTimeLeft -= dt;
                    if (PhaseTimeLeft <= 0f) StartCountdown();
                    break;
            }
        }

        /// <summary>Called by the HUD's difficulty buttons.</summary>
        public void StartMatch(Difficulty difficulty)
        {
            Difficulty = difficulty;
            opponent.SetDifficulty(difficulty);
            PlayerHealth = OpponentHealth = maxHealth;
            Round = 1;
            Stats.Reset();
            stamina.Reset();
            MatchResult = Result.None;
            StartCountdown();
        }

        public void Rematch()
        {
            Time.timeScale = 1f;
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        private void StartCountdown()
        {
            CurrentPhase = Phase.Countdown;
            PhaseTimeLeft = countdownSeconds;
            RoundTimeLeft = roundSeconds;
            stamina.Reset(); // fresh arms every round
            opponent.SetFighting(false);
        }

        private void StartFighting()
        {
            CurrentPhase = Phase.Fighting;
            opponent.SetFighting(true);
            RoundStarted?.Invoke();
        }

        private bool AcceptingInput => CurrentPhase == Phase.Fighting && (calibration == null || !calibration.IsPaused);

        private void HandlePunch(Punch punch)
        {
            if (!AcceptingInput) return;
            Stats.punchesThrown++;
            var staminaMultiplier = stamina.DamageMultiplier; // judged before this punch spends its share
            stamina.SpendPunch(Time.time);

            // The glove must actually reach the opponent; the hitbox it reached decides head or body.
            if (contact != null)
            {
                if (!contact.TryGetContact(punch, out var target))
                {
                    Stats.punchesMissed++;
                    PlayerPunchResolved?.Invoke(punch, new HitResult(HitOutcome.Missed, 0f));
                    return;
                }
                punch = punch.WithTarget(target);
            }

            var result = opponent.EvaluatePunch(punch);
            switch (result.outcome)
            {
                case HitOutcome.Blocked: Stats.punchesBlockedByOpponent++; break;
                case HitOutcome.Counter: Stats.punchesLanded++; Stats.counters++; break;
                case HitOutcome.Hit:
                case HitOutcome.Interrupt: Stats.punchesLanded++; break;
            }
            if (staminaMultiplier < 1f) result = new HitResult(result.outcome, result.damage * staminaMultiplier);
            Stats.damageDealt += result.damage;
            OpponentHealth = Mathf.Max(0f, OpponentHealth - result.damage);
            PlayerPunchResolved?.Invoke(punch, result);

            if (OpponentHealth <= 0f) StartKnockdown(opponentDown: true);
        }

        private void HandleOpponentAttack(OpponentAttack attack, float damage)
        {
            if (!AcceptingInput) return;

            DefenseOutcome outcome;
            if (defense.DodgedWithin(defense.DodgeGrace))
            {
                outcome = DefenseOutcome.Dodged;
                damage = 0f;
                Stats.dodges++;
            }
            else if (defense.GuardedWithin(Hand.Left, guardGraceWindow) || defense.GuardedWithin(Hand.Right, guardGraceWindow))
            {
                var leftGuard = defense.GuardedWithin(Hand.Left, guardGraceWindow);
                var rightGuard = defense.GuardedWithin(Hand.Right, guardGraceWindow);
                if (blocks == null || blocks.IsCleanBlock(leftGuard, rightGuard))
                {
                    outcome = DefenseOutcome.Blocked;
                    damage *= cleanBlockLeak;
                    Stats.blocks++;
                    opponent.Deflect();
                }
                else
                {
                    outcome = DefenseOutcome.PartialBlock;
                    damage *= partialBlockLeak;
                    Stats.partialBlocks++;
                }
            }
            else
            {
                outcome = DefenseOutcome.Hit;
                Stats.timesHit++;
            }

            Stats.damageTaken += damage;
            PlayerHealth = Mathf.Max(0f, PlayerHealth - damage);
            Debug.Log($"[Defense] {attack}: {outcome}, damage {damage:F1} (dodge {defense.CurrentDodge}, move from stance " +
                      $"x {defense.Shift.x:F2} y {defense.Shift.y:F2}, guard {defense.Stance})");
            OpponentAttackResolved?.Invoke(attack, outcome, damage);

            if (PlayerHealth <= 0f) StartKnockdown(opponentDown: false);
        }

        private void StartKnockdown(bool opponentDown)
        {
            CurrentPhase = Phase.Knockdown;
            PhaseTimeLeft = knockdownSeconds;
            PlayerIsDown = !opponentDown;

            if (opponentDown)
            {
                Stats.knockdownsScored++;
                opponent.KnockDown();
            }
            else
            {
                Stats.knockdownsTaken++;
                opponent.SetFighting(false);
            }
            Knockdown?.Invoke(opponentDown);

            if (Stats.knockdownsScored >= knockdownsForKO) EndMatch(Result.Win, "Knockout!");
            else if (Stats.knockdownsTaken >= knockdownsForKO) EndMatch(Result.Loss, "Knocked out");
        }

        private void GetUpFromKnockdown()
        {
            if (PlayerIsDown) PlayerHealth = healthAfterKnockdown;
            else
            {
                OpponentHealth = healthAfterKnockdown;
                opponent.GetUp();
            }
            PlayerIsDown = false;
            CurrentPhase = Phase.Fighting;
            opponent.SetFighting(true);
        }

        private void EndRound()
        {
            opponent.SetFighting(false);
            RoundEnded?.Invoke();

            if (Round >= rounds)
            {
                // Decision on points: knockdowns first, then damage dealt.
                var diff = (Stats.knockdownsScored - Stats.knockdownsTaken) * 1000f + (Stats.damageDealt - Stats.damageTaken);
                if (diff > 0.5f) EndMatch(Result.Win, "Won on points");
                else if (diff < -0.5f) EndMatch(Result.Loss, "Lost on points");
                else EndMatch(Result.Draw, "Draw");
                return;
            }

            Round++;
            PlayerHealth = Mathf.Min(maxHealth, PlayerHealth + healthBetweenRounds);
            OpponentHealth = Mathf.Min(maxHealth, OpponentHealth + healthBetweenRounds);
            CurrentPhase = Phase.RoundBreak;
            PhaseTimeLeft = breakSeconds;
        }

        private void EndMatch(Result result, string reason)
        {
            MatchResult = result;
            ResultReason = reason;
            CurrentPhase = Phase.MatchOver;
            if (result == Result.Win) opponent.KnockDown();
            else opponent.SetFighting(false);
            MatchEnded?.Invoke();
        }
    }

    [Serializable]
    public sealed class BoxingStats
    {
        public int punchesThrown, punchesLanded, punchesMissed, punchesBlockedByOpponent, counters;
        public int blocks, partialBlocks, dodges, timesHit;
        public int knockdownsScored, knockdownsTaken;
        public float damageDealt, damageTaken;

        public float Accuracy => punchesThrown > 0 ? (float)punchesLanded / punchesThrown : 0f;

        public void Reset()
        {
            punchesThrown = punchesLanded = punchesMissed = punchesBlockedByOpponent = counters = 0;
            blocks = partialBlocks = dodges = timesHit = 0;
            knockdownsScored = knockdownsTaken = 0;
            damageDealt = damageTaken = 0f;
        }
    }
}

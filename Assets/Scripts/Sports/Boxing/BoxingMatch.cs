using System;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// Boxing rules: pick a difficulty, 3 rounds of 90 s, health, knockdowns (3 = KO), points decision.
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
        [Tooltip("Tells whether the player is winding for a punch (an unblocked hit then stuns).")]
        [SerializeField] private WindupDetector windup;
        [SerializeField] private BoxingOpponent opponent;
        [SerializeField] private BlockResolver blocks;
        [Tooltip("Checks that the punch's glove actually reached the opponent's head or body hitbox.")]
        [SerializeField] private PunchContact contact;

        [Header("Rules")]
        [SerializeField] private int rounds = 3;
        [SerializeField] private float roundSeconds = 90f;
        [SerializeField] private float breakSeconds = 6f;
        [SerializeField] private float countdownSeconds = 10f;
        [SerializeField] private float knockdownSeconds = 3.5f;
        [SerializeField] private int knockdownsForKO = 3;
        [SerializeField] private float maxHealth = 100f;
        [Tooltip("Health given back after getting up from a knockdown.")]
        [SerializeField] private float healthAfterKnockdown = 45f;
        [Tooltip("Health both boxers recover between rounds.")]
        [SerializeField] private float healthBetweenRounds = 20f;
        [Header("Blocking")]
        [Tooltip("Fraction of damage a perfect block stops (guarding glove in the punch's path).")]
        [Range(0f, 1f)] [SerializeField] private float perfectBlockReduction = 0.9f;
        [Tooltip("Fraction of damage a partial block stops (guarding, but no glove in the punch's path).")]
        [Range(0f, 1f)] [SerializeField] private float partialBlockReduction = 0.7f;
        [Tooltip("Seconds the player is stunned (no punching, blocking or dodging) when a block breaks.")]
        [SerializeField] private float blockBreakStun = 0.5f;
        [Tooltip("Seconds the player is stunned when an attack lands (not blocked or dodged) while a hand is winding for a punch.")]
        [SerializeField] private float windupHitStun = 1.25f;
        [Tooltip("Seconds of tracking lag allowed when checking whether a hand was winding at impact.")]
        [SerializeField] private float windupGraceWindow = 0.1f;
        [SerializeField] private BlockDurability leftBlock = new BlockDurability();
        [SerializeField] private BlockDurability rightBlock = new BlockDurability();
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
        public BlockDurability BlockOf(Hand hand) => hand == Hand.Left ? leftBlock : rightBlock;
        public bool PlayerStunned => Time.time < _stunnedUntil;
        public float StunTimeLeft => Mathf.Max(0f, _stunnedUntil - Time.time);
        public BoxingStats Stats { get; } = new BoxingStats();

        public event Action<Punch, HitResult> PlayerPunchResolved;
        public event Action<OpponentAttack, DefenseOutcome, float> OpponentAttackResolved;
        public event Action<Hand> BlockBroken;
        public event Action<float> PlayerStunnedFor;
        public event Action PlayerCaughtWinding; // seconds
        public event Action<bool> Knockdown; // true = opponent went down
        public event Action RoundStarted;
        public event Action RoundEnded;
        public event Action MatchEnded;

        private float _stunnedUntil = float.NegativeInfinity;

        /// <summary>Stuns the player: no punches, no blocks, no dodges until it ends. A longer stun is never shortened.</summary>
        public void StunPlayer(float seconds)
        {
            var until = Time.time + seconds;
            if (until <= _stunnedUntil) return;
            _stunnedUntil = until;
            PlayerStunnedFor?.Invoke(seconds);
        }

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

        /// <summary>A match is running (countdown, fighting, knockdown or between rounds), as opposed to choosing the difficulty or the result screen.</summary>
        private bool InMatch => CurrentPhase == Phase.Countdown || CurrentPhase == Phase.Fighting ||
                               CurrentPhase == Phase.Knockdown || CurrentPhase == Phase.RoundBreak;

        private void Update()
        {
            // Leaving the picture only stops the game and asks for a recalibration during a match.
            if (calibration != null) calibration.GameInProgress = InMatch;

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
                    leftBlock.Tick(Time.time, dt);
                    rightBlock.Tick(Time.time, dt);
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
            leftBlock.Reset();
            rightBlock.Reset();
            _stunnedUntil = float.NegativeInfinity;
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
            leftBlock.Reset();
            rightBlock.Reset();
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
            if (!AcceptingInput || PlayerStunned) return;
            Stats.punchesThrown++;
            var staminaMultiplier = stamina.DamageMultiplier; // judged before this punch spends its share
            stamina.SpendPunch(Time.time, punch.quality);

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
            // Sloppy movements (swipes) hit weakly; tired arms hit weaker.
            var damageMultiplier = staminaMultiplier * punch.quality;
            if (damageMultiplier < 1f) result = new HitResult(result.outcome, result.damage * damageMultiplier);
            Stats.damageDealt += result.damage;
            OpponentHealth = Mathf.Max(0f, OpponentHealth - result.damage);
            PlayerPunchResolved?.Invoke(punch, result);

            if (OpponentHealth <= 0f) StartKnockdown(opponentDown: true);
        }

        private void HandleOpponentAttack(OpponentAttack attack, float damage)
        {
            if (!AcceptingInput) return;

            DefenseOutcome outcome;
            var stunned = PlayerStunned;
            var rawDamage = damage;
            var blockingHand = Hand.Left;
            var blockerFound = !stunned && TryPickBlockingHand(out blockingHand);
            if (stunned)
            {
                outcome = DefenseOutcome.Hit;
                Stats.timesHit++;
            }
            else if (defense.DodgedWithin(defense.DodgeGrace))
            {
                outcome = DefenseOutcome.Dodged;
                damage = 0f;
                Stats.dodges++;
            }
            else if (blockerFound)
            {
                var durability = BlockOf(blockingHand);
                var perfect = blocks == null || blocks.HandInPath(blockingHand);
                // A worn block (past half durability) is 25% less effective.
                var reduction = (perfect ? perfectBlockReduction : partialBlockReduction) * durability.WornEffectiveness;
                damage = rawDamage * (1f - reduction);
                if (perfect)
                {
                    outcome = DefenseOutcome.Blocked;
                    Stats.blocks++;
                    opponent.Deflect();
                }
                else
                {
                    outcome = DefenseOutcome.PartialBlock;
                    Stats.partialBlocks++;
                }

                // The block soaks up the attack's full strength; when it runs out it breaks and the player is stunned.
                if (durability.Absorb(rawDamage, Time.time))
                {
                    BlockBroken?.Invoke(blockingHand);
                    StunPlayer(blockBreakStun);
                }
            }
            else
            {
                outcome = DefenseOutcome.Hit;
                Stats.timesHit++;
            }

            // Caught mid-punch: an unblocked hit on a winding hand stuns (the punch is cancelled).
            if (outcome == DefenseOutcome.Hit && !stunned && windup != null && windup.AnyWindingWithin(windupGraceWindow))
            {
                Debug.Log($"[Windup] Hit while winding: stunned {windupHitStun:F2} s");
                PlayerCaughtWinding?.Invoke();
                StunPlayer(windupHitStun);
            }

            Stats.damageTaken += damage;
            PlayerHealth = Mathf.Max(0f, PlayerHealth - damage);
            Debug.Log($"[Defense] {attack}: {outcome}, damage {damage:F1} (dodge {defense.CurrentDodge}, move from stance " +
                      $"x {defense.Shift.x:F2} y {defense.Shift.y:F2}, guard {defense.Stance})");
            OpponentAttackResolved?.Invoke(attack, outcome, damage);

            if (PlayerHealth <= 0f) StartKnockdown(opponentDown: false);
        }

        /// <summary>
        /// Which guarding hand takes the hit: not a broken one; prefer the glove in the attack's path, then the sturdier block.
        /// </summary>
        private bool TryPickBlockingHand(out Hand hand)
        {
            var left = !leftBlock.IsBroken && defense.GuardedWithin(Hand.Left, guardGraceWindow);
            var right = !rightBlock.IsBroken && defense.GuardedWithin(Hand.Right, guardGraceWindow);
            hand = Hand.Left;
            if (!left && !right) return false;
            if (left != right)
            {
                hand = left ? Hand.Left : Hand.Right;
                return true;
            }
            if (blocks != null)
            {
                var leftPath = blocks.HandInPath(Hand.Left);
                var rightPath = blocks.HandInPath(Hand.Right);
                if (leftPath != rightPath)
                {
                    hand = leftPath ? Hand.Left : Hand.Right;
                    return true;
                }
            }
            hand = leftBlock.Fraction >= rightBlock.Fraction ? Hand.Left : Hand.Right;
            return true;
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

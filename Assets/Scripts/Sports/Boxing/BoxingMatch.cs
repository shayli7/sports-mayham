using System;
using System.Collections.Generic;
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

        /// <summary>How a fight ended by knockout: 3 knockdowns in a round, one heavy hit, or not beating the count.</summary>
        public enum KnockoutType { None, TKO, PowerKO, CountOut }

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
        [Tooltip("Knockdowns of one boxer within one round that end the fight (TKO).")]
        [SerializeField] private int knockdownsForTKO = 3;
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
        [Tooltip("Damage multiplier when the player guards at the wrong height for the attack (a little help, not a block).")]
        [Range(0f, 1f)] [SerializeField] private float wrongGuardDamage = 0.8f;
        [Tooltip("Seconds the player is stunned (no punching, blocking or dodging) when a block breaks.")]
        [SerializeField] private float blockBreakStun = 0.5f;
        [Tooltip("Seconds the player is stunned when an attack lands (not blocked or dodged) while a hand is winding for a punch.")]
        [SerializeField] private float windupHitStun = 1.25f;
        [Tooltip("Seconds of tracking lag allowed when checking whether a hand was winding at impact.")]
        [SerializeField] private float windupGraceWindow = 0.1f;
        [Tooltip("How much durability each absorbed attack takes, as a multiple of its damage (1 = equal to the damage).")]
        [SerializeField] private float blockDrainMultiplier = 1.5f;
        [SerializeField] private BlockDurability leftBlock = new BlockDurability();
        [SerializeField] private BlockDurability rightBlock = new BlockDurability();
        [Tooltip("Seconds before impact during which a guard still counts (tracking can flicker at impact).")]
        [SerializeField] private float guardGraceWindow = 0.3f;

        [Header("Knockdowns and knockouts")]
        [Tooltip("A hit of the player with at least this much damage that causes a knockdown is a straight KO.")]
        [SerializeField] private float koDamage = 14f;
        [Tooltip("Same for the opponent's hits (its damage is lower, so only its hardest hits can do it).")]
        [SerializeField] private float opponentKoDamage = 12.5f;
        [Tooltip("Seconds the player has to get up.")]
        [SerializeField] private float recoverySeconds = 10f;
        [Tooltip("Seconds the player must hold both gloves in the circles to get up after a first knockdown (one glove counts half).")]
        [SerializeField] private float recoveryBaseSeconds = 3f;
        [Tooltip("Extra seconds needed per knockdown level (see below).")]
        [SerializeField] private float recoveryExtraSecondsPerLevel = 1.5f;
        [SerializeField] private float recoveryMaxSeconds = 8f;
        [Tooltip("How much an earlier round's knockdown still counts: 0.6 = 60% after one break, 36% after two.")]
        [Range(0f, 1f)] [SerializeField] private float knockdownFadePerBreak = 0.6f;
        [Tooltip("Seconds the referee counts over the opponent.")]
        [SerializeField] private float opponentCountSeconds = 6f;
        [Tooltip("Chance (0..1) that the opponent can't get up grows by this with each of its knockdowns in the match (0, 10%, 20%...).")]
        [Range(0f, 1f)] [SerializeField] private float opponentFailStep = 0.1f;
        [Tooltip("On Hard only: each break between rounds lowers the opponent's chance by this much.")]
        [Range(0f, 1f)] [SerializeField] private float hardBreakRelief = 0.1f;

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
        public KnockoutType Ending { get; private set; }
        /// <summary>The three judges' cards, one per finished round.</summary>
        public IReadOnlyList<RoundScorecard> Scorecards => _scorecards;
        public RoundScorecard LastScorecard => _scorecards.Count > 0 ? _scorecards[_scorecards.Count - 1] : null;
        /// <summary>Set after round 3 when the fight goes to the judges.</summary>
        public JudgeDecision? Decision { get; private set; }
        /// <summary>Knockdowns each boxer has taken in the current round (TKO at the limit).</summary>
        public int PlayerKnockdownsThisRound => _playerKdRound;
        public int OpponentKnockdownsThisRound => _opponentKdRound;
        public int KnockdownsForTKO => knockdownsForTKO;
        /// <summary>0..1 progress of getting up (player). 1 = on his feet.</summary>
        public float RecoveryProgress { get; private set; }
        /// <summary>Weighted count of the player's knockdowns (this one counts 1, earlier rounds less). 1 = easiest.</summary>
        public float RecoveryLevel { get; private set; } = 1f;
        /// <summary>Seconds with both gloves in the circles needed to get up.</summary>
        public float RecoverySecondsNeeded { get; private set; } = 3f;
        public float RecoverySeconds => recoverySeconds;
        /// <summary>0..1 how hard this recovery is (circle size and speed).</summary>
        public float RecoveryDifficulty => Mathf.Clamp01((RecoveryLevel - 1f) / 3f);
        public float OpponentCountSeconds => opponentCountSeconds;
        /// <summary>Chance (0..1) the opponent can't get up from its next knockdown.</summary>
        public float OpponentFailChance => OpponentFailChanceFor(_opponentKdTotal + 1);

        public PunchStamina Stamina => stamina;
        public BlockDurability BlockOf(Hand hand) => hand == Hand.Left ? leftBlock : rightBlock;
        public bool PlayerStunned => Time.time < _stunnedUntil;
        public float StunTimeLeft => Mathf.Max(0f, _stunnedUntil - Time.time);
        public BoxingStats Stats { get; } = new BoxingStats();

        public event Action<Punch, HitResult> PlayerPunchResolved;
        public event Action<OpponentAttack, DefenseOutcome, float> OpponentAttackResolved;
        public event Action<RoundScorecard> RoundScored;
        public event Action<Hand> BlockBroken;
        public event Action<float> PlayerStunnedFor;
        public event Action PlayerCaughtWinding; // seconds
        public event Action<bool> Knockdown; // true = opponent went down
        public event Action RoundStarted;
        public event Action RoundEnded;
        public event Action MatchEnded;

        private float _stunnedUntil = float.NegativeInfinity;
        private int _playerKdRound, _opponentKdRound, _opponentKdTotal, _breaksPassed;
        private readonly List<int> _playerKdRounds = new List<int>();
        private bool _opponentStaysDown;
        private readonly List<RoundScorecard> _scorecards = new List<RoundScorecard>();
        private BoxingStats _roundStartStats = new BoxingStats();

        /// <summary>Stuns the player: no punches, no blocks, no dodges until it ends. A longer stun is never shortened.</summary>
        public void StunPlayer(float seconds)
        {
            var until = Time.time + seconds;
            if (until <= _stunnedUntil) return;
            _stunnedUntil = until;
            PlayerStunnedFor?.Invoke(seconds);
        }

        private void Start()
        {
            // Scenes made before the get-up mini-game existed don't have it: add it so a knockdown always works.
            if (FindFirstObjectByType<KnockdownRecovery>() == null)
            {
                Debug.Log("[Knockdown] No Knockdown Recovery in the scene: adding one. Recreate the scene to keep it.");
                gameObject.AddComponent<KnockdownRecovery>().Initialize(this,
                    FindFirstObjectByType<SportsMayhem.Avatar.PlayerAvatarDriver>(), FindFirstObjectByType<SportCamera>());
            }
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
        // Not the knockdown count: it must keep running even if the player's face leaves the picture (looking down at
        // their gloves, ducking), otherwise the game freezes with no count and no way to get up or end the fight.
        private bool InMatch => CurrentPhase == Phase.Countdown || CurrentPhase == Phase.Fighting ||
                               CurrentPhase == Phase.RoundBreak;

        private void Update()
        {
            // Leaving the picture only stops the game and asks for a recalibration during a match.
            if (calibration != null) calibration.GameInProgress = InMatch;

            // The opponent aims where the player's guard is open.
            if (opponent != null && defense != null)
            {
                opponent.ObservePlayerGuard(defense.Stance != GuardStance.Open, defense.LowStance != GuardStance.Open);
            }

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
                    if (PlayerIsDown)
                    {
                        if (RecoveryProgress >= 1f) GetUpFromKnockdown();
                        else if (PhaseTimeLeft <= 0f) EndMatch(Result.Loss, "Didn't beat the count", KnockoutType.CountOut);
                    }
                    else if (PhaseTimeLeft <= 0f)
                    {
                        if (_opponentStaysDown) EndMatch(Result.Win, "The robot didn't get up!", KnockoutType.CountOut);
                        else GetUpFromKnockdown();
                    }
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
            _playerKdRound = _opponentKdRound = _opponentKdTotal = _breaksPassed = 0;
            _playerKdRounds.Clear();
            _scorecards.Clear();
            Decision = null;
            Ending = KnockoutType.None;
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
            _roundStartStats = Stats.Clone(); // the judges score what happens from here to the bell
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

            if (OpponentHealth <= 0f) StartKnockdown(opponentDown: true, powerKo: result.damage >= koDamage);
        }

        private void HandleOpponentAttack(OpponentAttack attack, float damage)
        {
            if (!AcceptingInput) return;

            DefenseOutcome outcome;
            var stunned = PlayerStunned;
            var rawDamage = damage;
            var blockingHand = Hand.Left;
            var height = opponent.PendingHeight;
            var blockerFound = !stunned && TryPickBlockingHand(height, out blockingHand);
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
                if (durability.Absorb(rawDamage * blockDrainMultiplier, Time.time))
                {
                    BlockBroken?.Invoke(blockingHand);
                    StunPlayer(blockBreakStun);
                }
            }
            else
            {
                outcome = DefenseOutcome.Hit;
                Stats.timesHit++;
                // Guarding at the wrong height (hands at the face against a body shot, or the reverse) helps a little.
                var other = height == GuardHeight.High ? GuardHeight.Low : GuardHeight.High;
                if (defense.GuardedWithin(Hand.Left, guardGraceWindow, other) || defense.GuardedWithin(Hand.Right, guardGraceWindow, other))
                {
                    damage *= wrongGuardDamage;
                }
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

            if (PlayerHealth <= 0f) StartKnockdown(opponentDown: false, powerKo: outcome == DefenseOutcome.Hit && damage >= opponentKoDamage);
        }

        /// <summary>
        /// Which guarding hand takes the hit: not a broken one; prefer the glove in the attack's path, then the sturdier block.
        /// </summary>
        private bool TryPickBlockingHand(GuardHeight height, out Hand hand)
        {
            var left = !leftBlock.IsBroken && defense.GuardedWithin(Hand.Left, guardGraceWindow, height);
            var right = !rightBlock.IsBroken && defense.GuardedWithin(Hand.Right, guardGraceWindow, height);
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

        private void StartKnockdown(bool opponentDown, bool powerKo)
        {
            CurrentPhase = Phase.Knockdown;
            PlayerIsDown = !opponentDown;

            if (opponentDown)
            {
                Stats.knockdownsScored++;
                _opponentKdRound++;
                _opponentKdTotal++;
                opponent.KnockDown();
            }
            else
            {
                Stats.knockdownsTaken++;
                _playerKdRound++;
                _playerKdRounds.Add(Round);
                opponent.SetFighting(false);
            }
            try
            {
                Knockdown?.Invoke(opponentDown);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception); // a broken listener must never stop the count or the ending below
            }

            // Three ways to lose by knockout: one heavy hit, three knockdowns in a round, or not getting up.
            if (powerKo)
            {
                EndMatch(opponentDown ? Result.Win : Result.Loss, "Knockout!", KnockoutType.PowerKO);
                return;
            }
            if ((opponentDown ? _opponentKdRound : _playerKdRound) >= knockdownsForTKO)
            {
                EndMatch(opponentDown ? Result.Win : Result.Loss, $"TKO: {knockdownsForTKO} knockdowns in one round", KnockoutType.TKO);
                return;
            }

            if (opponentDown)
            {
                PhaseTimeLeft = opponentCountSeconds;
                var chance = OpponentFailChanceFor(_opponentKdTotal);
                _opponentStaysDown = UnityEngine.Random.value < chance;
                Debug.Log($"[Knockdown] Opponent down (#{_opponentKdTotal} of the match): {chance:P0} chance it can't get up, rolled {(_opponentStaysDown ? "stays down" : "gets up")}");
            }
            else
            {
                PhaseTimeLeft = recoverySeconds;
                RecoveryProgress = 0f;
                // This knockdown counts fully; earlier rounds' knockdowns count less after each break.
                RecoveryLevel = 0f;
                foreach (var round in _playerKdRounds) RecoveryLevel += Mathf.Pow(knockdownFadePerBreak, Round - round);
                RecoverySecondsNeeded = Mathf.Min(recoveryMaxSeconds, recoveryBaseSeconds + recoveryExtraSecondsPerLevel * (RecoveryLevel - 1f));
                Debug.Log($"[Knockdown] Player down: level {RecoveryLevel:F2}, needs {RecoverySecondsNeeded:F1} s in the circles within {recoverySeconds:F0} s");
            }
        }

        /// <summary>Chance the opponent can't get up from its Nth knockdown of the match: 0, 10%, 20%... (Hard: breaks lower it).</summary>
        private float OpponentFailChanceFor(int knockdownNumber)
        {
            var chance = (knockdownNumber - 1) * opponentFailStep;
            if (Difficulty == Difficulty.Hard) chance -= _breaksPassed * hardBreakRelief;
            return Mathf.Clamp01(chance);
        }

        /// <summary>
        /// Called by the recovery mini-game while the player is down. <paramref name="glovesInCircles"/> is 0, 1 or 2;
        /// <paramref name="dt"/> seconds with that many gloves in a circle. Both gloves in = full speed, one = half.
        /// </summary>
        public void AddRecovery(int glovesInCircles, float dt)
        {
            if (CurrentPhase != Phase.Knockdown || !PlayerIsDown) return;
            RecoveryProgress = Mathf.Clamp01(RecoveryProgress + dt * glovesInCircles * 0.5f / Mathf.Max(RecoverySecondsNeeded, 0.1f));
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

            // Three judges score the round (10-point must system).
            var card = BoxingJudges.ScoreRound(Round, Stats.Minus(_roundStartStats), Round * 1009 + Stats.punchesThrown);
            _scorecards.Add(card);
            RoundScored?.Invoke(card);

            if (Round >= rounds)
            {
                // The fight goes to the judges: whoever most judges' totals favor wins.
                var decision = BoxingJudges.Decide(_scorecards);
                Decision = decision;
                var totals = new string[BoxingJudges.Count];
                for (var judge = 0; judge < totals.Length; judge++)
                {
                    BoxingJudges.Total(_scorecards, judge, out var p, out var o);
                    totals[judge] = $"{p}-{o}";
                }
                EndMatch(decision.result, $"{decision.description}  ({string.Join(", ", totals)})");
                return;
            }

            Round++;
            _breaksPassed++;
            _playerKdRound = _opponentKdRound = 0; // three knockdowns count within one round
            PlayerHealth = Mathf.Min(maxHealth, PlayerHealth + healthBetweenRounds);
            OpponentHealth = Mathf.Min(maxHealth, OpponentHealth + healthBetweenRounds);
            CurrentPhase = Phase.RoundBreak;
            PhaseTimeLeft = breakSeconds;
        }

        private void EndMatch(Result result, string reason, KnockoutType ending = KnockoutType.None)
        {
            MatchResult = result;
            ResultReason = reason;
            Ending = ending;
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

        public BoxingStats Clone() => (BoxingStats)MemberwiseClone();

        /// <summary>What happened between <paramref name="earlier"/> and now (this minus earlier).</summary>
        public BoxingStats Minus(BoxingStats earlier) => new BoxingStats
        {
            punchesThrown = punchesThrown - earlier.punchesThrown,
            punchesLanded = punchesLanded - earlier.punchesLanded,
            punchesMissed = punchesMissed - earlier.punchesMissed,
            punchesBlockedByOpponent = punchesBlockedByOpponent - earlier.punchesBlockedByOpponent,
            counters = counters - earlier.counters,
            blocks = blocks - earlier.blocks,
            partialBlocks = partialBlocks - earlier.partialBlocks,
            dodges = dodges - earlier.dodges,
            timesHit = timesHit - earlier.timesHit,
            knockdownsScored = knockdownsScored - earlier.knockdownsScored,
            knockdownsTaken = knockdownsTaken - earlier.knockdownsTaken,
            damageDealt = damageDealt - earlier.damageDealt,
            damageTaken = damageTaken - earlier.damageTaken,
        };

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

using System;
using SportsMayhem.Avatar;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SportsMayhem.Boxing
{
    public enum OpponentAttack { LeftHook, RightHook, Straight }

    public enum HitOutcome { None, Missed, Blocked, Hit, Counter, Interrupt }

    public readonly struct HitResult
    {
        public readonly HitOutcome outcome;
        public readonly float damage;

        public HitResult(HitOutcome outcome, float damage)
        {
            this.outcome = outcome;
            this.damage = damage;
        }
    }

    /// <summary>
    /// AI boxer built from primitives. It guards, telegraphs each attack with a wind-up (glove pulls back
    /// and glows, "!" over its head), then strikes. After striking it is open for a counter.
    ///
    /// Local +z faces the player: rotate this object to face the player's position.
    /// </summary>
    public sealed class BoxingOpponent : MonoBehaviour
    {
        public enum State { Inactive, Idle, Guarding, WindUp, Striking, Recovering, Staggered, KnockedDown }

        [Serializable]
        public class Tuning
        {
            [Tooltip("Seconds of warning before an attack lands.")]
            public float windUp = 0.9f;
            [Tooltip("Seconds between actions (random in this range).")]
            public Vector2 thinkTime = new Vector2(1.2f, 2.2f);
            [Range(0f, 1f)] public float attackChance = 0.6f;
            [Tooltip("Seconds the opponent stays open after attacking.")]
            public float recoverTime = 0.8f;
            public float damage = 10f;
            [Tooltip("Chance that its guard height matches where the player has been punching (otherwise a coin flip).")]
            [Range(0f, 1f)] public float guardReadChance = 0.55f;
        }

        [SerializeField] private Tuning easy = new Tuning { windUp = 1.1f, thinkTime = new Vector2(1.6f, 2.6f), attackChance = 0.45f, recoverTime = 1f, damage = 7f, guardReadChance = 0.4f };
        [SerializeField] private Tuning normal = new Tuning();
        [SerializeField] private Tuning hard = new Tuning { windUp = 0.6f, thinkTime = new Vector2(0.8f, 1.6f), attackChance = 0.7f, recoverTime = 0.6f, damage = 13f, guardReadChance = 0.7f };

        [Header("Damage taken from the player's punches")]
        [Tooltip("Seconds the opponent is stunned when a hit interrupts its wind-up (it is open to counters meanwhile).")]
        [SerializeField] private float interruptStun = 1.25f;
        [Tooltip("Damage of the weakest punch that still counts.")]
        [SerializeField] private float minPunchDamage = 2f;
        [Tooltip("Damage approached by the strongest punches (diminishing returns, never quite reached).")]
        [SerializeField] private float maxPunchDamage = 12f;
        [SerializeField] private float hookMultiplier = 1.15f;
        [SerializeField] private float uppercutMultiplier = 1.3f;

        [Tooltip("Damage multiplier when the opponent is guarding but at the wrong height for the punch (high guard vs body shot, low guard vs head shot).")]
        [Range(0f, 1f)] [SerializeField] private float wrongGuardDamage = 0.8f;
        [Tooltip("Chance of a body attack when the player holds a high guard.")]
        [Range(0f, 1f)] [SerializeField] private float bodyAttackVsHighGuard = 0.7f;
        [Tooltip("Chance of a body attack when the player holds a low guard.")]
        [Range(0f, 1f)] [SerializeField] private float bodyAttackVsLowGuard = 0.15f;
        [Tooltip("Chance of a body attack when the player's guard is open.")]
        [Range(0f, 1f)] [SerializeField] private float bodyAttackVsOpen = 0.4f;

        [Header("Hitboxes (what the player's glove must reach)")]
        [Tooltip("Head hitbox size in meters (X/Y across, Z front-to-back).")]
        [SerializeField] private Vector3 headHitbox = new Vector3(0.4f, 0.4f, 0.4f);
        [Tooltip("Body hitbox size in meters.")]
        [SerializeField] private Vector3 bodyHitbox = new Vector3(0.6f, 0.7f, 0.4f);
        [Tooltip("Meters both hitboxes extend towards the player, because depth from one camera is unreliable " +
                 "(a straight punch often looks shorter than it is).")]
        [SerializeField] private float hitboxReachTowardsPlayer = 0.9f;

        [Header("Look")]
        [Tooltip("The opponent's model. Used when this object has no CharacterRig child already.")]
        [SerializeField] private CharacterRig characterPrefab;
        [Tooltip("Gloves glow this color while winding up an attack.")]
        [SerializeField] private Color windUpColor = new Color(1f, 0.15f, 0.1f);

        public State CurrentState { get; private set; } = State.Inactive;
        public OpponentAttack PendingAttack { get; private set; }
        /// <summary>Whether the current attack goes to the head (block high) or the body (block low).</summary>
        public GuardHeight PendingHeight { get; private set; } = GuardHeight.High;
        /// <summary>Where the opponent's own guard is while it guards.</summary>
        public GuardHeight CurrentGuard { get; private set; } = GuardHeight.High;
        /// <summary>0..1 progress of the current wind-up (for the warning UI).</summary>
        public float WindUpProgress => CurrentState == State.WindUp ? Mathf.Clamp01(_stateTime / _tuning.windUp) : 0f;
        public Vector3 HeadPosition => _head != null ? _head.TransformPoint(new Vector3(0f, 0.15f, 0f)) : transform.position;

        /// <summary>Raised when an attack reaches the player. The match decides if it was dodged or blocked.</summary>
        public event Action<OpponentAttack, float> AttackLanded;

        private Tuning _tuning;
        private float _stateTime;
        private float _stateDuration;
        private int _recentHits;
        private float _recentHitTimer;
        private float _extraGuardChance;
        private PunchTarget _lastPlayerTarget = PunchTarget.Head;
        private bool _playerGuardsHigh, _playerGuardsLow;

        private CharacterRig _rig;
        private Transform _root, _head, _leftGlove, _rightGlove;
        private Vector3 _headBase;
        private Renderer[] _leftGloveRenderers, _rightGloveRenderers;
        private Color[] _leftGloveColors, _rightGloveColors;
        private Vector3 _headKick;      // hit reaction offset, springs back to zero
        private Vector3 _recoil;        // blocked glove bouncing back
        private bool _recoilLeft;
        private Vector3 _leftBase, _rightBase; // glove positions before the recoil offset
        private float _bob;
        private float _downAmount;      // 0 standing .. 1 on the floor

        // Glove poses in local space (+z towards the player).
        private static readonly Vector3 GuardLeft = new Vector3(-0.12f, 0.22f, 0.22f);
        private static readonly Vector3 GuardRight = new Vector3(0.12f, 0.22f, 0.22f);
        private static readonly Vector3 GuardLowLeft = new Vector3(-0.14f, -0.2f, 0.26f);
        private static readonly Vector3 GuardLowRight = new Vector3(0.14f, -0.2f, 0.26f);
        private static readonly Vector3 IdleLeft = new Vector3(-0.2f, 0.05f, 0.3f);
        private static readonly Vector3 IdleRight = new Vector3(0.2f, 0.05f, 0.3f);
        private static readonly Vector3 LowLeft = new Vector3(-0.28f, -0.25f, 0.15f);
        private static readonly Vector3 LowRight = new Vector3(0.28f, -0.25f, 0.15f);

        private void Awake()
        {
            SetUpCharacter();
            SetDifficulty(Difficulty.Normal);
        }

        public void SetDifficulty(Difficulty difficulty)
        {
            _tuning = difficulty == Difficulty.Easy ? easy : difficulty == Difficulty.Hard ? hard : normal;
        }

        /// <summary>Start or stop fighting (stopping also ends any attack in progress).</summary>
        public void SetFighting(bool fighting)
        {
            if (fighting)
            {
                if (CurrentState == State.Inactive || CurrentState == State.KnockedDown) Enter(State.Idle, ThinkTime());
            }
            else if (CurrentState != State.KnockedDown)
            {
                Enter(State.Inactive, 0f);
            }
        }

        /// <summary>The match tells the opponent how the player is guarding, so it can aim where the player is open.</summary>
        public void ObservePlayerGuard(bool high, bool low)
        {
            _playerGuardsHigh = high;
            _playerGuardsLow = low;
        }

        public void KnockDown() => Enter(State.KnockedDown, 0f);

        public void GetUp()
        {
            _extraGuardChance = 0f;
            Enter(State.Idle, 1f);
        }

        /// <summary>Works out what a player's punch does. The match applies the damage.</summary>
        public HitResult EvaluatePunch(Punch punch)
        {
            switch (CurrentState)
            {
                case State.Inactive:
                case State.KnockedDown:
                    return new HitResult(HitOutcome.None, 0f);
            }

            // Damage from the punch's force (power already has diminishing returns), times the punch type.
            var typeMultiplier = punch.type == PunchType.Straight ? 1f : punch.type == PunchType.Hook ? hookMultiplier : uppercutMultiplier;
            var damage = Mathf.Lerp(minPunchDamage, maxPunchDamage, punch.power) * typeMultiplier;

            _lastPlayerTarget = punch.target;
            var guarding = CurrentState == State.Guarding;
            var covered = guarding && (punch.target == PunchTarget.Head ? CurrentGuard == GuardHeight.High : CurrentGuard == GuardHeight.Low);

            HitResult result;
            if (covered)
            {
                // A guard at the right height stops straights and uppercuts; hooks partly get around it.
                result = punch.type == PunchType.Hook
                    ? new HitResult(HitOutcome.Hit, damage * 0.4f)
                    : new HitResult(HitOutcome.Blocked, 0f);
            }
            else if (CurrentState == State.Recovering || CurrentState == State.Staggered)
            {
                result = new HitResult(HitOutcome.Counter, damage * 1.5f);
            }
            else if (CurrentState == State.WindUp)
            {
                result = new HitResult(HitOutcome.Interrupt, damage * 1.2f);
            }
            else
            {
                result = new HitResult(HitOutcome.Hit, guarding ? damage * wrongGuardDamage : damage); // guarding at the wrong height
            }

            React(result, punch);
            return result;
        }

        private void React(HitResult result, Punch punch)
        {
            if (result.outcome == HitOutcome.Blocked)
            {
                _headKick += new Vector3(0f, 0f, -0.03f);
                return;
            }

            var sideways = punch.type == PunchType.Hook ? (punch.hand == Hand.Left ? -1f : 1f) * 0.08f : 0f;
            var upwards = punch.type == PunchType.Uppercut ? 0.08f : 0f;
            var heavyKick = punch.power > 0.75f ? 1.7f : 1f; // heavy punches snap the head back harder
            _headKick += new Vector3(sideways, upwards, -0.12f * (0.5f + punch.power)) * heavyKick;

            if (result.outcome == HitOutcome.Interrupt)
            {
                Enter(State.Staggered, interruptStun); // attack cancelled, opponent stunned
            }

            // Several clean hits in a row stagger the opponent; afterwards it guards more (punishes spamming).
            _recentHits++;
            _recentHitTimer = 1.5f;
            // Sloppy punches (swipes) make it guard more, so spamming them gets blocked.
            _extraGuardChance = Mathf.Min(0.35f, _extraGuardChance + 0.07f + (punch.quality < 0.6f ? 0.08f : 0f));
            if (_recentHits >= 3 && CurrentState != State.Staggered)
            {
                _recentHits = 0;
                Enter(State.Staggered, 1.2f);
            }
        }

        private void Update()
        {
            if (_rig == null) return;
            var dt = Time.deltaTime;
            _stateTime += dt;
            _bob += dt;

            if (_recentHitTimer > 0f)
            {
                _recentHitTimer -= dt;
                if (_recentHitTimer <= 0f) _recentHits = 0;
            }

            Think();
            Animate(dt);
        }

        private void Think()
        {
            switch (CurrentState)
            {
                case State.Idle:
                case State.Guarding:
                    if (_stateTime < _stateDuration) return;
                    ChooseNextAction();
                    break;

                case State.WindUp:
                    if (_stateTime >= _tuning.windUp) Enter(State.Striking, 0.15f);
                    break;

                case State.Striking:
                    if (_stateTime >= _stateDuration)
                    {
                        // Change state first: the match reacts to the landed attack and may stop the opponent
                        // (player knocked down or out), which must not be overwritten afterwards.
                        Enter(State.Recovering, _tuning.recoverTime);
                        AttackLanded?.Invoke(PendingAttack, _tuning.damage);
                    }
                    break;

                case State.Recovering:
                case State.Staggered:
                    if (_stateTime >= _stateDuration) Enter(State.Guarding, 0.6f);
                    break;
            }
        }

        private void ChooseNextAction()
        {
            var roll = Random.value;
            if (roll < _tuning.attackChance - _extraGuardChance)
            {
                var pick = Random.Range(0, 3);
                PendingAttack = pick == 0 ? OpponentAttack.LeftHook : pick == 1 ? OpponentAttack.RightHook : OpponentAttack.Straight;

                // Aim where the player is open: body against a high guard, head against a low one.
                var bodyChance = _playerGuardsHigh && !_playerGuardsLow ? bodyAttackVsHighGuard
                    : _playerGuardsLow && !_playerGuardsHigh ? bodyAttackVsLowGuard
                    : bodyAttackVsOpen;
                PendingHeight = Random.value < bodyChance ? GuardHeight.Low : GuardHeight.High;
                Enter(State.WindUp, _tuning.windUp);
            }
            else if (roll < 0.85f)
            {
                // Guard where the player has been punching lately (sometimes guessing wrong).
                var expected = _lastPlayerTarget == PunchTarget.Body ? GuardHeight.Low : GuardHeight.High;
                CurrentGuard = Random.value < _tuning.guardReadChance ? expected : (Random.value < 0.5f ? GuardHeight.High : GuardHeight.Low);
                Enter(State.Guarding, ThinkTime());
            }
            else
            {
                Enter(State.Idle, ThinkTime());
            }
            _extraGuardChance = Mathf.Max(0f, _extraGuardChance - 0.03f);
        }

        private float ThinkTime() => Random.Range(_tuning.thinkTime.x, _tuning.thinkTime.y);

        /// <summary>
        /// A hitbox in world space: center, rotation (aligned with the opponent) and size. The box is stretched
        /// towards the player by <see cref="hitboxReachTowardsPlayer"/>.
        /// </summary>
        public bool GetHitbox(PunchTarget target, out Vector3 center, out Quaternion rotation, out Vector3 size)
        {
            rotation = transform.rotation;
            if (_rig == null)
            {
                center = transform.position;
                size = Vector3.zero;
                return false;
            }

            var baseSize = target == PunchTarget.Head ? headHitbox : bodyHitbox;
            var anchor = target == PunchTarget.Head ? _head.TransformPoint(new Vector3(0f, 0.15f, 0f)) : _rig.torso.TransformPoint(new Vector3(0f, -0.25f, 0f));
            // Local +Z faces the player: move the center half the extra reach that way.
            center = anchor + rotation * new Vector3(0f, 0f, hitboxReachTowardsPlayer * 0.5f);
            size = new Vector3(baseSize.x, baseSize.y, baseSize.z + hitboxReachTowardsPlayer);
            return true;
        }

        /// <summary>Which hitbox (if any) contains a world-space point. The head wins if both do.</summary>
        public bool TryGetHitTarget(Vector3 worldPoint, out PunchTarget target)
        {
            foreach (var candidate in new[] { PunchTarget.Head, PunchTarget.Body })
            {
                if (!GetHitbox(candidate, out var center, out var rotation, out var size)) break;
                var local = Quaternion.Inverse(rotation) * (worldPoint - center);
                if (Mathf.Abs(local.x) <= size.x * 0.5f && Mathf.Abs(local.y) <= size.y * 0.5f && Mathf.Abs(local.z) <= size.z * 0.5f)
                {
                    target = candidate;
                    return true;
                }
            }
            target = PunchTarget.Head;
            return false;
        }

        /// <summary>True while an attack is being wound up or thrown.</summary>
        public bool IsAttacking => CurrentState == State.WindUp || CurrentState == State.Striking;

        /// <summary>0..1 progress of the strike itself.</summary>
        public float StrikeProgress => CurrentState == State.Striking ? Mathf.Clamp01(_stateTime / Mathf.Max(_stateDuration, 0.01f)) : 0f;

        /// <summary>
        /// Fills <paramref name="worldPoints"/> with points along the current attack's path (world space),
        /// from the wind-up position to where it lands. Returns how many were written (0 when not attacking).
        /// The animation follows exactly this path, so it can be used to check what's in the way.
        /// </summary>
        public int GetAttackPath(Vector3[] worldPoints)
        {
            if (!IsAttacking || _root == null || worldPoints.Length < 2) return 0;
            for (var i = 0; i < worldPoints.Length; i++)
            {
                worldPoints[i] = _root.TransformPoint(StrikePointLocal(i / (worldPoints.Length - 1f)));
            }
            return worldPoints.Length;
        }

        /// <summary>The player blocked the punch: the glove bounces back.</summary>
        public void Deflect()
        {
            _recoilLeft = PendingAttack == OpponentAttack.LeftHook || PendingAttack == OpponentAttack.Straight;
            _recoil = new Vector3(0f, 0.08f, -0.35f);
            _headKick += new Vector3(0f, 0f, -0.04f);
        }

        /// <summary>Attack path in local space: t = 0 wind-up position, t = 1 just in front of the player's face.</summary>
        private Vector3 StrikePointLocal(float t)
        {
            var attackingLeft = PendingAttack == OpponentAttack.LeftHook || PendingAttack == OpponentAttack.Straight;
            var drop = PendingHeight == GuardHeight.Low ? -0.55f : 0f; // body attacks go to the player's belly
            var from = PendingAttack == OpponentAttack.Straight
                ? new Vector3(attackingLeft ? -0.15f : 0.15f, 0.15f + drop, -0.15f)
                : new Vector3(attackingLeft ? -0.45f : 0.45f, 0.15f + drop, -0.05f);
            var to = new Vector3(attackingLeft ? -0.05f : 0.05f, 0.24f + drop, 0.75f);

            var point = Vector3.Lerp(from, to, t * t);
            if (PendingAttack != OpponentAttack.Straight)
            {
                point.x = Mathf.Lerp(from.x, to.x, t); // hooks swing in from the side
                point.z = Mathf.Lerp(from.z, to.z, Mathf.Sin(t * Mathf.PI * 0.5f));
            }
            return point;
        }

        private void Enter(State state, float duration)
        {
            CurrentState = state;
            _stateTime = 0f;
            _stateDuration = duration;
        }

        // ---------- Visuals ----------

        private void SetUpCharacter()
        {
            _rig = GetComponentInChildren<CharacterRig>();
            if (_rig == null && characterPrefab != null) _rig = Instantiate(characterPrefab, transform, false);

            var problem = _rig == null ? "No character: assign Character Prefab" : _rig.FindProblem();
            if (problem != null)
            {
                Debug.LogError($"[{nameof(BoxingOpponent)}] {problem}.", this);
                enabled = false;
                return;
            }

            _root = _rig.transform;
            _root.localPosition = Vector3.zero;
            _root.localRotation = Quaternion.identity;
            _head = _rig.head;
            _headBase = _head.localPosition;
            _leftGlove = _rig.leftGlove;
            _rightGlove = _rig.rightGlove;
            _leftGlove.localPosition = _leftBase = GuardLeft;
            _rightGlove.localPosition = _rightBase = GuardRight;

            _leftGloveRenderers = _leftGlove.GetComponentsInChildren<Renderer>();
            _rightGloveRenderers = _rightGlove.GetComponentsInChildren<Renderer>();
            _leftGloveColors = BaseColors(_leftGloveRenderers);
            _rightGloveColors = BaseColors(_rightGloveRenderers);
        }

        private static Color[] BaseColors(Renderer[] renderers)
        {
            var colors = new Color[renderers.Length];
            for (var i = 0; i < renderers.Length; i++) colors[i] = renderers[i].material.color;
            return colors;
        }

        /// <summary>Blends a glove's colors towards the wind-up warning color.</summary>
        private void Tint(Renderer[] renderers, Color[] baseColors, float glow)
        {
            for (var i = 0; i < renderers.Length; i++)
            {
                renderers[i].material.color = Color.Lerp(baseColors[i], windUpColor, glow);
            }
        }

        private void Animate(float dt)
        {
            Vector3 left, right;
            var attackingLeft = PendingAttack == OpponentAttack.LeftHook || PendingAttack == OpponentAttack.Straight;
            var glow = 0f;

            switch (CurrentState)
            {
                case State.Guarding:
                    left = CurrentGuard == GuardHeight.Low ? GuardLowLeft : GuardLeft;
                    right = CurrentGuard == GuardHeight.Low ? GuardLowRight : GuardRight;
                    break;

                case State.WindUp:
                {
                    // Pull the attacking glove back and out; it glows brighter as the strike gets closer.
                    var t = WindUpProgress;
                    glow = t;
                    var pulled = StrikePointLocal(0f);
                    left = attackingLeft ? Vector3.Lerp(GuardLeft, pulled, t) : GuardLeft;
                    right = attackingLeft ? GuardRight : Vector3.Lerp(GuardRight, pulled, t);
                    break;
                }

                case State.Striking:
                {
                    // Glove flies at the player's face (local z ~ distance to the player).
                    var t = Mathf.Clamp01(_stateTime / Mathf.Max(_stateDuration, 0.01f));
                    glow = 1f;
                    var hit = StrikePointLocal(t);
                    left = attackingLeft ? hit : GuardLeft;
                    right = attackingLeft ? GuardRight : hit;
                    break;
                }

                case State.Recovering:
                case State.Staggered:
                    left = LowLeft;
                    right = LowRight;
                    break;

                default:
                    left = IdleLeft;
                    right = IdleRight;
                    break;
            }

            var speed = CurrentState == State.Striking ? 60f : 14f;
            var k = 1f - Mathf.Exp(-speed * dt);
            _leftBase = Vector3.Lerp(_leftBase, left, k);
            _rightBase = Vector3.Lerp(_rightBase, right, k);

            // A blocked punch bounces back off the player's glove (a fading offset on top of the pose).
            _recoil = Vector3.Lerp(_recoil, Vector3.zero, 1f - Mathf.Exp(-8f * dt));
            _leftGlove.localPosition = _leftBase + (_recoilLeft ? _recoil : Vector3.zero);
            _rightGlove.localPosition = _rightBase + (_recoilLeft ? Vector3.zero : _recoil);

            Tint(_leftGloveRenderers, _leftGloveColors, attackingLeft ? glow : 0f);
            Tint(_rightGloveRenderers, _rightGloveColors, attackingLeft ? 0f : glow);

            // Hit reaction springs back; idle bob; stagger wobble; knockdown fall.
            _headKick = Vector3.Lerp(_headKick, Vector3.zero, 1f - Mathf.Exp(-8f * dt));
            _head.localPosition = _headBase + _headKick;

            var down = CurrentState == State.KnockedDown ? 1f : 0f;
            _downAmount = Mathf.MoveTowards(_downAmount, down, dt * (down > _downAmount ? 2f : 1f));

            var wobble = CurrentState == State.Staggered ? Mathf.Sin(_stateTime * 12f) * 8f : 0f;
            var bob = CurrentState == State.Inactive || CurrentState == State.KnockedDown ? 0f : Mathf.Sin(_bob * 3f) * 0.02f;
            _root.localPosition = new Vector3(0f, bob - _downAmount * 0.6f, -_downAmount * 0.3f) + _headKick * 0.3f;
            _root.localRotation = Quaternion.Euler(-_downAmount * 70f + _headKick.z * 60f, 0f, wobble + _headKick.x * -80f);

            // Arms (if the model has them) reach from the shoulders to the gloves.
            PlaceArm(-1f, _leftGlove, _rig.leftUpperArm, _rig.leftForearm);
            PlaceArm(+1f, _rightGlove, _rig.rightUpperArm, _rig.rightForearm);
        }

        private void PlaceArm(float side, Transform glove, Transform upperArm, Transform forearm)
        {
            var shoulder = _rig.ShoulderPosition(side, Quaternion.identity);
            var pole = shoulder + new Vector3(side * 0.25f, -0.3f, -0.1f);
            var elbow = Avatar.TwoBoneIK.Solve(shoulder, glove.localPosition, _rig.upperArmLength, _rig.forearmLength, pole, out var reached);
            _rig.PlaceLimb(upperArm, shoulder, elbow);
            _rig.PlaceLimb(forearm, elbow, reached);

            // The glove points along the forearm, so the cuff and wrist line up with the arm.
            var forearmDirection = reached - elbow;
            if (forearmDirection.sqrMagnitude > 1e-6f) glove.localRotation = Quaternion.LookRotation(forearmDirection.normalized, Vector3.up);
        }
    }
}

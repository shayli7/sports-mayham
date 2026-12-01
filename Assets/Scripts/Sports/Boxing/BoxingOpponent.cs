using System;
using SportsMayhem.Avatar;
using SportsMayhem.Gestures;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SportsMayhem.Boxing
{
    public enum Difficulty { Easy, Normal, Hard }

    public enum OpponentAttack { LeftHook, RightHook, Straight }

    public enum HitOutcome { None, Blocked, Hit, Counter, Interrupt }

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
        }

        [SerializeField] private Tuning easy = new Tuning { windUp = 1.1f, thinkTime = new Vector2(1.6f, 2.6f), attackChance = 0.45f, recoverTime = 1f, damage = 7f };
        [SerializeField] private Tuning normal = new Tuning();
        [SerializeField] private Tuning hard = new Tuning { windUp = 0.6f, thinkTime = new Vector2(0.8f, 1.6f), attackChance = 0.7f, recoverTime = 0.6f, damage = 13f };

        [Header("Look")]
        [Tooltip("The opponent's model. Used when this object has no CharacterRig child already.")]
        [SerializeField] private CharacterRig characterPrefab;
        [Tooltip("Gloves glow this color while winding up an attack.")]
        [SerializeField] private Color windUpColor = new Color(1f, 0.15f, 0.1f);

        public State CurrentState { get; private set; } = State.Inactive;
        public OpponentAttack PendingAttack { get; private set; }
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

        private CharacterRig _rig;
        private Transform _root, _head, _leftGlove, _rightGlove;
        private Vector3 _headBase;
        private Renderer[] _leftGloveRenderers, _rightGloveRenderers;
        private Color[] _leftGloveColors, _rightGloveColors;
        private Vector3 _headKick;      // hit reaction offset, springs back to zero
        private float _bob;
        private float _downAmount;      // 0 standing .. 1 on the floor

        // Glove poses in local space (+z towards the player).
        private static readonly Vector3 GuardLeft = new Vector3(-0.12f, 0.22f, 0.22f);
        private static readonly Vector3 GuardRight = new Vector3(0.12f, 0.22f, 0.22f);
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

            var baseDamage = punch.type == PunchType.Straight ? 7f : punch.type == PunchType.Hook ? 9f : 11f;
            var damage = baseDamage * punch.power;

            HitResult result;
            if (CurrentState == State.Guarding && punch.target == PunchTarget.Head)
            {
                // A high guard stops straights and uppercuts; hooks partly get around it.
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
                result = new HitResult(HitOutcome.Hit, punch.target == PunchTarget.Body && CurrentState == State.Guarding ? damage * 0.7f : damage);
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
            _headKick += new Vector3(sideways, upwards, -0.12f * (0.5f + punch.power));

            if (result.outcome == HitOutcome.Interrupt)
            {
                Enter(State.Recovering, _tuning.recoverTime); // attack cancelled
            }

            // Several clean hits in a row stagger the opponent; afterwards it guards more (punishes spamming).
            _recentHits++;
            _recentHitTimer = 1.5f;
            _extraGuardChance = Mathf.Min(0.35f, _extraGuardChance + 0.07f);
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
                        AttackLanded?.Invoke(PendingAttack, _tuning.damage);
                        Enter(State.Recovering, _tuning.recoverTime);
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
                Enter(State.WindUp, _tuning.windUp);
            }
            else if (roll < 0.85f)
            {
                Enter(State.Guarding, ThinkTime());
            }
            else
            {
                Enter(State.Idle, ThinkTime());
            }
            _extraGuardChance = Mathf.Max(0f, _extraGuardChance - 0.03f);
        }

        private float ThinkTime() => Random.Range(_tuning.thinkTime.x, _tuning.thinkTime.y);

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
            _leftGlove.localPosition = GuardLeft;
            _rightGlove.localPosition = GuardRight;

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
                    left = GuardLeft;
                    right = GuardRight;
                    break;

                case State.WindUp:
                {
                    // Pull the attacking glove back and out; it glows brighter as the strike gets closer.
                    var t = WindUpProgress;
                    glow = t;
                    var pulled = PendingAttack == OpponentAttack.Straight
                        ? new Vector3(attackingLeft ? -0.15f : 0.15f, 0.15f, -0.15f)
                        : new Vector3(attackingLeft ? -0.45f : 0.45f, 0.15f, -0.05f);
                    left = attackingLeft ? Vector3.Lerp(GuardLeft, pulled, t) : GuardLeft;
                    right = attackingLeft ? GuardRight : Vector3.Lerp(GuardRight, pulled, t);
                    break;
                }

                case State.Striking:
                {
                    // Glove flies at the player's face (local z ~ distance to the player).
                    var t = Mathf.Clamp01(_stateTime / Mathf.Max(_stateDuration, 0.01f));
                    glow = 1f;
                    var from = PendingAttack == OpponentAttack.Straight
                        ? new Vector3(attackingLeft ? -0.15f : 0.15f, 0.15f, -0.15f)
                        : new Vector3(attackingLeft ? -0.45f : 0.45f, 0.15f, -0.05f);
                    var to = new Vector3(attackingLeft ? -0.05f : 0.05f, 0.24f, 0.75f); // ends just in front of the player's face
                    var hit = Vector3.Lerp(from, to, t * t);
                    if (PendingAttack != OpponentAttack.Straight)
                    {
                        hit.x = Mathf.Lerp(from.x, to.x, t); // hooks swing in from the side
                        hit.z = Mathf.Lerp(from.z, to.z, Mathf.Sin(t * Mathf.PI * 0.5f));
                    }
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
            _leftGlove.localPosition = Vector3.Lerp(_leftGlove.localPosition, left, k);
            _rightGlove.localPosition = Vector3.Lerp(_rightGlove.localPosition, right, k);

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
            PlaceArm(-1f, _leftGlove.localPosition, _rig.leftUpperArm, _rig.leftForearm);
            PlaceArm(+1f, _rightGlove.localPosition, _rig.rightUpperArm, _rig.rightForearm);
        }

        private void PlaceArm(float side, Vector3 glove, Transform upperArm, Transform forearm)
        {
            if (upperArm == null && forearm == null) return;
            var shoulder = _rig.ShoulderPosition(side, Quaternion.identity);
            var pole = shoulder + new Vector3(side * 0.25f, -0.3f, -0.1f);
            var elbow = Avatar.TwoBoneIK.Solve(shoulder, glove, _rig.upperArmLength, _rig.forearmLength, pole, out var reached);
            _rig.PlaceLimb(upperArm, shoulder, elbow);
            _rig.PlaceLimb(forearm, elbow, reached);
        }
    }
}

using System;
using SportsMayhem.Avatar;
using SportsMayhem.Gestures;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SportsMayhem.Boxing
{
    public enum Difficulty { Easy, Normal, Hard }

    public enum OpponentAttack { LeftHook, RightHook, Straight }

    public enum HitOutcome { None, Blocked, Hit, Counter, Interrupt, Short }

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

        [Header("Range")]
        [Tooltip("0..1. A straight punch must reach at least this far towards the camera to touch the opponent (hooks and uppercuts are exempt). 0 = no range check.")]
        [Range(0f, 1f)] [SerializeField] private float minStraightReach = 0.4f;

        [Header("Look")]
        [Tooltip("Optional 3D models (head, torso, gloves) replacing the placeholder shapes.")]
        [SerializeField] private CharacterSkin skin;
        [SerializeField] private Color bodyColor = new Color(0.25f, 0.22f, 0.3f);
        [SerializeField] private Color accentColor = new Color(0.65f, 0.2f, 0.9f);
        [SerializeField] private Color gloveColor = new Color(0.9f, 0.9f, 0.2f);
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

        private Transform _body, _head, _leftGlove, _rightGlove;
        private Renderer[] _leftGloveRenderers, _rightGloveRenderers;
        private Color[] _leftGloveColors, _rightGloveColors;
        private Vector3 _headKick;      // hit reaction offset, springs back to zero
        private float _bob;
        private float _downAmount;      // 0 standing .. 1 on the floor

        private static readonly Vector3 HeadBase = new Vector3(0f, 0.12f, 0f);

        // Glove poses in local space (+z towards the player).
        private static readonly Vector3 GuardLeft = new Vector3(-0.12f, 0.22f, 0.22f);
        private static readonly Vector3 GuardRight = new Vector3(0.12f, 0.22f, 0.22f);
        private static readonly Vector3 IdleLeft = new Vector3(-0.2f, 0.05f, 0.3f);
        private static readonly Vector3 IdleRight = new Vector3(0.2f, 0.05f, 0.3f);
        private static readonly Vector3 LowLeft = new Vector3(-0.28f, -0.25f, 0.15f);
        private static readonly Vector3 LowRight = new Vector3(0.28f, -0.25f, 0.15f);

        private void Awake()
        {
            Build();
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

            // Out of range: the arm never got far enough forward (a half-hearted jab doesn't reach).
            if (punch.type == PunchType.Straight && punch.reach < minStraightReach)
            {
                return new HitResult(HitOutcome.Short, 0f);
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

        private void Build()
        {
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);

            var scale = skin != null ? skin.partScale : 1f;
            if (skin != null && skin.torso != null)
            {
                CharacterSkin.Spawn(skin.torso, _body, "Torso Model", scale);
            }
            else
            {
                Part(PrimitiveType.Cube, "Chest", _body, new Vector3(0f, -0.25f, 0f), new Vector3(0.5f, 0.5f, 0.32f), bodyColor);
                Part(PrimitiveType.Cube, "Chest Plate", _body, new Vector3(0f, -0.2f, 0.165f), new Vector3(0.3f, 0.2f, 0.02f), accentColor);
                Part(PrimitiveType.Cylinder, "Waist", _body, new Vector3(0f, -0.58f, 0f), new Vector3(0.3f, 0.08f, 0.3f), accentColor);
                Part(PrimitiveType.Sphere, "Left Shoulder", _body, new Vector3(-0.27f, 0f, 0f), Vector3.one * 0.16f, accentColor);
                Part(PrimitiveType.Sphere, "Right Shoulder", _body, new Vector3(0.27f, 0f, 0f), Vector3.one * 0.16f, accentColor);
            }

            // Head pivot at the base of the neck (same convention as the player's robot and Character Skins).
            _head = new GameObject("Head").transform;
            _head.SetParent(_body, false);
            _head.localPosition = HeadBase;
            if (skin != null && skin.head != null)
            {
                CharacterSkin.Spawn(skin.head, _head, "Head Model", scale);
            }
            else
            {
                Part(PrimitiveType.Sphere, "Skull", _head, new Vector3(0f, 0.15f, 0f), new Vector3(0.3f, 0.3f, 0.3f), bodyColor);
                Part(PrimitiveType.Cube, "Eye Bar", _head, new Vector3(0f, 0.17f, 0.13f), new Vector3(0.22f, 0.06f, 0.05f), windUpColor);
                Part(PrimitiveType.Cube, "Crest", _head, new Vector3(0f, 0.32f, 0f), new Vector3(0.04f, 0.1f, 0.25f), accentColor);
            }

            _leftGlove = Glove("Left Glove", GuardLeft, skin != null ? skin.leftGlove : null, false, scale);
            var rightModel = skin != null ? (skin.rightGlove != null ? skin.rightGlove : skin.leftGlove) : null;
            _rightGlove = Glove("Right Glove", GuardRight, rightModel, skin != null && skin.rightGlove == null && skin.leftGlove != null, scale);

            _leftGloveRenderers = _leftGlove.GetComponentsInChildren<Renderer>();
            _rightGloveRenderers = _rightGlove.GetComponentsInChildren<Renderer>();
            _leftGloveColors = BaseColors(_leftGloveRenderers);
            _rightGloveColors = BaseColors(_rightGloveRenderers);
        }

        private Transform Glove(string gloveName, Vector3 position, GameObject model, bool mirror, float scale)
        {
            var glove = new GameObject(gloveName).transform;
            glove.SetParent(_body, false);
            glove.localPosition = position;
            if (model != null) CharacterSkin.Spawn(model, glove, gloveName + " Model", scale, mirror);
            else Part(PrimitiveType.Sphere, "Fist", glove, Vector3.zero, new Vector3(0.17f, 0.15f, 0.2f), gloveColor);
            return glove;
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

        private static Transform Part(PrimitiveType type, string partName, Transform parent, Vector3 position, Vector3 scale, Color color)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            Destroy(go.GetComponent<Collider>());
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = position;
            t.localScale = scale;
            go.GetComponent<Renderer>().material.color = color;
            return t;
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
            _head.localPosition = HeadBase + _headKick;

            var down = CurrentState == State.KnockedDown ? 1f : 0f;
            _downAmount = Mathf.MoveTowards(_downAmount, down, dt * (down > _downAmount ? 2f : 1f));

            var wobble = CurrentState == State.Staggered ? Mathf.Sin(_stateTime * 12f) * 8f : 0f;
            var bob = CurrentState == State.Inactive || CurrentState == State.KnockedDown ? 0f : Mathf.Sin(_bob * 3f) * 0.02f;
            _body.localPosition = new Vector3(0f, bob - _downAmount * 0.6f, -_downAmount * 0.3f) + _headKick * 0.3f;
            _body.localRotation = Quaternion.Euler(-_downAmount * 70f + _headKick.z * 60f, 0f, wobble + _headKick.x * -80f);
        }
    }
}

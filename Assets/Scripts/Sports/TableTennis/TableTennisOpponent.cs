using System;
using SportsMayhem.Avatar;
using SportsMayhem.Core;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// The AI player. It slides sideways to where it expects the ball, moves its paddle to meet it, and when the ball
    /// comes level decides whether it returns it (depending on difficulty, how fast the ball is and how far away it is).
    /// A return is aimed away from the player, with some random placement and mistakes. It never touches the ball
    /// itself: it reports its shots through <see cref="Struck"/> and the match launches the ball.
    ///
    /// Faces local +Z (rotate this object 180 degrees so it faces the player at -Z).
    /// </summary>
    public sealed class TableTennisOpponent : MonoBehaviour
    {
        [Serializable]
        public class Tuning
        {
            [Tooltip("m/s. How fast the body slides sideways.")]
            public float moveSpeed = 1.8f;
            [Tooltip("m/s. How fast the paddle hand moves.")]
            public float handSpeed = 3.5f;
            [Tooltip("Meters. How near the paddle must be to the ball to hit it.")]
            public float reach = 0.42f;
            [Range(0f, 1f), Tooltip("Chance of returning a ball it can reach (slow balls; faster balls are harder).")]
            public float success = 0.88f;
            [Tooltip("Seconds a returned ball takes to land (shorter = faster shots).")]
            public Vector2 flightTime = new Vector2(0.7f, 0.9f);
            [Tooltip("0..1. Shortest shot (0 = at the net, 1 = the far end). Short shots have to be lobbed over the net and bounce too high to hit.")]
            public float minDepth = 0.4f;
            [Tooltip("Meters of random error in where the ball lands.")]
            public float placementNoise = 0.18f;
            [Tooltip("Seconds between looking at the ball and updating where it moves to (slower = easier).")]
            public float reactionInterval = 0.18f;
            [Tooltip("Meters of error in where it thinks the ball will arrive.")]
            public float predictionError = 0.12f;
            [Tooltip("Seconds before it serves.")]
            public float serveDelay = 1.3f;
        }

        [SerializeField] private PingPongBall ball;
        [Tooltip("The player. The AI aims its shots away from where the player is.")]
        [SerializeField] private Transform playerTarget;
        [Tooltip("The opponent's model. Used when this object has no CharacterRig child already.")]
        [SerializeField] private CharacterRig characterPrefab;
        [Tooltip("The opponent's paddle model (Assets/Prefabs/Props/PaddleOpponent).")]
        [SerializeField] private GameObject paddlePrefab;

        [SerializeField] private Tuning easy = new Tuning
        {
            moveSpeed = 1f, handSpeed = 2.5f, reach = 0.34f, success = 0.75f, flightTime = new Vector2(0.8f, 1f), minDepth = 0.45f,
            placementNoise = 0.3f, reactionInterval = 0.3f, predictionError = 0.3f, serveDelay = 1.8f,
        };
        [SerializeField] private Tuning normal = new Tuning();
        [SerializeField] private Tuning hard = new Tuning
        {
            moveSpeed = 3f, handSpeed = 5f, reach = 0.5f, success = 0.95f, flightTime = new Vector2(0.55f, 0.75f), minDepth = 0.3f,
            placementNoise = 0.07f, reactionInterval = 0.08f, predictionError = 0.03f, serveDelay = 1f,
        };

        /// <summary>The AI hit the ball (or served). The match launches the ball.</summary>
        public event Action<ShotSolver.Shot> Struck;

        public Vector3 PaddlePosition => _paddle != null ? _paddle.position : transform.position;

        private Tuning _tuning;
        private CharacterRig _rig;
        private Transform _paddle;
        private bool _active;
        private bool _serving;
        private float _serveTimer;
        private bool _decided;          // already decided about the ball that is coming
        private float _reactionTimer;
        private float _predictedX, _predictedY;
        private float _homeX;
        private Vector3 _handLocal;     // paddle hand, relative to this object
        private float _swing = 1f;      // 0..1 progress of the swing; 1 = not swinging
        private float _bob;

        private static readonly Vector3 RestPaddleHand = new Vector3(0.3f, -0.3f, 0.35f);
        private static readonly Vector3 RestFreeHand = new Vector3(-0.35f, -0.3f, 0.2f);
        private const float SwingSeconds = 0.28f;

        private void Awake()
        {
            _rig = GetComponentInChildren<CharacterRig>();
            if (_rig == null && characterPrefab != null) _rig = Instantiate(characterPrefab, transform, false);

            var problem = _rig == null ? "No character: assign Character Prefab" : _rig.FindProblem();
            if (problem != null)
            {
                Debug.LogError($"[{nameof(TableTennisOpponent)}] {problem}.", this);
                enabled = false;
                return;
            }

            _rig.transform.localPosition = Vector3.zero;
            _rig.transform.localRotation = Quaternion.identity;
            _homeX = transform.position.x;

            if (paddlePrefab != null)
            {
                var instance = Instantiate(paddlePrefab, _rig.rightGlove, false);
                instance.name = "Paddle";
                foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) Destroy(collider);
                _paddle = instance.transform;
            }
            else
            {
                _paddle = _rig.rightGlove;
            }

            _handLocal = RestPaddleHand;
            SetDifficulty(Difficulty.Normal);
        }

        public void SetDifficulty(Difficulty difficulty)
        {
            _tuning = difficulty == Difficulty.Easy ? easy : difficulty == Difficulty.Hard ? hard : normal;
        }

        /// <summary>Between points the opponent is inactive and waits at its home position.</summary>
        public void SetRallyActive(bool active)
        {
            _active = active;
            _decided = false;
            _reactionTimer = 0f;
        }

        /// <summary>The opponent serves: it holds the ball on its paddle, waits a moment, then serves.</summary>
        public void BeginServe()
        {
            _serving = true;
            _serveTimer = _tuning.serveDelay;
            _decided = false;
            ball.Hold(_paddle, new Vector3(0f, 0.25f, 0.02f));
        }

        /// <summary>Cancels a serve in progress (e.g. when the match is reset).</summary>
        public void CancelServe() => _serving = false;

        private void Update()
        {
            if (_rig == null) return;
            var dt = Time.deltaTime;

            if (_serving) UpdateServe(dt);
            else if (_active) UpdateRally(dt);

            UpdateBody(dt);
            UpdateArms(dt);
        }

        // ---------- Serving ----------

        private void UpdateServe(float dt)
        {
            _serveTimer -= dt;
            if (_serveTimer > 0f) return;

            _serving = false;
            var lateral = Random.Range(-0.7f, 0.7f);
            var depth = Random.Range(Mathf.Max(_tuning.minDepth, 0.35f), 0.9f);
            Hit(ball.Position, lateral, depth, Random.Range(_tuning.flightTime.x, _tuning.flightTime.y), Random.Range(-0.2f, 0.4f), 0f);
        }

        // ---------- Returning the ball ----------

        private bool BallIncoming =>
            ball.CurrentState == PingPongBall.State.Flying && ball.HasBeenHit && ball.LastHitter == Side.Player;

        private void UpdateRally(float dt)
        {
            if (!BallIncoming)
            {
                _decided = false;
                return;
            }

            var spec = ball.Spec;

            // Look at the ball now and then, and guess where it will arrive.
            _reactionTimer -= dt;
            if (_reactionTimer <= 0f)
            {
                _reactionTimer = _tuning.reactionInterval;
                var planeZ = transform.position.z - 0.35f;
                if (BallPhysics.PredictCrossing(ball.Sim, spec, planeZ, 3f, out var arrival, out _))
                {
                    _predictedX = arrival.x + Random.Range(-_tuning.predictionError, _tuning.predictionError);
                    _predictedY = arrival.y;
                }
            }

            // Only a ball that has bounced on this side can be returned.
            if (_decided || ball.BouncesOnHalf(Side.Opponent) < 1) return;

            var paddle = PaddlePosition;
            var ballPosition = ball.Position;
            var level = ballPosition.z >= paddle.z - 0.1f;
            var pastOpponent = ballPosition.z > transform.position.z + 0.45f;
            if (!level && !pastOpponent) return;

            _decided = true;
            var dx = paddle.x - ballPosition.x;
            var dy = paddle.y - ballPosition.y;
            var distance = Mathf.Sqrt(dx * dx + dy * dy);

            var speedFactor = Mathf.Clamp01((ball.Velocity.magnitude - 4f) / 5f);
            var chance = _tuning.success * (1f - 0.5f * speedFactor);
            var reached = distance <= _tuning.reach && !pastOpponent;

            if (reached && Random.value < chance)
            {
                // Aim away from the player.
                var table = ball.Table;
                var playerOffset = playerTarget != null ? playerTarget.position.x - table.Center.x : 0f;
                var lateral = Mathf.Abs(playerOffset) > 0.15f
                    ? -Mathf.Sign(playerOffset) * Random.Range(0.3f, 0.85f)
                    : Random.Range(-0.8f, 0.8f);
                Hit(ballPosition, lateral, Random.Range(_tuning.minDepth, 0.95f), Random.Range(_tuning.flightTime.x, _tuning.flightTime.y),
                    Random.Range(-0.4f, 0.7f), _tuning.placementNoise);
            }
            else
            {
                _swing = 0f; // swings and misses
            }
        }

        private void Hit(Vector3 from, float lateral, float depth, float flightTime, float spin, float noise)
        {
            var table = ball.Table;
            var target = table.PointOnHalf(Side.Player, 0f, 0f);
            target.x = table.Center.x + lateral * table.width * 0.5f * 0.8f + Random.Range(-noise, noise);
            target.z = table.Center.z - depth * table.length * 0.5f * 0.88f + Random.Range(-noise, noise) * 0.6f;

            var shot = ShotSolver.Solve(from, target, flightTime, spin, ball.Spec);
            _swing = 0f;
            Struck?.Invoke(shot);
        }

        // ---------- Movement and animation ----------

        private void UpdateBody(float dt)
        {
            var targetX = _homeX;
            if (_active && BallIncoming) targetX = Mathf.Clamp(_predictedX, _homeX - 1.1f, _homeX + 1.1f);

            var position = transform.position;
            position.x = Mathf.MoveTowards(position.x, targetX, _tuning.moveSpeed * dt);
            transform.position = position;

            _bob += dt;
            _rig.torso.localPosition = new Vector3(0f, Mathf.Sin(_bob * 3f) * 0.015f, 0f);
        }

        private void UpdateArms(float dt)
        {
            // Where the paddle hand should be, relative to this object.
            var desired = RestPaddleHand;
            if (_serving)
            {
                desired = new Vector3(0.1f, -0.2f, 0.45f);
            }
            else if (_active && BallIncoming)
            {
                var worldX = Mathf.Clamp(_predictedX, transform.position.x - 0.55f, transform.position.x + 0.55f);
                var local = transform.InverseTransformPoint(new Vector3(worldX, _predictedY, transform.position.z));
                desired = new Vector3(local.x, Mathf.Clamp(local.y, -0.6f, 0.15f), 0.35f);
            }
            _handLocal = Vector3.MoveTowards(_handLocal, desired, _tuning.handSpeed * dt);

            // The swing: pulls back, then drives forward through the ball.
            var hand = _handLocal;
            if (_swing < 1f)
            {
                _swing = Mathf.Min(1f, _swing + dt / SwingSeconds);
                var t = _swing < 0.35f ? -Mathf.Sin(_swing / 0.35f * Mathf.PI * 0.5f) * 0.3f : Mathf.Lerp(-0.3f, 0.3f, (_swing - 0.35f) / 0.65f);
                hand += new Vector3(0f, 0f, t);
            }

            Place(+1f, hand, _rig.rightUpperArm, _rig.rightForearm, _rig.rightGlove, holdsPaddle: true);
            Place(-1f, RestFreeHand, _rig.leftUpperArm, _rig.leftForearm, _rig.leftGlove, holdsPaddle: false);
        }

        private void Place(float side, Vector3 glovePosition, Transform upper, Transform fore, Transform glove, bool holdsPaddle)
        {
            glove.localPosition = glovePosition;
            var shoulder = _rig.ShoulderPosition(side, Quaternion.identity);
            var pole = shoulder + new Vector3(side * 0.25f, -0.3f, -0.1f);
            var elbow = TwoBoneIK.Solve(shoulder, glovePosition, _rig.upperArmLength, _rig.forearmLength, pole, out var reached);
            _rig.PlaceLimb(upper, shoulder, elbow);
            _rig.PlaceLimb(fore, elbow, reached);

            // The paddle hangs off the glove, so that glove stays square to the body (the prefab saves gloves
            // turned along the forearm). The free glove points along the forearm so its cuff lines up with the arm.
            var forearmDirection = reached - elbow;
            if (holdsPaddle) glove.localRotation = Quaternion.identity;
            else if (forearmDirection.sqrMagnitude > 1e-6f) glove.localRotation = Quaternion.LookRotation(forearmDirection.normalized, Vector3.up);
        }
    }
}

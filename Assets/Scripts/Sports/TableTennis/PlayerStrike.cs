using System;
using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// Reads the player's movements for table tennis: the toss with the free hand, and swings of the paddle.
    ///
    /// Returns are assisted. A swing counts as a hit when, as the ball comes level with the paddle, the paddle was swung
    /// fast enough and passed near the ball (within <see cref="reach"/>, measured across and up/down only, because depth from
    /// one camera is unreliable). The swing's direction, speed and tilt then decide the aim, power and spin.
    /// </summary>
    [DefaultExecutionOrder(100)] // after the character has been moved this frame
    public sealed class PlayerStrike : MonoBehaviour
    {
        public struct Strike
        {
            /// <summary>Where the ball is when it is hit.</summary>
            public Vector3 position;
            /// <summary>0..1: how well the paddle met the ball (nearness, swing speed, timing).</summary>
            public float quality;
            /// <summary>-1 (to the player's left) .. +1 (right), from the swing direction.</summary>
            public float aimX;
            /// <summary>0..1, from the swing speed.</summary>
            public float power;
            /// <summary>-1 (backspin, swing downwards) .. +1 (topspin, swing upwards).</summary>
            public float spin;
            public float swingSpeed;
        }

        [SerializeField] private PlayerPaddle paddle;

        [Header("Swing")]
        [Tooltip("Meters (across and up/down). How near the paddle must pass to the ball. Generous, since depth is unreliable.")]
        [SerializeField] private float reach = 0.5f;
        [Tooltip("Meters. For serves: how far in front of or behind the paddle the ball may be.")]
        [SerializeField] private float depthTolerance = 0.6f;
        [Tooltip("m/s. Slower paddle movements are not a swing.")]
        [SerializeField] private float minSwingSpeed = 1.5f;
        [Tooltip("m/s. A swing this fast is a good, controlled shot.")]
        [SerializeField] private float goodSwingSpeed = 3.5f;
        [Tooltip("m/s. Swing speed that gives full power.")]
        [SerializeField] private float powerSwingSpeed = 5f;
        [Tooltip("m/s. Swings faster than this get wild and less accurate.")]
        [SerializeField] private float wildSwingSpeed = 7f;
        [Tooltip("Seconds. A swing that peaked this recently still counts (the ball arrives slightly after the swing).")]
        [SerializeField] private float swingWindow = 0.25f;
        [Tooltip("m/s of sideways swing that aims the ball all the way to the edge of the table.")]
        [SerializeField] private float aimSwingSpeed = 2f;
        [Tooltip("m/s of upward or downward swing that gives full topspin or backspin.")]
        [SerializeField] private float spinSwingSpeed = 2f;
        [Tooltip("Seconds before the next hit can happen.")]
        [SerializeField] private float cooldown = 0.4f;

        [Header("Where the ball can be hit (relative to the player)")]
        [Tooltip("Meters in front of the player where the hitting zone starts.")]
        [SerializeField] private float zoneFront = 0.95f;
        [Tooltip("Meters (negative = behind the player) where the zone ends.")]
        [SerializeField] private float zoneBack = -0.15f;
        [Tooltip("World height range (meters) of balls that can be hit.")]
        [SerializeField] private Vector2 heightRange = new Vector2(0.7f, 1.9f);

        [Header("Toss (free hand)")]
        [Tooltip("m/s. The free hand counts as holding still below this.")]
        [SerializeField] private float readyStillSpeed = 0.5f;
        [Tooltip("Seconds the free hand must hold still before a toss can start.")]
        [SerializeField] private float readySeconds = 0.4f;
        [Tooltip("m/s. Upward hand speed that starts a toss.")]
        [SerializeField] private float tossStartSpeed = 1f;
        [Tooltip("Seconds. The ball is let go at the latest this long after the toss started.")]
        [SerializeField] private float tossMaxRiseTime = 0.35f;
        [Tooltip("m/s. Upward speed the tossed ball gets (the hand's speed, kept within this range).")]
        [SerializeField] private Vector2 tossSpeedRange = new Vector2(2f, 3.4f);

        private enum TossPhase { Off, Waiting, Rising }

        private readonly MotionHistory _paddleHistory = new MotionHistory();
        private readonly MotionHistory _freeHistory = new MotionHistory();
        private TossPhase _toss;
        private float _stillTime;
        private bool _armed;
        private float _riseStart, _peakRise;
        private float _lastStrike = float.NegativeInfinity;

        /// <summary>True once the free hand has held still long enough that a toss can start.</summary>
        public bool TossArmed => _armed;
        public Vector3 PaddlePosition => _paddleHistory.Latest;
        public float PaddleSpeed { get { _paddleHistory.PeakSpeed(0.1f, out var v); return v.magnitude; } }

        private void LateUpdate()
        {
            if (paddle == null || !paddle.IsReady) return;
            var now = Time.unscaledTime;
            _paddleHistory.Add(now, paddle.BladePosition);
            _freeHistory.Add(now, paddle.FreeGlove.position);
        }

        // ---------- Toss ----------

        /// <summary>Starts watching the free hand for a toss.</summary>
        public void BeginToss()
        {
            _toss = TossPhase.Waiting;
            _stillTime = 0f;
            _armed = false;
        }

        public void EndToss() => _toss = TossPhase.Off;

        /// <summary>
        /// Call every frame while the ball is held. When the player holds the free hand still and then lifts it quickly,
        /// returns true once at the moment the ball should be let go, with the velocity it gets.
        /// </summary>
        public bool UpdateToss(out Vector3 releaseVelocity)
        {
            releaseVelocity = Vector3.zero;
            if (_toss == TossPhase.Off || !_freeHistory.HasData) return false;

            var velocity = _freeHistory.Velocity(0.1f);
            var now = Time.unscaledTime;

            if (_toss == TossPhase.Waiting)
            {
                // First the hand has to be held still for a moment (ready), so lifting it into place doesn't count.
                if (!_armed)
                {
                    _stillTime = velocity.magnitude < readyStillSpeed ? _stillTime + Time.unscaledDeltaTime : 0f;
                    if (_stillTime >= readySeconds) _armed = true;
                }
                else if (velocity.y >= tossStartSpeed)
                {
                    _toss = TossPhase.Rising;
                    _riseStart = now;
                    _peakRise = velocity.y;
                }
                return false;
            }

            // Rising: let go when the hand starts to slow down (the ball keeps going up), or after a short time.
            _peakRise = Mathf.Max(_peakRise, velocity.y);
            if (velocity.y < _peakRise * 0.6f || now - _riseStart > tossMaxRiseTime)
            {
                releaseVelocity = new Vector3(
                    Mathf.Clamp(velocity.x * 0.3f, -0.6f, 0.6f),
                    Mathf.Clamp(_peakRise * 0.9f, tossSpeedRange.x, tossSpeedRange.y),
                    Mathf.Clamp(velocity.z * 0.3f, -0.6f, 0.6f));
                _toss = TossPhase.Off;
                return true;
            }
            return false;
        }

        // ---------- Swing ----------

        /// <summary>
        /// Checks whether the player's swing hits the ball right now. <paramref name="serve"/>: the ball was tossed and may be
        /// hit anywhere near the paddle; otherwise it has to be inside the zone in front of the player and level with the paddle.
        /// </summary>
        public bool TryStrike(PingPongBall ball, bool serve, out Strike strike)
        {
            strike = default;
            if (paddle == null || !paddle.IsReady || !_paddleHistory.HasData) return false;

            var now = Time.unscaledTime;
            if (now - _lastStrike < cooldown) return false;

            var b = ball.Position;
            var paddlePosition = _paddleHistory.Latest;
            if (b.y < heightRange.x || b.y > heightRange.y) return false;

            float timing;
            if (serve)
            {
                if (ball.Velocity.y > 1f) return false; // let it come back down first
                if (Mathf.Abs(b.z - paddlePosition.z) > depthTolerance) return false;
                timing = 1f;
            }
            else
            {
                var relative = b.z - paddle.Player.transform.position.z;
                if (relative > zoneFront || relative < zoneBack) return false;

                // Wait until the ball has come level with the paddle (or is about to get past the player).
                var level = b.z <= paddlePosition.z + 0.1f || relative <= zoneBack + 0.2f;
                if (!level) return false;

                var middle = (zoneFront + zoneBack) * 0.5f;
                timing = Mathf.Clamp01(1f - Mathf.Abs(relative - middle) / (0.5f * (zoneFront - zoneBack)));
            }

            var peak = _paddleHistory.PeakSpeed(swingWindow, out var swing);
            if (peak < minSwingSpeed) return false;

            var distance = _paddleHistory.MinDistanceXY(b, 0.12f);
            if (distance > reach) return false;

            var proximity = 1f - distance / reach;
            float speedScore;
            if (peak <= goodSwingSpeed) speedScore = Mathf.Lerp(0.3f, 1f, Mathf.InverseLerp(minSwingSpeed, goodSwingSpeed, peak));
            else if (peak <= wildSwingSpeed) speedScore = 1f;
            else speedScore = Mathf.Lerp(1f, 0.5f, Mathf.Clamp01((peak - wildSwingSpeed) / wildSwingSpeed));

            strike = new Strike
            {
                position = b,
                quality = Mathf.Clamp01(0.45f * proximity + 0.35f * speedScore + 0.2f * timing),
                aimX = Mathf.Clamp(swing.x / aimSwingSpeed, -1f, 1f),
                power = Mathf.Clamp01((peak - minSwingSpeed) / (powerSwingSpeed - minSwingSpeed)),
                spin = Mathf.Clamp(swing.y / spinSwingSpeed, -1f, 1f),
                swingSpeed = peak,
            };
            _lastStrike = now;
            return true;
        }
    }
}

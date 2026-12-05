using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Gestures
{
    /// <summary>
    /// Tells whether each hand is "winding" for a punch: pulling back, or speeding up, before and during the swing.
    /// Used by the boxing rules: an opponent hit that lands while a hand is winding stuns the player.
    ///
    /// A hand starts winding when, relative to its shoulder, it
    /// - moves back toward the shoulder (or backward) faster than <see cref="pullBackSpeed"/>, or
    /// - speeds up faster than <see cref="minAcceleration"/> while already moving at <see cref="minSpeed"/>.
    /// It keeps winding while it extends fast (the swing itself) and for <see cref="holdTime"/> after the last sign,
    /// at most <see cref="maxDuration"/> in total. A hand that counts as guarding never winds (raising the guard looks like a pull-back).
    /// </summary>
    public sealed class WindupDetector : MonoBehaviour
    {
        [SerializeField] private PoseTracker tracker;
        [SerializeField] private DefenseDetector defense;

        [Header("Wind-up signs (hand relative to its shoulder)")]
        [Tooltip("m/s. Moving back toward the shoulder faster than this counts as pulling back.")]
        [SerializeField] private float pullBackSpeed = 0.6f;
        [Tooltip("m/s^2. Speeding up faster than this counts as winding.")]
        [SerializeField] private float minAcceleration = 8f;
        [Tooltip("m/s. The hand must be at least this fast for the acceleration sign.")]
        [SerializeField] private float minSpeed = 0.5f;
        [Tooltip("m/s. While extending faster than this, the swing is still in progress.")]
        [SerializeField] private float swingSpeed = 0.7f;
        [Tooltip("Seconds a hand keeps winding after the last sign.")]
        [SerializeField] private float holdTime = 0.2f;
        [Tooltip("Seconds. A wind-up never lasts longer than this.")]
        [SerializeField] private float maxDuration = 0.9f;
        [Tooltip("Seconds a hand missing from the picture keeps its state.")]
        [SerializeField] private float lostTrackGrace = 0.15f;
        [SerializeField] private bool logChanges;

        private readonly HandState _left = new HandState(PoseJoint.LeftShoulder, PoseJoint.LeftWrist);
        private readonly HandState _right = new HandState(PoseJoint.RightShoulder, PoseJoint.RightWrist);

        private sealed class HandState
        {
            public readonly PoseJoint shoulder, wrist;
            public bool hasPrevious;
            public double previousTime;
            public Vector3 previous;
            public float previousSpeed;
            public bool winding;
            public float windingSince;
            public float lastSign = float.NegativeInfinity;
            public float lastWindingTime = float.NegativeInfinity;
            public float lastSeen = float.NegativeInfinity;

            public HandState(PoseJoint shoulder, PoseJoint wrist)
            {
                this.shoulder = shoulder;
                this.wrist = wrist;
            }
        }

        public bool IsWinding(Hand hand) => (hand == Hand.Left ? _left : _right).winding;

        /// <summary>True if this hand was winding at any moment in the last <paramref name="seconds"/> (tracking lags a little).</summary>
        public bool WindingWithin(Hand hand, float seconds)
        {
            var state = hand == Hand.Left ? _left : _right;
            return state.winding || Time.unscaledTime - state.lastWindingTime <= seconds;
        }

        public bool AnyWindingWithin(float seconds) => WindingWithin(Hand.Left, seconds) || WindingWithin(Hand.Right, seconds);

        private void OnEnable()
        {
            if (tracker != null) tracker.PoseUpdated += HandlePose;
        }

        private void OnDisable()
        {
            if (tracker != null) tracker.PoseUpdated -= HandlePose;
        }

        private void HandlePose(PoseFrame pose)
        {
            Process(pose, _left, defense != null && (defense.LeftGuard || defense.LeftLowGuard), Hand.Left);
            Process(pose, _right, defense != null && (defense.RightGuard || defense.RightLowGuard), Hand.Right);
        }

        private void Process(PoseFrame pose, HandState state, bool guarding, Hand hand)
        {
            var now = Time.unscaledTime;

            if (!pose.IsVisible(state.wrist, 0.3f) || !pose.IsVisible(state.shoulder, 0.3f))
            {
                state.hasPrevious = false;
                if (state.winding && now - state.lastSeen > lostTrackGrace) SetWinding(state, hand, false, now);
                return;
            }
            state.lastSeen = now;

            var position = pose[state.wrist] - pose[state.shoulder];
            if (!state.hasPrevious || pose.time - state.previousTime <= 0.0 || pose.time - state.previousTime > 0.2)
            {
                state.hasPrevious = true;
                state.previousTime = pose.time;
                state.previous = position;
                state.previousSpeed = 0f;
                return;
            }

            var dt = (float)(pose.time - state.previousTime);
            var speed = (position - state.previous).magnitude / dt;
            var towardShoulder = (state.previous.magnitude - position.magnitude) / dt;
            var backward = (state.previous.z - position.z) / dt; // +z is forward from the player
            var acceleration = (speed - state.previousSpeed) / dt;
            var extending = position.magnitude > state.previous.magnitude || position.z > state.previous.z;

            var pullingBack = Mathf.Max(towardShoulder, backward) >= pullBackSpeed;
            var speedingUp = speed >= minSpeed && acceleration >= minAcceleration;
            var swinging = state.winding && extending && speed >= swingSpeed;

            if (guarding)
            {
                SetWinding(state, hand, false, now);
            }
            else
            {
                if (pullingBack || speedingUp || swinging) state.lastSign = now;

                if (!state.winding)
                {
                    if (pullingBack || speedingUp) SetWinding(state, hand, true, now);
                }
                else if (now - state.lastSign > holdTime || now - state.windingSince > maxDuration)
                {
                    SetWinding(state, hand, false, now);
                }
            }

            if (state.winding) state.lastWindingTime = now;
            state.previousTime = pose.time;
            state.previous = position;
            state.previousSpeed = speed;
        }

        private void SetWinding(HandState state, Hand hand, bool value, float now)
        {
            if (state.winding == value) return;
            state.winding = value;
            if (value) state.windingSince = now;
            if (logChanges) Debug.Log($"[Windup] {hand} hand {(value ? "winding" : "done")}");
        }
    }
}

using System;
using SportsMayhem.Calibration;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Gestures
{
    public enum Hand { Left, Right }

    public enum PunchType { Straight, Hook, Uppercut }

    public enum PunchTarget { Head, Body }

    public readonly struct Punch
    {
        public readonly Hand hand;
        public readonly PunchType type;
        public readonly PunchTarget target;
        /// <summary>0..1 strength from the force, with diminishing returns (see PunchDetector.Settings.forceScale).</summary>
        public readonly float power;
        /// <summary>Newtons: F = m * a (arm + glove mass times the punch's average acceleration).</summary>
        public readonly float force;
        /// <summary>m/s^2: average acceleration from the start of the punch to its top speed.</summary>
        public readonly float acceleration;
        public readonly float peakSpeed;

        public Punch(Hand hand, PunchType type, PunchTarget target, float power, float force, float acceleration, float peakSpeed)
        {
            this.hand = hand;
            this.type = type;
            this.target = target;
            this.power = power;
            this.force = force;
            this.acceleration = acceleration;
            this.peakSpeed = peakSpeed;
        }

        /// <summary>Boxing name, assuming an orthodox stance (left hand leads).</summary>
        public string Name
        {
            get
            {
                switch (type)
                {
                    case PunchType.Straight: return hand == Hand.Left ? "Jab" : "Cross";
                    case PunchType.Hook: return $"{hand} Hook";
                    default: return $"{hand} Uppercut";
                }
            }
        }
    }

    /// <summary>
    /// Detects punches from hand speed and direction, and measures their force with Newton's second law.
    ///
    /// Velocity is the rate of change of the hand's position relative to its shoulder (so swaying the
    /// body doesn't count). Acceleration is the average over the punch: (top speed - speed at the start)
    /// divided by the time it took. Force = arm mass * acceleration. Damage grows with force, with
    /// diminishing returns.
    ///
    /// Depth from a single camera is unreliable, so speed is measured both in 3D and from on-screen
    /// movement (converted to meters), and the larger is used. The punch type comes mostly from the
    /// on-screen path: sideways towards the body center = hook, upwards = uppercut, otherwise straight.
    /// </summary>
    public sealed class PunchDetector : MonoBehaviour
    {
        [Serializable]
        public class Settings
        {
            [Tooltip("m/s. A punch starts when the hand moves faster than this.")]
            public float startSpeed = 1.4f;
            [Tooltip("m/s. A punch ends when the hand slows below this.")]
            public float endSpeed = 0.7f;
            [Tooltip("m/s. Punches whose top speed stays below this are ignored (just moving hands around).")]
            public float minPeakSpeed = 2.0f;
            [Header("Force (F = m * a)")]
            [Tooltip("kg. Effective mass of the arm plus glove (about 5% of body weight plus the glove).")]
            public float armMass = 3.0f;
            [Tooltip("m/s^2. Accelerations above this are treated as tracking glitches and capped.")]
            public float maxAcceleration = 200f;
            [Tooltip("Newtons. Diminishing returns: power = 1 - e^(-force / forceScale). At this force a punch has 63% power; " +
                     "at twice it, 86%; at three times, 95%.")]
            public float forceScale = 120f;
            [Tooltip("Meters the hand must travel during the punch.")]
            public float minTravel = 0.12f;
            [Tooltip("Seconds. A punch longer than this is cut off and evaluated.")]
            public float maxDuration = 0.4f;
            [Tooltip("Seconds before the same hand can punch again.")]
            public float cooldown = 0.2f;
        }

        [SerializeField] private PoseTracker tracker;
        [SerializeField] private Settings settings = new Settings();
        [SerializeField] private bool logPunches = true;

        public event Action<Punch> PunchThrown;

        private readonly HandState _left = new HandState(Hand.Left);
        private readonly HandState _right = new HandState(Hand.Right);

        private sealed class HandState
        {
            public readonly Hand hand;
            public readonly float side; // -1 left, +1 right (player space x)
            public bool hasPrevious;
            public double previousTime;
            public Vector3 previous3D;     // wrist relative to its shoulder
            public Vector2 previousScreen; // wrist on screen, in meters (see ScreenMeters)
            public bool punching;
            public double startTime;
            public Vector3 start3D;
            public Vector2 startScreen;
            public float peakSpeed;
            public double peakTime;
            public float startSpeed;
            public float previousSpeed;
            public double cooldownUntil;

            public HandState(Hand hand)
            {
                this.hand = hand;
                side = hand == Hand.Left ? -1f : 1f;
            }
        }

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
            Process(pose, _left, PoseJoint.LeftShoulder, PoseJoint.LeftWrist);
            Process(pose, _right, PoseJoint.RightShoulder, PoseJoint.RightWrist);
        }

        private void Process(PoseFrame pose, HandState state, PoseJoint shoulderJoint, PoseJoint wristJoint)
        {
            if (!pose.IsVisible(wristJoint, 0.3f) || !pose.IsVisible(shoulderJoint, 0.3f))
            {
                // Fast hands blur and drop out: judge the punch on what we saw so far.
                if (state.punching) Finish(pose, state, state.previous3D, state.previousScreen);
                state.hasPrevious = false;
                return;
            }

            var now = pose.time;
            var position = pose[wristJoint] - pose[shoulderJoint];
            var screen = ScreenMeters(pose, pose.ScreenPoint(wristJoint)) - ScreenMeters(pose, pose.ScreenPoint(shoulderJoint));

            if (!state.hasPrevious || now - state.previousTime <= 0 || now - state.previousTime > 0.2)
            {
                state.hasPrevious = true;
                state.punching = false;
                state.previousTime = now;
                state.previous3D = position;
                state.previousScreen = screen;
                state.previousSpeed = 0f;
                return;
            }

            var dt = (float)(now - state.previousTime);
            var speed3D = (position - state.previous3D).magnitude / dt;
            var speedScreen = (screen - state.previousScreen).magnitude / dt;
            var speed = Mathf.Max(speed3D, speedScreen);

            if (!state.punching)
            {
                // Must be moving away from the shoulder (extending), not pulling back.
                var extending = position.magnitude > state.previous3D.magnitude || position.z > state.previous3D.z;
                if (now >= state.cooldownUntil && speed > settings.startSpeed && extending)
                {
                    state.punching = true;
                    state.startTime = state.previousTime;
                    state.start3D = state.previous3D;
                    state.startScreen = state.previousScreen;
                    state.startSpeed = state.previousSpeed; // speed just before the punch took off
                    state.peakSpeed = speed;
                    state.peakTime = now;
                }
            }
            else
            {
                if (speed > state.peakSpeed)
                {
                    state.peakSpeed = speed;
                    state.peakTime = now;
                }
                if (speed < settings.endSpeed || now - state.startTime > settings.maxDuration)
                {
                    Finish(pose, state, position, screen);
                }
            }

            state.previousTime = now;
            state.previous3D = position;
            state.previousScreen = screen;
            state.previousSpeed = speed;
        }

        private void Finish(PoseFrame pose, HandState state, Vector3 end3D, Vector2 endScreen)
        {
            state.punching = false;
            state.cooldownUntil = pose.time + settings.cooldown;

            var travel3D = end3D - state.start3D;
            var travelScreen = endScreen - state.startScreen;
            if (state.peakSpeed < settings.minPeakSpeed) return;
            if (Mathf.Max(travel3D.magnitude, travelScreen.magnitude) < settings.minTravel) return;

            var inward = -state.side * travelScreen.x; // towards the body center
            var up = travelScreen.y;

            PunchType type;
            if (up > 0.12f && up > Mathf.Abs(travelScreen.x) * 1.3f && state.start3D.y < 0f) type = PunchType.Uppercut;
            else if (inward > 0.15f && inward > Mathf.Abs(up) * 1.2f) type = PunchType.Hook;
            else type = PunchType.Straight;

            // Hand ending above shoulder level = head shot (position is relative to the shoulder).
            var target = end3D.y > -0.05f ? PunchTarget.Head : PunchTarget.Body;
            // Newton's second law with the average acceleration up to top speed (at least one frame's time).
            var accelerationTime = Mathf.Max((float)(state.peakTime - state.startTime), 1f / 60f);
            var acceleration = Mathf.Min((state.peakSpeed - state.startSpeed) / accelerationTime, settings.maxAcceleration);
            var force = settings.armMass * Mathf.Max(acceleration, 0f);
            var power = 1f - Mathf.Exp(-force / Mathf.Max(settings.forceScale, 1f));

            var punch = new Punch(state.hand, type, target, power, force, acceleration, state.peakSpeed);
            if (logPunches)
            {
                Debug.Log($"[Punch] {punch.Name} to the {target}: {force:F0} N = {settings.armMass:F1} kg x {acceleration:F0} m/s² " +
                          $"(peak {state.peakSpeed:F1} m/s in {accelerationTime * 1000f:F0} ms), power {power:F2}");
            }
            PunchThrown?.Invoke(punch);
        }

        /// <summary>Screen position converted to meters using the player's shoulder width as the ruler.</summary>
        private Vector2 ScreenMeters(PoseFrame pose, Vector2 screenPoint)
        {
            var screenShoulder = Mathf.Max(BodyChecks.ScreenShoulderWidth(pose), 0.02f);
            var metersPerUnit = Mathf.Max(pose.shoulderWidth, 0.2f) / screenShoulder;
            var aspect = tracker != null ? tracker.ImageAspect : 4f / 3f;
            return new Vector2(screenPoint.x * metersPerUnit, screenPoint.y / aspect * metersPerUnit);
        }
    }
}

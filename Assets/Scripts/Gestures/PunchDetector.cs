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
        /// <summary>0..1, from how fast the punch was.</summary>
        public readonly float power;
        public readonly float peakSpeed;
        /// <summary>0..1, how far the arm reached towards the camera at its furthest (1 = fully extended).</summary>
        public readonly float reach;

        public Punch(Hand hand, PunchType type, PunchTarget target, float power, float peakSpeed, float reach = 1f)
        {
            this.hand = hand;
            this.type = type;
            this.target = target;
            this.power = power;
            this.peakSpeed = peakSpeed;
            this.reach = reach;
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
    /// Detects punches from hand speed and direction.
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
            [Tooltip("m/s. Top speed that counts as full power.")]
            public float fullPowerSpeed = 5.0f;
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
            public float peakReach;
            public float previousReach;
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
            var screen = ScreenMeters(pose, pose.ScreenPoint(wristJoint));
            var reach = state.hand == Hand.Left ? pose.leftReach : pose.rightReach;

            if (!state.hasPrevious || now - state.previousTime <= 0 || now - state.previousTime > 0.2)
            {
                state.hasPrevious = true;
                state.punching = false;
                state.previousTime = now;
                state.previous3D = position;
                state.previousScreen = screen;
                state.previousReach = reach;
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
                    state.peakSpeed = speed;
                    state.peakReach = Mathf.Max(state.previousReach, reach);
                }
            }
            else
            {
                state.peakSpeed = Mathf.Max(state.peakSpeed, speed);
                state.peakReach = Mathf.Max(state.peakReach, reach);
                if (speed < settings.endSpeed || now - state.startTime > settings.maxDuration)
                {
                    Finish(pose, state, position, screen);
                }
            }

            state.previousTime = now;
            state.previous3D = position;
            state.previousScreen = screen;
            state.previousReach = reach;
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
            var power = Mathf.Lerp(0.3f, 1f, Mathf.InverseLerp(settings.minPeakSpeed, settings.fullPowerSpeed, state.peakSpeed));

            var punch = new Punch(state.hand, type, target, power, state.peakSpeed, state.peakReach);
            if (logPunches) Debug.Log($"[Punch] {punch.Name} to the {target}, power {power:F2} (peak {state.peakSpeed:F1} m/s, reach {state.peakReach:F2})");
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

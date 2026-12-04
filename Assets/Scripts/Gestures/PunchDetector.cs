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
        /// <summary>Seconds from the start of the punch until it was recognized.</summary>
        public readonly float duration;
        /// <summary>0..1, how far the arm reached towards the camera at its furthest (1 = fully extended). See ArmReach.</summary>
        public readonly float reach;
        /// <summary>0..1, how much the movement looked like a real punch (arm extends, hand travels in a straight line). Swipes score low; damage scales with it.</summary>
        public readonly float quality;

        public Punch(Hand hand, PunchType type, PunchTarget target, float power, float force, float acceleration, float peakSpeed, float duration, float reach = 1f, float quality = 1f)
        {
            this.hand = hand;
            this.type = type;
            this.target = target;
            this.power = power;
            this.force = force;
            this.acceleration = acceleration;
            this.peakSpeed = peakSpeed;
            this.duration = duration;
            this.reach = reach;
            this.quality = quality;
        }

        /// <summary>The same punch aimed at a different target (e.g. decided by which hitbox the glove reached).</summary>
        public Punch WithTarget(PunchTarget newTarget) =>
            new Punch(hand, type, newTarget, power, force, acceleration, peakSpeed, duration, reach, quality);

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
    /// Detects punches and measures their force with Newton's second law.
    ///
    /// A fast hand movement only counts if the arm moves like a punch:
    /// - Straight: the arm extends (elbow opens, or the hand moves clearly away from the shoulder),
    ///   without sweeping outward or chopping down.
    /// - Hook: the elbow stays bent while the hand swings in towards the body's center.
    /// - Uppercut: the elbow stays bent while the hand rises from below the shoulder.
    /// Anything else (straight-arm swipes, outward sweeps, downward chops) is ignored.
    ///
    /// Velocity is the rate of change of the hand's position relative to its shoulder (3D and on screen,
    /// the larger is used, because depth from one camera is unreliable). Acceleration is the average over
    /// the punch: (top speed - speed at the start) / time taken. Force = arm mass x acceleration; damage
    /// grows with force with diminishing returns.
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
            [Tooltip("Meters the hand must travel during the punch.")]
            public float minTravel = 0.12f;
            [Tooltip("Seconds. A punch longer than this is cut off and evaluated.")]
            public float maxDuration = 0.4f;
            [Tooltip("Seconds before the same hand can punch again.")]
            public float cooldown = 0.2f;

            [Header("Arm shape")]
            [Tooltip("Degrees the elbow must open for a straight punch (or see Min Extension Gain).")]
            public float straightElbowOpening = 20f;
            [Tooltip("Fraction of arm length the hand must move away from the shoulder for a straight punch (alternative to the elbow opening).")]
            public float minExtensionGain = 0.2f;
            [Tooltip("Degrees. For hooks and uppercuts the elbow must stay between these.")]
            public Vector2 bentElbowRange = new Vector2(55f, 130f);
            [Tooltip("Meters the hand may move outward (away from the body center) before it counts as a swipe.")]
            public float maxOutward = 0.12f;
            [Tooltip("Meters the hand may move downward before it counts as a chop (unless the arm also reaches forward: a body shot).")]
            public float maxDownward = 0.15f;
            [Tooltip("0..1 (see ArmReach). An arm reaching at least this far towards the camera counts as extended, even if the screen shows little movement.")]
            public float minReachForStraight = 0.3f;

            [Header("Punch quality (swipes hit weakly)")]
            [Tooltip("Damage multiplier of the sloppiest accepted movement (a swipe that just passes the shape rules).")]
            [Range(0f, 1f)] public float minQuality = 0.25f;
            [Tooltip("Straightness (net travel / distance moved) at or below which the movement counts as a wave: quality 0 on that part.")]
            [Range(0f, 1f)] public float wavyDirectness = 0.4f;
            [Tooltip("Straightness at or above which the path counts as a clean punch.")]
            [Range(0f, 1f)] public float straightDirectness = 0.8f;

            [Header("Force (F = m * a)")]
            [Tooltip("kg. Effective mass of the arm plus glove (about 5% of body weight plus the glove).")]
            public float armMass = 3.0f;
            [Tooltip("m/s^2. Accelerations above this are treated as tracking glitches and capped.")]
            public float maxAcceleration = 200f;
            [Tooltip("Newtons. Diminishing returns: power = 1 - e^(-force / forceScale). At this force a punch has 63% power; " +
                     "at twice it, 86%; at three times, 95%.")]
            public float forceScale = 120f;
        }

        [SerializeField] private PoseTracker tracker;
        [SerializeField] private Settings settings = new Settings();
        [SerializeField] private bool logPunches = true;
        [Tooltip("Also log fast movements that were rejected and why (for tuning).")]
        [SerializeField] private bool logRejected = true;

        public event Action<Punch> PunchThrown;

        private readonly HandState _left = new HandState(Hand.Left, PoseJoint.LeftShoulder, PoseJoint.LeftElbow, PoseJoint.LeftWrist);
        private readonly HandState _right = new HandState(Hand.Right, PoseJoint.RightShoulder, PoseJoint.RightElbow, PoseJoint.RightWrist);

        private sealed class HandState
        {
            public readonly Hand hand;
            public readonly float side; // -1 left, +1 right (player space x)
            public readonly PoseJoint shoulder, elbow, wrist;
            public bool hasPrevious;
            public double previousTime;
            public Vector3 previous3D;     // wrist relative to its shoulder
            public Vector2 previousScreen; // wrist relative to its shoulder on screen, in meters
            public float previousElbow;    // elbow angle in degrees, NaN when not visible
            public float previousSpeed;
            public bool punching;
            public double startTime;
            public Vector3 start3D;
            public Vector2 startScreen;
            public float startElbow;
            public float maxElbow, minElbow;
            public float startSpeed;
            public float peakSpeed;
            public double peakTime;
            public float peakReach;
            public float previousReach;
            public float path3D, pathScreen; // distance the hand moved during the punch (for straightness)
            public double cooldownUntil;

            public HandState(Hand hand, PoseJoint shoulder, PoseJoint elbow, PoseJoint wrist)
            {
                this.hand = hand;
                this.shoulder = shoulder;
                this.elbow = elbow;
                this.wrist = wrist;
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
            Process(pose, _left);
            Process(pose, _right);
        }

        private void Process(PoseFrame pose, HandState state)
        {
            if (!pose.IsVisible(state.wrist, 0.3f) || !pose.IsVisible(state.shoulder, 0.3f))
            {
                // Fast hands blur and drop out: judge the punch on what we saw so far.
                if (state.punching) Finish(pose, state, state.previous3D, state.previousScreen, state.previousElbow);
                state.hasPrevious = false;
                return;
            }

            var now = pose.time;
            var position = pose[state.wrist] - pose[state.shoulder];
            var screen = ScreenMeters(pose, pose.ScreenPoint(state.wrist)) - ScreenMeters(pose, pose.ScreenPoint(state.shoulder));
            var elbowAngle = pose.IsVisible(state.elbow, 0.3f)
                ? Vector3.Angle(pose[state.shoulder] - pose[state.elbow], pose[state.wrist] - pose[state.elbow])
                : float.NaN;
            var reach = state.hand == Hand.Left ? pose.leftReach : pose.rightReach;

            if (!state.hasPrevious || now - state.previousTime <= 0 || now - state.previousTime > 0.2)
            {
                state.hasPrevious = true;
                state.punching = false;
                state.previousTime = now;
                state.previous3D = position;
                state.previousScreen = screen;
                state.previousElbow = elbowAngle;
                state.previousSpeed = 0f;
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
                    state.startElbow = state.previousElbow;
                    state.minElbow = state.maxElbow = state.previousElbow;
                    state.startSpeed = state.previousSpeed; // speed just before the punch took off
                    state.peakSpeed = speed;
                    state.peakTime = now;
                    state.peakReach = Mathf.Max(state.previousReach, reach);
                    state.path3D = state.pathScreen = 0f;
                }
            }
            else
            {
                if (speed > state.peakSpeed)
                {
                    state.peakSpeed = speed;
                    state.peakTime = now;
                }
            }

            if (state.punching)
            {
                state.peakReach = Mathf.Max(state.peakReach, reach);
                state.path3D += (position - state.previous3D).magnitude;
                state.pathScreen += (screen - state.previousScreen).magnitude;
            }

            if (state.punching && !float.IsNaN(elbowAngle))
            {
                state.minElbow = float.IsNaN(state.minElbow) ? elbowAngle : Mathf.Min(state.minElbow, elbowAngle);
                state.maxElbow = float.IsNaN(state.maxElbow) ? elbowAngle : Mathf.Max(state.maxElbow, elbowAngle);
            }

            if (state.punching && (speed < settings.endSpeed || now - state.startTime > settings.maxDuration))
            {
                Finish(pose, state, position, screen, elbowAngle);
            }

            state.previousTime = now;
            state.previous3D = position;
            state.previousScreen = screen;
            state.previousElbow = elbowAngle;
            state.previousSpeed = speed;
            state.previousReach = reach;
        }

        private void Finish(PoseFrame pose, HandState state, Vector3 end3D, Vector2 endScreen, float endElbow)
        {
            state.punching = false;
            state.cooldownUntil = pose.time + settings.cooldown;

            var travel3D = end3D - state.start3D;
            var travelScreen = endScreen - state.startScreen;
            if (state.peakSpeed < settings.minPeakSpeed) return;
            if (Mathf.Max(travel3D.magnitude, travelScreen.magnitude) < settings.minTravel) return;

            if (!TryClassify(state, end3D, travel3D, travelScreen, endElbow, out var type, out var reason))
            {
                if (logRejected) Debug.Log($"[Punch] {state.hand} hand: not a punch ({reason}), peak {state.peakSpeed:F1} m/s");
                return;
            }

            // Hand ending above shoulder level = head shot. The match may override this from the hitbox the glove reached.
            var target = end3D.y > -0.05f ? PunchTarget.Head : PunchTarget.Body;

            // Newton's second law with the average acceleration up to top speed (at least one frame's time).
            var accelerationTime = Mathf.Max((float)(state.peakTime - state.startTime), 1f / 60f);
            var acceleration = Mathf.Min((state.peakSpeed - state.startSpeed) / accelerationTime, settings.maxAcceleration);
            var force = settings.armMass * Mathf.Max(acceleration, 0f);
            var power = 1f - Mathf.Exp(-force / Mathf.Max(settings.forceScale, 1f));
            var duration = (float)(pose.time - state.startTime);

            var quality = ComputeQuality(state, type, end3D, travel3D, travelScreen, endElbow);
            var punch = new Punch(state.hand, type, target, power, force, acceleration, state.peakSpeed, duration, state.peakReach, quality);
            if (logPunches)
            {
                Debug.Log($"[Punch] {punch.Name} to the {target}: {force:F0} N = {settings.armMass:F1} kg x {acceleration:F0} m/s² " +
                          $"(peak {state.peakSpeed:F1} m/s in {accelerationTime * 1000f:F0} ms), power {power:F2}, reach {state.peakReach:F2}, quality {quality:F2}");
            }
            PunchThrown?.Invoke(punch);
        }

        /// <summary>Decides the punch type from the arm's shape and direction, or rejects the movement.</summary>
        private bool TryClassify(HandState state, Vector3 end3D, Vector3 travel3D, Vector2 travelScreen, float endElbow,
            out PunchType type, out string reason)
        {
            type = PunchType.Straight;

            var inward = -state.side * travelScreen.x; // towards the body center (+) or outward (-)
            var up = travelScreen.y;
            var forward = travel3D.z;

            // Direction filter: sweeping outward or chopping down is never a punch.
            if (-inward > settings.maxOutward && -inward > Mathf.Abs(up))
            {
                reason = $"moved outward {-inward:F2} m";
                return false;
            }
            // A body shot also moves down, but the arm reaches forward; a chop does not. So only reject downward movement without extension.
            if (-up > settings.maxDownward && -up > Mathf.Abs(inward) && !ArmExtended(state, end3D, endElbow, forward))
            {
                reason = $"moved downward {-up:F2} m";
                return false;
            }

            var elbowKnown = !float.IsNaN(endElbow) && !float.IsNaN(state.startElbow);
            var elbowStaysBent = !float.IsNaN(state.maxElbow) && state.maxElbow <= settings.bentElbowRange.y &&
                                 !float.IsNaN(state.minElbow) && state.minElbow >= settings.bentElbowRange.x;

            // Uppercut: bent elbow, hand rising from below the shoulder.
            if (up > 0.12f && up > Mathf.Abs(travelScreen.x) * 1.3f && state.start3D.y < 0f)
            {
                if (elbowStaysBent || !elbowKnown)
                {
                    type = PunchType.Uppercut;
                    reason = null;
                    return true;
                }
                reason = "rising with a straight arm";
                return false;
            }

            // Hook: bent elbow, hand swinging in towards the center.
            if (inward > 0.15f && inward > Mathf.Abs(up) * 1.2f)
            {
                if (elbowStaysBent || !elbowKnown)
                {
                    type = PunchType.Hook;
                    reason = null;
                    return true;
                }
                // A straight punch thrown across the body also moves inward: accept it as a straight if the arm extended.
                if (!ArmExtended(state, end3D, endElbow, forward))
                {
                    reason = $"sideways swipe (elbow {state.minElbow:F0}-{state.maxElbow:F0}°)";
                    return false;
                }
            }

            // Straight: the arm must extend.
            if (ArmExtended(state, end3D, endElbow, forward))
            {
                type = PunchType.Straight;
                reason = null;
                return true;
            }

            reason = "arm did not extend";
            return false;
        }

        /// <summary>How far each sign of an extending arm is past its threshold (1 = exactly at the threshold).</summary>
        private void ExtensionRatios(HandState state, Vector3 end3D, float endElbow,
            out float elbowRatio, out float extensionRatio, out float reachRatio)
        {
            var calibration = PlayerCalibration.Current;
            var armLength = calibration.isCalibrated ? calibration.ArmLength : 0.54f;
            var extensionGain = (end3D.magnitude - state.start3D.magnitude) / Mathf.Max(armLength, 0.2f);
            var elbowOpening = !float.IsNaN(endElbow) && !float.IsNaN(state.startElbow) ? endElbow - state.startElbow : 0f;
            elbowRatio = Mathf.Max(0f, elbowOpening) / Mathf.Max(settings.straightElbowOpening, 1f);
            extensionRatio = Mathf.Max(0f, extensionGain) / Mathf.Max(settings.minExtensionGain, 0.01f);
            reachRatio = state.peakReach / Mathf.Max(settings.minReachForStraight, 0.01f);
        }

        /// <summary>
        /// Elbow opened, or the hand moved clearly away from the shoulder or forward. Reaching towards the camera
        /// (ArmReach) only counts together with some elbow opening or extension, so it can't pass a swipe on its own.
        /// </summary>
        private bool ArmExtended(HandState state, Vector3 end3D, float endElbow, float forward)
        {
            ExtensionRatios(state, end3D, endElbow, out var elbowRatio, out var extensionRatio, out var reachRatio);
            var reachCounts = reachRatio >= 1f && (elbowRatio >= 0.5f || extensionRatio >= 0.5f);
            return elbowRatio >= 1f || extensionRatio >= 1f || forward >= settings.minTravel || reachCounts;
        }

        /// <summary>
        /// 0..1 from how punch-like the movement was: the arm extends (straights) or stays bent (hooks, uppercuts),
        /// and the hand travels in a straight line instead of waving back and forth. Swipes end up near
        /// <see cref="Settings.minQuality"/>.
        /// </summary>
        private float ComputeQuality(HandState state, PunchType type, Vector3 end3D, Vector3 travel3D, Vector2 travelScreen, float endElbow)
        {
            float shape;
            if (type == PunchType.Straight)
            {
                ExtensionRatios(state, end3D, endElbow, out var elbowRatio, out var extensionRatio, out var reachRatio);
                var ratio = Mathf.Max(elbowRatio, extensionRatio, reachRatio >= 1f ? 1f : 0f);
                shape = Mathf.Clamp01(0.2f + 0.4f * ratio); // at the threshold 0.6, at twice the threshold 1
            }
            else
            {
                var elbowKnown = !float.IsNaN(state.maxElbow) && !float.IsNaN(state.minElbow);
                shape = elbowKnown ? 1f : 0.7f;
            }

            var directness = 1f;
            var d3 = state.path3D > 0.01f ? travel3D.magnitude / state.path3D : 0f;
            var ds = state.pathScreen > 0.01f ? travelScreen.magnitude / state.pathScreen : 0f;
            if (state.path3D > 0.01f || state.pathScreen > 0.01f) directness = Mathf.Max(d3, ds);
            var straight = Mathf.InverseLerp(settings.wavyDirectness, settings.straightDirectness, directness);

            return Mathf.Lerp(settings.minQuality, 1f, shape * straight);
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

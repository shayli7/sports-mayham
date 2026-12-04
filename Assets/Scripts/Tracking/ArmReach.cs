using System;
using SportsMayhem.Calibration;
using UnityEngine;

namespace SportsMayhem.Tracking
{
    /// <summary>
    /// Fixes arm depth for arms pointing at the camera (e.g. a straight punch).
    ///
    /// A single camera sees an arm pointing at the lens as short: the missing length is depth. Each bone
    /// (upper arm, forearm) is judged on its own, because a bent elbow also shortens the shoulder-to-wrist
    /// distance but never shortens a bone. For each bone:
    ///
    ///   looks = on-screen length / on-screen shoulder distance      (independent of distance to the camera)
    ///   cos   = remap(looks / its side-on value from calibration)   (1 = side-on, 0 = pointing at the lens)
    ///   depth = boneLength * sqrt(1 - cos^2)                        (towards the camera)
    ///
    /// Why this is steadier than a plain sqrt per frame (the earlier ArmDepthCorrector was jittery):
    /// - A dead zone: bones that look nearly full length add no depth, so small noise there does nothing.
    /// - Each bone's depth fraction is smoothed on its own, so the sqrt's noise amplification is not passed on.
    /// - Depth is only ever added towards the camera and never reduces what the pose model already reports.
    ///
    /// It also publishes <see cref="PoseFrame.leftReach"/> / <see cref="PoseFrame.rightReach"/> (0..1).
    /// </summary>
    public sealed class ArmReach
    {
        [Serializable]
        public class Settings
        {
            public bool enabled = true;

            [Tooltip("A bone that looks at least this fraction of its side-on length counts as side-on (no depth added).")]
            [Range(0.6f, 1f)] public float sideOnRatio = 0.9f;

            [Tooltip("Hz. Smoothing of the depth when still. Lower = steadier but laggier.")]
            public float minCutoff = 1.5f;

            [Tooltip("Higher = less lag on fast moves (punches).")]
            public float beta = 8f;

            [Tooltip("Hz. How quickly a move is noticed.")]
            public float derivativeCutoff = 3f;
        }

        private const float MaxGapSeconds = 0.5f;
        private const float MinVisibility = 0.3f;
        public const float DefaultTowardsRatio = 0.2f;

        private readonly OneEuroFilter3 _leftUpper = new OneEuroFilter3();
        private readonly OneEuroFilter3 _leftFore = new OneEuroFilter3();
        private readonly OneEuroFilter3 _rightUpper = new OneEuroFilter3();
        private readonly OneEuroFilter3 _rightFore = new OneEuroFilter3();
        private double _lastTime;
        private bool _hasLast;

        private static readonly PoseJoint[] LeftHand = { PoseJoint.LeftWrist, PoseJoint.LeftPinky, PoseJoint.LeftIndex, PoseJoint.LeftThumb };
        private static readonly PoseJoint[] RightHand = { PoseJoint.RightWrist, PoseJoint.RightPinky, PoseJoint.RightIndex, PoseJoint.RightThumb };

        public void Reset()
        {
            _hasLast = false;
            _leftUpper.Reset();
            _leftFore.Reset();
            _rightUpper.Reset();
            _rightFore.Reset();
        }

        /// <summary>Corrects the arms of <paramref name="pose"/> in place and sets its reach values.</summary>
        /// <param name="imageAspect">Width / height of the tracked image, so on-screen x and y compare fairly.</param>
        public void Apply(PoseFrame pose, float imageAspect, PlayerCalibration calibration, Settings settings)
        {
            pose.leftReach = pose.rightReach = 0f;
            if (!pose.hasPose)
            {
                Reset();
                return;
            }

            var dt = _hasLast ? (float)(pose.time - _lastTime) : 0f;
            if (_hasLast && (dt <= 0f || dt > MaxGapSeconds))
            {
                Reset();
                dt = 0f;
            }
            _lastTime = pose.time;
            _hasLast = true;

            var correct = settings.enabled && Shoulder2D(pose, imageAspect) > 0.02f;
            var upperLength = calibration.upperArmLength;
            var foreLength = calibration.forearmLength;

            if (correct)
            {
                CorrectArm(pose, imageAspect, PoseJoint.LeftShoulder, PoseJoint.LeftElbow, PoseJoint.LeftWrist, LeftHand,
                    upperLength, foreLength, calibration, settings, dt, _leftUpper, _leftFore);
                CorrectArm(pose, imageAspect, PoseJoint.RightShoulder, PoseJoint.RightElbow, PoseJoint.RightWrist, RightHand,
                    upperLength, foreLength, calibration, settings, dt, _rightUpper, _rightFore);
            }

            var armLength = Mathf.Max(upperLength + foreLength, 0.2f);
            pose.leftReach = ReachOf(pose, PoseJoint.LeftShoulder, PoseJoint.LeftWrist, armLength);
            pose.rightReach = ReachOf(pose, PoseJoint.RightShoulder, PoseJoint.RightWrist, armLength);
        }

        private static float ReachOf(PoseFrame pose, PoseJoint shoulder, PoseJoint wrist, float armLength)
        {
            if (!pose.IsVisible(shoulder, MinVisibility) || !pose.IsVisible(wrist, MinVisibility)) return 0f;
            return Mathf.Clamp01((pose[wrist].z - pose[shoulder].z) / armLength);
        }

        private static void CorrectArm(PoseFrame pose, float aspect, PoseJoint shoulder, PoseJoint elbow, PoseJoint wrist,
            PoseJoint[] hand, float upperLength, float foreLength, PlayerCalibration calibration, Settings settings,
            float dt, OneEuroFilter3 upperFilter, OneEuroFilter3 foreFilter)
        {
            if (!pose.IsVisible(shoulder, MinVisibility) || !pose.IsVisible(elbow, MinVisibility) ||
                !pose.IsVisible(wrist, MinVisibility) || upperLength < 0.05f || foreLength < 0.05f)
            {
                upperFilter.Reset();
                foreFilter.Reset();
                return;
            }

            var shoulder2D = Shoulder2D(pose, aspect);
            var upperLooks = Bone2D(pose, shoulder, elbow, aspect) / shoulder2D;
            var foreLooks = Bone2D(pose, elbow, wrist, aspect) / shoulder2D;

            var upperFraction = Smooth(upperFilter, ForwardFraction(upperLooks, calibration.upperArmScreenRatio, calibration.upperArmTowardsRatio, settings), dt, settings);
            var foreFraction = Smooth(foreFilter, ForwardFraction(foreLooks, calibration.forearmScreenRatio, calibration.forearmTowardsRatio, settings), dt, settings);

            // Elbow, then wrist (relative to the corrected elbow). Never pull a joint back, only push it forward, and never
            // add more depth than the bone can have: with x and y already taking up part of its length, only
            // sqrt(length^2 - flat^2) is left. Without this the arm can come out longer than it is, and the avatar's
            // elbow then jumps because the hand is out of reach.
            var elbowRelative = pose[elbow].z - pose[shoulder].z;
            var newElbowRelative = Mathf.Max(elbowRelative,
                Mathf.Min(upperLength * upperFraction, DepthLeft(pose[elbow] - pose[shoulder], upperLength)));
            var elbowShift = newElbowRelative - elbowRelative;

            var foreRelative = pose[wrist].z - pose[elbow].z;
            var newForeRelative = Mathf.Max(foreRelative,
                Mathf.Min(foreLength * foreFraction, DepthLeft(pose[wrist] - pose[elbow], foreLength)));
            var wristShift = elbowShift + (newForeRelative - foreRelative);

            pose.position[(int)elbow].z += elbowShift;
            foreach (var joint in hand) pose.position[(int)joint].z += wristShift;
        }

        /// <summary>The most depth a bone of this length can have, given how much of it its x and y already use.</summary>
        public static float DepthLeft(Vector3 bone, float length) =>
            Mathf.Sqrt(Mathf.Max(0f, length * length - (bone.x * bone.x + bone.y * bone.y)));

        private static float Smooth(OneEuroFilter3 filter, float value, float dt, Settings settings) =>
            Mathf.Clamp01(filter.Filter(new Vector3(value, 0f, 0f), dt, settings.minCutoff, settings.beta, settings.derivativeCutoff).x);

        /// <summary>
        /// 0..1: how much of a bone's length points towards the camera, from how long it looks on screen.
        /// <paramref name="looks"/> is the bone's on-screen length in shoulder distances, <paramref name="sideOnLooks"/>
        /// what it measured side-on when calibrating, <paramref name="towardsRatio"/> how short it looked pointing at the
        /// camera when calibrating (as a fraction of the side-on length).
        /// </summary>
        public static float ForwardFraction(float looks, float sideOnLooks, float towardsRatio, Settings settings)
        {
            if (sideOnLooks < 0.05f) return 0f;
            if (towardsRatio <= 0.01f) towardsRatio = DefaultTowardsRatio; // calibration without the punch step
            towardsRatio = Mathf.Min(towardsRatio, settings.sideOnRatio - 0.1f); // keep the remap range valid
            var ratio = looks / sideOnLooks;
            // cos = 1 when the bone looks side-on (or longer), 0 when it points at the lens.
            var cos = Mathf.InverseLerp(towardsRatio, settings.sideOnRatio, ratio);
            return Mathf.Sqrt(Mathf.Max(0f, 1f - cos * cos));
        }

        /// <summary>
        /// How long each bone of one arm looks right now, as a fraction of its side-on length (1 = side-on,
        /// near 0 = pointing at the camera). Used by the calibration to measure how short a bone looks when
        /// the arm points at the lens. False when the arm or shoulders aren't usable.
        /// </summary>
        public static bool MeasureForeshortening(PoseFrame pose, float aspect, PlayerCalibration calibration, bool left,
            out float upper, out float fore)
        {
            upper = fore = 1f;
            var shoulder = left ? PoseJoint.LeftShoulder : PoseJoint.RightShoulder;
            var elbow = left ? PoseJoint.LeftElbow : PoseJoint.RightElbow;
            var wrist = left ? PoseJoint.LeftWrist : PoseJoint.RightWrist;
            if (!pose.IsVisible(shoulder, MinVisibility) || !pose.IsVisible(elbow, MinVisibility) ||
                !pose.IsVisible(wrist, MinVisibility)) return false;

            var shoulder2D = Shoulder2D(pose, aspect);
            if (shoulder2D < 0.02f || calibration.upperArmScreenRatio < 0.05f || calibration.forearmScreenRatio < 0.05f) return false;

            upper = Bone2D(pose, shoulder, elbow, aspect) / (shoulder2D * calibration.upperArmScreenRatio);
            fore = Bone2D(pose, elbow, wrist, aspect) / (shoulder2D * calibration.forearmScreenRatio);
            return true;
        }

        /// <summary>Distance between two joints on screen, with x and y in the same units (image height).</summary>
        public static float Bone2D(PoseFrame pose, PoseJoint a, PoseJoint b, float aspect)
        {
            var d = pose.ScreenPoint(b) - pose.ScreenPoint(a);
            return new Vector2(d.x * aspect, d.y).magnitude;
        }

        /// <summary>On-screen distance between the shoulders, the ruler for arm bones (image height units).</summary>
        public static float Shoulder2D(PoseFrame pose, float aspect) =>
            Bone2D(pose, PoseJoint.LeftShoulder, PoseJoint.RightShoulder, aspect);
    }
}

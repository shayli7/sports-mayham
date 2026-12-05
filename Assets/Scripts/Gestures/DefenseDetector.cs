using System;
using SportsMayhem.Calibration;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Gestures
{
    public enum Dodge { None, Left, Right, Duck }

    public enum GuardStance { Open, LeftOnly, RightOnly, Full }

    /// <summary>Where a guard protects (and where an attack lands): the head, or the body.</summary>
    public enum GuardHeight { High, Low }

    /// <summary>
    /// Defensive stance and dodges.
    ///
    /// A hand counts as "up" when any of its tracked points (wrist, index, pinky, thumb) is in the guard zone:
    /// in front of the face, from just below the shoulder line to just above the head, measured on screen
    /// in shoulder widths (so distance to the camera doesn't matter), and the hand isn't mid-punch.
    /// Hands often vanish when they cover the face, so a hand's last state is remembered briefly.
    /// A hand must stay up for a moment to count, and stays counted for a short grace window after.
    /// </summary>
    public sealed class DefenseDetector : MonoBehaviour
    {
        [SerializeField] private PoseTracker tracker;

        [Header("Guard zone (in shoulder widths, around the nose)")]
        [Tooltip("How far left/right of the nose a hand may be.")]
        [SerializeField] private float zoneHalfWidth = 0.75f;
        [Tooltip("How far above the nose a hand may be.")]
        [SerializeField] private float zoneAboveNose = 0.6f;
        [Tooltip("How far below the shoulder line a hand may be.")]
        [SerializeField] private float zoneBelowShoulders = 0.25f;

        [Header("Low guard zone (hands in front of the belly, in shoulder widths)")]
        [Tooltip("How far left/right of the shoulder center a hand may be for a low guard.")]
        [SerializeField] private float lowZoneHalfWidth = 0.65f;
        [Tooltip("How far below the shoulder line the low zone reaches (it starts where the high zone ends). " +
                 "Hands hanging at the sides are outside it, so relaxing your arms is not a guard.")]
        [SerializeField] private float lowZoneBelowShoulders = 1.2f;

        [Header("Guard timing")]
        [Tooltip("m/s. A hand moving faster than this is punching, not guarding.")]
        [SerializeField] private float maxGuardHandSpeed = 1.4f;
        [Tooltip("Seconds a hand must stay up before it counts (a hand passing through doesn't).")]
        [SerializeField] private float holdToCount = 0.1f;
        [Tooltip("Seconds a hand's last state is remembered when it vanishes in front of the face.")]
        [SerializeField] private float lostHandMemory = 0.3f;
        [Range(0f, 1f)] [SerializeField] private float minPointVisibility = 0.2f;

        [Header("Dodge (in shoulder widths, measured from where the player is standing)")]
        [Tooltip("How far sideways from the usual stance counts as a dodge.")]
        [SerializeField] private float sideDodge = 0.6f;
        [Tooltip("How far down from the usual stance counts as a duck.")]
        [SerializeField] private float duck = 0.45f;
        [Tooltip("Seconds. The 'usual stance' slowly follows where the player stands, so only a quick move away from it " +
                 "is a dodge, and standing off-center or crouching in a boxing stance never counts as one.")]
        [SerializeField] private float stanceFollowSeconds = 2f;
        [Tooltip("A dodge ends when the player is back within this fraction of the dodge distance.")]
        [Range(0.3f, 1f)] [SerializeField] private float dodgeExit = 0.6f;
        [Tooltip("Seconds a dodge still counts after the player has moved back (tracking and reactions lag slightly).")]
        [SerializeField] private float dodgeGrace = 0.25f;

        public GuardStance Stance { get; private set; }
        public bool LeftGuard => _left.counted;
        public bool RightGuard => _right.counted;
        /// <summary>Hand held low in front of the body (protects the body, not the head).</summary>
        public bool LeftLowGuard => _left.lowCounted;
        public bool RightLowGuard => _right.lowCounted;
        public GuardStance LowStance { get; private set; }
        public Dodge CurrentDodge { get; private set; }

        /// <summary>Movement away from the player's usual stance, in shoulder widths (x = their right, y = up). For debugging.</summary>
        public Vector2 Shift { get; private set; }
        /// <summary>True if the player was dodging at any moment in the last <paramref name="seconds"/>.</summary>
        public bool DodgedWithin(float seconds) => CurrentDodge != Dodge.None || Time.unscaledTime - _lastDodgeTime <= seconds;
        public float DodgeGrace => dodgeGrace;

        /// <summary>Guard zone on the camera image (0..1, y up), for debug drawing.</summary>
        public Rect GuardZone { get; private set; }
        public Rect LowGuardZone { get; private set; }
        /// <summary>Representative hand points on the camera image (0..1, y up), for debug drawing.</summary>
        public Vector2 LeftHandPoint => _left.point;
        public Vector2 RightHandPoint => _right.point;

        public event Action<Dodge> DodgeStarted;

        private Vector2 _stance;
        private bool _hasStance;
        private double _stanceTime;
        private float _lastDodgeTime = float.NegativeInfinity;

        private readonly HandGuard _left = new HandGuard();
        private readonly HandGuard _right = new HandGuard();

        private static readonly PoseJoint[] LeftPoints = { PoseJoint.LeftWrist, PoseJoint.LeftIndex, PoseJoint.LeftPinky, PoseJoint.LeftThumb };
        private static readonly PoseJoint[] RightPoints = { PoseJoint.RightWrist, PoseJoint.RightIndex, PoseJoint.RightPinky, PoseJoint.RightThumb };

        private sealed class HandGuard
        {
            public bool up;            // in the zone right now (or remembered)
            public bool counted;       // up long enough to count
            public float upSince = -1f;
            public float lastCountedTime = float.NegativeInfinity;
            public bool lowUp, lowCounted;
            public float lowUpSince = -1f;
            public float lastLowCountedTime = float.NegativeInfinity;
            public float lastSeenTime = float.NegativeInfinity;
            public Vector2 point;
            public bool hasPrevious;
            public Vector2 previousPoint;
            public double previousTime;
        }

        /// <summary>True if this hand counted as guarding at any moment in the last <paramref name="seconds"/>.</summary>
        public bool GuardedWithin(Hand hand, float seconds)
        {
            var state = hand == Hand.Left ? _left : _right;
            return state.counted || Time.unscaledTime - state.lastCountedTime <= seconds;
        }

        /// <summary>Same as <see cref="GuardedWithin(Hand, float)"/> for a high or a low guard.</summary>
        public bool GuardedWithin(Hand hand, float seconds, GuardHeight height)
        {
            if (height == GuardHeight.High) return GuardedWithin(hand, seconds);
            var state = hand == Hand.Left ? _left : _right;
            return state.lowCounted || Time.unscaledTime - state.lastLowCountedTime <= seconds;
        }

        /// <summary>True right now: this hand guards at that height.</summary>
        public bool IsGuarding(Hand hand, GuardHeight height)
        {
            var state = hand == Hand.Left ? _left : _right;
            return height == GuardHeight.High ? state.counted : state.lowCounted;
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
            var now = Time.unscaledTime;
            var aspect = tracker.ImageAspect;
            var hasZone = TryGetZone(pose, aspect, out var zone, out var unitX, out var unitY);
            // The low zone sits right under the high one, centered on the shoulders.
            var lowZone = default(Rect);
            if (hasZone)
            {
                GuardZone = zone;
                var shoulders = BodyChecks.ShoulderCenter(pose);
                lowZone = Rect.MinMaxRect(shoulders.x - lowZoneHalfWidth * unitX, shoulders.y - lowZoneBelowShoulders * unitY,
                    shoulders.x + lowZoneHalfWidth * unitX, zone.yMin);
                LowGuardZone = lowZone;
            }

            UpdateHand(_left, LeftPoints, pose, hasZone, zone, lowZone, unitX, unitY, now);
            UpdateHand(_right, RightPoints, pose, hasZone, zone, lowZone, unitX, unitY, now);

            LowStance = _left.lowCounted && _right.lowCounted ? GuardStance.Full
                : _left.lowCounted ? GuardStance.LeftOnly
                : _right.lowCounted ? GuardStance.RightOnly
                : GuardStance.Open;

            Stance = _left.counted && _right.counted ? GuardStance.Full
                : _left.counted ? GuardStance.LeftOnly
                : _right.counted ? GuardStance.RightOnly
                : GuardStance.Open;

            UpdateDodge(pose, aspect);
        }

        /// <summary>Guard zone in screen units, plus the size of one shoulder width on each axis.</summary>
        private bool TryGetZone(PoseFrame pose, float aspect, out Rect zone, out float unitX, out float unitY)
        {
            zone = default;
            unitX = unitY = 0f;
            if (!pose.hasPose) return false;

            var shoulderWidth = BodyChecks.ScreenShoulderWidth(pose);
            if (shoulderWidth < 0.02f) return false;
            unitX = shoulderWidth;          // one shoulder width, in image-width units
            unitY = shoulderWidth * aspect; // the same physical length, in image-height units

            var shoulders = BodyChecks.ShoulderCenter(pose);
            var nose = pose.IsVisible(PoseJoint.Nose, 0.3f) ? pose.ScreenPoint(PoseJoint.Nose) : shoulders + new Vector2(0f, 0.6f * unitY);

            var top = nose.y + zoneAboveNose * unitY;
            var bottom = shoulders.y - zoneBelowShoulders * unitY;
            zone = Rect.MinMaxRect(nose.x - zoneHalfWidth * unitX, bottom, nose.x + zoneHalfWidth * unitX, top);
            return true;
        }

        private void UpdateHand(HandGuard hand, PoseJoint[] points, PoseFrame pose, bool hasZone, Rect zone, Rect lowZone, float unitX, float unitY, float now)
        {
            // Average of the visible hand points; inside the zone if any point is.
            var sum = Vector2.zero;
            var count = 0;
            var anyInside = false;
            var anyInsideLow = false;
            if (pose.hasPose)
            {
                foreach (var joint in points)
                {
                    if (!pose.IsVisible(joint, minPointVisibility)) continue;
                    var p = pose.ScreenPoint(joint);
                    sum += p;
                    count++;
                    if (hasZone && zone.Contains(p)) anyInside = true;
                    if (hasZone && lowZone.Contains(p)) anyInsideLow = true;
                }
            }

            if (count > 0)
            {
                var point = sum / count;
                var speed = 0f;
                if (hand.hasPrevious && pose.time > hand.previousTime && unitX > 0f)
                {
                    // Screen movement converted to meters using the shoulder width as the ruler.
                    var delta = point - hand.previousPoint;
                    var shoulderWidths = new Vector2(delta.x / unitX, delta.y / unitY).magnitude;
                    speed = shoulderWidths * Mathf.Max(pose.shoulderWidth, 0.2f) / (float)(pose.time - hand.previousTime);
                }

                hand.point = point;
                hand.previousPoint = point;
                hand.previousTime = pose.time;
                hand.hasPrevious = true;
                hand.lastSeenTime = now;
                hand.up = anyInside && speed <= maxGuardHandSpeed;
                hand.lowUp = anyInsideLow && !anyInside && speed <= maxGuardHandSpeed; // a hand is high or low, not both
            }
            else
            {
                // Hand not visible: keep the last state for a moment (hands covering the face often vanish).
                hand.hasPrevious = false;
                if (now - hand.lastSeenTime > lostHandMemory) hand.up = hand.lowUp = false;
            }

            if (hand.up)
            {
                if (hand.upSince < 0f) hand.upSince = now;
                hand.counted = now - hand.upSince >= holdToCount;
            }
            else
            {
                hand.upSince = -1f;
                hand.counted = false;
            }
            if (hand.counted) hand.lastCountedTime = now;

            if (hand.lowUp)
            {
                if (hand.lowUpSince < 0f) hand.lowUpSince = now;
                hand.lowCounted = now - hand.lowUpSince >= holdToCount;
            }
            else
            {
                hand.lowUpSince = -1f;
                hand.lowCounted = false;
            }
            if (hand.lowCounted) hand.lastLowCountedTime = now;
        }

        private void UpdateDodge(PoseFrame pose, float aspect)
        {
            if (!BodyChecks.TryGetBodyShift(pose, aspect, out var raw))
            {
                SetDodge(Dodge.None);
                return;
            }

            // Where the player is now, compared with where they have been standing for the last moment.
            var dt = (float)(pose.time - _stanceTime);
            if (!_hasStance || dt <= 0f || dt > 1f)
            {
                _stance = raw;
                _hasStance = true;
            }
            else
            {
                _stance = Vector2.Lerp(_stance, raw, 1f - Mathf.Exp(-dt / Mathf.Max(stanceFollowSeconds, 0.1f)));
            }
            _stanceTime = pose.time;

            var shift = raw - _stance;
            Shift = shift;

            // Enter at the full distance, leave at a fraction of it (so it doesn't flicker at the edge).
            var factor = CurrentDodge == Dodge.None ? 1f : dodgeExit;
            var dodge = Dodge.None;
            if (shift.y < -duck * factor) dodge = Dodge.Duck;
            else if (shift.x < -sideDodge * factor) dodge = Dodge.Left;
            else if (shift.x > sideDodge * factor) dodge = Dodge.Right;

            SetDodge(dodge);
        }

        private void SetDodge(Dodge dodge)
        {
            if (dodge != Dodge.None) _lastDodgeTime = Time.unscaledTime;
            if (dodge == CurrentDodge) return;
            CurrentDodge = dodge;
            if (dodge != Dodge.None) DodgeStarted?.Invoke(dodge);
        }
    }
}

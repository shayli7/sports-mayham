using System;
using SportsMayhem.Calibration;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Gestures
{
    public enum Dodge { None, Left, Right, Duck }

    /// <summary>
    /// Guard (both hands up in front of the face) and dodges (stepping or leaning sideways, ducking),
    /// measured against where the player stood when calibrating.
    /// </summary>
    public sealed class DefenseDetector : MonoBehaviour
    {
        [SerializeField] private PoseTracker tracker;

        [Header("Guard")]
        [Tooltip("Meters above the shoulder line both wrists must be.")]
        [SerializeField] private float guardMinHeight = 0.05f;
        [Tooltip("Meters from the body's center line both wrists must be within.")]
        [SerializeField] private float guardMaxSideways = 0.3f;

        [Header("Dodge (in shoulder widths)")]
        [SerializeField] private float sideDodge = 0.6f;
        [SerializeField] private float duck = 0.45f;

        public bool IsGuarding { get; private set; }
        public Dodge CurrentDodge { get; private set; }

        public event Action<Dodge> DodgeStarted;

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
            IsGuarding = pose.hasPose && IsHandUp(pose, PoseJoint.LeftWrist) && IsHandUp(pose, PoseJoint.RightWrist);

            var dodge = Dodge.None;
            if (BodyChecks.TryGetBodyShift(pose, tracker.ImageAspect, out var shift))
            {
                if (shift.y < -duck) dodge = Dodge.Duck;
                else if (shift.x < -sideDodge) dodge = Dodge.Left;
                else if (shift.x > sideDodge) dodge = Dodge.Right;
            }

            if (dodge != CurrentDodge)
            {
                CurrentDodge = dodge;
                if (dodge != Dodge.None) DodgeStarted?.Invoke(dodge);
            }
        }

        private bool IsHandUp(PoseFrame pose, PoseJoint wrist)
        {
            if (!pose.IsVisible(wrist, 0.3f)) return false;
            var p = pose[wrist]; // relative to the shoulder midpoint
            return p.y > guardMinHeight && Mathf.Abs(p.x) < guardMaxSideways;
        }
    }
}

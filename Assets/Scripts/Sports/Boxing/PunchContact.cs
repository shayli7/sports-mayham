using SportsMayhem.Avatar;
using SportsMayhem.Gestures;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// Checks whether a punch actually reached the opponent: records where the player character's gloves
    /// were over the last moment, and tests those positions against the opponent's head and body hitboxes.
    /// </summary>
    [DefaultExecutionOrder(100)] // after the character has been moved this frame
    public sealed class PunchContact : MonoBehaviour
    {
        [SerializeField] private BoxingOpponent opponent;
        [SerializeField] private PlayerAvatarDriver player;
        [Tooltip("Seconds of glove positions to keep.")]
        [SerializeField] private float historySeconds = 1f;
        [Tooltip("Extra seconds checked before and after the punch (tracking and the character lag slightly).")]
        [SerializeField] private float extraWindow = 0.15f;

        private const int Capacity = 128;
        private readonly float[] _times = new float[Capacity];
        private readonly Vector3[] _left = new Vector3[Capacity];
        private readonly Vector3[] _right = new Vector3[Capacity];
        private int _next, _count;

        /// <summary>Where the last connecting punch touched (for the debug view), and when.</summary>
        public Vector3 LastContactPoint { get; private set; }
        public float LastContactTime { get; private set; } = float.NegativeInfinity;

        private void LateUpdate()
        {
            var rig = player != null ? player.Character : null;
            if (rig == null) return;

            _times[_next] = Time.unscaledTime;
            _left[_next] = rig.leftGlove.position;
            _right[_next] = rig.rightGlove.position;
            _next = (_next + 1) % Capacity;
            _count = Mathf.Min(_count + 1, Capacity);
        }

        /// <summary>
        /// True if the punching hand's glove was inside one of the opponent's hitboxes during the punch.
        /// <paramref name="target"/> is the hitbox it was in last.
        /// </summary>
        public bool TryGetContact(Punch punch, out PunchTarget target)
        {
            target = punch.target;
            if (opponent == null) return true; // nothing to check against: don't block gameplay

            var now = Time.unscaledTime;
            var from = now - Mathf.Min(punch.duration + extraWindow, historySeconds);
            var samples = punch.hand == Hand.Left ? _left : _right;

            // Newest first: the hitbox the glove was in closest to the end of the punch decides the target
            // (a body shot thrown from a high guard starts near the head).
            for (var i = 0; i < _count; i++)
            {
                var index = (_next - 1 - i + Capacity) % Capacity;
                if (_times[index] < from) break;
                if (!opponent.TryGetHitTarget(samples[index], out var hit)) continue;

                target = hit;
                LastContactPoint = samples[index];
                LastContactTime = now;
                return true;
            }
            return false;
        }
    }
}

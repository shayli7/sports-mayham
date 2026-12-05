using SportsMayhem.Avatar;
using SportsMayhem.Gestures;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// Decides whether the player's gloves are in the way of the opponent's punch.
    ///
    /// Each player glove has a box-shaped "block hitbox", aligned with the opponent (its Z axis points
    /// along the punch). The box is deeper than it is wide because depth from a single camera is
    /// unreliable. A glove is "in the path" when any point of the attack path is inside its box.
    /// A guarding glove that was in the path near the end of the wind-up or during the strike is
    /// remembered until the punch lands.
    /// </summary>
    public sealed class BlockResolver : MonoBehaviour
    {
        [SerializeField] private BoxingOpponent opponent;
        [SerializeField] private PlayerAvatarDriver player;
        [SerializeField] private DefenseDetector defense;

        [Tooltip("Size of each glove's block hitbox in meters: X/Y across the punch, Z along it (generous: depth is unreliable).")]
        [SerializeField] private Vector3 gloveHitboxSize = new Vector3(0.3f, 0.3f, 0.7f);
        [Tooltip("Wind-up progress (0..1) after which a guarding glove in the path is remembered as a block.")]
        [Range(0f, 1f)] [SerializeField] private float latchFromWindUp = 0.6f;

        private const int PathSamples = 16;
        private readonly Vector3[] _path = new Vector3[PathSamples];
        private BoxingOpponent.State _previousState;
        private bool _latchedLeft, _latchedRight;

        public Vector3 HitboxSize => gloveHitboxSize;
        /// <summary>Hitbox orientation: aligned with the opponent, so Z runs along its punches.</summary>
        public Quaternion HitboxRotation => opponent != null ? opponent.transform.rotation : Quaternion.identity;
        public int PathCount { get; private set; }
        public Vector3 PathPoint(int index) => _path[index];
        public bool LeftInPath { get; private set; }
        public bool RightInPath { get; private set; }

        public Transform Glove(Hand hand)
        {
            var rig = player != null ? player.Character : null;
            if (rig == null) return null;
            return hand == Hand.Left ? rig.leftGlove : rig.rightGlove;
        }

        private void Update() => Refresh();

        /// <summary>Recomputes the path and which gloves are in it. Called every frame and right before resolving a punch.</summary>
        public void Refresh()
        {
            if (opponent == null) return;

            var state = opponent.CurrentState;
            if (state == BoxingOpponent.State.WindUp && _previousState != BoxingOpponent.State.WindUp)
            {
                _latchedLeft = _latchedRight = false; // new attack
            }
            _previousState = state;

            PathCount = opponent.GetAttackPath(_path);
            LeftInPath = PathCount > 0 && IsInPath(Glove(Hand.Left));
            RightInPath = PathCount > 0 && IsInPath(Glove(Hand.Right));

            var late = state == BoxingOpponent.State.Striking ||
                       (state == BoxingOpponent.State.WindUp && opponent.WindUpProgress >= latchFromWindUp);
            if (late && defense != null)
            {
                // Only a guard at the attack's height counts (a high guard doesn't stop a body shot).
                if (LeftInPath && defense.IsGuarding(Hand.Left, opponent.PendingHeight)) _latchedLeft = true;
                if (RightInPath && defense.IsGuarding(Hand.Right, opponent.PendingHeight)) _latchedRight = true;
            }
        }

        /// <summary>
        /// A clean block: a hand that counts as guarding (<paramref name="leftGuard"/> / <paramref name="rightGuard"/>)
        /// has its glove in the attack path now, or had it there while guarding during this attack.
        /// </summary>
        public bool IsCleanBlock(bool leftGuard, bool rightGuard)
        {
            Refresh();
            return (leftGuard && (LeftInPath || _latchedLeft)) || (rightGuard && (RightInPath || _latchedRight));
        }

        /// <summary>True if this hand's glove is in the attack path now, or was while guarding during this attack.</summary>
        public bool HandInPath(Hand hand)
        {
            Refresh();
            return hand == Hand.Left ? LeftInPath || _latchedLeft : RightInPath || _latchedRight;
        }

        private bool IsInPath(Transform glove)
        {
            if (glove == null) return false;
            var inverse = Quaternion.Inverse(HitboxRotation);
            var half = gloveHitboxSize * 0.5f;
            for (var i = 0; i < PathCount; i++)
            {
                var local = inverse * (_path[i] - glove.position);
                if (Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z) return true;
            }
            return false;
        }
    }
}

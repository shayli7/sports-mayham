using UnityEngine;

namespace SportsMayhem.Avatar
{
    /// <summary>
    /// Put this on the root of a character model prefab. It tells the game which child objects are
    /// the moving body parts, so any model can be driven by tracking (player) or by the AI (opponent).
    ///
    /// Conventions: the character faces +Z, +Y is up, sizes in meters. The root's origin is the
    /// midpoint between the shoulders. Gloves and arm containers must be direct children of the root.
    /// See docs/Characters.md.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CharacterRig : MonoBehaviour
    {
        [Header("Body parts")]
        [Tooltip("Leans and twists with the player. Pivot at the midpoint between the shoulders. Put the head inside it.")]
        public Transform torso;

        [Tooltip("Turns with the player's head. Pivot at the base of the neck.")]
        public Transform head;

        [Tooltip("Pivot at the center of the fist, knuckles pointing +Z. Must be a direct child of this object.")]
        public Transform leftGlove;

        [Tooltip("Pivot at the center of the fist, knuckles pointing +Z. Must be a direct child of this object.")]
        public Transform rightGlove;

        [Header("Arms (optional)")]
        [Tooltip("Empty object, direct child of this object, with the arm model inside it modeled 1 unit long along +Y. " +
                 "It is placed at the shoulder and stretched to reach the elbow.")]
        public Transform leftUpperArm;
        [Tooltip("Same as the upper arm, placed at the elbow and stretched to reach the glove.")]
        public Transform leftForearm;
        public Transform rightUpperArm;
        public Transform rightForearm;

        [Header("Proportions (meters)")]
        public float shoulderWidth = 0.5f;
        public float upperArmLength = 0.34f;
        public float forearmLength = 0.34f;

        public float ArmLength => upperArmLength + forearmLength;

        /// <summary>Where a shoulder is in this object's space, for a given torso rotation.</summary>
        public Vector3 ShoulderPosition(float side, Quaternion torsoRotation)
        {
            var pivot = torso != null ? torso.localPosition : Vector3.zero;
            return pivot + torsoRotation * new Vector3(side * shoulderWidth * 0.5f, 0f, 0f);
        }

        /// <summary>Returns a description of the first setup problem, or null when the rig is usable.</summary>
        public string FindProblem()
        {
            if (torso == null) return "Torso is not assigned";
            if (head == null) return "Head is not assigned";
            if (leftGlove == null || rightGlove == null) return "Both gloves must be assigned";
            foreach (var part in new[] { leftGlove, rightGlove, leftUpperArm, leftForearm, rightUpperArm, rightForearm })
            {
                if (part != null && part.parent != transform) return $"'{part.name}' must be a direct child of '{name}'";
            }
            return null;
        }

        /// <summary>Moves and stretches an arm container from one joint to the next (points in this object's space).</summary>
        public void PlaceLimb(Transform limb, Vector3 from, Vector3 to)
        {
            if (limb == null) return;
            var direction = to - from;
            var length = direction.magnitude;
            if (length < 1e-4f) return;
            limb.localPosition = from;
            limb.localRotation = Quaternion.FromToRotation(Vector3.up, direction / length);
            limb.localScale = new Vector3(1f, length, 1f);
        }

        private void OnDrawGizmosSelected()
        {
            // Shoulders and arm reach, to help line up a new model.
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = Color.yellow;
            for (var side = -1f; side <= 1f; side += 2f)
            {
                var shoulder = ShoulderPosition(side, Quaternion.identity);
                Gizmos.DrawWireSphere(shoulder, 0.04f);
                Gizmos.DrawLine(shoulder, shoulder + Vector3.forward * ArmLength);
            }
        }
    }
}

using UnityEngine;

namespace SportsMayhem.Avatar
{
    /// <summary>
    /// A set of 3D models that replaces a character's placeholder shapes.
    /// Create one with: Project window > right-click > Create > Sports Mayhem > Character Skin.
    /// Every slot is optional: empty slots keep the built-in robot part. See docs/Characters.md.
    ///
    /// Model conventions (all parts): +Z = the direction the character faces, +Y = up, sizes in meters.
    /// </summary>
    [CreateAssetMenu(menuName = "Sports Mayhem/Character Skin", fileName = "New Character Skin")]
    public sealed class CharacterSkin : ScriptableObject
    {
        [Tooltip("Pivot at the base of the neck.")]
        public GameObject head;

        [Tooltip("Pivot at the midpoint between the shoulders. Shoulders about 0.5 m apart.")]
        public GameObject torso;

        [Tooltip("Pivot at the center of the fist; knuckles point +Z.")]
        public GameObject leftGlove;

        [Tooltip("Leave empty to use a mirrored copy of the left glove.")]
        public GameObject rightGlove;

        [Tooltip("Pivot at the shoulder end. Model it exactly 1 unit long along +Y; it is stretched to the arm's length.")]
        public GameObject upperArm;

        [Tooltip("Pivot at the elbow end. Model it exactly 1 unit long along +Y; it is stretched to the arm's length.")]
        public GameObject forearm;

        [Tooltip("Scales every part (limbs only get thicker or thinner; their length always fits the arm).")]
        public float partScale = 1f;

        /// <summary>Instantiates a part model under <paramref name="parent"/>, without colliders.</summary>
        public static Transform Spawn(GameObject prefab, Transform parent, string partName, float scale, bool mirror = false)
        {
            var instance = Instantiate(prefab, parent, false);
            instance.name = partName;
            foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) Destroy(collider);

            var t = instance.transform;
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            var s = t.localScale * scale;
            if (mirror) s.x = -s.x;
            t.localScale = s;
            return t;
        }
    }
}

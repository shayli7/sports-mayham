using UnityEngine;

namespace SportsMayhem.Tracking
{
    /// <summary>
    /// A face the face detector found, in the same "screen" space as the pose (0..1 across the upright, mirrored camera picture,
    /// x to the right, y up). Both numbers are fractions of the picture's width and height.
    /// </summary>
    public struct FaceBox
    {
        public Vector2 center;
        public Vector2 size;
        /// <summary>Detector confidence 0..1.</summary>
        public float score;
    }
}

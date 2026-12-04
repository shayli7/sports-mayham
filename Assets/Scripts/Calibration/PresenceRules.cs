using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Calibration
{
    public enum FaceVerdict
    {
        /// <summary>The player's face is clearly in the picture.</summary>
        Good,
        /// <summary>No usable face (none found, or only tiny ones).</summary>
        NoFace,
        /// <summary>A face is found, but the edge of the picture cuts it off.</summary>
        CutOff,
        /// <summary>Faces are found, but none is where the player's head is (someone else, or a picture of a face).</summary>
        NotYou,
    }

    /// <summary>Decides whether the faces the detector found mean the player is really in the picture.</summary>
    public static class PresenceRules
    {
        /// <summary>
        /// Picks the face that belongs to the player and judges it.
        /// </summary>
        /// <param name="hasNose">Whether the pose model currently sees the player's nose. If so, the player's face is the one
        /// nearest to it; if not, the biggest face is assumed to be the player's.</param>
        /// <param name="nose">The pose model's nose, in the same screen space as the faces.</param>
        /// <param name="minWidth">Faces narrower than this (fraction of the picture width) are ignored as too small or far away.</param>
        /// <param name="edgeMargin">A face must be this far (fraction of the picture) inside every edge.</param>
        /// <param name="maxNoseDistance">How far the face may be from the nose, in face widths.</param>
        public static FaceVerdict Evaluate(FaceBox[] faces, int count, bool hasNose, Vector2 nose,
            float minWidth, float edgeMargin, float maxNoseDistance, out int chosen)
        {
            chosen = -1;
            var best = float.MaxValue;
            for (var i = 0; i < count; i++)
            {
                var face = faces[i];
                if (face.size.x < minWidth) continue;

                // With the nose: nearest face (in face widths). Without it: the biggest face wins.
                var rank = hasNose ? Vector2.Distance(face.center, nose) / face.size.x : -face.size.x;
                if (rank < best)
                {
                    best = rank;
                    chosen = i;
                }
            }
            if (chosen < 0) return FaceVerdict.NoFace;

            if (hasNose && best > maxNoseDistance) return FaceVerdict.NotYou;

            var f = faces[chosen];
            var half = f.size * 0.5f;
            if (f.center.x - half.x < edgeMargin || f.center.x + half.x > 1f - edgeMargin ||
                f.center.y - half.y < edgeMargin || f.center.y + half.y > 1f - edgeMargin)
            {
                return FaceVerdict.CutOff;
            }
            return FaceVerdict.Good;
        }
    }
}

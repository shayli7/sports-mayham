using UnityEngine;

namespace SportsMayhem.Avatar
{
    /// <summary>Analytic two-bone IK (shoulder - elbow - hand).</summary>
    public static class TwoBoneIK
    {
        /// <summary>
        /// Places the elbow so the arm (lengths <paramref name="upper"/>, <paramref name="lower"/>) reaches
        /// from <paramref name="root"/> towards <paramref name="target"/>, bending towards <paramref name="pole"/>.
        /// </summary>
        /// <param name="end">Where the hand ends up (the target, pulled in if it's out of reach).</param>
        /// <returns>The elbow position.</returns>
        public static Vector3 Solve(Vector3 root, Vector3 target, float upper, float lower, Vector3 pole, out Vector3 end)
        {
            var toTarget = target - root;
            var direction = toTarget.sqrMagnitude > 1e-8f ? toTarget.normalized : Vector3.forward;
            var distance = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(upper - lower) + 1e-3f, (upper + lower) * 0.999f);
            end = root + direction * distance;

            // Law of cosines: how far along the root->hand line the elbow sits, and how far off it.
            var along = (upper * upper - lower * lower + distance * distance) / (2f * distance);
            var offset = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));

            var bend = Vector3.ProjectOnPlane(pole - root, direction);
            if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(Vector3.down, direction);
            if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(Vector3.back, direction);

            return root + direction * along + bend.normalized * offset;
        }

        /// <summary>
        /// A steady direction for the elbow to bend, returned as a pole point for <see cref="Solve"/>.
        ///
        /// The tracked elbow only says which way to bend when the arm is clearly bent. Near a straight arm its sideways
        /// offset from the shoulder-to-hand line is tiny and noisy, so trusting it makes the elbow flick around.
        /// So the tracked direction is blended with a natural one (<paramref name="naturalBend"/>) by how bent the arm
        /// is, and the result is smoothed over time so it can't jump between frames.
        /// This only chooses the direction: how much the elbow bows still comes from the hand's distance, so a straight arm stays straight.
        /// </summary>
        /// <param name="trackedElbow">Where the player's elbow is (same space as root and target).</param>
        /// <param name="naturalBend">Which way a relaxed elbow bows (e.g. down and a little outward).</param>
        /// <param name="previousBend">Last frame's bend direction; updated here. Zero on the first call.</param>
        /// <param name="followRate">1/seconds. How quickly the bend direction follows changes.</param>
        public static Vector3 StableBend(Vector3 root, Vector3 target, Vector3 trackedElbow, Vector3 naturalBend,
            float upperLength, ref Vector3 previousBend, float dt, float followRate = 15f)
        {
            var toTarget = target - root;
            if (toTarget.sqrMagnitude < 1e-8f)
            {
                return root + (previousBend.sqrMagnitude > 1e-8f ? previousBend : naturalBend.normalized);
            }
            var direction = toTarget.normalized;

            var natural = Vector3.ProjectOnPlane(naturalBend, direction);
            if (natural.sqrMagnitude < 1e-6f) natural = Vector3.ProjectOnPlane(Vector3.back, direction);
            if (natural.sqrMagnitude < 1e-6f) natural = Vector3.ProjectOnPlane(Vector3.right, direction);
            natural.Normalize();

            // How far the tracked elbow sits off the shoulder-hand line, as a fraction of the upper arm:
            // below about 10% the arm counts as straight (don't trust it), above about 35% it is clearly bent.
            var tracked = Vector3.ProjectOnPlane(trackedElbow - root, direction);
            var trust = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.35f, tracked.magnitude / Mathf.Max(upperLength, 1e-3f)));

            var wanted = natural;
            if (trust > 1e-3f)
            {
                var blended = Vector3.Lerp(natural, tracked.normalized, trust);
                if (blended.sqrMagnitude > 1e-6f) wanted = blended.normalized; // opposite directions can cancel out
            }

            var previous = Vector3.ProjectOnPlane(previousBend, direction);
            var bend = wanted;
            if (previous.sqrMagnitude > 1e-6f)
            {
                var follow = 1f - Mathf.Exp(-followRate * Mathf.Max(dt, 0f));
                bend = Vector3.Slerp(previous.normalized, wanted, follow);
                if (bend.sqrMagnitude < 1e-6f) bend = wanted;
                bend.Normalize();
            }

            previousBend = bend;
            return root + bend;
        }
    }
}

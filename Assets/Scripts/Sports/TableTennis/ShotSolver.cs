using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// Works out how to hit the ball so it lands where we want. Returns are assisted: the swing only decides
    /// the aim, power and spin, and this finds the launch velocity that makes the ball land there, clearing the net.
    /// </summary>
    public static class ShotSolver
    {
        public struct Shot
        {
            public Vector3 velocity;
            public float spin;
            public float flightTime;
            /// <summary>Where it is aimed to bounce (on the table surface).</summary>
            public Vector3 target;
            public bool clearsNet;
        }

        /// <summary>Extra height above the top of the net that a shot must clear by.</summary>
        public const float NetMargin = 0.05f;

        /// <summary>
        /// Launch velocity from <paramref name="from"/> so the ball lands on <paramref name="target"/> (x and z) after about
        /// <paramref name="flightTime"/> seconds. If that arc would hit the net, the flight time is lengthened (a higher arc).
        /// </summary>
        public static Shot Solve(Vector3 from, Vector3 target, float flightTime, float spin, in TableSpec t)
        {
            var g = BallPhysics.EffectiveGravity(spin);
            var targetY = t.BounceY;
            var time = Mathf.Max(flightTime, 0.25f);
            var velocity = Vector3.zero;
            var clears = false;

            for (var i = 0; i < 16; i++)
            {
                velocity = new Vector3(
                    (target.x - from.x) / time,
                    (targetY - from.y + 0.5f * g * time * time) / time,
                    (target.z - from.z) / time);

                if (Mathf.Abs(velocity.z) < 1e-3f) { clears = true; break; }
                var timeToNet = (t.centerZ - from.z) / velocity.z;
                if (timeToNet <= 0f || timeToNet >= time) { clears = true; break; } // never crosses the net on the way

                var heightAtNet = from.y + velocity.y * timeToNet - 0.5f * g * timeToNet * timeToNet;
                if (heightAtNet >= t.netTop + t.ballRadius + NetMargin) { clears = true; break; }
                time *= 1.1f; // higher, slower arc
            }

            return new Shot
            {
                velocity = velocity,
                spin = spin,
                flightTime = time,
                target = new Vector3(target.x, targetY, target.z),
                clearsNet = clears,
            };
        }
    }
}

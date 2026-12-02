using UnityEngine;

namespace SportsMayhem.TableTennis
{
    public struct BallSim
    {
        public Vector3 position;
        public Vector3 velocity;
        /// <summary>-1 (backspin) .. +1 (topspin). Topspin makes the ball dip faster and shoot forward off the bounce.</summary>
        public float spin;
    }

    public enum BallEvent { None, TableBounce, NetHit, FloorBounce }

    /// <summary>
    /// The ball's physics: gravity (a little stronger with topspin), bounces on the table and floor, the net.
    /// A plain function over <see cref="BallSim"/>, so the same code drives the real ball and every prediction
    /// (AI, landing marker, shot solver).
    /// </summary>
    public static class BallPhysics
    {
        public const float Gravity = 9.81f;
        /// <summary>Extra gravity per unit of spin (topspin dips, backspin floats).</summary>
        public const float SpinGravity = 0.12f;
        public const float TableRestitution = 0.88f;
        public const float TableFriction = 0.93f;
        /// <summary>How much spin speeds up or slows down the ball's forward motion at a bounce.</summary>
        public const float SpinBounce = 0.12f;
        public const float FloorRestitution = 0.55f;
        /// <summary>Fixed physics step in seconds. Small, so a fast ball can't skip through the net or table.</summary>
        public const float SubStep = 1f / 240f;

        public static float EffectiveGravity(float spin) => Gravity * (1f + SpinGravity * spin);

        /// <summary>Advances the ball by <paramref name="dt"/> (at most one event happens). Constant gravity is integrated exactly.</summary>
        public static BallEvent Step(ref BallSim s, in TableSpec t, float dt, out Vector3 eventPosition)
        {
            var g = EffectiveGravity(s.spin);
            var previous = s.position;

            s.position += s.velocity * dt;
            s.position.y -= 0.5f * g * dt * dt;
            s.velocity.y -= g * dt;
            eventPosition = s.position;

            // Net: crossing the plane through the table's middle, low enough to touch it.
            var before = previous.z - t.centerZ;
            var after = s.position.z - t.centerZ;
            if (before * after < 0f)
            {
                var f = before / (before - after);
                var crossX = previous.x + (s.position.x - previous.x) * f;
                var crossY = previous.y + (s.position.y - previous.y) * f;
                if (Mathf.Abs(crossX - t.centerX) <= t.halfWidth + t.netOverhang &&
                    crossY <= t.netTop + t.ballRadius && crossY >= t.surfaceY - t.ballRadius)
                {
                    // Stops dead and drops back on the side it came from.
                    s.position = new Vector3(crossX, crossY, t.centerZ + Mathf.Sign(before) * t.ballRadius * 1.5f);
                    s.velocity = new Vector3(s.velocity.x * 0.4f, Mathf.Min(s.velocity.y, 0f), -s.velocity.z * 0.15f);
                    eventPosition = s.position;
                    return BallEvent.NetHit;
                }
            }

            // Table: coming down through the ball-sized layer above the surface, over the table.
            var bounceY = t.BounceY;
            if (s.velocity.y < 0f && previous.y >= bounceY && s.position.y < bounceY)
            {
                var f = (previous.y - bounceY) / (previous.y - s.position.y);
                var bx = previous.x + (s.position.x - previous.x) * f;
                var bz = previous.z + (s.position.z - previous.z) * f;
                if (t.IsOverTable(bx, bz))
                {
                    var friction = TableFriction + SpinBounce * s.spin;
                    s.position = new Vector3(bx, bounceY, bz);
                    s.velocity = new Vector3(s.velocity.x * friction, -s.velocity.y * TableRestitution, s.velocity.z * friction);
                    s.spin *= 0.7f;
                    eventPosition = s.position;
                    return BallEvent.TableBounce;
                }
            }

            // Floor.
            if (s.position.y <= t.ballRadius && s.velocity.y < 0f)
            {
                s.position.y = t.ballRadius;
                s.velocity = new Vector3(s.velocity.x * 0.8f, -s.velocity.y * FloorRestitution, s.velocity.z * 0.8f);
                eventPosition = s.position;
                return BallEvent.FloorBounce;
            }

            return BallEvent.None;
        }

        /// <summary>
        /// Simulates ahead until the ball first touches the table on <paramref name="half"/>.
        /// Returns false if it hits the net or floor first, or doesn't within <paramref name="maxTime"/>.
        /// </summary>
        public static bool PredictBounceOnHalf(BallSim sim, in TableSpec t, Side half, float maxTime, out Vector3 position, out float time)
        {
            position = sim.position;
            time = 0f;
            while (time < maxTime)
            {
                var e = Step(ref sim, t, SubStep, out var at);
                time += SubStep;
                if (e == BallEvent.TableBounce && t.SideOf(at.z) == half)
                {
                    position = at;
                    return true;
                }
                if (e == BallEvent.NetHit || e == BallEvent.FloorBounce) return false;
            }
            return false;
        }

        /// <summary>
        /// Simulates ahead until the ball crosses the plane z = <paramref name="zPlane"/> (bounces included).
        /// Returns false if it hits the net or floor first, or doesn't get there within <paramref name="maxTime"/>.
        /// </summary>
        public static bool PredictCrossing(BallSim sim, in TableSpec t, float zPlane, float maxTime, out Vector3 position, out float time)
        {
            position = sim.position;
            time = 0f;
            while (time < maxTime)
            {
                var before = sim.position.z - zPlane;
                var e = Step(ref sim, t, SubStep, out _);
                time += SubStep;
                if (e == BallEvent.NetHit || e == BallEvent.FloorBounce) return false;

                var after = sim.position.z - zPlane;
                if (before * after <= 0f)
                {
                    position = sim.position;
                    return true;
                }
            }
            return false;
        }
    }
}

using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>The two players. The player stands at -Z, the opponent at +Z, the net is at the table's center.</summary>
    public enum Side { Player, Opponent }

    public static class SideExtensions
    {
        public static Side Other(this Side side) => side == Side.Player ? Side.Opponent : Side.Player;
    }

    /// <summary>
    /// The table's dimensions as plain numbers (meters, world space), for the ball physics and shot solver.
    /// The table is axis-aligned: its length runs along Z, the net crosses it at <see cref="centerZ"/>.
    /// </summary>
    public readonly struct TableSpec
    {
        public readonly float centerX, centerZ;
        public readonly float halfWidth, halfLength;
        /// <summary>Height of the table top.</summary>
        public readonly float surfaceY;
        /// <summary>Height of the top of the net.</summary>
        public readonly float netTop;
        /// <summary>How far the net sticks out past the table's sides.</summary>
        public readonly float netOverhang;
        public readonly float ballRadius;

        public TableSpec(float centerX, float centerZ, float halfWidth, float halfLength, float surfaceY, float netTop, float netOverhang, float ballRadius)
        {
            this.centerX = centerX;
            this.centerZ = centerZ;
            this.halfWidth = halfWidth;
            this.halfLength = halfLength;
            this.surfaceY = surfaceY;
            this.netTop = netTop;
            this.netOverhang = netOverhang;
            this.ballRadius = ballRadius;
        }

        /// <summary>Height of the ball's center when it rests on the table.</summary>
        public float BounceY => surfaceY + ballRadius;

        public Side SideOf(float z) => z < centerZ ? Side.Player : Side.Opponent;

        public bool IsOverTable(float x, float z) =>
            Mathf.Abs(x - centerX) <= halfWidth && Mathf.Abs(z - centerZ) <= halfLength;

        /// <summary>+1 for points on the opponent's half, -1 on the player's half (the direction away from the net).</summary>
        public static float Direction(Side side) => side == Side.Player ? -1f : 1f;
    }
}

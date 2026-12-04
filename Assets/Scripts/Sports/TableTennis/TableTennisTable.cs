using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// The table's size. Put on the table prefab's root, which sits on the floor in the middle of the table,
    /// not rotated: its length runs along Z, the player stands at -Z and the opponent at +Z.
    /// </summary>
    public sealed class TableTennisTable : MonoBehaviour
    {
        [Tooltip("Along Z, in meters (a real table is 2.74 m).")]
        public float length = 2.74f;
        [Tooltip("Along X, in meters (a real table is 1.525 m).")]
        public float width = 1.525f;
        [Tooltip("Height of the table top above the floor (a real table is 0.76 m).")]
        public float height = 0.76f;
        [Tooltip("Height of the net above the table top (a real net is 0.1525 m).")]
        public float netHeight = 0.1525f;
        [Tooltip("How far the net sticks out past the table's sides.")]
        public float netOverhang = 0.1525f;

        public Vector3 Center => transform.position;
        public float SurfaceY => transform.position.y + height;

        /// <summary>The table as plain numbers for the physics.</summary>
        public TableSpec GetSpec(float ballRadius) => new TableSpec(
            transform.position.x, transform.position.z, width * 0.5f, length * 0.5f,
            SurfaceY, SurfaceY + netHeight, netOverhang, ballRadius);

        /// <summary>
        /// A point on the table top: <paramref name="lateral"/> -1..1 left to right (as seen by the player),
        /// <paramref name="depth"/> 0 at the net .. 1 at the far end of <paramref name="side"/>'s half.
        /// </summary>
        public Vector3 PointOnHalf(Side side, float lateral, float depth)
        {
            var c = transform.position;
            return new Vector3(c.x + lateral * width * 0.5f, SurfaceY, c.z + TableSpec.Direction(side) * depth * length * 0.5f);
        }
    }
}

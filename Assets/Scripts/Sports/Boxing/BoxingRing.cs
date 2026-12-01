using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>Simple boxing ring built from primitives at runtime (floor, corner posts, ropes).</summary>
    public sealed class BoxingRing : MonoBehaviour
    {
        [SerializeField] private float size = 5f;
        [Tooltip("Height of the ring floor (the robots float above it).")]
        [SerializeField] private float floorHeight = 0.4f;
        [SerializeField] private Color canvasColor = new Color(0.18f, 0.32f, 0.55f);
        [SerializeField] private Color apronColor = new Color(0.1f, 0.1f, 0.12f);
        [SerializeField] private Color postColor = new Color(0.85f, 0.85f, 0.9f);
        [SerializeField] private Color[] ropeColors = { new Color(0.9f, 0.2f, 0.2f), Color.white, new Color(0.2f, 0.4f, 0.95f) };

        private void Awake()
        {
            var half = size * 0.5f;
            Part(PrimitiveType.Cube, "Canvas", new Vector3(0f, floorHeight - 0.05f, 0f), new Vector3(size, 0.1f, size), Quaternion.identity, canvasColor);
            Part(PrimitiveType.Cube, "Apron", new Vector3(0f, floorHeight * 0.5f - 0.05f, 0f), new Vector3(size + 0.4f, floorHeight - 0.1f, size + 0.4f), Quaternion.identity, apronColor);
            Part(PrimitiveType.Plane, "Arena Floor", Vector3.zero, new Vector3(4f, 1f, 4f), Quaternion.identity, new Color(0.08f, 0.08f, 0.1f));

            var corners = new[] { new Vector3(-half, 0f, -half), new Vector3(half, 0f, -half), new Vector3(half, 0f, half), new Vector3(-half, 0f, half) };
            foreach (var c in corners)
            {
                Part(PrimitiveType.Cylinder, "Post", c + Vector3.up * (floorHeight + 0.6f), new Vector3(0.12f, 0.6f, 0.12f), Quaternion.identity, postColor);
            }

            // Three ropes per side, except the side behind the player (it would block the view).
            for (var side = 0; side < 4; side++)
            {
                var a = corners[side];
                var b = corners[(side + 1) % 4];
                if (a.z < 0f && b.z < 0f) continue;
                for (var r = 0; r < ropeColors.Length; r++)
                {
                    var height = floorHeight + 0.4f + r * 0.35f;
                    var from = a + Vector3.up * height;
                    var to = b + Vector3.up * height;
                    var mid = (from + to) * 0.5f;
                    var rotation = Quaternion.FromToRotation(Vector3.up, (to - from).normalized);
                    Part(PrimitiveType.Cylinder, "Rope", mid, new Vector3(0.04f, (to - from).magnitude * 0.5f, 0.04f), rotation, ropeColors[r]);
                }
            }
        }

        private void Part(PrimitiveType type, string partName, Vector3 position, Vector3 scale, Quaternion rotation, Color color)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            Destroy(go.GetComponent<Collider>());
            var t = go.transform;
            t.SetParent(transform, false);
            t.localPosition = position;
            t.localRotation = rotation;
            t.localScale = scale;
            go.GetComponent<Renderer>().material.color = color;
        }
    }
}

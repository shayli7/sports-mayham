using SportsMayhem.Gestures;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// Debug drawing for blocking, switched with the "Hitboxes" button (or Show in the Inspector):
    /// - Red boxes around the player's gloves: the block hitboxes. Green = guarding and in the punch's path
    ///   (this glove would block right now); yellow = guarding but not in the path.
    /// - Red dots: the opponent's attack path while it attacks.
    /// - Red rectangle (camera view): the guard zone hands must be in, with the hand positions.
    /// - Red boxes on the opponent: its head and body hitboxes your glove must reach (flash green on a hit).
    /// </summary>
    public sealed class BlockDebugView : MonoBehaviour
    {
        [SerializeField] private BlockResolver resolver;
        [SerializeField] private DefenseDetector defense;
        [SerializeField] private BoxingOpponent opponent;
        [SerializeField] private PunchContact contact;
        [Tooltip("Transparent material for the boxes (Assets/Materials/Effects/AvatarGhost). Without it the boxes are solid.")]
        [SerializeField] private Material transparentMaterial;
        [SerializeField] private bool show;
        [SerializeField] private bool showToggleButton = true;

        private static readonly Color Red = new Color(1f, 0.1f, 0.1f, 0.3f);
        private static readonly Color Green = new Color(0.1f, 1f, 0.2f, 0.4f);
        private static readonly Color Yellow = new Color(1f, 0.85f, 0.1f, 0.35f);

        private Renderer _leftBox, _rightBox, _headBox, _bodyBox;
        private Transform[] _pathDots;
        private Texture2D _white;
        private GUIStyle _button, _label;

        public bool Show
        {
            get => show;
            set => show = value;
        }

        private void Awake()
        {
            _white = Texture2D.whiteTexture;
            _leftBox = CreateShape(PrimitiveType.Cube, "Left Glove Hitbox");
            _rightBox = CreateShape(PrimitiveType.Cube, "Right Glove Hitbox");
            _headBox = CreateShape(PrimitiveType.Cube, "Opponent Head Hitbox");
            _bodyBox = CreateShape(PrimitiveType.Cube, "Opponent Body Hitbox");
            _pathDots = new Transform[16];
            for (var i = 0; i < _pathDots.Length; i++)
            {
                var dot = CreateShape(PrimitiveType.Sphere, "Attack Path");
                dot.transform.localScale = Vector3.one * 0.04f;
                dot.material.color = new Color(1f, 0.1f, 0.1f, 0.8f);
                _pathDots[i] = dot.transform;
            }
        }

        private Renderer CreateShape(PrimitiveType type, string shapeName)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = shapeName;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(transform, false);
            var renderer = go.GetComponent<Renderer>();
            if (transparentMaterial != null) renderer.material = new Material(transparentMaterial);
            renderer.material.color = Red;
            go.SetActive(false);
            return renderer;
        }

        private void LateUpdate()
        {
            var active = show && resolver != null;
            UpdateBox(_leftBox, active ? resolver.Glove(Hand.Left) : null, resolver != null && resolver.LeftInPath, defense != null && defense.LeftGuard);
            UpdateBox(_rightBox, active ? resolver.Glove(Hand.Right) : null, resolver != null && resolver.RightInPath, defense != null && defense.RightGuard);

            var justHit = contact != null && Time.unscaledTime - contact.LastContactTime < 0.25f;
            UpdateTargetBox(_headBox, show, PunchTarget.Head, justHit);
            UpdateTargetBox(_bodyBox, show, PunchTarget.Body, justHit);

            var count = active ? resolver.PathCount : 0;
            for (var i = 0; i < _pathDots.Length; i++)
            {
                var visible = i < count;
                _pathDots[i].gameObject.SetActive(visible);
                if (visible) _pathDots[i].position = resolver.PathPoint(i);
            }
        }

        private void UpdateTargetBox(Renderer box, bool visible, PunchTarget target, bool justHit)
        {
            var available = visible && opponent != null && opponent.GetHitbox(target, out _, out _, out _);
            box.gameObject.SetActive(available);
            if (!available) return;
            opponent.GetHitbox(target, out var center, out var rotation, out var size);
            box.transform.SetPositionAndRotation(center, rotation);
            box.transform.localScale = size;
            box.material.color = justHit ? Green : new Color(1f, 0.1f, 0.1f, 0.18f);
        }

        private void UpdateBox(Renderer box, Transform glove, bool inPath, bool guarding)
        {
            box.gameObject.SetActive(glove != null);
            if (glove == null) return;
            box.transform.SetPositionAndRotation(glove.position, resolver.HitboxRotation);
            box.transform.localScale = resolver.HitboxSize;
            box.material.color = guarding && inPath ? Green : guarding ? Yellow : Red;
        }

        private void OnGUI()
        {
            _button ??= new GUIStyle(GUI.skin.button);
            _label ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            var size = Mathf.Max(14, Mathf.RoundToInt(UnityEngine.Screen.height * 0.025f));
            _button.fontSize = size;
            _label.fontSize = size;

            if (showToggleButton)
            {
                var w = size * 7f;
                var h = size * 2f;
                var rect = new Rect(UnityEngine.Screen.width - w - 16f, UnityEngine.Screen.height - h * 2.4f - 16f, w, h); // above calibration's Skip button
                if (GUI.Button(rect, show ? "Hitboxes: ON" : "Hitboxes: OFF", _button)) show = !show;
            }

            if (!show || defense == null) return;

            // Guard zone, drawn where it is on the camera image (stretched to the screen).
            var zone = defense.GuardZone;
            var min = ToGui(new Vector2(zone.xMin, zone.yMax));
            var max = ToGui(new Vector2(zone.xMax, zone.yMin));
            var box = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            var color = defense.Stance == GuardStance.Open ? new Color(1f, 0.1f, 0.1f, 0.9f) : new Color(0.1f, 1f, 0.2f, 0.9f);
            const float t = 3f;
            DrawRect(new Rect(box.x, box.y, box.width, t), color);
            DrawRect(new Rect(box.x, box.yMax - t, box.width, t), color);
            DrawRect(new Rect(box.x, box.y, t, box.height), color);
            DrawRect(new Rect(box.xMax - t, box.y, t, box.height), color);
            // The low guard zone, right under it.
            var lowZone = defense.LowGuardZone;
            var lowMin = ToGui(new Vector2(lowZone.xMin, lowZone.yMax));
            var lowMax = ToGui(new Vector2(lowZone.xMax, lowZone.yMin));
            var lowBox = Rect.MinMaxRect(lowMin.x, lowMin.y, lowMax.x, lowMax.y);
            var lowColor = defense.LowStance == GuardStance.Open ? new Color(1f, 0.5f, 0.1f, 0.9f) : new Color(0.1f, 1f, 0.2f, 0.9f);
            DrawRect(new Rect(lowBox.x, lowBox.y, lowBox.width, t), lowColor);
            DrawRect(new Rect(lowBox.x, lowBox.yMax - t, lowBox.width, t), lowColor);
            DrawRect(new Rect(lowBox.x, lowBox.y, t, lowBox.height), lowColor);
            DrawRect(new Rect(lowBox.xMax - t, lowBox.y, t, lowBox.height), lowColor);
            GUI.Label(new Rect(lowBox.x, lowBox.yMax, size * 20f, size * 1.6f), $"Low guard zone: {defense.LowStance}", _label);
            DrawDot(defense.LeftHandPoint, defense.LeftGuard ? Color.green : new Color(0.25f, 0.55f, 1f));
            DrawDot(defense.RightHandPoint, defense.RightGuard ? Color.green : new Color(1f, 0.3f, 0.3f));
            GUI.Label(new Rect(box.x, box.y - size * 1.6f, size * 20f, size * 1.6f), $"Guard zone (camera view): {defense.Stance}", _label);
            GUI.Label(new Rect(16f, UnityEngine.Screen.height * 0.2f, size * 30f, size * 1.6f),
                $"Move from stance: x {defense.Shift.x:F2}  y {defense.Shift.y:F2}   (dodge at ±0.6 / -0.45)   Dodge: {defense.CurrentDodge}", _label);
        }

        private void DrawDot(Vector2 point, Color color)
        {
            var p = ToGui(point);
            DrawRect(new Rect(p.x - 7f, p.y - 7f, 14f, 14f), color);
        }

        private static Vector2 ToGui(Vector2 screen) =>
            new Vector2(screen.x * UnityEngine.Screen.width, (1f - screen.y) * UnityEngine.Screen.height);

        private void DrawRect(Rect rect, Color color)
        {
            var previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _white);
            GUI.color = previous;
        }
    }
}

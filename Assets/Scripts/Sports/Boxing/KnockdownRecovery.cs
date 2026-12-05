using SportsMayhem.Avatar;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// What the player goes through after a knockdown, and the way back up.
    ///
    /// Down: the camera drops to the canvas, the picture gets blurry and doubled (a low-resolution copy of the
    /// scene drawn twice, slightly apart), and the screen edges turn red.
    /// Up: two glowing circles drift around (one per glove). The longer the gloves stay in them, the more the
    /// player gets up (<see cref="BoxingMatch.AddRecovery"/>). Both gloves in = full speed, one = half.
    /// Harder recoveries (more knockdowns, counted across rounds, fewer breaks since) have smaller, faster circles
    /// and need more time in them. Out of time = knockout.
    ///
    /// The circles are placed around where the gloves are when they appear, so they are always reachable,
    /// and checked in screen space (what the player sees).
    /// </summary>
    public sealed class KnockdownRecovery : MonoBehaviour
    {
        [SerializeField] private BoxingMatch match;
        [SerializeField] private PlayerAvatarDriver player;
        [SerializeField] private SportCamera boxingCamera;

        [Header("Look")]
        [Tooltip("Seconds of falling before the circles appear.")]
        [SerializeField] private float fallSeconds = 0.6f;
        [Tooltip("Size of the blurry copy relative to the screen (smaller = blurrier).")]
        [Range(0.05f, 0.5f)] [SerializeField] private float blurResolution = 0.12f;
        [Tooltip("Sideways offset of the second image, as a fraction of the screen width.")]
        [SerializeField] private float splitOffset = 0.025f;

        private bool _wasDown;
        private float _downTime;
        private float _intensity; // 0..1 fade of the dizzy effects
        private float _phase;
        private Vector2 _anchorL, _anchorR, _circleL, _circleR; // IMGUI pixels (y down)
        private bool _inL, _inR, _circlesActive;

        private Camera _ghost;
        private RenderTexture _ghostTexture;
        private Texture2D _vignette, _disk;
        private GUIStyle _big, _small;

        private static readonly Color Red = new Color(0.9f, 0.05f, 0.05f);

        /// <summary>Used when this component is added from code (scenes made before it existed don't have one).</summary>
        public void Initialize(BoxingMatch boxingMatch, PlayerAvatarDriver avatar, SportCamera sportCamera)
        {
            match = boxingMatch;
            player = avatar;
            boxingCamera = sportCamera;
        }

        private void Awake()
        {
            _vignette = MakeVignette(128);
            _disk = MakeDisk(96);
        }

        private void OnDisable()
        {
            DestroyGhost();
            if (boxingCamera != null) boxingCamera.FallTarget = 0f;
        }

        private void Update()
        {
            if (match == null) return;
            var down = match.PlayerIsDown;
            if (down != _wasDown)
            {
                _wasDown = down;
                if (down) BeginDown();
                else EndDown();
            }

            _intensity = Mathf.MoveTowards(_intensity, down ? 1f : 0f, Time.unscaledDeltaTime * (down ? 2.5f : 2f));
            if (!down && _intensity <= 0f) DestroyGhost();
            if (!down) return;

            var dt = Time.deltaTime; // paused with the game
            _downTime += dt;
            var recovering = match.CurrentPhase == BoxingMatch.Phase.Knockdown;
            if (recovering && !_circlesActive && _downTime >= fallSeconds) PlaceCircles();
            if (!recovering) _circlesActive = false;
            if (!_circlesActive) return;

            var d = match.RecoveryDifficulty;
            var h = (float)UnityEngine.Screen.height;
            _phase += dt * Mathf.Lerp(0.9f, 2.3f, d);
            var amplitude = h * Mathf.Lerp(0.07f, 0.14f, d);
            _circleL = _anchorL + new Vector2(Mathf.Cos(_phase), Mathf.Sin(_phase * 1.3f)) * amplitude;
            _circleR = _anchorR + new Vector2(Mathf.Cos(_phase * 1.1f + 2f), Mathf.Sin(_phase * 0.9f + 1f)) * amplitude;

            var radius = Radius();
            var rig = player != null ? player.Character : null;
            _inL = GloveInside(rig != null ? rig.leftGlove : null, _circleL, radius * InsideForgiveness);
            _inR = GloveInside(rig != null ? rig.rightGlove : null, _circleR, radius * InsideForgiveness);
            match.AddRecovery((_inL ? 1 : 0) + (_inR ? 1 : 0), dt);
        }

        private float Radius() => UnityEngine.Screen.height * Mathf.Lerp(0.14f, 0.085f, match.RecoveryDifficulty);

        /// <summary>A glove counts as inside a bit beyond the drawn ring: tracking jitters and the view is blurry.</summary>
        private const float InsideForgiveness = 1.2f;

        private void BeginDown()
        {
            _downTime = 0f;
            _phase = 0f;
            _circlesActive = false;
            if (boxingCamera != null) boxingCamera.FallTarget = 1f;
            CreateGhost();
        }

        private void EndDown()
        {
            _circlesActive = false;
            _inL = _inR = false;
            if (boxingCamera != null) boxingCamera.FallTarget = 0f;
        }

        /// <summary>Circles go around where the gloves are now (after the fall has settled), so they are reachable.</summary>
        private void PlaceCircles()
        {
            var w = (float)UnityEngine.Screen.width;
            var h = (float)UnityEngine.Screen.height;
            var rig = player != null ? player.Character : null;
            var left = rig != null && TryScreen(rig.leftGlove, out var l) ? l : new Vector2(w * 0.35f, h * 0.6f);
            var right = rig != null && TryScreen(rig.rightGlove, out var r) ? r : new Vector2(w * 0.65f, h * 0.6f);
            _anchorL = new Vector2(Mathf.Clamp(left.x, w * 0.15f, w * 0.45f), Mathf.Clamp(left.y, h * 0.3f, h * 0.8f));
            _anchorR = new Vector2(Mathf.Clamp(right.x, w * 0.55f, w * 0.85f), Mathf.Clamp(right.y, h * 0.3f, h * 0.8f));
            _circleL = _anchorL;
            _circleR = _anchorR;
            _circlesActive = true;
            Debug.Log($"[Knockdown] Circles placed at left {_anchorL}, right {_anchorR} (screen {w}x{h}), radius {Radius():F0}px, " +
                      $"needs {match.RecoverySecondsNeeded:F1} s");
        }

        private bool TryScreen(Transform glove, out Vector2 gui)
        {
            gui = default;
            var camera = SceneCamera();
            if (glove == null || camera == null) return false;
            var p = camera.WorldToScreenPoint(glove.position);
            if (p.z < 0f) return false;
            gui = new Vector2(p.x, UnityEngine.Screen.height - p.y);
            return true;
        }

        private bool GloveInside(Transform glove, Vector2 center, float radius) =>
            TryScreen(glove, out var p) && (p - center).sqrMagnitude <= radius * radius;

        private Camera SceneCamera() => boxingCamera != null ? boxingCamera.GetComponent<Camera>() : Camera.main;

        // ---------- Dizzy picture ----------

        private void CreateGhost()
        {
            var main = SceneCamera();
            if (main == null || _ghost != null) return;
            var width = Mathf.Max(64, Mathf.RoundToInt(UnityEngine.Screen.width * blurResolution));
            var height = Mathf.Max(36, Mathf.RoundToInt(UnityEngine.Screen.height * blurResolution));
            _ghostTexture = new RenderTexture(width, height, 16) { filterMode = FilterMode.Bilinear };

            var go = new GameObject("Dizzy Camera");
            go.transform.SetParent(main.transform, false);
            _ghost = go.AddComponent<Camera>();
            _ghost.CopyFrom(main);
            _ghost.targetTexture = _ghostTexture;
            _ghost.depth = main.depth - 1f;
            var listener = go.GetComponent<AudioListener>();
            if (listener != null) Destroy(listener);
        }

        private void DestroyGhost()
        {
            if (_ghost != null) Destroy(_ghost.gameObject);
            _ghost = null;
            if (_ghostTexture != null)
            {
                _ghostTexture.Release();
                Destroy(_ghostTexture);
                _ghostTexture = null;
            }
        }

        private void OnGUI()
        {
            if (match == null || Event.current.type != EventType.Repaint || _intensity <= 0.01f) return;
            var w = (float)UnityEngine.Screen.width;
            var h = (float)UnityEngine.Screen.height;
            var saved = GUI.color;
            var time = Time.unscaledTime;

            // Blurry, doubled picture (behind the HUD).
            GUI.depth = 50;
            if (_ghostTexture != null)
            {
                GUI.color = new Color(1f, 1f, 1f, _intensity);
                GUI.DrawTexture(new Rect(0f, 0f, w, h), _ghostTexture, ScaleMode.StretchToFill, false);
                var offset = w * splitOffset * (0.7f + 0.3f * Mathf.Sin(time * 2.3f)) * _intensity;
                GUI.color = new Color(1f, 1f, 1f, 0.5f * _intensity);
                GUI.DrawTexture(new Rect(offset, 0f, w, h), _ghostTexture, ScaleMode.StretchToFill, false);
                GUI.DrawTexture(new Rect(-offset, 0f, w, h), _ghostTexture, ScaleMode.StretchToFill, false);
            }

            // Red edges, pulsing like a heartbeat.
            GUI.depth = 40;
            var beat = 0.8f + 0.2f * Mathf.Pow(Mathf.Max(0f, Mathf.Sin(time * 5f)), 3f);
            GUI.color = new Color(Red.r, Red.g, Red.b, Mathf.Clamp01(_intensity * beat));
            GUI.DrawTexture(new Rect(0f, 0f, w, h), _vignette, ScaleMode.StretchToFill, true);

            // Circles and the count.
            GUI.depth = 5;
            if (match.CurrentPhase == BoxingMatch.Phase.Knockdown && match.PlayerIsDown) DrawRecovery(w, h);
            GUI.color = saved;
        }

        private void DrawRecovery(float w, float h)
        {
            EnsureStyles();
            if (_circlesActive)
            {
                var radius = Radius();
                DrawCircle(_circleL, radius, _inL);
                DrawCircle(_circleR, radius, _inR);

                // The picture is blurry, so mark exactly where each glove is.
                var rig = player != null ? player.Character : null;
                if (rig != null)
                {
                    DrawGloveMarker(rig.leftGlove, _inL);
                    DrawGloveMarker(rig.rightGlove, _inR);
                }
            }

            // Progress bar and time left.
            var barW = w * 0.4f;
            var barH = Mathf.Max(14f, h * 0.035f);
            var bar = new Rect((w - barW) * 0.5f, h * 0.9f, barW, barH);
            GUI.color = new Color(0f, 0f, 0f, 0.7f);
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = Color.Lerp(new Color(1f, 0.6f, 0.2f), new Color(0.4f, 1f, 0.5f), match.RecoveryProgress);
            GUI.DrawTexture(new Rect(bar.x + 3f, bar.y + 3f, (bar.width - 6f) * match.RecoveryProgress, bar.height - 6f), Texture2D.whiteTexture);

            var seconds = Mathf.CeilToInt(Mathf.Max(0f, match.PhaseTimeLeft));
            _big.fontSize = Mathf.RoundToInt(h * 0.09f);
            _small.fontSize = Mathf.RoundToInt(h * 0.03f);
            Label(new Rect(0f, h * 0.06f, w, h * 0.12f), "GET UP!", _big, new Color(1f, 0.85f, 0.85f));
            Label(new Rect(0f, h * 0.18f, w, h * 0.08f), seconds.ToString(), _big, seconds <= 3 ? new Color(1f, 0.3f, 0.2f) : Color.white);
            var hint = _circlesActive ? "Put your gloves in the circles and keep them there" : "You're down...";
            Label(new Rect(0f, h * 0.85f, w, h * 0.05f), $"{hint}  ·  needs {match.RecoverySecondsNeeded:F1} s", _small, new Color(1f, 1f, 1f, 0.9f));
        }

        private void DrawGloveMarker(Transform glove, bool inside)
        {
            if (!TryScreen(glove, out var p)) return;
            var size = UnityEngine.Screen.height * 0.035f;
            GUI.color = inside ? new Color(0.4f, 1f, 0.5f, 1f) : new Color(1f, 1f, 1f, 0.95f);
            GUI.DrawTexture(new Rect(p.x - size * 0.5f, p.y - size * 0.5f, size, size), _disk, ScaleMode.StretchToFill, true);
            GUI.DrawTexture(new Rect(p.x - size * 0.25f, p.y - size * 0.25f, size * 0.5f, size * 0.5f), Texture2D.whiteTexture);
        }

        private void DrawCircle(Vector2 center, float radius, bool inside)
        {
            var pulse = 1f + 0.06f * Mathf.Sin(Time.unscaledTime * 8f);
            var size = radius * 2f * pulse;
            GUI.color = inside ? new Color(0.4f, 1f, 0.5f, 0.95f) : new Color(0.5f, 0.9f, 1f, 0.8f);
            GUI.DrawTexture(new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size), _disk, ScaleMode.StretchToFill, true);
        }

        private void EnsureStyles()
        {
            _big ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            _small ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
        }

        private static void Label(Rect rect, string text, GUIStyle style, Color color)
        {
            var saved = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.7f * color.a);
            GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), text, style);
            GUI.color = color;
            GUI.Label(rect, text, style);
            GUI.color = saved;
        }

        // ---------- Generated textures ----------

        /// <summary>Transparent in the middle, opaque at the edges.</summary>
        internal static Texture2D MakeVignette(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var dx = (x + 0.5f) / size * 2f - 1f;
                    var dy = (y + 0.5f) / size * 2f - 1f;
                    var distance = Mathf.Sqrt(dx * dx + dy * dy);
                    var alpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1.3f, distance)) * 0.85f;
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            texture.Apply();
            return texture;
        }

        /// <summary>A glowing ring with a faint filled middle (tinted with GUI.color).</summary>
        private static Texture2D MakeDisk(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var dx = (x + 0.5f) / size * 2f - 1f;
                    var dy = (y + 0.5f) / size * 2f - 1f;
                    var distance = Mathf.Sqrt(dx * dx + dy * dy);
                    var fill = distance < 1f ? 0.28f : 0f;
                    var ring = Mathf.Clamp01(1f - Mathf.Abs(distance - 0.9f) / 0.1f);
                    var glow = Mathf.Clamp01(1f - Mathf.Abs(distance - 0.9f) / 0.25f) * 0.4f;
                    var edge = Mathf.Clamp01((1.05f - distance) / 0.05f);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(Mathf.Max(fill, ring, glow)) * edge));
                }
            }
            texture.Apply();
            return texture;
        }
    }
}

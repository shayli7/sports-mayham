using System.Collections.Generic;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>Table tennis UI (IMGUI): scoreboard, serve hints, popups, menus and results.</summary>
    public sealed class TableTennisHud : MonoBehaviour
    {
        [SerializeField] private TableTennisMatch match;
        [SerializeField] private CalibrationController calibration;
        [SerializeField] private PlayerStrike strike;
        [SerializeField] private PlayerPaddle paddle;

        private readonly List<Popup> _popups = new List<Popup>();
        private GUIStyle _big, _medium, _small, _button, _popup;
        private Texture2D _white;

        private struct Popup
        {
            public string text;
            public Color color;
            public float age;
            public Vector2 position; // 0..1 screen, y down
        }

        private void Awake() => _white = Texture2D.whiteTexture;

        private void OnEnable()
        {
            if (match == null) return;
            match.ShotPlayed += OnShot;
            match.PointWon += OnPoint;
            match.TossMissed += OnTossMissed;
        }

        private void OnDisable()
        {
            if (match == null) return;
            match.ShotPlayed -= OnShot;
            match.PointWon -= OnPoint;
            match.TossMissed -= OnTossMissed;
        }

        private void OnShot(Side side, string label, Vector3 position)
        {
            if (side != Side.Player || label == null) return;
            var color = label == "PERFECT!" ? new Color(1f, 0.85f, 0.2f) : label == "GOOD" ? new Color(0.5f, 1f, 0.6f) : label == "WEAK" ? Color.white : new Color(1f, 0.5f, 0.4f);
            Add(label, color, 0.5f, 0.62f);
        }

        private void OnPoint(Side winner, TableTennisMatch.PointReason reason)
        {
            // The scoreboard and the big message show it; a short popup keeps the reason readable.
            _lastWinnerPlayer = winner == Side.Player;
            Add(Describe(winner, reason), winner == Side.Player ? new Color(0.5f, 1f, 0.6f) : new Color(1f, 0.55f, 0.45f), 0.5f, 0.48f);
        }

        private void OnTossMissed() => Add("Toss again!", new Color(1f, 0.85f, 0.2f), 0.5f, 0.5f);

        private static string Who(Side side) => side == Side.Player ? "You" : "ROBO";

        private static string Describe(Side winner, TableTennisMatch.PointReason reason)
        {
            var loser = winner.Other();
            switch (reason)
            {
                case TableTennisMatch.PointReason.Missed: return $"{Who(loser)} missed it";
                case TableTennisMatch.PointReason.Net: return $"{Who(loser)} hit the net";
                case TableTennisMatch.PointReason.Out: return $"{Who(loser)} hit it out";
                case TableTennisMatch.PointReason.Short: return $"{Who(loser)} landed it on their own side";
                default: return $"Two bounces on {(loser == Side.Player ? "your" : "ROBO's")} side";
            }
        }

        private void Add(string text, Color color, float x, float y) =>
            _popups.Add(new Popup { text = text, color = color, position = new Vector2(x, y) });

        private void Update()
        {
            for (var i = _popups.Count - 1; i >= 0; i--)
            {
                var p = _popups[i];
                p.age += Time.unscaledDeltaTime;
                if (p.age > 1.3f) _popups.RemoveAt(i);
                else _popups[i] = p;
            }
        }

        private void OnGUI()
        {
            if (match == null) return;
            EnsureStyles();
            var w = (float)UnityEngine.Screen.width;
            var h = (float)UnityEngine.Screen.height;

            if (match.CurrentPhase == TableTennisMatch.Phase.WaitingForCalibration) return; // calibration draws its own UI
            if (calibration != null && calibration.IsPaused) return;

            switch (match.CurrentPhase)
            {
                case TableTennisMatch.Phase.ChoosingDifficulty:
                    DrawDifficultyMenu(w, h);
                    return;
                case TableTennisMatch.Phase.MatchOver:
                    DrawScoreboard(w, h);
                    DrawResults(w, h);
                    return;
            }

            DrawScoreboard(w, h);

            switch (match.CurrentPhase)
            {
                case TableTennisMatch.Phase.Countdown:
                    var n = Mathf.CeilToInt(match.PhaseTimeLeft);
                    Center(n > 0 ? $"Get ready\n{n}" : "Play!", _big, h * 0.28f, Color.white);
                    var free = paddle != null && paddle.RightHanded ? "LEFT" : "RIGHT";
                    var hit = paddle != null && paddle.RightHanded ? "RIGHT" : "LEFT";
                    Center($"Serve: hold the ball in your {free} hand, toss it up, then swing your {hit} hand (the paddle) at it.\n" +
                           "Rally: swing the paddle through the ball after it bounces on your side.  Lean to reach wide balls.",
                        _small, h * 0.7f, new Color(1f, 1f, 1f, 0.85f));
                    break;

                case TableTennisMatch.Phase.Serving:
                    DrawServeHint(w, h);
                    break;

                case TableTennisMatch.Phase.PointOver:
                    var won = _lastWinnerPlayer;
                    Center(won ? "Point for you!" : "Point for ROBO", _big, h * 0.28f, won ? new Color(0.5f, 1f, 0.6f) : new Color(1f, 0.55f, 0.45f));
                    break;
            }

            DrawPopups(w, h);
        }

        private bool _lastWinnerPlayer;

        private void DrawServeHint(float w, float h)
        {
            if (match.Server == Side.Opponent)
            {
                Center("ROBO serves. Get ready to return it", _medium, h * 0.3f, Color.white);
                return;
            }

            var free = paddle != null && paddle.RightHanded ? "LEFT" : "RIGHT";
            var armed = strike != null && strike.TossArmed;
            Center(armed ? "Toss the ball up, then swing the paddle" : $"You serve: hold your {free} hand still with the ball", _medium, h * 0.3f,
                armed ? new Color(0.5f, 1f, 0.6f) : Color.white);

            if (match.TossHelpAvailable)
            {
                var bw = w * 0.22f;
                var bh = h * 0.1f;
                if (GUI.Button(new Rect((w - bw) * 0.5f, h * 0.45f, bw, bh), "Toss for me", _button)) match.TossForMe();
            }
        }

        private void DrawScoreboard(float w, float h)
        {
            var top = 16f + h * 0.08f; // below the performance counter
            var boxW = w * 0.34f;
            var boxH = _big.fontSize * 1.6f;
            var rect = new Rect((w - boxW) * 0.5f, top, boxW, boxH);
            DrawRect(rect, new Color(0f, 0f, 0f, 0.6f));

            var serverDot = "●";
            var left = $"YOU {(match.Server == Side.Player && ServingShown ? serverDot : "")}";
            var right = $"{(match.Server == Side.Opponent && ServingShown ? serverDot : "")} ROBO";
            Label(new Rect(rect.x, rect.y, boxW * 0.32f, boxH), left, _medium, new Color(0.45f, 0.75f, 1f));
            Label(new Rect(rect.x + boxW * 0.32f, rect.y, boxW * 0.36f, boxH), $"{match.PlayerScore} : {match.OpponentScore}", _big, Color.white);
            Label(new Rect(rect.x + boxW * 0.68f, rect.y, boxW * 0.32f, boxH), right, _medium, new Color(0.8f, 0.5f, 1f));

            var note = ScoreNote();
            if (note != null) Label(new Rect(rect.x, rect.yMax, boxW, _small.fontSize * 1.6f), note, _small, new Color(1f, 0.85f, 0.2f));
            else Label(new Rect(rect.x, rect.yMax, boxW, _small.fontSize * 1.6f), $"First to {match.PointsToWin}", _small, new Color(1f, 1f, 1f, 0.6f));
        }

        private bool ServingShown => match.CurrentPhase == TableTennisMatch.Phase.Serving || match.CurrentPhase == TableTennisMatch.Phase.Rally;

        private string ScoreNote()
        {
            var a = match.PlayerScore;
            var b = match.OpponentScore;
            var near = match.PointsToWin - 1;
            if (a >= near && b >= near) return a == b ? "Deuce" : (a > b ? "Match point: you" : "Match point: ROBO");
            if (a >= near) return "Match point: you";
            if (b >= near) return "Match point: ROBO";
            return null;
        }

        private void DrawPopups(float w, float h)
        {
            foreach (var p in _popups)
            {
                var color = p.color;
                color.a = 1f - Mathf.Clamp01((p.age - 0.8f) / 0.5f);
                var size = _popup.CalcSize(new GUIContent(p.text));
                var x = Mathf.Clamp(p.position.x * w - size.x * 0.5f, 8f, Mathf.Max(8f, w - size.x - 8f));
                var y = (p.position.y - p.age * 0.05f) * h;
                Label(new Rect(x, y, size.x + 4f, size.y), p.text, _popup, color);
            }
        }

        private void DrawDifficultyMenu(float w, float h)
        {
            DrawRect(new Rect(0, 0, w, h), new Color(0f, 0f, 0f, 0.45f));
            Center("TABLE TENNIS", _big, h * 0.18f, Color.white);
            Center("Choose your opponent", _medium, h * 0.32f, Color.white);

            var bw = w * 0.22f;
            var bh = h * 0.13f;
            var y = h * 0.45f;
            var gap = w * 0.03f;
            var x = (w - (bw * 3f + gap * 2f)) * 0.5f;
            if (GUI.Button(new Rect(x, y, bw, bh), "Easy", _button)) match.StartMatch(Difficulty.Easy);
            if (GUI.Button(new Rect(x + bw + gap, y, bw, bh), "Normal", _button)) match.StartMatch(Difficulty.Normal);
            if (GUI.Button(new Rect(x + (bw + gap) * 2f, y, bw, bh), "Hard", _button)) match.StartMatch(Difficulty.Hard);
        }

        private void DrawResults(float w, float h)
        {
            DrawRect(new Rect(0, 0, w, h), new Color(0f, 0f, 0f, 0.55f));
            var won = match.PlayerWon;
            Center(won ? "YOU WIN!" : "ROBO WINS", _big, h * 0.14f, won ? new Color(1f, 0.85f, 0.2f) : Color.white);
            Center($"{match.PlayerScore} : {match.OpponentScore}", _medium, h * 0.27f, Color.white);

            var s = match.Stats;
            Center($"Your hits: {s.playerHits}    Perfect hits: {s.perfectHits}\n" +
                   $"Longest rally: {s.longestRally} hits    Your errors: {s.playerErrors}",
                _small, h * 0.38f, Color.white);

            var bw = w * 0.25f;
            var bh = h * 0.12f;
            if (GUI.Button(new Rect((w - bw) * 0.5f, h * 0.66f, bw, bh), "Rematch", _button)) match.Rematch();
        }

        // ---------- Helpers ----------

        private void EnsureStyles()
        {
            var size = Mathf.Max(14, Mathf.RoundToInt(UnityEngine.Screen.height * 0.035f));
            _big ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = true };
            _medium ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = true };
            _small ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
            _button ??= new GUIStyle(GUI.skin.button);
            _popup ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = false, clipping = TextClipping.Overflow };
            _big.fontSize = size * 2;
            _medium.fontSize = Mathf.RoundToInt(size * 1.1f);
            _small.fontSize = Mathf.RoundToInt(size * 0.75f);
            _button.fontSize = Mathf.RoundToInt(size * 1.1f);
            _popup.fontSize = Mathf.RoundToInt(size * 1.1f);
        }

        private void Center(string text, GUIStyle style, float y, Color color)
        {
            var w = (float)UnityEngine.Screen.width;
            var height = style.fontSize * (text.Split('\n').Length + 1) * 1.3f;
            Label(new Rect(w * 0.1f, y, w * 0.8f, height), text, style, color);
        }

        private static void Label(Rect rect, string text, GUIStyle style, Color color)
        {
            // Drop shadow for readability over the 3D scene.
            var previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, color.a * 0.8f);
            GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), text, style);
            GUI.color = color;
            GUI.Label(rect, text, style);
            GUI.color = previous;
        }

        private void DrawRect(Rect rect, Color color)
        {
            var previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _white);
            GUI.color = previous;
        }
    }
}

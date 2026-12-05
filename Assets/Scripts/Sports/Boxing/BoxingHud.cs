using System.Collections.Generic;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>Boxing UI (IMGUI): health bars, round timer, attack warnings, hit popups, menus.</summary>
    public sealed class BoxingHud : MonoBehaviour
    {
        [SerializeField] private BoxingMatch match;
        [SerializeField] private BoxingFeel feel;
        [SerializeField] private CalibrationController calibration;
        [Tooltip("Show BLOCK / DODGE hints while the opponent winds up.")]
        [SerializeField] private bool showDefenseHints = true;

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

        [Header("Screen cues")]
        [Tooltip("Red screen edges start below this fraction of health.")]
        [Range(0.05f, 0.8f)] [SerializeField] private float lowHealthStart = 0.35f;
        [Tooltip("How strongly the screen grays out when stamina is empty (0..1).")]
        [Range(0f, 0.8f)] [SerializeField] private float grayMaxAlpha = 0.5f;

        private Texture2D _vignette;
        private float _lowHealthCue, _tiredCue; // 0..1, smoothed

        private void Awake()
        {
            _white = Texture2D.whiteTexture;
            _vignette = KnockdownRecovery.MakeVignette(128);
        }

        private void OnEnable()
        {
            if (match == null) return;
            match.PlayerPunchResolved += OnPunch;
            match.OpponentAttackResolved += OnAttack;
            match.Knockdown += OnKnockdown;
            match.BlockBroken += OnBlockBroken;
            match.PlayerCaughtWinding += OnCaughtWinding;
        }

        private void OnDisable()
        {
            if (match == null) return;
            match.PlayerPunchResolved -= OnPunch;
            match.OpponentAttackResolved -= OnAttack;
            match.Knockdown -= OnKnockdown;
            match.BlockBroken -= OnBlockBroken;
            match.PlayerCaughtWinding -= OnCaughtWinding;
        }

        private void OnPunch(Punch punch, HitResult result)
        {
            var x = punch.hand == Hand.Left ? 0.38f : 0.62f;
            switch (result.outcome)
            {
                case HitOutcome.Missed: Add("MISS", new Color(1f, 1f, 1f, 0.7f), x, 0.45f); break;
                case HitOutcome.Blocked: Add("BLOCKED", Color.gray, x, 0.42f); break;
                case HitOutcome.Hit:
                    if (result.damage >= 9f) Add($"HEAVY {punch.Name.ToUpper()}!  {result.damage:F0}  ({punch.force:F0} N)", new Color(1f, 0.6f, 0.15f), x, 0.38f);
                    else Add($"{punch.Name.ToUpper()}  {result.damage:F0}  ({punch.force:F0} N)", Color.white, x, 0.38f);
                    break;
                case HitOutcome.Counter: Add($"COUNTER!  {result.damage:F0}  ({punch.force:F0} N)", new Color(1f, 0.85f, 0.2f), x, 0.34f); break;
                case HitOutcome.Interrupt: Add($"INTERRUPTED!  {result.damage:F0}  ({punch.force:F0} N)", new Color(0.4f, 1f, 0.5f), x, 0.34f); break;
            }
        }

        private void OnAttack(OpponentAttack attack, BoxingMatch.DefenseOutcome outcome, float damage)
        {
            switch (outcome)
            {
                case BoxingMatch.DefenseOutcome.Dodged: Add("DODGED!", new Color(0.4f, 0.9f, 1f), 0.5f, 0.6f); break;
                case BoxingMatch.DefenseOutcome.Blocked: Add(damage >= 0.5f ? $"BLOCKED  -{damage:F0}" : "BLOCKED!", new Color(0.4f, 0.9f, 1f), 0.5f, 0.6f); break;
                case BoxingMatch.DefenseOutcome.PartialBlock: Add($"PARTIAL BLOCK  -{damage:F0}", new Color(1f, 0.75f, 0.3f), 0.5f, 0.6f); break;
                case BoxingMatch.DefenseOutcome.Hit: Add($"OUCH  -{damage:F0}", new Color(1f, 0.3f, 0.3f), 0.5f, 0.6f); break;
            }
        }

        private void OnCaughtWinding() => Add("CAUGHT MID-PUNCH!", new Color(1f, 0.3f, 0.3f), 0.5f, 0.55f);

        private void OnBlockBroken(Hand hand) =>
            Add((hand == Hand.Left ? "LEFT" : "RIGHT") + " BLOCK BROKEN!", new Color(1f, 0.3f, 0.3f), 0.5f, 0.45f);

        private void OnKnockdown(bool opponentDown) =>
            Add(opponentDown ? "KNOCKDOWN!" : "YOU'RE DOWN!", opponentDown ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 0.3f, 0.3f), 0.5f, 0.3f);

        private void Add(string text, Color color, float x, float y) =>
            _popups.Add(new Popup { text = text, color = color, position = new Vector2(x, y) });

        private void Update()
        {
            // Visual cues: red screen edges when health is low, a grayer screen when the arms are tired.
            var fighting = match != null && !match.PlayerIsDown &&
                           (match.CurrentPhase == BoxingMatch.Phase.Fighting || match.CurrentPhase == BoxingMatch.Phase.Countdown);
            var healthFraction = match != null ? match.PlayerHealth / Mathf.Max(match.MaxHealth, 1f) : 1f;
            var lowHealth = fighting ? Mathf.InverseLerp(lowHealthStart, 0.05f, healthFraction) : 0f;
            var tired = 0f;
            if (fighting && match.Stamina != null)
            {
                var stamina = match.Stamina;
                tired = Mathf.InverseLerp(stamina.tiredThreshold, 0f, stamina.Value);
            }
            _lowHealthCue = Mathf.MoveTowards(_lowHealthCue, lowHealth, Time.unscaledDeltaTime * 2f);
            _tiredCue = Mathf.MoveTowards(_tiredCue, tired, Time.unscaledDeltaTime * 1.5f);

            for (var i = _popups.Count - 1; i >= 0; i--)
            {
                var p = _popups[i];
                p.age += Time.unscaledDeltaTime;
                if (p.age > 1.1f) _popups.RemoveAt(i);
                else _popups[i] = p;
            }
        }

        private void OnGUI()
        {
            if (match == null) return;
            EnsureStyles();
            var w = (float)UnityEngine.Screen.width;
            var h = (float)UnityEngine.Screen.height;

            DrawCues(w, h);
            if (feel != null && feel.DamageFlash > 0f) DrawRect(new Rect(0, 0, w, h), new Color(1f, 0f, 0f, 0.35f * feel.DamageFlash));

            // Calibration draws its own UI until it's done.
            if (match.CurrentPhase == BoxingMatch.Phase.WaitingForCalibration) return;
            if (calibration != null && calibration.IsPaused) return;

            switch (match.CurrentPhase)
            {
                case BoxingMatch.Phase.ChoosingDifficulty:
                    DrawDifficultyMenu(w, h);
                    return;
                case BoxingMatch.Phase.MatchOver:
                    DrawBars(w, h);
                    DrawResults(w, h);
                    return;
            }

            DrawBars(w, h);

            switch (match.CurrentPhase)
            {
                case BoxingMatch.Phase.Countdown:
                    var n = Mathf.CeilToInt(match.PhaseTimeLeft);
                    Center(n > 0 ? $"Round {match.Round}\n{n}" : "FIGHT!", _big, h * 0.3f, Color.white);
                    if (match.LastScorecard != null) DrawScorecards(w, h, h * 0.52f); // the last round's scores stay up during the countdown
                    else DrawHowTo(w, h);
                    break;
                case BoxingMatch.Phase.Fighting:
                    DrawWarning();
                    if (match.PlayerStunned) Center("STUNNED!", _big, UnityEngine.Screen.height * 0.45f, new Color(1f, 0.3f, 0.3f));
                    DrawGuardIndicator(w, h);
                    break;
                case BoxingMatch.Phase.Knockdown:
                    // The player's own count is drawn by KnockdownRecovery (circles and timer).
                    if (!match.PlayerIsDown)
                    {
                        var count = Mathf.Clamp(Mathf.CeilToInt((1f - match.PhaseTimeLeft / match.OpponentCountSeconds) * 10f), 1, 10);
                        Center($"Knockdown!\n{count}", _big, h * 0.3f, new Color(1f, 0.85f, 0.2f));
                    }
                    break;
                case BoxingMatch.Phase.RoundBreak:
                    Center($"End of round {match.Round - 1}\nNext round in {Mathf.CeilToInt(match.PhaseTimeLeft)}", _medium, h * 0.2f, Color.white);
                    DrawScorecards(w, h, h * 0.4f);
                    break;
            }

            foreach (var p in _popups)
            {
                var color = p.color;
                color.a = 1f - Mathf.Clamp01((p.age - 0.6f) / 0.5f);
                // One line, sized to the text (no wrapping, so nothing gets cut off) and kept inside the screen.
                var size = _popup.CalcSize(new GUIContent(p.text));
                var x = Mathf.Clamp(p.position.x * w - size.x * 0.5f, 8f, Mathf.Max(8f, w - size.x - 8f));
                var y = (p.position.y - p.age * 0.06f) * h;
                Label(new Rect(x, y, size.x + 4f, size.y), p.text, _popup, color);
            }
        }

        private void DrawBars(float w, float h)
        {
            var barW = w * 0.34f;
            var barH = Mathf.Max(14f, h * 0.035f);
            var top = 16f + h * 0.08f; // below the performance counter
            DrawBar(new Rect(24f, top, barW, barH), match.PlayerHealth / match.MaxHealth, new Color(0.3f, 0.7f, 1f), "YOU", false);
            DrawBar(new Rect(w - 24f - barW, top, barW, barH), match.OpponentHealth / match.MaxHealth, new Color(0.75f, 0.35f, 1f), "ROBO", true);

            var stamina = match.Stamina;
            var staminaColor = stamina.IsEmpty ? new Color(1f, 0.3f, 0.2f) : stamina.IsTired ? new Color(1f, 0.75f, 0.2f) : new Color(0.4f, 0.9f, 0.4f);
            var staminaLabel = stamina.IsEmpty ? "STAMINA: EXHAUSTED (no damage)" : stamina.IsTired ? "STAMINA: TIRED (-20% damage)" : "STAMINA";
            DrawBar(new Rect(24f, top + barH * 2.6f, barW * 0.7f, barH * 0.6f), stamina.Value, staminaColor, staminaLabel, false);

            DrawBar(new Rect(24f, top + barH * 4f, barW * 0.35f, barH * 0.6f), match.BlockOf(Hand.Left).Fraction, BlockColor(match.BlockOf(Hand.Left)), BlockLabel("L BLOCK", match.BlockOf(Hand.Left)), false);
            DrawBar(new Rect(24f + barW * 0.4f, top + barH * 4f, barW * 0.35f, barH * 0.6f), match.BlockOf(Hand.Right).Fraction, BlockColor(match.BlockOf(Hand.Right)), BlockLabel("R BLOCK", match.BlockOf(Hand.Right)), false);

            var time = Mathf.Max(0f, match.RoundTimeLeft);
            Label(new Rect(w * 0.5f - 150f, top - barH * 0.4f, 300f, barH * 2f),
                $"R{match.Round}/{match.Rounds}  {Mathf.FloorToInt(time / 60f)}:{Mathf.FloorToInt(time % 60f):00}", _medium, Color.white);
        }

        private static Color BlockColor(BlockDurability b) =>
            b.IsBroken ? new Color(1f, 0.3f, 0.2f) : b.IsWorn ? new Color(1f, 0.75f, 0.2f) : new Color(0.4f, 0.8f, 1f);

        private static string BlockLabel(string name, BlockDurability b) => b.IsBroken ? name + " BROKEN" : name;

        private void DrawBar(Rect rect, float fill, Color color, string label, bool rightAligned)
        {
            DrawRect(rect, new Color(0f, 0f, 0f, 0.6f));
            var inner = new Rect(rect.x + 3f, rect.y + 3f, (rect.width - 6f) * Mathf.Clamp01(fill), rect.height - 6f);
            if (rightAligned) inner.x = rect.xMax - 3f - inner.width;
            DrawRect(inner, fill < 0.25f ? new Color(1f, 0.3f, 0.2f) : color);
            Label(new Rect(rect.x, rect.yMax, rect.width, _small.fontSize * 1.6f), label, _small, Color.white);
        }

        private void DrawWarning()
        {
            var opponent = match.Opponent;
            if (opponent == null || opponent.CurrentState != BoxingOpponent.State.WindUp) return;

            var camera = Camera.main;
            if (camera == null) return;
            var screen = camera.WorldToScreenPoint(opponent.HeadPosition + Vector3.up * 0.35f);
            if (screen.z < 0f) return;

            var pulse = 0.6f + 0.4f * Mathf.Sin(Time.unscaledTime * 20f);
            var color = Color.Lerp(new Color(1f, 0.8f, 0.2f), new Color(1f, 0.2f, 0.1f), opponent.WindUpProgress);
            color.a = pulse;
            var size = _big.fontSize * 1.5f;
            Label(new Rect(screen.x - size, UnityEngine.Screen.height - screen.y - size, size * 2f, size * 2f), "!", _big, color);

            if (showDefenseHints)
            {
                var defense = match.Defense;
                var height = opponent.PendingHeight;
                var ready = defense != null && (defense.IsGuarding(Hand.Left, height) || defense.IsGuarding(Hand.Right, height) ||
                                                defense.CurrentDodge != Dodge.None);
                var hint = height == GuardHeight.Low ? "BODY SHOT: BLOCK LOW (hands at your belly) or DODGE!" : "HEAD SHOT: BLOCK HIGH (hands at your face) or DODGE!";
                Center(ready ? "Good!" : hint, _medium,
                    UnityEngine.Screen.height * 0.72f, ready ? new Color(0.4f, 1f, 0.5f) : new Color(1f, 0.85f, 0.2f));
            }
        }

        /// <summary>Two boxes at the bottom: lit when the game sees that hand guarding.</summary>
        private void DrawGuardIndicator(float w, float h)
        {
            var defense = match.Defense;
            if (defense == null) return;
            var size = Mathf.Max(18f, h * 0.045f);
            var y = h - size - 16f;
            var x = w * 0.5f;
            var on = new Color(0.45f, 1f, 1f, 0.95f);
            var off = new Color(1f, 1f, 1f, 0.2f);
            var low = new Color(1f, 0.7f, 0.25f, 0.95f);
            DrawRect(new Rect(x - size * 1.15f, y, size, size), defense.LeftGuard ? on : defense.LeftLowGuard ? low : off);
            DrawRect(new Rect(x + size * 0.15f, y, size, size), defense.RightGuard ? on : defense.RightLowGuard ? low : off);
            var high = defense.Stance != GuardStance.Open;
            var lowGuard = defense.LowStance != GuardStance.Open;
            Label(new Rect(x - size * 4f, y - size * 0.9f, size * 8f, size * 0.9f),
                high && lowGuard ? "GUARD HIGH + LOW" : high ? "GUARD HIGH" : lowGuard ? "GUARD LOW" : "GUARD", _small,
                high ? on : lowGuard ? low : new Color(1f, 1f, 1f, 0.5f));
        }

        /// <summary>Red screen edges (pulsing faster as health drops) and a gray veil when stamina is low.</summary>
        private void DrawCues(float w, float h)
        {
            if (_tiredCue > 0.01f)
            {
                // A translucent gray over the picture takes the color and contrast out of it.
                DrawRect(new Rect(0f, 0f, w, h), new Color(0.5f, 0.5f, 0.52f, grayMaxAlpha * _tiredCue));
            }
            if (_lowHealthCue > 0.01f)
            {
                var beatSpeed = Mathf.Lerp(4f, 9f, _lowHealthCue);
                var beat = 0.75f + 0.25f * Mathf.Pow(Mathf.Max(0f, Mathf.Sin(Time.unscaledTime * beatSpeed)), 2f);
                var saved = GUI.color;
                GUI.color = new Color(0.9f, 0.05f, 0.05f, Mathf.Clamp01(_lowHealthCue * beat));
                GUI.DrawTexture(new Rect(0f, 0f, w, h), _vignette, ScaleMode.StretchToFill, true);
                GUI.color = saved;
            }
        }

        /// <summary>The three judges' cards: this round's score and each judge's running total.</summary>
        private void DrawScorecards(float w, float h, float top)
        {
            var card = match.LastScorecard;
            if (card == null) return;
            var row = Mathf.Max(20f, h * 0.05f);
            var panelW = w * 0.56f;
            var left = (w - panelW) * 0.5f;
            DrawRect(new Rect(left, top, panelW, row * 5.4f), new Color(0f, 0f, 0f, 0.6f));

            var col = panelW / 4f;
            Label(new Rect(left, top + row * 0.1f, panelW, row), $"JUDGES' SCORES - ROUND {card.round}", _small, new Color(1f, 0.85f, 0.2f));
            var heading = top + row * 1.1f;
            Label(new Rect(left + col, heading, col, row), "YOU", _small, new Color(0.4f, 0.8f, 1f));
            Label(new Rect(left + col * 2f, heading, col, row), "ROBO", _small, new Color(0.8f, 0.5f, 1f));
            Label(new Rect(left + col * 3f, heading, col, row), "TOTAL", _small, new Color(1f, 1f, 1f, 0.7f));
            for (var judge = 0; judge < BoxingJudges.Count; judge++)
            {
                var y = top + row * (2.2f + judge * 1.05f);
                var score = card.judges[judge];
                BoxingJudges.Total(match.Scorecards, judge, out var totalP, out var totalO);
                var win = new Color(0.5f, 1f, 0.5f);
                var rest = new Color(1f, 1f, 1f, 0.85f);
                Label(new Rect(left, y, col, row), BoxingJudges.Names[judge], _small, rest);
                Label(new Rect(left + col, y, col, row), score.player.ToString(), _small, score.player > score.opponent ? win : rest);
                Label(new Rect(left + col * 2f, y, col, row), score.opponent.ToString(), _small, score.opponent > score.player ? win : rest);
                Label(new Rect(left + col * 3f, y, col, row), $"{totalP} - {totalO}", _small, totalP > totalO ? win : totalO > totalP ? new Color(1f, 0.55f, 0.5f) : rest);
            }
        }

        private void DrawHowTo(float w, float h)
        {
            Center("Punch: jab, cross, hooks, uppercuts  ·  Block: hands up at your face (head shots) or at your belly (body shots)  ·  Dodge: step aside or duck\n" +
                   "Hit the robot right after it attacks for a COUNTER", _small, h * 0.68f, new Color(1f, 1f, 1f, 0.85f));
        }

        private void DrawDifficultyMenu(float w, float h)
        {
            DrawRect(new Rect(0, 0, w, h), new Color(0f, 0f, 0f, 0.45f));
            Center("BOXING", _big, h * 0.18f, Color.white);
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
            var title = match.MatchResult == BoxingMatch.Result.Win ? "YOU WIN!" : match.MatchResult == BoxingMatch.Result.Loss ? "YOU LOSE" : "DRAW";
            var color = match.MatchResult == BoxingMatch.Result.Win ? new Color(1f, 0.85f, 0.2f) : Color.white;
            Center(title, _big, h * 0.12f, color);
            var ending = match.Ending == BoxingMatch.KnockoutType.TKO ? "TKO  ·  " :
                         match.Ending == BoxingMatch.KnockoutType.PowerKO ? "KO  ·  " :
                         match.Ending == BoxingMatch.KnockoutType.CountOut ? "KO (count)  ·  " : "";
            Center(ending + match.ResultReason, _medium, h * 0.25f, Color.white);

            var s = match.Stats;
            Center($"Punches thrown: {s.punchesThrown}    Landed: {s.punchesLanded}    Missed: {s.punchesMissed}    Accuracy: {s.Accuracy:P0}\n" +
                   $"Counters: {s.counters}    Blocked by robot: {s.punchesBlockedByOpponent}\n" +
                   $"Your blocks: {s.blocks} clean, {s.partialBlocks} partial    Dodges: {s.dodges}    Times hit: {s.timesHit}\n" +
                   $"Knockdowns: {s.knockdownsScored} scored, {s.knockdownsTaken} taken",
                _small, h * 0.36f, Color.white);

            if (match.Scorecards.Count > 0 && match.Decision.HasValue)
            {
                var lines = new System.Text.StringBuilder();
                for (var judge = 0; judge < BoxingJudges.Count; judge++)
                {
                    BoxingJudges.Total(match.Scorecards, judge, out var p, out var o);
                    lines.Append($"{BoxingJudges.Names[judge]}: {p} - {o}  ({(p > o ? "you" : o > p ? "robo" : "even")})");
                    if (judge < BoxingJudges.Count - 1) lines.Append("    ");
                }
                Center(lines.ToString(), _small, h * 0.55f, new Color(1f, 1f, 1f, 0.9f));
            }

            var bw = w * 0.25f;
            var bh = h * 0.12f;
            if (GUI.Button(new Rect((w - bw) * 0.5f, h * 0.68f, bw, bh), "Rematch", _button)) match.Rematch();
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
            _popup.fontSize = Mathf.RoundToInt(size * 1.0f);
            _small.fontSize = Mathf.RoundToInt(size * 0.75f);
            _button.fontSize = Mathf.RoundToInt(size * 1.1f);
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

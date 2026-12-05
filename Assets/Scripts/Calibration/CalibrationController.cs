using System;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Calibration
{
    /// <summary>
    /// Calibration flow and the tracking-lost pause.
    ///
    /// 1. Framing: stand inside the guide box (distance, centering, lighting, hands visible).
    /// 2. T-pose: hold both arms out to measure arm and shoulder size.
    /// 3. Punch: reach one arm straight at the screen to measure how short a bone looks when it points at the camera.
    /// 4. Playing: if the player leaves the frame, the game pauses (Time.timeScale = 0) until they return.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class CalibrationController : MonoBehaviour
    {
        public enum State { Framing, TPose, Punch, Playing }

        [SerializeField] private PoseTracker tracker;
        [Tooltip("Tells calibration when the light is too dim. Found or added automatically when empty.")]
        [SerializeField] private LightMeter lightMeter;
        [Tooltip("Checks the player's face is in the picture. Found or added automatically when empty.")]
        [SerializeField] private PlayerPresence presence;
        [Tooltip("When the player leaves the picture during a match, the game stops, and once they are back they recalibrate before it continues. " +
                 "Outside a match (e.g. while choosing the difficulty) leaving the picture does nothing.")]
        [SerializeField] private bool recalibrateAfterFaceLoss = true;
        [Tooltip("The 'make a T' step measures your arms and is only needed once. Later recalibrations (after leaving the picture, or the " +
                 "Recalibrate button) only ask you to get back in position, so play keeps flowing. Turn off to measure every time.")]
        [SerializeField] private bool tPoseOnlyFirstTime = true;
        [Tooltip("Skip calibration on start when this device already has a saved calibration.")]
        [SerializeField] private bool useSavedCalibration = true;
        [SerializeField] private BodyChecks.Limits limits = new BodyChecks.Limits();

        [Header("Timing (seconds)")]
        [SerializeField] private float framingHoldTime = 1.5f;
        [SerializeField] private float tPoseHoldTime = 1.2f;
        [Tooltip("How long one arm must be held pointing at the screen.")]
        [SerializeField] private float punchHoldTime = 0.8f;
        [Tooltip("Both arm bones must look shorter than this fraction of their side-on length to count as pointing at the screen.")]
        [Range(0.2f, 0.9f)] [SerializeField] private float punchMaxRatio = 0.6f;
        [Tooltip("How long tracking must be lost before the game pauses (short glitches are ignored).")]
        [SerializeField] private float pauseAfter = 0.5f;
        [Tooltip("Seconds from the moment the player's face leaves the picture until the game stops. This includes the face check's own " +
                 "forgiveness (Grace Seconds on Player Presence), so the game stops this long after the face is really gone.")]
        [SerializeField] private float faceLossGrace = 4f;
        [Tooltip("Only recalibrate after a lost face if the player was away at least this long (seconds since the game stopped). " +
                 "A shorter absence just resumes: the player has probably not moved.")]
        [SerializeField] private float recalibrateIfAwayFor = 5f;
        [Tooltip("How long tracking must be good again before the game resumes.")]
        [SerializeField] private float resumeAfter = 1f;

        [Header("Pause")]
        [Tooltip("Set Time.timeScale to 0 while paused. Turn off if gameplay handles IsPaused itself.")]
        [SerializeField] private bool freezeTimeWhenPaused = true;

        public State CurrentState { get; private set; } = State.Framing;
        public bool IsPaused { get; private set; }
        public FramingIssue CurrentIssue { get; private set; } = FramingIssue.NoPerson;

        /// <summary>The light level from the <see cref="LightMeter"/> (Unknown when there is none).</summary>
        public LightLevel Light => lightMeter != null ? lightMeter.Level : LightLevel.Unknown;

        /// <summary>Why the player's face isn't counted as in the picture (None when it is, or when the face check is off).</summary>
        private FramingIssue PresenceIssue => presence != null ? presence.Issue : FramingIssue.None;

        private static bool IsFaceIssue(FramingIssue issue) => issue == FramingIssue.FaceNotFound || issue == FramingIssue.FaceCutOff;

        /// <summary>
        /// Whether a match is running. The game sets this: leaving the picture only stops the game and asks for a recalibration
        /// while it is true (not while choosing the difficulty, for example). Games that never set it behave as if always in a match.
        /// </summary>
        public bool GameInProgress { get; set; } = true;

        /// <summary>True while the game is stopped because the player left the picture.</summary>
        public bool PausedForFace => IsPaused && _faceLost;

        private bool _faceLost;
        private float _faceLostSeconds;
        private bool _includeTPose = true;

        // While getting in position we also note where the player stands (used when the T-pose is skipped).
        private int _frameSamples;
        private Vector2 _frameCenter;
        private float _frameWidth;

        private bool LightBlocks => Light == LightLevel.Dim || Light == LightLevel.TooDark;

        public event Action CalibrationCompleted;
        public event Action<bool> PausedChanged;

        private float _holdTimer;
        private float _issueTimer;
        private float _goodTimer;

        // T-pose measurement accumulators.
        private int _samples;
        private float _sumShoulder, _sumUpper, _sumFore, _sumScreenWidth, _sumUpperRatio, _sumForeRatio;
        private int _ratioSamples;
        private Vector2 _sumScreenCenter;

        // Punch-step measurement: the T-pose result waits here until this step is done (or skipped).
        private PlayerCalibration _pending;
        private int _punchSamples;
        private float _sumPunchUpper, _sumPunchFore;

        private Texture2D _white;
        private GUIStyle _titleStyle, _textStyle, _buttonStyle, _smallStyle;

        private void Start()
        {
            _white = Texture2D.whiteTexture;
            if (lightMeter == null) lightMeter = GetComponent<LightMeter>();
            if (lightMeter == null && tracker != null)
            {
                // Scenes built before the light meter existed: add it here so they work without being rebuilt.
                lightMeter = tracker.gameObject.AddComponent<LightMeter>();
                lightMeter.Initialize(tracker);
            }
            if (presence == null) presence = GetComponent<PlayerPresence>();
            if (presence == null && tracker != null)
            {
                presence = tracker.gameObject.AddComponent<PlayerPresence>();
                presence.Initialize(tracker);
            }
            if (useSavedCalibration && PlayerCalibration.Current.isCalibrated)
            {
                EnterPlaying();
            }
            else
            {
                BeginCalibration();
                _includeTPose = true; // starting without a saved calibration (or asked to calibrate at start): measure the arms
            }
        }

        public void BeginCalibration()
        {
            // Recalibrating in the middle of a game keeps the game frozen until it is done.
            SetPaused(CurrentState == State.Playing);
            CurrentState = State.Framing;
            _holdTimer = 0f;
            _pending = null;
            _faceLost = false;

            // The arms only need measuring once; after that, getting back in position is enough.
            _includeTPose = !tPoseOnlyFirstTime || !PlayerCalibration.Current.isCalibrated;
            ResetFramingSamples();
        }

        private void Update()
        {
            if (tracker == null) return;
            var dt = Time.unscaledDeltaTime;
            var light = Light;

            var pose = tracker.Current;
            switch (CurrentState)
            {
                case State.Framing:
                    CurrentIssue = BodyChecks.CheckFraming(pose, limits, light);
                    // The face check comes before the body checks (but after the light, which it depends on).
                    if (PresenceIssue != FramingIssue.None && CurrentIssue != FramingIssue.TooDim && CurrentIssue != FramingIssue.TooDark)
                    {
                        CurrentIssue = PresenceIssue;
                    }
                    if (CurrentIssue == FramingIssue.None)
                    {
                        _holdTimer += dt;
                        _frameSamples++;
                        _frameCenter += BodyChecks.ShoulderCenter(pose);
                        _frameWidth += BodyChecks.ScreenShoulderWidth(pose);
                    }
                    else
                    {
                        _holdTimer = 0f;
                        ResetFramingSamples();
                    }

                    if (_holdTimer >= framingHoldTime)
                    {
                        if (_includeTPose)
                        {
                            CurrentState = State.TPose;
                            _holdTimer = 0f;
                            ResetSamples();
                        }
                        else
                        {
                            FinishQuickRecalibration();
                        }
                    }
                    break;

                case State.TPose:
                    CurrentIssue = light == LightLevel.Dim ? FramingIssue.TooDim : BodyChecks.CheckTracking(pose, limits, light);
                    if (CurrentIssue == FramingIssue.None) CurrentIssue = PresenceIssue;
                    if (CurrentIssue == FramingIssue.None && BodyChecks.IsTPose(pose, limits.minVisibility))
                    {
                        _holdTimer += dt;
                        AddSample(pose);
                        if (_holdTimer >= tPoseHoldTime) FinishCalibration();
                    }
                    else
                    {
                        _holdTimer = 0f;
                        ResetSamples();
                    }
                    break;

                case State.Punch:
                    CurrentIssue = light == LightLevel.Dim ? FramingIssue.TooDim : BodyChecks.CheckTracking(pose, limits, light);
                    if (CurrentIssue == FramingIssue.None) CurrentIssue = PresenceIssue;
                    if (CurrentIssue == FramingIssue.None && TryAddPunchSample(pose))
                    {
                        _holdTimer += dt;
                        if (_holdTimer >= punchHoldTime) FinishPunchStep();
                    }
                    else
                    {
                        _holdTimer = 0f;
                        ResetPunchSamples();
                    }
                    break;

                case State.Playing:
                    UpdatePause(pose, dt);
                    break;
            }
        }

        private void UpdatePause(PoseFrame pose, float dt)
        {
            // During play only really dark light pauses the game; dim light is only a calibration matter.
            var issue = BodyChecks.CheckTracking(pose, limits, Light);
            var inMatch = GameInProgress;
            if (issue == FramingIssue.None && inMatch) issue = PresenceIssue; // the face only matters during a match
            CurrentIssue = issue;
            var faceIssue = IsFaceIssue(issue);

            if (issue != FramingIssue.None)
            {
                _goodTimer = 0f;
                _issueTimer += dt;
                // A lost face stops the game after the grace time. PlayerPresence has already waited out its own short
                // forgiveness, which counts towards that time.
                var pauseDelay = faceIssue
                    ? Mathf.Max(0f, faceLossGrace - (presence != null ? presence.GraceSeconds : 0f))
                    : pauseAfter;
                if (!IsPaused && _issueTimer >= pauseDelay) SetPaused(true);
                if (faceIssue && IsPaused)
                {
                    _faceLost = true;
                    _faceLostSeconds += dt;
                }
            }
            else
            {
                _issueTimer = 0f;
                _goodTimer += dt;
                if (!IsPaused)
                {
                    _faceLost = false;
                    _faceLostSeconds = 0f;
                }
                else if (_goodTimer >= resumeAfter)
                {
                    // Back in view. After leaving the picture the player has probably moved, so they recalibrate first.
                    if (_faceLost && recalibrateAfterFaceLoss && inMatch && _faceLostSeconds >= recalibrateIfAwayFor) BeginCalibration();
                    else SetPaused(false);
                    _faceLost = false;
                    _faceLostSeconds = 0f;
                }
            }
        }

        private void SetPaused(bool paused)
        {
            if (IsPaused == paused) return;
            IsPaused = paused;
            if (freezeTimeWhenPaused) Time.timeScale = paused ? 0f : 1f;
            PausedChanged?.Invoke(paused);
        }

        private void ResetSamples()
        {
            _samples = 0;
            _sumShoulder = _sumUpper = _sumFore = _sumScreenWidth = _sumUpperRatio = _sumForeRatio = 0f;
            _ratioSamples = 0;
            _sumScreenCenter = Vector2.zero;
        }

        private void AddSample(PoseFrame pose)
        {
            _samples++;
            _sumShoulder += pose.shoulderWidth;
            _sumUpper += 0.5f * (Vector3.Distance(pose[PoseJoint.LeftShoulder], pose[PoseJoint.LeftElbow]) +
                                 Vector3.Distance(pose[PoseJoint.RightShoulder], pose[PoseJoint.RightElbow]));
            _sumFore += 0.5f * (Vector3.Distance(pose[PoseJoint.LeftElbow], pose[PoseJoint.LeftWrist]) +
                                Vector3.Distance(pose[PoseJoint.RightElbow], pose[PoseJoint.RightWrist]));
            _sumScreenWidth += BodyChecks.ScreenShoulderWidth(pose);
            _sumScreenCenter += BodyChecks.ShoulderCenter(pose);

            // Arms are side-on in the T-pose, so this is how long the bones look at full length (used for depth).
            var aspect = tracker.ImageAspect;
            var shoulder2D = ArmReach.Shoulder2D(pose, aspect);
            if (shoulder2D > 0.02f)
            {
                _ratioSamples++;
                _sumUpperRatio += 0.5f * (ArmReach.Bone2D(pose, PoseJoint.LeftShoulder, PoseJoint.LeftElbow, aspect) +
                                          ArmReach.Bone2D(pose, PoseJoint.RightShoulder, PoseJoint.RightElbow, aspect)) / shoulder2D;
                _sumForeRatio += 0.5f * (ArmReach.Bone2D(pose, PoseJoint.LeftElbow, PoseJoint.LeftWrist, aspect) +
                                         ArmReach.Bone2D(pose, PoseJoint.RightElbow, PoseJoint.RightWrist, aspect)) / shoulder2D;
            }
        }

        private void ResetFramingSamples()
        {
            _frameSamples = 0;
            _frameCenter = Vector2.zero;
            _frameWidth = 0f;
        }

        /// <summary>
        /// Recalibration without the T-pose: keeps the measured arms and only updates where the player stands
        /// (so the character is centered on them again), then play continues.
        /// </summary>
        private void FinishQuickRecalibration()
        {
            var previous = PlayerCalibration.Current;
            if (_frameSamples > 0)
            {
                var n = (float)_frameSamples;
                PlayerCalibration.Save(new PlayerCalibration
                {
                    isCalibrated = previous.isCalibrated,
                    shoulderWidth = previous.shoulderWidth,
                    upperArmLength = previous.upperArmLength,
                    forearmLength = previous.forearmLength,
                    // Keep the depth measurements from the first-time T-pose and punch steps.
                    upperArmScreenRatio = previous.upperArmScreenRatio,
                    forearmScreenRatio = previous.forearmScreenRatio,
                    upperArmTowardsRatio = previous.upperArmTowardsRatio,
                    forearmTowardsRatio = previous.forearmTowardsRatio,
                    hasReachCalibration = previous.hasReachCalibration,
                    screenShoulderWidth = _frameWidth / n,
                    screenCenter = _frameCenter / n,
                });
            }
            EnterPlaying();
            CalibrationCompleted?.Invoke();
        }

        private void FinishCalibration()
        {
            if (_samples == 0) return;
            var n = (float)_samples;
            var calibration = new PlayerCalibration
            {
                isCalibrated = true,
                shoulderWidth = _sumShoulder / n,
                upperArmLength = _sumUpper / n,
                forearmLength = _sumFore / n,
                screenShoulderWidth = _sumScreenWidth / n,
                screenCenter = _sumScreenCenter / n,
            };
            if (_ratioSamples > 0)
            {
                calibration.upperArmScreenRatio = _sumUpperRatio / _ratioSamples;
                calibration.forearmScreenRatio = _sumForeRatio / _ratioSamples;
            }

            // Not saved yet: the punch step adds how short a bone looks when it points at the camera.
            _pending = calibration;
            Debug.Log($"[Calibration] shoulders {calibration.shoulderWidth:F2} m, upper arm {calibration.upperArmLength:F2} m, " +
                      $"forearm {calibration.forearmLength:F2} m, on-screen bone ratios {calibration.upperArmScreenRatio:F2}/{calibration.forearmScreenRatio:F2} ({_samples} samples)");

            CurrentState = State.Punch;
            _holdTimer = 0f;
            ResetPunchSamples();
        }

        private void ResetPunchSamples()
        {
            _punchSamples = 0;
            _sumPunchUpper = _sumPunchFore = 0f;
        }

        /// <summary>
        /// True while one arm clearly points at the screen: both of its bones look much shorter than side-on.
        /// A bent guard never counts, because its bones stay full length in the image.
        /// </summary>
        private bool TryAddPunchSample(PoseFrame pose)
        {
            var aspect = tracker.ImageAspect;
            var found = false;
            float bestUpper = 1f, bestFore = 1f;
            foreach (var left in new[] { true, false })
            {
                if (!ArmReach.MeasureForeshortening(pose, aspect, _pending, left, out var upper, out var fore)) continue;
                if (upper >= punchMaxRatio || fore >= punchMaxRatio) continue;
                if (found && upper + fore >= bestUpper + bestFore) continue;
                found = true;
                bestUpper = upper;
                bestFore = fore;
            }

            if (!found) return false;
            _punchSamples++;
            _sumPunchUpper += bestUpper;
            _sumPunchFore += bestFore;
            return true;
        }

        private void FinishPunchStep()
        {
            if (_pending == null || _punchSamples == 0) return;
            _pending.upperArmTowardsRatio = Mathf.Clamp(_sumPunchUpper / _punchSamples, 0.05f, 0.5f);
            _pending.forearmTowardsRatio = Mathf.Clamp(_sumPunchFore / _punchSamples, 0.05f, 0.5f);
            _pending.hasReachCalibration = true;
            PlayerCalibration.Save(_pending);
            Debug.Log($"[Calibration] bones look {_pending.upperArmTowardsRatio:F2} / {_pending.forearmTowardsRatio:F2} of their length " +
                      $"when pointing at the camera ({_punchSamples} samples)");

            _pending = null;
            EnterPlaying();
            CalibrationCompleted?.Invoke();
        }

        /// <summary>Skip button on the punch step: keep the T-pose measurements and use default depth values.</summary>
        private void SkipPunchStep()
        {
            if (_pending != null) PlayerCalibration.Save(_pending);
            _pending = null;
            EnterPlaying();
            CalibrationCompleted?.Invoke();
        }

        private void EnterPlaying()
        {
            CurrentState = State.Playing;
            _issueTimer = _goodTimer = 0f;
            SetPaused(false);
        }

        private void OnDisable()
        {
            if (IsPaused && freezeTimeWhenPaused) Time.timeScale = 1f;
        }

        // ---------- UI ----------

        private void OnGUI()
        {
            if (tracker == null) return;
            EnsureStyles();

            switch (CurrentState)
            {
                case State.Framing:
                    DrawGuideBox(CurrentIssue == FramingIssue.None ? Color.green : Color.white);
                    DrawBodyDots(tracker.Current);
                    DrawLightStatus(DrawPanel(_includeTPose ? "Step 1 of 3: Get in position" : "Get back in position", BodyChecks.Describe(CurrentIssue), _holdTimer / framingHoldTime));
                    DrawSkipButton();
                    break;

                case State.TPose:
                    DrawBodyDots(tracker.Current);
                    var hint = CurrentIssue != FramingIssue.None
                        ? BodyChecks.Describe(CurrentIssue)
                        : "Hold both arms straight out to the sides, at shoulder height";
                    DrawLightStatus(DrawPanel("Step 2 of 3: Make a T", hint, _holdTimer / tPoseHoldTime));
                    DrawSkipButton();
                    break;

                case State.Punch:
                    DrawBodyDots(tracker.Current);
                    var punchHint = CurrentIssue != FramingIssue.None
                        ? BodyChecks.Describe(CurrentIssue)
                        : "Reach one arm straight out at the screen and hold it there";
                    DrawLightStatus(DrawPanel("Step 3 of 3: Punch at the screen", punchHint, _holdTimer / punchHoldTime));
                    DrawSkipButton();
                    break;

                case State.Playing:
                    if (IsPaused)
                    {
                        if (_faceLost)
                        {
                            DrawFaceBox();
                            var text = CurrentIssue != FramingIssue.None
                                ? BodyChecks.Describe(CurrentIssue) + "\nThen a quick position check, and the game continues."
                                : "Got you. One quick position check...";
                            DrawPanel("You're out of frame: game stopped", text, _goodTimer / resumeAfter);
                        }
                        else
                        {
                            DrawPanel("Paused", BodyChecks.Describe(CurrentIssue), _goodTimer / resumeAfter);
                        }
                    }
                    else
                    {
                        var size = _buttonStyle.fontSize;
                        var rect = new Rect((UnityEngine.Screen.width - size * 8f) * 0.5f, 16f, size * 8f, size * 1.8f);
                        if (GUI.Button(rect, "Recalibrate", _buttonStyle)) BeginCalibration();
                    }
                    break;
            }
        }

        private void EnsureStyles()
        {
            var size = Mathf.Max(16, Mathf.RoundToInt(UnityEngine.Screen.height * 0.04f));
            _titleStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = true };
            _textStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
            _buttonStyle ??= new GUIStyle(GUI.skin.button);
            _titleStyle.fontSize = size;
            _textStyle.fontSize = Mathf.RoundToInt(size * 0.8f);
            _buttonStyle.fontSize = Mathf.RoundToInt(size * 0.6f);
        }

        private Rect DrawPanel(string title, string text, float progress)
        {
            var w = UnityEngine.Screen.width * 0.6f;
            var h = _titleStyle.fontSize * 4.2f;
            var rect = new Rect((UnityEngine.Screen.width - w) * 0.5f, UnityEngine.Screen.height * 0.22f, w, h);

            DrawRect(rect, new Color(0f, 0f, 0f, 0.65f));
            GUI.Label(new Rect(rect.x, rect.y + h * 0.05f, w, h * 0.35f), title, _titleStyle);
            GUI.Label(new Rect(rect.x + 16f, rect.y + h * 0.38f, w - 32f, h * 0.4f), text, _textStyle);

            var bar = new Rect(rect.x + 24f, rect.yMax - h * 0.14f, w - 48f, h * 0.06f);
            DrawRect(bar, new Color(1f, 1f, 1f, 0.2f));
            bar.width *= Mathf.Clamp01(progress);
            DrawRect(bar, new Color(0.3f, 1f, 0.4f, 0.9f));
            return rect;
        }

        /// <summary>Light meter under the instruction panel: a bar, the verdict and the numbers behind it.</summary>
        private void DrawLightStatus(Rect panel)
        {
            if (lightMeter == null || lightMeter.Level == LightLevel.Unknown) return;

            var level = lightMeter.Level;
            var color = level == LightLevel.Good ? new Color(0.3f, 1f, 0.4f) : level == LightLevel.Dim ? new Color(1f, 0.8f, 0.2f) : new Color(1f, 0.3f, 0.3f);
            var verdict = level == LightLevel.Good ? "Good" : level == LightLevel.Dim ? "Dim: turn up the lights" : "Too dark: turn on the lights";

            var h = _textStyle.fontSize * 2.6f;
            var rect = new Rect(panel.x, panel.yMax + 8f, panel.width, h);
            DrawRect(rect, new Color(0f, 0f, 0f, 0.55f));

            var previous = _textStyle.normal.textColor;
            _textStyle.normal.textColor = color;
            GUI.Label(new Rect(rect.x + 16f, rect.y + 2f, rect.width - 32f, h * 0.5f), $"Lighting: {verdict}", _textStyle);
            _textStyle.normal.textColor = previous;

            var bar = new Rect(rect.x + 24f, rect.y + h * 0.58f, rect.width * 0.5f - 24f, h * 0.14f);
            DrawRect(bar, new Color(1f, 1f, 1f, 0.2f));
            bar.width *= Mathf.Clamp01(lightMeter.Score);
            DrawRect(bar, color);

            var details = $"brightness {Percent(lightMeter.Brightness)}   camera {(lightMeter.CameraFps >= 0f ? lightMeter.CameraFps.ToString("F0") + " FPS" : "-")}";
            if (lightMeter.Lux >= 0f) details += $"   {lightMeter.Lux:F0} lux";
            _smallStyle ??= new GUIStyle(_textStyle) { alignment = TextAnchor.MiddleRight };
            _smallStyle.fontSize = Mathf.RoundToInt(_textStyle.fontSize * 0.6f);
            GUI.Label(new Rect(rect.x + rect.width * 0.5f, rect.y + h * 0.5f, rect.width * 0.5f - 16f, h * 0.4f), details, _smallStyle);
        }

        private static string Percent(float value) => value >= 0f ? Mathf.RoundToInt(value * 100f) + "%" : "-";

        private void DrawSkipButton()
        {
            // Skipping would get around the light and face checks, so it only shows once both are fine.
            if (LightBlocks || PresenceIssue != FramingIssue.None) return;
            var size = _buttonStyle.fontSize;
            var rect = new Rect(UnityEngine.Screen.width - size * 7f - 16f, UnityEngine.Screen.height - size * 2.2f - 16f, size * 7f, size * 2.2f);
            if (CurrentState == State.Punch)
            {
                if (GUI.Button(rect, "Skip", _buttonStyle)) SkipPunchStep();
                return;
            }
            if (GUI.Button(rect, PlayerCalibration.Current.isCalibrated ? "Use saved" : "Skip", _buttonStyle)) EnterPlaying();
        }

        /// <summary>The zone the shoulder midpoint should be in, with marks at the target shoulder width.</summary>
        private void DrawGuideBox(Color color)
        {
            var min = ToGui(new Vector2(limits.minCenterX, limits.maxCenterY));
            var max = ToGui(new Vector2(limits.maxCenterX, limits.minCenterY));
            var box = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            const float t = 4f;
            DrawRect(new Rect(box.x, box.y, box.width, t), color);
            DrawRect(new Rect(box.x, box.yMax - t, box.width, t), color);
            DrawRect(new Rect(box.x, box.y, t, box.height), color);
            DrawRect(new Rect(box.xMax - t, box.y, t, box.height), color);
        }

        /// <summary>The face the detector found: green when it counts as yours, yellow when it doesn't.</summary>
        private void DrawFaceBox()
        {
            if (presence == null || !presence.Active || !presence.HasFaceBox) return;
            var face = presence.FaceBox;
            var min = ToGui(new Vector2(face.xMin, face.yMax));
            var max = ToGui(new Vector2(face.xMax, face.yMin));
            var box = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            var color = presence.LastVerdict == FaceVerdict.Good ? new Color(0.3f, 1f, 0.4f) : new Color(1f, 0.8f, 0.2f);
            const float t = 3f;
            DrawRect(new Rect(box.x, box.y, box.width, t), color);
            DrawRect(new Rect(box.x, box.yMax - t, box.width, t), color);
            DrawRect(new Rect(box.x, box.y, t, box.height), color);
            DrawRect(new Rect(box.xMax - t, box.y, t, box.height), color);
        }

        private void DrawBodyDots(PoseFrame pose)
        {
            DrawFaceBox();
            if (!pose.hasPose) return;
            DrawDot(pose, PoseJoint.Nose, Color.white);
            DrawDot(pose, PoseJoint.LeftShoulder, new Color(0.25f, 0.55f, 1f));
            DrawDot(pose, PoseJoint.LeftWrist, new Color(0.25f, 0.55f, 1f));
            DrawDot(pose, PoseJoint.RightShoulder, new Color(1f, 0.3f, 0.3f));
            DrawDot(pose, PoseJoint.RightWrist, new Color(1f, 0.3f, 0.3f));
            var center = ToGui(BodyChecks.ShoulderCenter(pose));
            DrawRect(new Rect(center.x - 6f, center.y - 6f, 12f, 12f), Color.yellow);
        }

        private void DrawDot(PoseFrame pose, PoseJoint joint, Color color)
        {
            if (!pose.IsVisible(joint, limits.minVisibility)) return;
            var p = ToGui(pose.ScreenPoint(joint));
            var r = Mathf.Max(8f, UnityEngine.Screen.height * 0.015f);
            DrawRect(new Rect(p.x - r, p.y - r, r * 2f, r * 2f), color);
        }

        /// <summary>Pose screen coordinates (0..1, y up) to GUI pixels (y down).</summary>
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

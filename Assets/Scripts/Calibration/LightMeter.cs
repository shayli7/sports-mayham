using System;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Calibration
{
    public enum LightLevel
    {
        /// <summary>Can't tell (no live camera, e.g. during playback, or the camera hasn't started yet).</summary>
        Unknown,
        Good,
        /// <summary>Works, but the camera slows down: tracking gets laggy and blurry. Calibration asks for more light.</summary>
        Dim,
        /// <summary>Too dark for tracking to work.</summary>
        TooDark,
    }

    /// <summary>
    /// "Light meter" for the tracking setup. A webcam can't measure real lux (auto-exposure hides how dark
    /// the room is), so this estimates how good the light is from two things the camera does show:
    ///
    ///  1. Image brightness: the average brightness of the camera picture.
    ///  2. Camera speed: webcams lengthen their exposure in dim light and drop from 30 to 10-15 images per
    ///     second, which slows tracking down. This is the most reliable sign of dim light.
    ///
    /// The worse of the two decides the <see cref="Level"/>. Later, the phone's ambient light sensor can give
    /// real lux: set <see cref="AmbientLuxProvider"/> and it is used as well. Put this on the Tracking object.
    /// </summary>
    public sealed class LightMeter : MonoBehaviour
    {
        [SerializeField] private PoseTracker tracker;

        [Header("Image brightness (0-1)")]
        [Tooltip("Below this the picture is too dark for tracking. Tune with the numbers shown in calibration.")]
        [Range(0f, 0.5f)] [SerializeField] private float tooDarkBrightness = 0.12f;
        [Tooltip("Below this the light is dim: the camera is probably struggling.")]
        [Range(0f, 0.6f)] [SerializeField] private float dimBrightness = 0.22f;
        [Tooltip("Brightness that counts as a full light bar in the UI.")]
        [Range(0.2f, 0.8f)] [SerializeField] private float goodBrightness = 0.38f;

        [Header("Camera speed (images per second)")]
        [Tooltip("Below this the camera has clearly slowed down (dim light). Webcams drop to about 15 or 10.")]
        [SerializeField] private float dimCameraFps = 16f;
        [Tooltip("Below this the light is too dark for the camera to work properly.")]
        [SerializeField] private float tooDarkCameraFps = 9f;
        [Tooltip("Camera speed that counts as a full light bar in the UI.")]
        [SerializeField] private float goodCameraFps = 26f;

        [Header("Ambient light sensor (real lux, set later from the phone's sensor)")]
        [SerializeField] private float tooDarkLux = 20f;
        [SerializeField] private float dimLux = 100f;

        [Header("Behavior")]
        [Tooltip("Seconds between brightness measurements.")]
        [SerializeField] private float measureInterval = 0.5f;
        [Tooltip("Seconds a new light level must last before it is reported (stops flickering between levels).")]
        [SerializeField] private float settleSeconds = 0.8f;

        /// <summary>The current verdict. Calibration waits for <see cref="LightLevel.Good"/>.</summary>
        public LightLevel Level { get; private set; } = LightLevel.Unknown;

        /// <summary>0-1 for a light bar: how close the light is to good. -1 when unknown.</summary>
        public float Score { get; private set; } = -1f;

        /// <summary>Average picture brightness 0-1, or -1 when unknown.</summary>
        public float Brightness { get; private set; } = -1f;

        /// <summary>Camera images per second, or -1 when unknown.</summary>
        public float CameraFps { get; private set; } = -1f;

        /// <summary>Real lux from the ambient light sensor, or -1 when there is no sensor.</summary>
        public float Lux { get; private set; } = -1f;

        /// <summary>
        /// Plug in the phone's ambient light sensor here (should return lux, or a negative number when not available).
        /// Example: <c>meter.AmbientLuxProvider = () => mySensor.lightLevel.ReadValue();</c>
        /// </summary>
        public Func<float> AmbientLuxProvider { get; set; }

        /// <summary>One line for the player, or null when the light is fine.</summary>
        public string Advice
        {
            get
            {
                switch (Level)
                {
                    case LightLevel.TooDark: return "It's too dark. Turn on the lights or face a lamp before continuing";
                    case LightLevel.Dim: return "The light is dim and slows the camera down. Turn up the lights, or face a lamp, before continuing";
                    default: return null;
                }
            }
        }

        private Color32[] _pixels;
        private float _timer;
        private LightLevel _candidate = LightLevel.Unknown;
        private float _candidateSince;

        private void Awake()
        {
            if (tracker == null) tracker = GetComponent<PoseTracker>();
            if (tracker == null) tracker = FindFirstObjectByType<PoseTracker>();
        }

        /// <summary>Used when this component is added from code.</summary>
        public void Initialize(PoseTracker poseTracker) => tracker = poseTracker;

        private void Update()
        {
            _timer -= Time.unscaledDeltaTime;
            if (_timer <= 0f)
            {
                _timer = measureInterval;
                Measure();
            }
        }

        private void Measure()
        {
            var source = tracker != null ? tracker.LiveSource : null;
            var camera = source != null ? source.CameraTexture : null;
            var cameraReady = camera != null && camera.width > 16;

            Brightness = cameraReady ? MeasureBrightness(camera) : -1f;
            var fps = cameraReady ? source.Stats.cameraFps : 0f;
            CameraFps = fps > 0f ? fps : -1f; // the first second has no speed yet
            Lux = AmbientLuxProvider != null ? AmbientLuxProvider() : -1f;

            var verdict = Evaluate();
            if (verdict != _candidate)
            {
                _candidate = verdict;
                _candidateSince = Time.unscaledTime;
            }

            // Report a change only after it has lasted a moment, so the message doesn't flicker.
            if (_candidate != Level && Time.unscaledTime - _candidateSince >= settleSeconds) Level = _candidate;
            Score = ComputeScore();
        }

        private LightLevel Evaluate()
        {
            var worst = LightLevel.Unknown;
            var any = false;

            if (Brightness >= 0f)
            {
                any = true;
                worst = Worse(worst, Brightness < tooDarkBrightness ? LightLevel.TooDark : Brightness < dimBrightness ? LightLevel.Dim : LightLevel.Good);
            }
            if (CameraFps >= 0f)
            {
                any = true;
                worst = Worse(worst, CameraFps < tooDarkCameraFps ? LightLevel.TooDark : CameraFps < dimCameraFps ? LightLevel.Dim : LightLevel.Good);
            }
            if (Lux >= 0f)
            {
                any = true;
                worst = Worse(worst, Lux < tooDarkLux ? LightLevel.TooDark : Lux < dimLux ? LightLevel.Dim : LightLevel.Good);
            }
            return any ? worst : LightLevel.Unknown;
        }

        private float ComputeScore()
        {
            var score = -1f;
            if (Brightness >= 0f) score = Mathf.Clamp01(Brightness / goodBrightness);
            if (CameraFps >= 0f) score = score < 0f ? Mathf.Clamp01(CameraFps / goodCameraFps) : Mathf.Min(score, Mathf.Clamp01(CameraFps / goodCameraFps));
            if (Lux >= 0f) score = score < 0f ? Mathf.Clamp01(Lux / (dimLux * 2f)) : Mathf.Min(score, Mathf.Clamp01(Lux / (dimLux * 2f)));
            return score;
        }

        private static LightLevel Worse(LightLevel a, LightLevel b)
        {
            // Unknown < Good < Dim < TooDark, in order of badness.
            return Rank(b) > Rank(a) ? b : a;
        }

        private static int Rank(LightLevel level)
        {
            switch (level)
            {
                case LightLevel.Good: return 1;
                case LightLevel.Dim: return 2;
                case LightLevel.TooDark: return 3;
                default: return 0;
            }
        }

        /// <summary>Average brightness (0-1) of a sparse sample of the camera picture.</summary>
        private float MeasureBrightness(WebCamTexture camera)
        {
            var count = camera.width * camera.height;
            if (_pixels == null || _pixels.Length != count) _pixels = new Color32[count];
            camera.GetPixels32(_pixels);

            long sum = 0;
            var sampled = 0;
            for (var i = 0; i < count; i += 97) // a sparse sample is plenty for an average
            {
                var c = _pixels[i];
                sum += (c.r * 299 + c.g * 587 + c.b * 114) / 1000;
                sampled++;
            }
            return sampled > 0 ? sum / (255f * sampled) : -1f;
        }
    }
}

using System;
using SportsMayhem.Calibration;
using UnityEngine;

namespace SportsMayhem.Tracking
{
    /// <summary>
    /// The one place gameplay gets poses from. Picks the live camera or a recorded session,
    /// smooths the pose, and publishes it.
    ///
    ///   source (camera / recording) -> RawPoseReceived -> smoothing -> PoseUpdated / Current
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class PoseTracker : MonoBehaviour
    {
        public enum Mode { Live, Playback }

        [Tooltip("Live = phone or webcam. Playback = a recorded session (set it on the Playback Pose Source).")]
        [SerializeField] private Mode mode = Mode.Live;
        [SerializeField] private MediaPipePoseSource liveSource;
        [SerializeField] private PlaybackPoseSource playbackSource;

        [Header("Smoothing")]
        [SerializeField] private bool smoothing = true;
        [SerializeField] private PoseFilter.Settings filterSettings = new PoseFilter.Settings();

        [Header("Arm depth")]
        [Tooltip("Fixes arms pointing at the camera (straight punches), which a single camera barely sees.")]
        [SerializeField] private ArmReach.Settings armDepthSettings = new ArmReach.Settings();

        /// <summary>The latest smoothed pose. Read this from gameplay code.</summary>
        public PoseFrame Current { get; } = new PoseFrame();

        /// <summary>The latest pose exactly as the source produced it (before smoothing).</summary>
        public PoseFrame Raw { get; } = new PoseFrame();

        /// <summary>Raised with the unsmoothed pose (used by the recorder).</summary>
        public event Action<PoseFrame> RawPoseReceived;

        /// <summary>Raised with the smoothed pose, once per new tracking result.</summary>
        public event Action<PoseFrame> PoseUpdated;

        public Mode CurrentMode => mode;
        public PoseSource ActiveSource { get; private set; }

        /// <summary>The camera source when in Live mode, otherwise null.</summary>
        public MediaPipePoseSource LiveSource => mode == Mode.Live ? liveSource : null;

        /// <summary>
        /// Width / height of the tracked image as shown upright. Needed to compare horizontal and
        /// vertical distances in <see cref="PoseFrame.screen"/> units. Assumes 4:3 when unknown (playback).
        /// </summary>
        public float ImageAspect
        {
            get
            {
                var cam = LiveSource != null ? LiveSource.CameraTexture : null;
                if (cam == null || cam.width <= 16 || cam.height <= 16) return 4f / 3f;
                var rotated = cam.videoRotationAngle == 90 || cam.videoRotationAngle == 270;
                return rotated ? (float)cam.height / cam.width : (float)cam.width / cam.height;
            }
        }

        private readonly PoseFilter _filter = new PoseFilter();
        private readonly ArmReach _armReach = new ArmReach();

        private void Awake()
        {
            // Only the chosen source runs; the other one never starts (no camera opened during playback).
            if (liveSource != null) liveSource.enabled = mode == Mode.Live;
            if (playbackSource != null) playbackSource.enabled = mode == Mode.Playback;

            ActiveSource = mode == Mode.Live ? (PoseSource)liveSource : playbackSource;
            if (ActiveSource == null)
            {
                Debug.LogError($"[{nameof(PoseTracker)}] No {(mode == Mode.Live ? "live" : "playback")} source assigned.", this);
            }
        }

        private void OnEnable()
        {
            if (ActiveSource != null) ActiveSource.FrameProduced += HandleFrame;
        }

        private void OnDisable()
        {
            if (ActiveSource != null) ActiveSource.FrameProduced -= HandleFrame;
        }

        private void HandleFrame(PoseFrame frame)
        {
            Raw.CopyFrom(frame);
            RawPoseReceived?.Invoke(Raw);

            Current.CopyFrom(frame);
            if (smoothing) _filter.Apply(Current, filterSettings);
            else _filter.Reset();

            // After smoothing, but ArmReach filters its own output, so it adds no jitter of its own.
            _armReach.Apply(Current, ImageAspect, PlayerCalibration.Current, armDepthSettings);

            PoseUpdated?.Invoke(Current);
        }
    }
}

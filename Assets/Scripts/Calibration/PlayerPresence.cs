using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Calibration
{
    /// <summary>
    /// Checks that the player is really in the camera picture, using MediaPipe's face detector: the player's face has to be found,
    /// fully inside the picture, and where the pose model sees the head (so someone else's face, or a poster, doesn't count).
    /// The face detector runs a few times a second, so a short gap is forgiven (<see cref="graceSeconds"/>).
    ///
    /// Calibration waits for the face, and a game in progress is stopped when it is lost (see <see cref="CalibrationController"/>).
    /// Put this on the Tracking object (it is added automatically to older scenes).
    /// </summary>
    public sealed class PlayerPresence : MonoBehaviour
    {
        [SerializeField] private PoseTracker tracker;
        [Tooltip("Turn off to ignore the face check (the game then only uses the pose model).")]
        [SerializeField] private bool requireFace = true;

        [Header("What counts as the player's face")]
        [Tooltip("Faces narrower than this (fraction of the picture's width) are ignored as too small or too far away.")]
        [Range(0.01f, 0.3f)] [SerializeField] private float minFaceWidth = 0.04f;
        [Tooltip("The face must be at least this far inside every edge of the picture (fraction of the picture).")]
        [Range(0f, 0.1f)] [SerializeField] private float edgeMargin = 0.005f;
        [Tooltip("How far the face may be from where the pose model sees the nose, in face widths.")]
        [SerializeField] private float maxNoseDistance = 2.2f;

        [Header("Timing")]
        [Tooltip("Seconds without a good face before the player counts as out of the picture (turning your head briefly is fine).")]
        [SerializeField] private float graceSeconds = 1.5f;

        /// <summary>Seconds without a good face before the player counts as out of the picture.</summary>
        public float GraceSeconds => graceSeconds;

        /// <summary>True when the face check is on and the face model is running. Otherwise nobody is ever "out of frame" by this check.</summary>
        public bool Active => requireFace && _source != null && _source.FaceDetectorRunning;

        /// <summary>
        /// The player's face has been found recently. Also true while the check isn't active or hasn't produced a first result yet
        /// (the face detector needs a moment to start; that is not the same as the player being gone).
        /// </summary>
        public bool InFrame => !Active || !_hasResult ||
    (_lastVerdict == FaceVerdict.CutOff
        ? _cutOffSince < 0f || Time.unscaledTime - _cutOffSince <= graceSeconds
        : _lastVerdict == FaceVerdict.Good ||
          Time.unscaledTime - _lastGood <= graceSeconds);

        /// <summary>Why the player is out of the picture, or None while they are in it.</summary>
        public FramingIssue Issue
        {
            get
            {
                if (InFrame) return FramingIssue.None;
                return _lastVerdict == FaceVerdict.CutOff ? FramingIssue.FaceCutOff : FramingIssue.FaceNotFound;
            }
        }

        /// <summary>The face the check is looking at (even if it isn't good), for drawing. 0..1 of the picture, y up.</summary>
        public bool HasFaceBox { get; private set; }
        public Rect FaceBox { get; private set; }
        public FaceVerdict LastVerdict => _lastVerdict;
        public float SecondsOffFrame=0f;

        private MediaPipePoseSource _source;
        private float _cutOffSince = -1f;
        private float _lastGood = float.NegativeInfinity;
        private FaceVerdict _lastVerdict = FaceVerdict.NoFace;
        private int _seenResult;      // FaceResultId starts at 0 and counts up with every result
        private bool _hasResult;
        private FaceBox[] _faces;

        private void Awake()
        {
            if (tracker == null) tracker = GetComponent<PoseTracker>();
            if (tracker == null) tracker = FindFirstObjectByType<PoseTracker>();
        }

        /// <summary>Used when this component is added from code.</summary>
        public void Initialize(PoseTracker poseTracker) => tracker = poseTracker;

        private void Update()
        {
            _source = tracker != null ? tracker.LiveSource : null;
            if (!Active) return;
            if (_source.FaceResultId == _seenResult) return; // nothing new from the face detector
            _seenResult = _source.FaceResultId;
            _hasResult = true;

            _faces ??= new FaceBox[MediaPipePoseSource.MaxFaces];
            var count = Mathf.Min(_source.FaceCount, _faces.Length);
            for (var i = 0; i < count; i++) _faces[i] = _source.GetFace(i);

            var pose = tracker.Current;
            var hasNose = pose.hasPose && pose.IsVisible(PoseJoint.Nose, 0.5f);
            var nose = hasNose ? pose.ScreenPoint(PoseJoint.Nose) : Vector2.zero;

            _lastVerdict = PresenceRules.Evaluate(_faces, count, hasNose, nose, minFaceWidth, edgeMargin, maxNoseDistance, out var chosen);
          if (_lastVerdict == FaceVerdict.CutOff)
        {
        if (_cutOffSince < 0f)
        _cutOffSince = Time.unscaledTime;
        }
        else
        {
    _cutOffSince = -1f;
        }
          
            HasFaceBox = chosen >= 0;
            if (chosen >= 0)
            {
                var face = _faces[chosen];
                FaceBox = new Rect(face.center.x - face.size.x * 0.5f, face.center.y - face.size.y * 0.5f, face.size.x, face.size.y);
            }

            if (_lastVerdict == FaceVerdict.Good) _lastGood = Time.unscaledTime;
        }
    }
}

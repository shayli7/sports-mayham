using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using SportsMayhem.Calibration;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using Mediapipe.Unity;
using Mediapipe.Unity.CoordinateSystem;
using Mediapipe.Unity.Experimental;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using MpImage = Mediapipe.Image;
using MpDelegate = Mediapipe.Tasks.Core.BaseOptions.Delegate;
using MpRunningMode = Mediapipe.Tasks.Vision.Core.RunningMode;
using FaceDetectionResult = Mediapipe.Tasks.Components.Containers.DetectionResult;
using MpFaceDetector = Mediapipe.Tasks.Vision.FaceDetector.FaceDetector;
using MpFaceDetectorOptions = Mediapipe.Tasks.Vision.FaceDetector.FaceDetectorOptions;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace SportsMayhem.Tracking
{
    /// <summary>
    /// Live pose tracking: opens the camera, runs MediaPipe Pose Landmarker and emits
    /// <see cref="PoseFrame"/>s in player space. Replaces the MediaPipe sample's runner and needs
    /// no Bootstrap or sample assets: just assign the two model files.
    /// </summary>
    public sealed class MediaPipePoseSource : PoseSource
    {
        public enum ModelQuality { Lite, Full }

        [Header("Model")]
        [Tooltip("pose_landmarker_lite.bytes from the MediaPipe package (Packages/MediaPipe Unity Plugin/PackageResources/MediaPipe).")]
        [SerializeField] private TextAsset liteModel;
        [Tooltip("pose_landmarker_full.bytes from the MediaPipe package.")]
        [SerializeField] private TextAsset fullModel;
        [SerializeField] private ModelQuality quality = ModelQuality.Full;
        [Tooltip("Run the model on the GPU (Android only; the Editor always uses the CPU). Falls back to the CPU if the GPU can't start.")]
        [SerializeField] private bool useGpuOnDevice = true;

        [Header("Camera")]
        [Tooltip("Use the phone's selfie camera. Ignored when Camera Name is set.")]
        [SerializeField] private bool preferFrontCamera = true;
        [Tooltip("Optional: exact camera name to use (see the Console log for the list).")]
        [SerializeField] private string cameraName = "";
        [Tooltip("Requested camera resolution. Lower is faster; the model only needs about 256 px.")]
        [SerializeField] private Vector2Int requestedResolution = new Vector2Int(640, 480);
        [SerializeField] private int requestedFps = 30;
        [Tooltip("Camera images that may be read back from the GPU at the same time. Reading takes several frames; " +
                 "doing one at a time caps tracking FPS far below the camera's FPS.")]
        [Range(1, 6)] [SerializeField] private int framesInFlight = 3;

        [Header("Face check")]
        [Tooltip("blaze_face_short_range.bytes from the MediaPipe package. It finds faces (it doesn't identify anyone) so the game can " +
                 "tell whether the player's face is really in the picture. Empty = no face check.")]
        [SerializeField] private TextAsset faceModel;
        [Tooltip("Seconds between face checks. The face model runs on a few camera images per second, not on every one, to save speed.")]
        [SerializeField] private float faceCheckInterval = 0.25f;
        [Range(0.1f, 1f)] [SerializeField] private float minFaceConfidence = 0.5f;

        [Header("Detection")]
        [Range(0f, 1f)] [SerializeField] private float minPoseDetectionConfidence = 0.5f;
        [Range(0f, 1f)] [SerializeField] private float minPosePresenceConfidence = 0.5f;
        [Range(0f, 1f)] [SerializeField] private float minTrackingConfidence = 0.5f;
        [Tooltip("The camera image is mirrored before tracking, which makes MediaPipe swap left and right. " +
                 "Leave this on. If raising your RIGHT hand moves the LEFT (blue) hand, turn it off and tell Claude.")]
        [SerializeField] private bool swapLeftRight = true;

        [Header("Debug")]
        [SerializeField] private bool showCameraPreview = true;
        [Tooltip("Draw the tracked joints on the camera preview (shoulders, elbows, wrists, hand) with a readout, to check " +
                 "that the dots line up with your real body and to see why the 'too far left/right' check fires.")]
        [SerializeField] private bool showPoseOverlay = true;

        public WebCamTexture CameraTexture => _webCam;
        public override string Status => _status;

        /// <summary>How fast each step of the tracking pipeline runs (updated once a second). For diagnosing low tracking FPS.</summary>
        public struct PipelineStats
        {
            /// <summary>New camera images per second. Webcams drop to 10-15 in dim light.</summary>
            public float cameraFps;
            /// <summary>Camera images handed to the model per second (limited by reading frames back from the GPU).</summary>
            public float submittedFps;
            /// <summary>Results coming back from the model per second (the real tracking FPS).</summary>
            public float resultFps;
            /// <summary>Milliseconds from handing an image to the model until its result arrives.</summary>
            public float modelMs;
            /// <summary>Milliseconds spent waiting for a camera image to be read back from the GPU.</summary>
            public float readbackMs;
        }

        /// <summary>The most faces reported at once.</summary>
        public const int MaxFaces = 4;

        /// <summary>True when the face model is loaded and running.</summary>
        public bool FaceDetectorRunning => _faceDetector != null;
        /// <summary>Faces found in the latest face result.</summary>
        public int FaceCount { get; private set; }
        /// <summary>Goes up by one every time a new face result arrives (even one with no faces).</summary>
        public int FaceResultId { get; private set; }
        public FaceBox GetFace(int index) => _faces[index];

        public PipelineStats Stats => _stats;
        private PipelineStats _stats;
        private int _cameraFrames, _submitted, _results;
        private float _statsTimer;
        private volatile float _modelMs;
        private float _readbackMs;

        // Camera image -> MediaPipe -> callback (MediaPipe's thread) -> _pending -> Update (main thread) -> Emit.
        private readonly object _lock = new object();
        private readonly RawPose _pending = new RawPose();
        private readonly RawPose _working = new RawPose();
        private readonly PoseFrame _frame = new PoseFrame();
        private int _pendingVersion;
        private int _consumedVersion;
        private volatile int _submittedRotation;

        // Face detector: runs on a few images per second; results arrive on MediaPipe's thread and are handed over like the pose.
        private MpFaceDetector _faceDetector;
        private readonly object _faceLock = new object();
        private readonly float[] _pendingFace = new float[MaxFaces * 5]; // per face: left, top, right, bottom (0..1 of the image), score
        private readonly float[] _workingFace = new float[MaxFaces * 5];
        private readonly FaceBox[] _faces = new FaceBox[MaxFaces];
        private int _pendingFaceCount, _pendingFaceRotation, _pendingFaceVersion, _consumedFaceVersion;
        private volatile int _faceImageWidth = 1, _faceImageHeight = 1, _faceRotation;
        private long _lastFaceTimestampMs = -1;
        private float _nextFaceTime;

        private readonly Stopwatch _clock = new Stopwatch();
        private long _lastTimestampMs = -1;
        private WebCamTexture _webCam;
        private PoseLandmarker _landmarker;
        private TextureFramePool _framePool;
        private bool _gpuInitializedHere;
        private string _status = "Starting...";

        private sealed class RawPose
        {
            public long timestampMs;
            public int rotation;
            public bool hasPose;
            public readonly Vector3[] normalized = new Vector3[PoseJoints.Count]; // x, y in 0..1 (y down), z unused
            public readonly Vector3[] world = new Vector3[PoseJoints.Count];      // meters, MediaPipe axes
            public readonly float[] visibility = new float[PoseJoints.Count];

            public void CopyFrom(RawPose o)
            {
                timestampMs = o.timestampMs;
                rotation = o.rotation;
                hasPose = o.hasPose;
                System.Array.Copy(o.normalized, normalized, PoseJoints.Count);
                System.Array.Copy(o.world, world, PoseJoints.Count);
                System.Array.Copy(o.visibility, visibility, PoseJoints.Count);
            }
        }

#if UNITY_EDITOR
        // In the Editor, find the face model by itself, so scenes made before the face check existed pick it up.
        private void OnValidate()
        {
            if (faceModel != null) return;
            foreach (var guid in UnityEditor.AssetDatabase.FindAssets("blaze_face_short_range"))
            {
                var path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                if (System.IO.Path.GetFileName(path) != "blaze_face_short_range.bytes") continue;
                faceModel = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                UnityEditor.EditorUtility.SetDirty(this);
                return;
            }
        }
#endif

        private IEnumerator Start()
        {
            yield return RequestCameraPermission();
            if (!HasCameraPermission())
            {
                _status = "No camera permission. Allow it in the phone's app settings.";
                Debug.LogWarning($"[{nameof(MediaPipePoseSource)}] {_status}");
                yield break;
            }

            if (!StartCamera()) yield break;

            var waited = 0f;
            while (_webCam.width <= 16 && waited < 10f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            if (_webCam.width <= 16)
            {
                _status = "Camera did not start (is another app using it?)";
                Debug.LogError($"[{nameof(MediaPipePoseSource)}] {_status}");
                yield break;
            }

            var model = quality == ModelQuality.Full ? fullModel : liteModel;
            if (model == null)
            {
                _status = $"No {quality} model assigned on {nameof(MediaPipePoseSource)}";
                Debug.LogError($"[{nameof(MediaPipePoseSource)}] {_status}. Drag pose_landmarker_{quality.ToString().ToLower()}.bytes into the field.");
                yield break;
            }

            var delegateType = MpDelegate.CPU;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (useGpuOnDevice)
            {
                if (!GpuManager.IsInitialized)
                {
                    yield return GpuManager.Initialize();
                    _gpuInitializedHere = GpuManager.IsInitialized;
                }
                if (GpuManager.IsInitialized) delegateType = MpDelegate.GPU;
                else Debug.LogWarning($"[{nameof(MediaPipePoseSource)}] GPU could not start, using CPU.");
            }
#endif

            var options = new PoseLandmarkerOptions(
                new Mediapipe.Tasks.Core.BaseOptions(delegateType, modelAssetBuffer: model.bytes),
                runningMode: MpRunningMode.LIVE_STREAM,
                numPoses: 1,
                minPoseDetectionConfidence: minPoseDetectionConfidence,
                minPosePresenceConfidence: minPosePresenceConfidence,
                minTrackingConfidence: minTrackingConfidence,
                outputSegmentationMasks: false,
                resultCallback: OnPoseResult);

            _landmarker = PoseLandmarker.CreateFromOptions(options, delegateType == MpDelegate.GPU ? GpuManager.GpuResources : null);
            _framePool = new TextureFramePool(_webCam.width, _webCam.height, TextureFormat.RGBA32, 10);
            _clock.Restart();
            CreateFaceDetector(delegateType);

            _status = $"Tracking ({quality}, {delegateType}, {_webCam.width}x{_webCam.height}, rot {_webCam.videoRotationAngle})";
            Debug.Log($"[{nameof(MediaPipePoseSource)}] {_status}");

            yield return RunLoop();
        }

        private struct InFlight
        {
            public TextureFrame frame;
            public AsyncGPUReadbackRequest request;
            public int rotation;
            public float startTime;
        }

        private readonly Queue<InFlight> _inFlight = new Queue<InFlight>();
        private bool _cameraUpdated; // a new camera image arrived and hasn't been picked up yet

        /// <summary>
        /// Pipeline: a new camera image starts a GPU read-back (several frames long); finished read-backs are
        /// handed to the model, oldest first. Several read-backs run at once so the delay doesn't limit the FPS.
        /// </summary>
        private void CreateFaceDetector(MpDelegate delegateType)
        {
            if (faceModel == null)
            {
                Debug.LogWarning($"[{nameof(MediaPipePoseSource)}] No face model assigned: the face check is off. " +
                                 "Drag blaze_face_short_range.bytes into 'Face Model'.");
                return;
            }

            try
            {
                var options = new MpFaceDetectorOptions(
                    new Mediapipe.Tasks.Core.BaseOptions(delegateType, modelAssetBuffer: faceModel.bytes),
                    runningMode: MpRunningMode.LIVE_STREAM,
                    minDetectionConfidence: minFaceConfidence,
                    minSuppressionThreshold: 0.3f,
                    numFaces: MaxFaces,
                    resultCallback: OnFaceResult);
                _faceDetector = MpFaceDetector.CreateFromOptions(options, delegateType == MpDelegate.GPU ? GpuManager.GpuResources : null);
            }
            catch (System.Exception e)
            {
                _faceDetector = null;
                Debug.LogWarning($"[{nameof(MediaPipePoseSource)}] The face detector could not start, so the face check is off: {e.Message}");
            }
        }

        private IEnumerator RunLoop()
        {
            var processingOptions = new Mediapipe.Tasks.Vision.Core.ImageProcessingOptions(rotationDegrees: 0);

            while (_landmarker != null)
            {
                // 1. Start reading the newest camera image (never an old one: skipping ahead keeps latency low).
                if (_cameraUpdated && _webCam != null && _webCam.isPlaying && _inFlight.Count < framesInFlight &&
                    _framePool.TryGetTextureFrame(out var textureFrame))
                {
                    _cameraUpdated = false;

                    // Always mirror the image (selfie view) so it matches what the player sees.
                    var rotation = (RotationAngle)_webCam.videoRotationAngle;
                    var flips = ImageTransformationOptions.Build(true, _webCam.videoVerticallyMirrored, rotation);
                    _inFlight.Enqueue(new InFlight
                    {
                        frame = textureFrame,
                        request = textureFrame.ReadTextureAsync(_webCam, flips.flipHorizontally, flips.flipVertically),
                        rotation = (int)rotation,
                        startTime = Time.realtimeSinceStartup,
                    });
                }

                // 2. Give finished read-backs to the model, in order.
                while (_inFlight.Count > 0 && _inFlight.Peek().request.done && _landmarker != null)
                {
                    var item = _inFlight.Dequeue();
                    _readbackMs = Mathf.Lerp(_readbackMs, (Time.realtimeSinceStartup - item.startTime) * 1000f, 0.1f);

                    if (item.request.hasError)
                    {
                        item.frame.Release();
                        continue;
                    }

                    var image = item.frame.BuildCPUImage();

                    // Every so often the same picture also goes to the face detector (its own Image object over the same pixels).
                    var checkFace = _faceDetector != null && Time.realtimeSinceStartup >= _nextFaceTime;
                    var faceImage = checkFace ? item.frame.BuildCPUImage() : null;
                    item.frame.Release();

                    // MediaPipe requires strictly increasing timestamps.
                    var timestamp = _clock.ElapsedMilliseconds;
                    if (timestamp <= _lastTimestampMs) timestamp = _lastTimestampMs + 1;
                    _lastTimestampMs = timestamp;

                    _submittedRotation = item.rotation;
                    _landmarker.DetectAsync(image, timestamp, processingOptions);
                    _submitted++;

                    if (checkFace) SubmitFace(faceImage, item.rotation, timestamp, processingOptions);
                }

                yield return null;
            }
        }

        private void SubmitFace(MpImage faceImage, int rotation, long timestamp, Mediapipe.Tasks.Vision.Core.ImageProcessingOptions processingOptions)
        {
            _nextFaceTime = Time.realtimeSinceStartup + faceCheckInterval;
            if (timestamp <= _lastFaceTimestampMs) timestamp = _lastFaceTimestampMs + 1;
            _lastFaceTimestampMs = timestamp;

            _faceImageWidth = Mathf.Max(_webCam.width, 1);
            _faceImageHeight = Mathf.Max(_webCam.height, 1);
            _faceRotation = rotation;
            try
            {
                _faceDetector.DetectAsync(faceImage, timestamp, processingOptions);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[{nameof(MediaPipePoseSource)}] Face check failed: {e.Message}");
            }
        }

        // Called on MediaPipe's thread. Boxes are in pixels of the image that was sent; keep them as fractions.
        private void OnFaceResult(FaceDetectionResult result, MpImage image, long timestampMs)
        {
            lock (_faceLock)
            {
                var width = (float)_faceImageWidth;
                var height = (float)_faceImageHeight;
                var count = 0;
                if (result.detections != null)
                {
                    foreach (var detection in result.detections)
                    {
                        if (count >= MaxFaces) break;
                        var score = detection.categories != null && detection.categories.Count > 0 ? detection.categories[0].score : 1f;
                        if (score < minFaceConfidence) continue;

                        var box = detection.boundingBox;
                        var o = count * 5;
                        _pendingFace[o] = box.left / width;
                        _pendingFace[o + 1] = box.top / height;
                        _pendingFace[o + 2] = box.right / width;
                        _pendingFace[o + 3] = box.bottom / height;
                        _pendingFace[o + 4] = score;
                        count++;
                    }
                }
                _pendingFaceCount = count;
                _pendingFaceRotation = _faceRotation;
                _pendingFaceVersion++;
            }
        }

        /// <summary>Turns the latest face boxes into the same upright, mirrored screen space as the pose.</summary>
        private void UpdateFaces()
        {
            int count, rotation;
            lock (_faceLock)
            {
                if (_pendingFaceVersion == _consumedFaceVersion) return;
                _consumedFaceVersion = _pendingFaceVersion;
                count = _pendingFaceCount;
                rotation = _pendingFaceRotation;
                System.Array.Copy(_pendingFace, _workingFace, count * 5);
            }

            var rotationAngle = (RotationAngle)rotation;
            for (var i = 0; i < count; i++)
            {
                var o = i * 5;
                var a = ToScreen(_workingFace[o], _workingFace[o + 1], rotationAngle);
                var b = ToScreen(_workingFace[o + 2], _workingFace[o + 3], rotationAngle);
                var min = new Vector2(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y));
                var max = new Vector2(Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
                _faces[i] = new FaceBox { center = (min + max) * 0.5f, size = max - min, score = _workingFace[o + 4] };
            }
            FaceCount = count;
            FaceResultId++;
        }

        // Called on MediaPipe's thread. Copy everything out immediately: the result is reused afterwards.
        private void OnPoseResult(PoseLandmarkerResult result, MpImage image, long timestampMs)
        {
            lock (_lock)
            {
                _pending.timestampMs = timestampMs;
                _pending.rotation = _submittedRotation;
                _pending.hasPose = result.poseLandmarks != null && result.poseLandmarks.Count > 0 &&
                                   result.poseWorldLandmarks != null && result.poseWorldLandmarks.Count > 0;

                if (_pending.hasPose)
                {
                    var normalized = result.poseLandmarks[0].landmarks;
                    var world = result.poseWorldLandmarks[0].landmarks;
                    var count = Mathf.Min(PoseJoints.Count, Mathf.Min(normalized.Count, world.Count));
                    for (var i = 0; i < count; i++)
                    {
                        var n = normalized[i];
                        var w = world[i];
                        _pending.normalized[i] = new Vector3(n.x, n.y, 0f);
                        _pending.world[i] = new Vector3(w.x, w.y, w.z);
                        _pending.visibility[i] = n.visibility ?? 1f;
                    }
                }

                _pendingVersion++;
            }

            System.Threading.Interlocked.Increment(ref _results);
            _modelMs = Mathf.Lerp(_modelMs, _clock.ElapsedMilliseconds - timestampMs, 0.1f);
            PerformanceHud.ReportTrackingResult();
        }

        private void UpdateStats()
        {
            if (_webCam != null && _webCam.didUpdateThisFrame)
            {
                _cameraFrames++;
                _cameraUpdated = true;
            }

            _statsTimer += Time.unscaledDeltaTime;
            if (_statsTimer < 1f) return;

            var results = System.Threading.Interlocked.Exchange(ref _results, 0);
            _stats = new PipelineStats
            {
                cameraFps = _cameraFrames / _statsTimer,
                submittedFps = _submitted / _statsTimer,
                resultFps = results / _statsTimer,
                modelMs = _modelMs,
                readbackMs = _readbackMs,
            };
            _cameraFrames = _submitted = 0;
            _statsTimer = 0f;
        }

        private void Update()
        {
            UpdateStats();
            UpdateFaces();

            lock (_lock)
            {
                if (_pendingVersion == _consumedVersion) return;
                _consumedVersion = _pendingVersion;
                _working.CopyFrom(_pending);
            }

            ConvertToPlayerSpace(_working, _frame, swapLeftRight);
            Emit(_frame);
        }

        /// <summary>
        /// MediaPipe image space -> player space (see <see cref="PoseFrame"/>).
        /// Undoes the camera's rotation and, because the image was mirrored, swaps left/right labels.
        /// </summary>
        private static void ConvertToPlayerSpace(RawPose raw, PoseFrame frame, bool swapLeftRight)
        {
            frame.time = raw.timestampMs / 1000.0;
            frame.hasPose = raw.hasPose;
            if (!raw.hasPose)
            {
                frame.Clear(frame.time);
                return;
            }

            var rotation = (RotationAngle)raw.rotation;
            // The image->screen mapping is a swap/flip of axes, so its linear part also turns world x/y upright.
            var origin = ToScreen(0f, 0f, rotation);

            for (var i = 0; i < PoseJoints.Count; i++)
            {
                var source = swapLeftRight ? PoseJoints.Opposite(i) : i;
                var n = raw.normalized[source];
                var w = raw.world[source];

                frame.screen[i] = ToScreen(n.x, n.y, rotation);

                var upright = ToScreen(w.x, w.y, rotation) - origin;
                // MediaPipe z: smaller = closer to the camera. Player space z: + = towards the camera.
                frame.position[i] = new Vector3(upright.x, upright.y, -w.z);
                frame.visibility[i] = raw.visibility[source];
            }

            frame.CenterOnShoulders();
        }

        private static Vector2 ToScreen(float x, float y, RotationAngle rotation)
        {
            var p = ImageCoordinate.ImageNormalizedToLocalPoint(x, y, 0f, 0f, 1f, 0f, 1f, 1f, rotation, false);
            return new Vector2(p.x, p.y);
        }

        private bool StartCamera()
        {
            var devices = WebCamTexture.devices;
            if (devices == null || devices.Length == 0)
            {
                _status = "No camera found";
                Debug.LogError($"[{nameof(MediaPipePoseSource)}] {_status}");
                return false;
            }

            var names = new string[devices.Length];
            for (var i = 0; i < devices.Length; i++) names[i] = $"'{devices[i].name}'{(devices[i].isFrontFacing ? " (front)" : "")}";
            Debug.Log($"[{nameof(MediaPipePoseSource)}] Cameras: {string.Join(", ", names)}");

            var chosen = devices[0];
            var found = false;
            if (!string.IsNullOrEmpty(cameraName))
            {
                foreach (var d in devices)
                {
                    if (d.name == cameraName) { chosen = d; found = true; break; }
                }
                if (!found) Debug.LogWarning($"[{nameof(MediaPipePoseSource)}] Camera '{cameraName}' not found, using '{chosen.name}'.");
            }
            if (!found && preferFrontCamera)
            {
                foreach (var d in devices)
                {
                    if (d.isFrontFacing) { chosen = d; break; }
                }
            }

            _webCam = new WebCamTexture(chosen.name, requestedResolution.x, requestedResolution.y, requestedFps);
            _webCam.Play();
            _status = $"Starting camera '{chosen.name}'...";
            return true;
        }

        private static IEnumerator RequestCameraPermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Permission.HasUserAuthorizedPermission(Permission.Camera)) yield break;
            Permission.RequestUserPermission(Permission.Camera);
            // Wait for the system dialog to be answered (or give up after 30 s).
            var waited = 0f;
            while (!Permission.HasUserAuthorizedPermission(Permission.Camera) && waited < 30f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
#else
            yield break;
#endif
        }

        private static bool HasCameraPermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(Permission.Camera);
#else
            return true;
#endif
        }

        private void OnGUI()
        {
            if (!showCameraPreview || _webCam == null || _webCam.width <= 16) return;

            // Small mirrored camera preview in the top-right corner, for checking you're in frame.
            var height = UnityEngine.Screen.height * 0.25f;
            var width = height * _webCam.width / _webCam.height;
            var safe = UnityEngine.Screen.safeArea;
            var rect = new Rect(safe.xMax - width - 16f, (UnityEngine.Screen.height - safe.yMax) + 16f, width, height);

            var texCoords = _webCam.videoVerticallyMirrored ? new Rect(1f, 1f, -1f, -1f) : new Rect(1f, 0f, -1f, 1f);
            var previous = GUI.matrix;
            GUIUtility.RotateAroundPivot(_webCam.videoRotationAngle, rect.center);
            GUI.DrawTextureWithTexCoords(rect, _webCam, texCoords);
            GUI.matrix = previous;

            if (showPoseOverlay) DrawPoseOverlay(rect);
        }

        private static readonly PoseJoint[] OverlayJoints =
        {
            PoseJoint.LeftShoulder, PoseJoint.RightShoulder, PoseJoint.LeftElbow, PoseJoint.RightElbow,
            PoseJoint.LeftWrist, PoseJoint.RightWrist,
        };

        private static readonly PoseJoint[] LeftFingers = { PoseJoint.LeftWrist, PoseJoint.LeftPinky, PoseJoint.LeftIndex, PoseJoint.LeftThumb };
        private static readonly PoseJoint[] RightFingers = { PoseJoint.RightWrist, PoseJoint.RightPinky, PoseJoint.RightIndex, PoseJoint.RightThumb };

        private float _overlayLogTime;
        private Texture2D _overlayWhite;
        private GUIStyle _overlayLabel;

        /// <summary>
        /// Draws the latest tracked joints on the preview picture. The pose's screen coordinates are 0..1 across the
        /// upright, mirrored picture (x right, y up), which is exactly what the preview shows. If the dots don't sit on
        /// your body here, the mapping (mirror / rotation) is wrong; if they do, the problem is elsewhere.
        /// </summary>
        private void DrawPoseOverlay(Rect previewRect)
        {
            _overlayWhite ??= Texture2D.whiteTexture;
            _overlayLabel ??= new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false };

            // A 90/270 degree camera is shown rotated, so the picture's visible rectangle swaps width and height.
            var rotated = _webCam.videoRotationAngle == 90 || _webCam.videoRotationAngle == 270;
            var picture = rotated
                ? new Rect(previewRect.center.x - previewRect.height * 0.5f, previewRect.center.y - previewRect.width * 0.5f, previewRect.height, previewRect.width)
                : previewRect;

            var pose = _frame;
            var lines = new System.Text.StringBuilder();
            lines.AppendLine($"rot {_webCam.videoRotationAngle}  vMirror {_webCam.videoVerticallyMirrored}  {_webCam.width}x{_webCam.height}");

            if (!pose.hasPose)
            {
                lines.AppendLine("no pose");
            }
            else
            {
                foreach (var joint in OverlayJoints)
                {
                    if (pose.Visibility(joint) < 0.3f) continue;
                    var left = PoseJoints.IsLeft(joint);
                    var color = left ? new Color(0.25f, 0.55f, 1f) : new Color(1f, 0.3f, 0.3f);
                    var size = joint == PoseJoint.LeftWrist || joint == PoseJoint.RightWrist ? 8f : 5f;
                    OverlayDot(picture, pose.ScreenPoint(joint), color, size);
                }
                // Where the game puts the hand (average of wrist, pinky, index and thumb): white.
                OverlayDot(picture, FingerAverage(pose, LeftFingers), Color.white, 4f);
                OverlayDot(picture, FingerAverage(pose, RightFingers), Color.white, 4f);

                var ls = pose.ScreenPoint(PoseJoint.LeftShoulder);
                var rs = pose.ScreenPoint(PoseJoint.RightShoulder);
                var lw = pose.ScreenPoint(PoseJoint.LeftWrist);
                var rw = pose.ScreenPoint(PoseJoint.RightWrist);
                lines.AppendLine($"shoulders x {ls.x:F2} / {rs.x:F2}   (edge < {BodyChecks.EdgeMargin:F2} or > {1f - BodyChecks.EdgeMargin:F2})");
                lines.AppendLine($"wrists  L ({lw.x:F2},{lw.y:F2})  R ({rw.x:F2},{rw.y:F2})");

                var minX = Mathf.Min(ls.x, rs.x);
                var maxX = Mathf.Max(ls.x, rs.x);
                if (minX < BodyChecks.EdgeMargin || maxX > 1f - BodyChecks.EdgeMargin)
                {
                    lines.AppendLine("SHOULDER AT EDGE -> 'too far left/right'");
                    if (Time.unscaledTime - _overlayLogTime > 1f)
                    {
                        _overlayLogTime = Time.unscaledTime;
                        Debug.Log($"[Tracking] shoulder at the picture edge: x {ls.x:F3} / {rs.x:F3}, rotation {_webCam.videoRotationAngle}, " +
                                  $"vertically mirrored {_webCam.videoVerticallyMirrored}, camera {_webCam.width}x{_webCam.height}, " +
                                  $"wrists L ({lw.x:F2},{lw.y:F2}) R ({rw.x:F2},{rw.y:F2})");
                    }
                }
            }

            var height = _overlayLabel.fontSize * 1.4f;
            var y = previewRect.yMax + 4f;
            foreach (var line in lines.ToString().Split('\n'))
            {
                if (line.Length == 0) continue;
                GUI.Label(new Rect(previewRect.xMin - 260f, y, previewRect.width + 260f, height), line, _overlayLabel);
                y += height;
            }
        }

        private static Vector2 FingerAverage(PoseFrame pose, PoseJoint[] joints)
        {
            var sum = Vector2.zero;
            var count = 0;
            foreach (var joint in joints)
            {
                if (pose.Visibility(joint) < 0.3f) continue;
                sum += pose.ScreenPoint(joint);
                count++;
            }
            return count > 0 ? sum / count : new Vector2(-10f, -10f);
        }

        /// <summary>A dot at a pose screen position (0..1, y up) on the picture rectangle (GUI pixels, y down).</summary>
        private void OverlayDot(Rect picture, Vector2 screen, Color color, float size)
        {
            if (screen.x < -1f) return; // off-screen marker for a missing point
            var x = picture.x + screen.x * picture.width;
            var y = picture.y + (1f - screen.y) * picture.height;
            var previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(x - size * 0.5f, y - size * 0.5f, size, size), _overlayWhite);
            GUI.color = previous;
        }

        private void OnDestroy()
        {
            var landmarker = _landmarker;
            _landmarker = null; // stops RunLoop
            _inFlight.Clear();
            landmarker?.Close();

            var faceDetector = _faceDetector;
            _faceDetector = null;
            faceDetector?.Close();

            _framePool?.Dispose();
            _framePool = null;

            if (_webCam != null)
            {
                _webCam.Stop();
                Destroy(_webCam);
                _webCam = null;
            }
        }

        private void OnApplicationQuit()
        {
            if (_gpuInitializedHere) GpuManager.Shutdown();
        }
    }
}

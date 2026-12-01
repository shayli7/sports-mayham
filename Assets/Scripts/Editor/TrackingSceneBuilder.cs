using System.IO;
using System.Linq;
using SportsMayhem.Avatar;
using SportsMayhem.Boxing;
using SportsMayhem.Calibration;
using SportsMayhem.Gestures;
using SportsMayhem.Tracking;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SportsMayhem.EditorTools
{
    /// <summary>Menu: Sports Mayhem > Create Tracking Test Scene / Create Boxing Scene.</summary>
    public static class TrackingSceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/TrackingTest.unity";
        private const string BoxingScenePath = "Assets/Scenes/Boxing.unity";
        private const string MediaPipePackageFolder = "Packages/com.github.homuler.mediapipe";

        [MenuItem("Sports Mayhem/Create Tracking Test Scene")]
        public static void CreateScene()
        {
            if (File.Exists(ScenePath) &&
                !EditorUtility.DisplayDialog("Tracking Test Scene", $"{ScenePath} already exists. Replace it?", "Replace", "Cancel"))
            {
                return;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            // Third-person camera behind and above the robot, looking forward (+z): you see your avatar from behind.
            var camera = Camera.main;
            if (camera != null)
            {
                camera.transform.SetPositionAndRotation(new Vector3(0f, 1.8f, -2.1f), Quaternion.Euler(12f, 0f, 0f));
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.12f, 0.13f, 0.16f);
            }

            var (tracker, _, modelsFound) = CreateTrackingRig();

            var robot = new GameObject("Robot Avatar");
            robot.transform.position = new Vector3(0f, 1.4f, 0f); // shoulder height
            SetReferences(robot.AddComponent<RobotAvatar>(), ("tracker", tracker));

            // Small debug stick figure off to the side (raw tracking, for comparison with the robot).
            var figure = new GameObject("Pose Debug View");
            figure.transform.position = new Vector3(1.3f, 1.5f, 0.6f);
            figure.transform.localScale = Vector3.one * 0.5f;
            var view = figure.AddComponent<PoseDebugView>();
            SetReferences(view, ("tracker", tracker));

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Floor";
            floor.transform.localScale = new Vector3(2f, 1f, 2f);

            new GameObject("Performance HUD").AddComponent<PerformanceHud>();

            SaveAndReport(scene, ScenePath, modelsFound);
        }

        [MenuItem("Sports Mayhem/Create Boxing Scene")]
        public static void CreateBoxingScene()
        {
            if (File.Exists(BoxingScenePath) &&
                !EditorUtility.DisplayDialog("Boxing Scene", $"{BoxingScenePath} already exists. Replace it?", "Replace", "Cancel"))
            {
                return;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var (tracker, calibration, modelsFound) = CreateTrackingRig();

            // Player: seen from behind (third person, like Wii Sports Boxing), drawn see-through so the
            // opponent stays visible. Gloves stay solid.
            var player = new GameObject("Player Robot");
            player.transform.position = new Vector3(0f, 1.4f, 0f);
            var avatar = player.AddComponent<RobotAvatar>();
            SetReferences(avatar, ("tracker", tracker), ("ghostMaterial", GetOrCreateGhostMaterial()));
            SetFloat(avatar, "bodyOpacity", 0.35f);
            // Longer arms than the default robot so punches visibly reach the opponent.
            SetFloat(avatar, "upperArmLength", 0.36f);
            SetFloat(avatar, "forearmLength", 0.36f);

            var camera = Camera.main;
            BoxingCamera boxingCamera = null;
            if (camera != null)
            {
                // Behind and above the player's robot, looking past it at the opponent.
                camera.transform.SetPositionAndRotation(new Vector3(0f, 2.1f, -1.5f), Quaternion.Euler(12f, 0f, 0f));
                camera.fieldOfView = 60f;
                camera.nearClipPlane = 0.1f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.05f, 0.05f, 0.08f);
                boxingCamera = camera.gameObject.AddComponent<BoxingCamera>();
                SetReferences(boxingCamera, ("avatar", avatar));
                SetFloat(boxingCamera, "followBody", 0.6f);
            }

            // Opponent faces the player.
            var opponentObject = new GameObject("Opponent");
            opponentObject.transform.SetPositionAndRotation(new Vector3(0f, 1.4f, 1.0f), Quaternion.Euler(0f, 180f, 0f));
            var opponent = opponentObject.AddComponent<BoxingOpponent>();

            new GameObject("Ring").AddComponent<BoxingRing>();

            var game = new GameObject("Boxing");
            var punches = game.AddComponent<PunchDetector>();
            var defense = game.AddComponent<DefenseDetector>();
            var match = game.AddComponent<BoxingMatch>();
            var feel = game.AddComponent<BoxingFeel>();
            var hud = game.AddComponent<BoxingHud>();
            SetReferences(punches, ("tracker", tracker));
            SetReferences(defense, ("tracker", tracker));
            SetReferences(match, ("calibration", calibration), ("punches", punches), ("defense", defense), ("opponent", opponent));
            SetReferences(feel, ("match", match), ("calibration", calibration), ("boxingCamera", boxingCamera));
            SetReferences(hud, ("match", match), ("feel", feel), ("calibration", calibration));

            new GameObject("Performance HUD").AddComponent<PerformanceHud>();

            SaveAndReport(scene, BoxingScenePath, modelsFound);
        }

        /// <summary>Camera tracking, smoothing, recorder and calibration: shared by every scene.</summary>
        private static (PoseTracker tracker, CalibrationController calibration, bool modelsFound) CreateTrackingRig()
        {
            var tracking = new GameObject("Tracking");
            var live = tracking.AddComponent<MediaPipePoseSource>();
            var playback = tracking.AddComponent<PlaybackPoseSource>();
            var tracker = tracking.AddComponent<PoseTracker>();
            var recorder = tracking.AddComponent<PoseRecorder>();
            var calibration = tracking.AddComponent<CalibrationController>();

            var lite = FindModel("pose_landmarker_lite");
            var full = FindModel("pose_landmarker_full");
            SetReferences(live, ("liteModel", lite), ("fullModel", full));
            SetReferences(tracker, ("liveSource", live), ("playbackSource", playback));
            SetReferences(recorder, ("tracker", tracker));
            SetReferences(calibration, ("tracker", tracker));
            return (tracker, calibration, lite != null && full != null);
        }

        private static void SaveAndReport(UnityEngine.SceneManagement.Scene scene, string path, bool modelsFound)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            EditorSceneManager.SaveScene(scene, path);
            AddToBuildSettingsFirst(path);

            if (!modelsFound)
            {
                EditorUtility.DisplayDialog("Sports Mayhem",
                    "Scene created, but the pose models were not found.\n\n" +
                    "Select the 'Tracking' object and drag pose_landmarker_lite.bytes and pose_landmarker_full.bytes " +
                    "(from Packages > MediaPipe Unity Plugin) into Media Pipe Pose Source.", "OK");
            }
            else
            {
                Debug.Log($"[Sports Mayhem] Created {path} and made it the first scene in the build.");
            }
        }

        [MenuItem("Sports Mayhem/Clear Saved Calibration")]
        public static void ClearCalibration()
        {
            PlayerCalibration.Clear();
            Debug.Log("[Sports Mayhem] Saved calibration cleared. Calibration will run on the next Play.");
        }

        [MenuItem("Sports Mayhem/Open Pose Recordings Folder")]
        public static void OpenRecordingsFolder()
        {
            Directory.CreateDirectory(PoseRecorder.RecordingsFolder);
            EditorUtility.RevealInFinder(PoseRecorder.RecordingsFolder);
        }

        private static TextAsset FindModel(string fileName)
        {
            var folders = AssetDatabase.IsValidFolder(MediaPipePackageFolder)
                ? new[] { "Assets", MediaPipePackageFolder }
                : new[] { "Assets" };

            return AssetDatabase.FindAssets(fileName, folders)
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Where(path => Path.GetFileName(path) == fileName + ".bytes")
                .Select(path => AssetDatabase.LoadAssetAtPath<TextAsset>(path))
                .FirstOrDefault(asset => asset != null);
        }

        private static void SetReferences(Object target, params (string field, Object value)[] references)
        {
            var serialized = new SerializedObject(target);
            foreach (var (field, value) in references)
            {
                var property = serialized.FindProperty(field);
                if (property == null)
                {
                    Debug.LogError($"[Sports Mayhem] Field '{field}' not found on {target.GetType().Name}.");
                    continue;
                }
                property.objectReferenceValue = value;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>
        /// Transparent URP Lit material for see-through avatars. Saved as an asset so Android builds
        /// include the transparent shader variant.
        /// </summary>
        private static Material GetOrCreateGhostMaterial()
        {
            const string path = "Assets/Materials/AvatarGhost.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) return existing;

            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
            {
                Debug.LogWarning("[Sports Mayhem] URP Lit shader not found; the player robot will be solid.");
                return null;
            }

            var material = new Material(shader) { name = "AvatarGhost" };
            material.SetFloat("_Surface", 1f); // Transparent
            material.SetFloat("_Blend", 0f);   // Alpha
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            material.color = new Color(1f, 1f, 1f, 0.35f);

            Directory.CreateDirectory("Assets/Materials");
            AssetDatabase.CreateAsset(material, path);
            AssetDatabase.SaveAssets();
            return material;
        }

        private static void SetBool(Object target, string field, bool value)
        {
            var serialized = new SerializedObject(target);
            var property = serialized.FindProperty(field);
            if (property == null)
            {
                Debug.LogError($"[Sports Mayhem] Field '{field}' not found on {target.GetType().Name}.");
                return;
            }
            property.boolValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetFloat(Object target, string field, float value)
        {
            var serialized = new SerializedObject(target);
            var property = serialized.FindProperty(field);
            if (property == null)
            {
                Debug.LogError($"[Sports Mayhem] Field '{field}' not found on {target.GetType().Name}.");
                return;
            }
            property.floatValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void AddToBuildSettingsFirst(string scenePath)
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.path != scenePath).ToList();
            scenes.Insert(0, new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}

using System.IO;
using System.Linq;
using SportsMayhem.Avatar;
using SportsMayhem.Boxing;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using SportsMayhem.TableTennis;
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
        private const string TableTennisScenePath = "Assets/Scenes/TableTennis.unity";
        private const string MediaPipePackageFolder = "Packages/com.github.homuler.mediapipe";

        [MenuItem("Sports Mayhem/Create Tracking Test Scene")]
        public static void CreateScene()
        {
            if (!ConfirmReplace(ScenePath)) return;
            PrefabLibrary.EnsureAll();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            // Third-person camera behind and above the character, looking forward (+z).
            var camera = Camera.main;
            if (camera != null)
            {
                camera.transform.SetPositionAndRotation(new Vector3(0f, 1.8f, -2.1f), Quaternion.Euler(12f, 0f, 0f));
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.12f, 0.13f, 0.16f);
            }

            var (tracker, _, modelsFound) = CreateTrackingRig();
            CreatePlayer(tracker, bodyOpacity: 1f);

            // Small debug stick figure off to the side (raw tracking, for comparison with the character).
            var figure = new GameObject("Pose Debug View");
            figure.transform.position = new Vector3(1.3f, 1.5f, 0.6f);
            figure.transform.localScale = Vector3.one * 0.5f;
            SetReferences(figure.AddComponent<PoseDebugView>(), ("tracker", tracker));

            PlacePrefab(PrefabLibrary.Floor, Vector3.zero);
            new GameObject("Performance HUD").AddComponent<PerformanceHud>();

            SaveAndReport(scene, ScenePath, modelsFound);
        }

        [MenuItem("Sports Mayhem/Create Boxing Scene")]
        public static void CreateBoxingScene()
        {
            if (!ConfirmReplace(BoxingScenePath)) return;
            PrefabLibrary.EnsureAll();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var (tracker, calibration, modelsFound) = CreateTrackingRig();

            // Player seen from behind (third person, like Wii Sports Boxing), drawn see-through so the
            // opponent stays visible. Gloves stay solid.
            var avatar = CreatePlayer(tracker, bodyOpacity: 0.35f);

            var camera = Camera.main;
            SportCamera boxingCamera = null;
            if (camera != null)
            {
                camera.transform.SetPositionAndRotation(new Vector3(0f, 2.1f, -1.5f), Quaternion.Euler(12f, 0f, 0f));
                camera.fieldOfView = 60f;
                camera.nearClipPlane = 0.1f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.05f, 0.05f, 0.08f);
                boxingCamera = camera.gameObject.AddComponent<SportCamera>();
                SetReferences(boxingCamera, ("avatar", avatar));
                SetFloat(boxingCamera, "followBody", 0.6f);
            }

            // Opponent faces the player. Its look comes from its Character Prefab field.
            var opponentObject = new GameObject("Opponent");
            opponentObject.transform.SetPositionAndRotation(new Vector3(0f, 1.4f, 1.0f), Quaternion.Euler(0f, 180f, 0f));
            var opponent = opponentObject.AddComponent<BoxingOpponent>();
            SetReferences(opponent, ("characterPrefab", PrefabLibrary.OpponentRobot));

            PlacePrefab(PrefabLibrary.BoxingRing, Vector3.zero);

            var game = new GameObject("Boxing");
            var punches = game.AddComponent<PunchDetector>();
            var defense = game.AddComponent<DefenseDetector>();
            var windup = game.AddComponent<WindupDetector>();
            var match = game.AddComponent<BoxingMatch>();
            var feel = game.AddComponent<BoxingFeel>();
            var hud = game.AddComponent<BoxingHud>();
            var blocks = game.AddComponent<BlockResolver>();
            var blockDebug = game.AddComponent<BlockDebugView>();
            var contact = game.AddComponent<PunchContact>();
            var recovery = game.AddComponent<KnockdownRecovery>();
            SetReferences(recovery, ("match", match), ("player", avatar), ("boxingCamera", boxingCamera));
            SetReferences(punches, ("tracker", tracker));
            SetReferences(defense, ("tracker", tracker));
            SetReferences(windup, ("tracker", tracker), ("defense", defense));
            SetReferences(match, ("calibration", calibration), ("windup", windup), ("punches", punches), ("defense", defense), ("opponent", opponent), ("blocks", blocks), ("contact", contact));
            SetReferences(feel, ("match", match), ("calibration", calibration), ("boxingCamera", boxingCamera), ("player", avatar));
            SetReferences(blocks, ("opponent", opponent), ("player", avatar), ("defense", defense));
            SetReferences(contact, ("opponent", opponent), ("player", avatar));
            SetReferences(blockDebug, ("resolver", blocks), ("defense", defense), ("opponent", opponent), ("contact", contact),
                ("transparentMaterial", PrefabLibrary.GhostMaterial));
            SetReferences(hud, ("match", match), ("feel", feel), ("calibration", calibration));

            new GameObject("Performance HUD").AddComponent<PerformanceHud>();

            SaveAndReport(scene, BoxingScenePath, modelsFound);
        }

        [MenuItem("Sports Mayhem/Create Table Tennis Scene")]
        public static void CreateTableTennisScene()
        {
            if (!ConfirmReplace(TableTennisScenePath)) return;
            PrefabLibrary.EnsureAll();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var (tracker, calibration, modelsFound) = CreateTrackingRig();

            // Player behind the near end of the table, seen from behind (third person, like Wii Sports), see-through body.
            var playerHeight = 1.25f;
            var avatar = CreatePlayer(tracker, 0.35f, new Vector3(0f, playerHeight, -2.25f));
            var playerObject = avatar.gameObject;
            var paddle = playerObject.AddComponent<PlayerPaddle>();
            var strike = playerObject.AddComponent<PlayerStrike>();
            SetReferences(paddle, ("player", avatar), ("paddlePrefab", PrefabLibrary.PaddlePlayerPrefab));
            SetReferences(strike, ("paddle", paddle));

            var camera = Camera.main;
            SportCamera sportCamera = null;
            if (camera != null)
            {
                camera.transform.SetPositionAndRotation(new Vector3(0f, 2.3f, -4.4f), Quaternion.Euler(17f, 0f, 0f));
                camera.fieldOfView = 58f;
                camera.nearClipPlane = 0.1f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.07f, 0.08f, 0.11f);
                sportCamera = camera.gameObject.AddComponent<SportCamera>();
                SetReferences(sportCamera, ("avatar", avatar));
                SetFloat(sportCamera, "followBody", 0.6f);
            }

            var table = PlaceComponent<TableTennisTable>(PrefabLibrary.TableTennisTablePrefab, Vector3.zero);
            PlacePrefab(PrefabLibrary.Floor, Vector3.zero);

            var ball = PlaceComponent<PingPongBall>(PrefabLibrary.PingPongBallPrefab, new Vector3(0f, 1.2f, -1f));
            SetReferences(ball, ("table", table));

            // The opponent faces the player. Its look comes from its Character Prefab and Paddle Prefab fields.
            var opponentObject = new GameObject("Opponent");
            opponentObject.transform.SetPositionAndRotation(new Vector3(0f, playerHeight, 2.25f), Quaternion.Euler(0f, 180f, 0f));
            var opponent = opponentObject.AddComponent<TableTennisOpponent>();
            SetReferences(opponent, ("ball", ball), ("playerTarget", playerObject.transform),
                ("characterPrefab", PrefabLibrary.OpponentRobot), ("paddlePrefab", PrefabLibrary.PaddleOpponentPrefab));

            var game = new GameObject("Table Tennis");
            var match = game.AddComponent<TableTennisMatch>();
            var hud = game.AddComponent<TableTennisHud>();
            var feel = game.AddComponent<TableTennisFeel>();
            SetReferences(match, ("calibration", calibration), ("table", table), ("ball", ball), ("paddle", paddle), ("strike", strike), ("opponent", opponent));
            SetReferences(hud, ("match", match), ("calibration", calibration), ("strike", strike), ("paddle", paddle));
            SetReferences(feel, ("match", match), ("sportCamera", sportCamera));

            var marker = PlaceComponent<BounceMarker>(PrefabLibrary.BounceMarkerPrefab, Vector3.zero);
            SetReferences(marker, ("match", match), ("player", playerObject.transform));

            new GameObject("Performance HUD").AddComponent<PerformanceHud>();

            SaveAndReport(scene, TableTennisScenePath, modelsFound);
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

        // ---------- Building blocks ----------

        /// <summary>
        /// The player: an empty "Player" object with the driver. The look comes from its Character Prefab
        /// field (PlayerRobot by default): swap that field to change the model.
        /// </summary>
        private static PlayerAvatarDriver CreatePlayer(PoseTracker tracker, float bodyOpacity, Vector3? position = null)
        {
            var player = new GameObject("Player");
            player.transform.position = position ?? new Vector3(0f, 1.4f, 0f); // shoulder height
            var driver = player.AddComponent<PlayerAvatarDriver>();
            SetReferences(driver, ("tracker", tracker), ("characterPrefab", PrefabLibrary.PlayerRobot), ("ghostMaterial", PrefabLibrary.GhostMaterial));
            SetFloat(driver, "bodyOpacity", bodyOpacity);
            return driver;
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
            var light = tracking.AddComponent<LightMeter>();
            var presence = tracking.AddComponent<PlayerPresence>();

            var lite = FindModel("pose_landmarker_lite");
            var full = FindModel("pose_landmarker_full");
            var face = FindModel("blaze_face_short_range");
            SetReferences(live, ("liteModel", lite), ("fullModel", full), ("faceModel", face));
            if (face == null)
            {
                Debug.LogWarning("[Sports Mayhem] blaze_face_short_range.bytes was not found, so the face check is off. " +
                                 "Drag it into 'Face Model' on the Tracking object's Media Pipe Pose Source.");
            }
            SetReferences(presence, ("tracker", tracker));
            SetReferences(tracker, ("liveSource", live), ("playbackSource", playback));
            SetReferences(recorder, ("tracker", tracker));
            SetReferences(light, ("tracker", tracker));
            SetReferences(calibration, ("tracker", tracker), ("lightMeter", light), ("presence", presence));
            return (tracker, calibration, lite != null && full != null);
        }

        /// <summary>Puts a prefab in the scene and returns one of its components (the prefab's root must have it).</summary>
        private static T PlaceComponent<T>(GameObject prefab, Vector3 position) where T : Component
        {
            if (prefab == null) return null;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            instance.transform.position = position;
            return instance.GetComponent<T>();
        }

        private static void PlacePrefab(GameObject prefab, Vector3 position)
        {
            if (prefab == null) return;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            instance.transform.position = position;
        }

        private static bool ConfirmReplace(string path)
        {
            if (File.Exists(path) &&
                !EditorUtility.DisplayDialog("Sports Mayhem", $"{path} already exists. Replace it?", "Replace", "Cancel"))
            {
                return false;
            }
            return EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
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

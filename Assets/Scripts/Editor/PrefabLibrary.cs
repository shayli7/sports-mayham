using System;
using System.IO;
using SportsMayhem.Avatar;
using SportsMayhem.TableTennis;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SportsMayhem.EditorTools
{
    /// <summary>
    /// Creates the game's default models as prefabs (and their materials), organized by category:
    ///
    ///   Assets/Prefabs/Characters    PlayerRobot, OpponentRobot
    ///   Assets/Prefabs/Environment   BoxingRing, TableTennisTable, Floor
    ///   Assets/Prefabs/Props         PingPongBall, PaddlePlayer, PaddleOpponent, BounceMarker
    ///   Assets/Materials/Characters  | Environment | Props | Effects
    ///   Assets/Models/Characters     | Environment   (put your own imported models here)
    ///
    /// Scene builders call <see cref="EnsureAll"/>, which only creates what's missing. The menu item
    /// "Rebuild Default Prefabs" overwrites the defaults (your own prefabs are never touched).
    /// </summary>
    public static class PrefabLibrary
    {
        public const string PlayerRobotPath = "Assets/Prefabs/Characters/PlayerRobot.prefab";
        public const string OpponentRobotPath = "Assets/Prefabs/Characters/OpponentRobot.prefab";
        public const string BoxingRingPath = "Assets/Prefabs/Environment/BoxingRing.prefab";
        public const string FloorPath = "Assets/Prefabs/Environment/Floor.prefab";
        public const string TableTennisTablePath = "Assets/Prefabs/Environment/TableTennisTable.prefab";
        public const string PingPongBallPath = "Assets/Prefabs/Props/PingPongBall.prefab";
        public const string PaddlePlayerPath = "Assets/Prefabs/Props/PaddlePlayer.prefab";
        public const string PaddleOpponentPath = "Assets/Prefabs/Props/PaddleOpponent.prefab";
        public const string BounceMarkerPath = "Assets/Prefabs/Props/BounceMarker.prefab";
        public const string GhostMaterialPath = "Assets/Materials/Effects/AvatarGhost.mat";

        private static readonly string[] Folders =
        {
            "Assets/Prefabs/Characters", "Assets/Prefabs/Environment", "Assets/Prefabs/Props",
            "Assets/Materials/Characters", "Assets/Materials/Environment", "Assets/Materials/Props", "Assets/Materials/Effects",
            "Assets/Models/Characters", "Assets/Models/Environment",
        };

        public static CharacterRig PlayerRobot => LoadRig(PlayerRobotPath);
        public static CharacterRig OpponentRobot => LoadRig(OpponentRobotPath);
        public static GameObject BoxingRing => AssetDatabase.LoadAssetAtPath<GameObject>(BoxingRingPath);
        public static GameObject Floor => AssetDatabase.LoadAssetAtPath<GameObject>(FloorPath);
        public static GameObject TableTennisTablePrefab => AssetDatabase.LoadAssetAtPath<GameObject>(TableTennisTablePath);
        public static GameObject PingPongBallPrefab => AssetDatabase.LoadAssetAtPath<GameObject>(PingPongBallPath);
        public static GameObject PaddlePlayerPrefab => AssetDatabase.LoadAssetAtPath<GameObject>(PaddlePlayerPath);
        public static GameObject PaddleOpponentPrefab => AssetDatabase.LoadAssetAtPath<GameObject>(PaddleOpponentPath);
        public static GameObject BounceMarkerPrefab => AssetDatabase.LoadAssetAtPath<GameObject>(BounceMarkerPath);
        public static Material GhostMaterial => AssetDatabase.LoadAssetAtPath<Material>(GhostMaterialPath);

        [MenuItem("Sports Mayhem/Rebuild Default Prefabs")]
        public static void RebuildMenu()
        {
            if (!EditorUtility.DisplayDialog("Rebuild Default Prefabs",
                    "This overwrites PlayerRobot, OpponentRobot, BoxingRing, TableTennisTable, Floor and the table tennis props " +
                    "(and their materials) with the defaults.\n\n" +
                    "Your own prefabs are not touched.", "Rebuild", "Cancel"))
            {
                return;
            }
            Build(overwrite: true);
            Debug.Log("[Sports Mayhem] Default prefabs rebuilt.");
        }

        /// <summary>Creates any default prefab or material that doesn't exist yet.</summary>
        public static void EnsureAll() => Build(overwrite: false);

        private static void Build(bool overwrite)
        {
            foreach (var folder in Folders) EnsureFolder(folder);
            AddReadme("Assets/Models/Characters", "Put imported character models (FBX) here. See docs/Characters.md.");
            AddReadme("Assets/Models/Environment", "Put imported environment models (FBX) here.");

            GetOrCreateGhostMaterial(overwrite);
            SavePrefab(PlayerRobotPath, overwrite, BuildPlayerRobot);
            SavePrefab(OpponentRobotPath, overwrite, BuildOpponentRobot);
            SavePrefab(BoxingRingPath, overwrite, BuildBoxingRing);
            SavePrefab(FloorPath, overwrite, BuildFloor);
            SavePrefab(TableTennisTablePath, overwrite, BuildTableTennisTable);
            SavePrefab(PingPongBallPath, overwrite, BuildPingPongBall);
            SavePrefab(PaddlePlayerPath, overwrite, () => BuildPaddle("PaddlePlayer", new Color(0.9f, 0.15f, 0.15f), new Color(0.1f, 0.1f, 0.12f)));
            SavePrefab(PaddleOpponentPath, overwrite, () => BuildPaddle("PaddleOpponent", new Color(0.15f, 0.35f, 0.95f), new Color(0.1f, 0.1f, 0.12f)));
            SavePrefab(BounceMarkerPath, overwrite, BuildBounceMarker);
            AssetDatabase.SaveAssets();
        }

        // ---------- Characters ----------

        private static GameObject BuildPlayerRobot()
        {
            var body = Mat("Characters", "PlayerRobot_Body", new Color(0.85f, 0.86f, 0.9f));
            var accent = Mat("Characters", "PlayerRobot_Accent", new Color(1f, 0.55f, 0.1f));
            var visor = Mat("Characters", "PlayerRobot_Visor", new Color(0.1f, 0.9f, 1f));
            var leftGlove = Mat("Characters", "PlayerRobot_GloveLeft", new Color(0.25f, 0.55f, 1f));
            var rightGlove = Mat("Characters", "PlayerRobot_GloveRight", new Color(1f, 0.3f, 0.3f));

            var root = new GameObject("PlayerRobot");
            var rig = root.AddComponent<CharacterRig>();
            rig.shoulderWidth = 0.5f;
            rig.upperArmLength = 0.34f;
            rig.forearmLength = 0.34f;

            // Chunky body hanging below the shoulders, with a hover ring instead of legs.
            rig.torso = Empty("Torso", root.transform, Vector3.zero);
            Shape(PrimitiveType.Cube, "Chest", rig.torso, new Vector3(0f, -0.25f, 0f), new Vector3(0.48f, 0.5f, 0.32f), body);
            Shape(PrimitiveType.Cube, "Belly Plate", rig.torso, new Vector3(0f, -0.3f, 0.165f), new Vector3(0.25f, 0.25f, 0.02f), accent);
            Shape(PrimitiveType.Cylinder, "Waist", rig.torso, new Vector3(0f, -0.58f, 0f), new Vector3(0.3f, 0.08f, 0.3f), accent);
            Shape(PrimitiveType.Cylinder, "Hover Ring", rig.torso, new Vector3(0f, -0.72f, 0f), new Vector3(0.42f, 0.02f, 0.42f), visor);
            Shape(PrimitiveType.Sphere, "Left Shoulder", rig.torso, new Vector3(-0.25f, 0f, 0f), Vector3.one * 0.15f, accent);
            Shape(PrimitiveType.Sphere, "Right Shoulder", rig.torso, new Vector3(0.25f, 0f, 0f), Vector3.one * 0.15f, accent);
            Shape(PrimitiveType.Cylinder, "Neck", rig.torso, new Vector3(0f, 0.06f, 0f), new Vector3(0.1f, 0.05f, 0.1f), accent);

            // Head pivot at the base of the neck; visor and antenna show which way it faces.
            rig.head = Empty("Head", rig.torso, new Vector3(0f, 0.12f, 0f));
            Shape(PrimitiveType.Cube, "Skull", rig.head, new Vector3(0f, 0.16f, 0f), new Vector3(0.3f, 0.28f, 0.28f), body);
            Shape(PrimitiveType.Cube, "Visor", rig.head, new Vector3(0f, 0.18f, 0.14f), new Vector3(0.24f, 0.08f, 0.02f), visor);
            Shape(PrimitiveType.Cylinder, "Antenna", rig.head, new Vector3(0f, 0.36f, -0.05f), new Vector3(0.02f, 0.07f, 0.02f), accent);
            Shape(PrimitiveType.Sphere, "Antenna Tip", rig.head, new Vector3(0f, 0.44f, -0.05f), Vector3.one * 0.05f, visor);

            rig.leftUpperArm = Limb("Left Upper Arm", root.transform, 0.08f, body);
            rig.leftForearm = Limb("Left Forearm", root.transform, 0.07f, body);
            rig.rightUpperArm = Limb("Right Upper Arm", root.transform, 0.08f, body);
            rig.rightForearm = Limb("Right Forearm", root.transform, 0.07f, body);

            rig.leftGlove = Glove("Left Glove", root.transform, leftGlove, body);
            rig.rightGlove = Glove("Right Glove", root.transform, rightGlove, body);

            PoseArms(rig, new Vector3(-0.16f, 0.12f, 0.3f), new Vector3(0.16f, 0.12f, 0.3f));
            return root;
        }

        private static GameObject BuildOpponentRobot()
        {
            var body = Mat("Characters", "OpponentRobot_Body", new Color(0.25f, 0.22f, 0.3f));
            var accent = Mat("Characters", "OpponentRobot_Accent", new Color(0.65f, 0.2f, 0.9f));
            var eye = Mat("Characters", "OpponentRobot_Eye", new Color(1f, 0.15f, 0.1f));
            var glove = Mat("Characters", "OpponentRobot_Glove", new Color(0.9f, 0.9f, 0.2f));

            var root = new GameObject("OpponentRobot");
            var rig = root.AddComponent<CharacterRig>();
            rig.shoulderWidth = 0.54f;
            rig.upperArmLength = 0.3f;
            rig.forearmLength = 0.3f;

            rig.torso = Empty("Torso", root.transform, Vector3.zero);
            Shape(PrimitiveType.Cube, "Chest", rig.torso, new Vector3(0f, -0.25f, 0f), new Vector3(0.5f, 0.5f, 0.32f), body);
            Shape(PrimitiveType.Cube, "Chest Plate", rig.torso, new Vector3(0f, -0.2f, 0.165f), new Vector3(0.3f, 0.2f, 0.02f), accent);
            Shape(PrimitiveType.Cylinder, "Waist", rig.torso, new Vector3(0f, -0.58f, 0f), new Vector3(0.3f, 0.08f, 0.3f), accent);
            Shape(PrimitiveType.Sphere, "Left Shoulder", rig.torso, new Vector3(-0.27f, 0f, 0f), Vector3.one * 0.16f, accent);
            Shape(PrimitiveType.Sphere, "Right Shoulder", rig.torso, new Vector3(0.27f, 0f, 0f), Vector3.one * 0.16f, accent);

            rig.head = Empty("Head", rig.torso, new Vector3(0f, 0.12f, 0f));
            Shape(PrimitiveType.Sphere, "Skull", rig.head, new Vector3(0f, 0.15f, 0f), new Vector3(0.3f, 0.3f, 0.3f), body);
            Shape(PrimitiveType.Cube, "Eye Bar", rig.head, new Vector3(0f, 0.17f, 0.13f), new Vector3(0.22f, 0.06f, 0.05f), eye);
            Shape(PrimitiveType.Cube, "Crest", rig.head, new Vector3(0f, 0.32f, 0f), new Vector3(0.04f, 0.1f, 0.25f), accent);

            rig.leftUpperArm = Limb("Left Upper Arm", root.transform, 0.08f, body);
            rig.leftForearm = Limb("Left Forearm", root.transform, 0.07f, body);
            rig.rightUpperArm = Limb("Right Upper Arm", root.transform, 0.08f, body);
            rig.rightForearm = Limb("Right Forearm", root.transform, 0.07f, body);

            rig.leftGlove = Glove("Left Glove", root.transform, glove, null);
            rig.rightGlove = Glove("Right Glove", root.transform, glove, null);

            PoseArms(rig, new Vector3(-0.12f, 0.22f, 0.22f), new Vector3(0.12f, 0.22f, 0.22f));
            return root;
        }

        private static Transform Glove(string gloveName, Transform parent, Material fist, Material cuff)
        {
            var glove = Empty(gloveName, parent, Vector3.zero);
            Shape(PrimitiveType.Sphere, "Fist", glove, Vector3.zero, new Vector3(0.17f, 0.15f, 0.2f), fist);
            if (cuff != null)
            {
                Shape(PrimitiveType.Cylinder, "Cuff", glove, new Vector3(0f, 0f, -0.1f), new Vector3(0.13f, 0.03f, 0.13f), cuff, Quaternion.Euler(90f, 0f, 0f));
            }
            return glove;
        }

        /// <summary>An arm container with a capsule 1 unit long along +Y inside (stretched at runtime).</summary>
        private static Transform Limb(string limbName, Transform parent, float thickness, Material material)
        {
            var container = Empty(limbName, parent, Vector3.zero);
            Shape(PrimitiveType.Capsule, "Shape", container, new Vector3(0f, 0.5f, 0f), new Vector3(thickness, 0.5f, thickness), material);
            return container;
        }

        /// <summary>Places gloves and arms in a guard pose so the prefab looks right in the editor.</summary>
        private static void PoseArms(CharacterRig rig, Vector3 leftGlove, Vector3 rightGlove)
        {
            rig.leftGlove.localPosition = leftGlove;
            rig.rightGlove.localPosition = rightGlove;
            for (var side = -1f; side <= 1f; side += 2f)
            {
                var glove = side < 0f ? leftGlove : rightGlove;
                var shoulder = rig.ShoulderPosition(side, Quaternion.identity);
                var pole = shoulder + new Vector3(side * 0.25f, -0.3f, -0.1f);
                var elbow = TwoBoneIK.Solve(shoulder, glove, rig.upperArmLength, rig.forearmLength, pole, out var reached);
                rig.PlaceLimb(side < 0f ? rig.leftUpperArm : rig.rightUpperArm, shoulder, elbow);
                rig.PlaceLimb(side < 0f ? rig.leftForearm : rig.rightForearm, elbow, reached);
            }
        }

        // ---------- Environment ----------

        private static GameObject BuildBoxingRing()
        {
            const float size = 5f;
            const float floorHeight = 0.4f;
            var half = size * 0.5f;

            var canvas = Mat("Environment", "Ring_Canvas", new Color(0.18f, 0.32f, 0.55f));
            var apron = Mat("Environment", "Ring_Apron", new Color(0.1f, 0.1f, 0.12f));
            var arena = Mat("Environment", "Arena_Floor", new Color(0.08f, 0.08f, 0.1f));
            var post = Mat("Environment", "Ring_Post", new Color(0.85f, 0.85f, 0.9f));
            var ropes = new[]
            {
                Mat("Environment", "Ring_Rope_Red", new Color(0.9f, 0.2f, 0.2f)),
                Mat("Environment", "Ring_Rope_White", Color.white),
                Mat("Environment", "Ring_Rope_Blue", new Color(0.2f, 0.4f, 0.95f)),
            };

            var root = new GameObject("BoxingRing");
            var t = root.transform;
            Shape(PrimitiveType.Cube, "Canvas", t, new Vector3(0f, floorHeight - 0.05f, 0f), new Vector3(size, 0.1f, size), canvas);
            Shape(PrimitiveType.Cube, "Apron", t, new Vector3(0f, floorHeight * 0.5f - 0.05f, 0f), new Vector3(size + 0.4f, floorHeight - 0.1f, size + 0.4f), apron);
            Shape(PrimitiveType.Plane, "Arena Floor", t, Vector3.zero, new Vector3(4f, 1f, 4f), arena);

            var corners = new[] { new Vector3(-half, 0f, -half), new Vector3(half, 0f, -half), new Vector3(half, 0f, half), new Vector3(-half, 0f, half) };
            foreach (var corner in corners)
            {
                Shape(PrimitiveType.Cylinder, "Post", t, corner + Vector3.up * (floorHeight + 0.6f), new Vector3(0.12f, 0.6f, 0.12f), post);
            }

            // Three ropes per side, except the side behind the player (it would block the camera).
            for (var side = 0; side < 4; side++)
            {
                var a = corners[side];
                var b = corners[(side + 1) % 4];
                if (a.z < 0f && b.z < 0f) continue;
                for (var r = 0; r < ropes.Length; r++)
                {
                    var height = floorHeight + 0.4f + r * 0.35f;
                    var from = a + Vector3.up * height;
                    var to = b + Vector3.up * height;
                    Shape(PrimitiveType.Cylinder, "Rope", t, (from + to) * 0.5f, new Vector3(0.04f, (to - from).magnitude * 0.5f, 0.04f), ropes[r],
                        Quaternion.FromToRotation(Vector3.up, (to - from).normalized));
                }
            }
            return root;
        }

        private static GameObject BuildFloor()
        {
            var root = new GameObject("Floor");
            Shape(PrimitiveType.Plane, "Plane", root.transform, Vector3.zero, new Vector3(2f, 1f, 2f), Mat("Environment", "Floor", new Color(0.35f, 0.36f, 0.4f)));
            return root;
        }

        // ---------- Table tennis ----------

        private static GameObject BuildTableTennisTable()
        {
            var top = Mat("Environment", "TT_TableTop", new Color(0.08f, 0.25f, 0.5f));
            var line = Mat("Environment", "TT_Line", Color.white);
            var net = Mat("Environment", "TT_Net", new Color(0.85f, 0.87f, 0.9f));
            var leg = Mat("Environment", "TT_Leg", new Color(0.12f, 0.12f, 0.14f));

            var root = new GameObject("TableTennisTable");
            var table = root.AddComponent<TableTennisTable>(); // default size = a real table
            var t = root.transform;
            var halfW = table.width * 0.5f;
            var halfL = table.length * 0.5f;
            var surface = table.height;

            // The top surface is at table.height; the white lines sit just above it.
            Shape(PrimitiveType.Cube, "Top", t, new Vector3(0f, surface - 0.025f, 0f), new Vector3(table.width, 0.05f, table.length), top);
            var lineY = surface + 0.002f;
            Shape(PrimitiveType.Cube, "Line Left", t, new Vector3(-halfW + 0.01f, lineY, 0f), new Vector3(0.02f, 0.004f, table.length), line);
            Shape(PrimitiveType.Cube, "Line Right", t, new Vector3(halfW - 0.01f, lineY, 0f), new Vector3(0.02f, 0.004f, table.length), line);
            Shape(PrimitiveType.Cube, "Line Near", t, new Vector3(0f, lineY, -halfL + 0.01f), new Vector3(table.width, 0.004f, 0.02f), line);
            Shape(PrimitiveType.Cube, "Line Far", t, new Vector3(0f, lineY, halfL - 0.01f), new Vector3(table.width, 0.004f, 0.02f), line);
            Shape(PrimitiveType.Cube, "Line Middle", t, new Vector3(0f, lineY, 0f), new Vector3(0.006f, 0.004f, table.length), line);

            // The net (just a visual: the ball physics knows where the net is) with a white tape on top, and its posts.
            var netWidth = table.width + table.netOverhang * 2f;
            Shape(PrimitiveType.Cube, "Net", t, new Vector3(0f, surface + table.netHeight * 0.5f, 0f), new Vector3(netWidth, table.netHeight, 0.012f), net);
            Shape(PrimitiveType.Cube, "Net Tape", t, new Vector3(0f, surface + table.netHeight - 0.005f, 0f), new Vector3(netWidth, 0.012f, 0.016f), line);
            foreach (var side in new[] { -1f, 1f })
            {
                Shape(PrimitiveType.Cylinder, "Net Post", t, new Vector3(side * (halfW + table.netOverhang), surface + table.netHeight * 0.5f + 0.01f, 0f),
                    new Vector3(0.03f, table.netHeight * 0.5f + 0.01f, 0.03f), leg);
            }

            foreach (var x in new[] { -0.65f, 0.65f })
            {
                foreach (var z in new[] { -1.1f, 1.1f })
                {
                    Shape(PrimitiveType.Cube, "Leg", t, new Vector3(x, (surface - 0.05f) * 0.5f, z), new Vector3(0.06f, surface - 0.05f, 0.06f), leg);
                }
            }
            return root;
        }

        private static GameObject BuildPingPongBall()
        {
            var orange = Mat("Props", "Ball_Orange", new Color(1f, 0.55f, 0.1f));
            var root = new GameObject("PingPongBall");
            root.AddComponent<PingPongBall>(); // radius 0.035: bigger than a real ball so it is easy to follow
            Shape(PrimitiveType.Sphere, "Ball", root.transform, Vector3.zero, Vector3.one * 0.07f, orange);

            var trail = root.AddComponent<TrailRenderer>();
            trail.time = 0.18f;
            trail.startWidth = 0.05f;
            trail.endWidth = 0f;
            trail.minVertexDistance = 0.02f;
            trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trail.sharedMaterial = Mat("Props", "Ball_Trail", new Color(1f, 0.8f, 0.5f));
            return root;
        }

        /// <summary>A paddle: grip at the origin, the blade above it (middle at y = 0.17) with its face towards +Z.</summary>
        private static GameObject BuildPaddle(string paddleName, Color rubberFront, Color rubberBack)
        {
            var wood = Mat("Props", "Paddle_Wood", new Color(0.75f, 0.55f, 0.3f));
            var front = Mat("Props", paddleName + "_RubberFront", rubberFront);
            var back = Mat("Props", paddleName + "_RubberBack", rubberBack);

            var root = new GameObject(paddleName);
            var t = root.transform;
            Shape(PrimitiveType.Cylinder, "Handle", t, new Vector3(0f, 0.05f, 0f), new Vector3(0.03f, 0.05f, 0.03f), wood);
            var face = Quaternion.Euler(90f, 0f, 0f); // a cylinder's axis is Y: turn it so the flat faces point along Z
            Shape(PrimitiveType.Cylinder, "Blade", t, new Vector3(0f, 0.17f, 0f), new Vector3(0.16f, 0.005f, 0.16f), wood, face);
            Shape(PrimitiveType.Cylinder, "Rubber Front", t, new Vector3(0f, 0.17f, 0.007f), new Vector3(0.155f, 0.002f, 0.155f), front, face);
            Shape(PrimitiveType.Cylinder, "Rubber Back", t, new Vector3(0f, 0.17f, -0.007f), new Vector3(0.155f, 0.002f, 0.155f), back, face);
            return root;
        }

        private static GameObject BuildBounceMarker()
        {
            var root = new GameObject("BounceMarker");
            var marker = root.AddComponent<BounceMarker>();

            // Yellow disc on the table where the ball will bounce.
            var disc = Shape(PrimitiveType.Cylinder, "Bounce Disc", root.transform, Vector3.zero, new Vector3(0.2f, 0.003f, 0.2f),
                GhostMat("Props", "Marker_Bounce", new Color(1f, 0.85f, 0.1f, 0.7f)));
            disc.gameObject.SetActive(false);

            // Green ring in front of the player, as wide as the paddle's reach (1 m across), facing the player.
            var ring = Shape(PrimitiveType.Cylinder, "Hit Ring", root.transform, Vector3.zero, new Vector3(1f, 0.004f, 1f),
                GhostMat("Props", "Marker_Hit", new Color(0.2f, 1f, 0.4f, 0.22f)), Quaternion.Euler(90f, 0f, 0f));
            ring.gameObject.SetActive(false);

            marker.bounceDisc = disc;
            marker.hitRing = ring;
            return root;
        }

        // ---------- Effects ----------

        /// <summary>
        /// Transparent URP Lit material for see-through characters. Saved as an asset so Android builds
        /// include the transparent shader variant.
        /// </summary>
        private static Material GetOrCreateGhostMaterial(bool overwrite)
        {
            var existing = GhostMaterial;
            if (existing != null && !overwrite) return existing;

            var material = existing != null ? existing : new Material(LitShader()) { name = "AvatarGhost" };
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

            if (existing == null) AssetDatabase.CreateAsset(material, GhostMaterialPath);
            else EditorUtility.SetDirty(material);
            return material;
        }

        // ---------- Helpers ----------

        private static CharacterRig LoadRig(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            return prefab != null ? prefab.GetComponent<CharacterRig>() : null;
        }

        private static void SavePrefab(string path, bool overwrite, Func<GameObject> build)
        {
            if (!overwrite && File.Exists(path)) return;
            var instance = build();
            PrefabUtility.SaveAsPrefabAsset(instance, path);
            Object.DestroyImmediate(instance);
        }

        private static Material Mat(string category, string materialName, Color color)
        {
            var path = $"Assets/Materials/{category}/{materialName}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(LitShader()) { name = materialName };
                material.color = color;
                AssetDatabase.CreateAsset(material, path);
            }
            else
            {
                material.color = color;
                EditorUtility.SetDirty(material);
            }
            return material;
        }

        /// <summary>A transparent material (copy of the ghost material) in the given color; the alpha matters.</summary>
        private static Material GhostMat(string category, string materialName, Color color)
        {
            var path = $"Assets/Materials/{category}/{materialName}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(GetOrCreateGhostMaterial(false)) { name = materialName };
                material.color = color;
                AssetDatabase.CreateAsset(material, path);
            }
            else
            {
                material.color = color;
                EditorUtility.SetDirty(material);
            }
            return material;
        }

        private static Shader LitShader() => Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

        private static Transform Empty(string objectName, Transform parent, Vector3 localPosition)
        {
            var t = new GameObject(objectName).transform;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            return t;
        }

        private static Transform Shape(PrimitiveType type, string objectName, Transform parent, Vector3 localPosition, Vector3 localScale,
            Material material, Quaternion? localRotation = null)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = objectName;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            t.localRotation = localRotation ?? Quaternion.identity;
            t.localScale = localScale;
            go.GetComponent<Renderer>().sharedMaterial = material;
            return t;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        private static void AddReadme(string folder, string text)
        {
            var path = Path.Combine(folder, "README.txt");
            if (File.Exists(path)) return;
            File.WriteAllText(path, text + "\n");
            AssetDatabase.ImportAsset(path);
        }
    }
}

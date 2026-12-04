using System;
using System.Collections.Generic;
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
    ///   Assets/Models/Characters     | Environment   (FBX models; the defaults come from Blender/build_models.py)
    ///
    /// The robots, BoxingRing and Floor are copies of their FBX models with the right materials (plus a
    /// CharacterRig for the robots). The table tennis table and props are still built from Unity primitives.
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

        public const string PlayerRobotModel = "Assets/Models/Characters/PlayerRobot.fbx";
        public const string OpponentRobotModel = "Assets/Models/Characters/OpponentRobot.fbx";
        public const string BoxingRingModel = "Assets/Models/Environment/BoxingRing.fbx";
        public const string FloorModel = "Assets/Models/Environment/Floor.fbx";

        private static readonly string[] Models = { PlayerRobotModel, OpponentRobotModel, BoxingRingModel, FloorModel };

        private static readonly string[] Folders =
        {
            "Assets/Prefabs/Characters", "Assets/Prefabs/Environment", "Assets/Prefabs/Props",
            "Assets/Materials/Characters", "Assets/Materials/Environment", "Assets/Materials/Props", "Assets/Materials/Effects",
            "Assets/Models/Characters", "Assets/Models/Environment",
        };

        /// <summary>
        /// Materials by the name they have in the FBX (the Blender material name). Colors are sRGB hex,
        /// matching Blender/build_models.py. Smoothness gives the slightly shiny look.
        /// </summary>
        private static readonly Dictionary<string, MaterialSpec> MaterialSpecs = new()
        {
            // Player: #15F4EE body, pearl white limbs.
            ["PlayerRobot_Body"] = new("Characters", "15F4EE", 0.82f),
            ["PlayerRobot_Glove"] = new("Characters", "15F4EE", 0.82f),
            ["PlayerRobot_Elbow"] = new("Characters", "15F4EE", 0.82f),
            ["PlayerRobot_Strap"] = new("Characters", "15F4EE", 0.82f),
            ["PlayerRobot_Pearl"] = new("Characters", "F2F4F7", 0.78f),
            ["PlayerRobot_Joint"] = new("Characters", "F2F4F7", 0.78f),
            ["PlayerRobot_Limb"] = new("Characters", "F2F4F7", 0.78f),
            ["PlayerRobot_Cuff"] = new("Characters", "F2F4F7", 0.78f),
            ["PlayerRobot_Dark"] = new("Characters", "1C1F26", 0.6f),
            ["PlayerRobot_Screen"] = new("Characters", "050608", 0.95f),
            ["PlayerRobot_Eye"] = new("Characters", "B8FFFC", 0.6f, "9BFFFA", 2f),
            ["PlayerRobot_Glow"] = new("Characters", "15F4EE", 0.6f, "15F4EE", 2f),

            // Opponent: #9B111E body, graphite limbs, light gloves (so the red wind-up glow shows).
            ["OpponentRobot_Body"] = new("Characters", "9B111E", 0.82f),
            ["OpponentRobot_Elbow"] = new("Characters", "9B111E", 0.82f),
            ["OpponentRobot_Cuff"] = new("Characters", "9B111E", 0.82f),
            ["OpponentRobot_Glove"] = new("Characters", "EDEEF2", 0.82f),
            ["OpponentRobot_Plate"] = new("Characters", "2A2D35", 0.7f),
            ["OpponentRobot_Joint"] = new("Characters", "2A2D35", 0.7f),
            ["OpponentRobot_Limb"] = new("Characters", "2A2D35", 0.7f),
            ["OpponentRobot_Strap"] = new("Characters", "2A2D35", 0.7f),
            ["OpponentRobot_Dark"] = new("Characters", "15171C", 0.6f),
            ["OpponentRobot_Screen"] = new("Characters", "050505", 0.95f),
            ["OpponentRobot_Eye"] = new("Characters", "FFC24A", 0.6f, "FFB020", 2f),
            ["OpponentRobot_Glow"] = new("Characters", "E0101E", 0.6f, "E0101E", 2f),

            // Environment: red and blue arena (ring canvas red; ropes red, blue, red), metal truss, stage lamps.
            // Detail textures (Assets/Textures/Environment) are made by build_models.py; tiling = repeats per meter.
            ["Arena_Canvas"] = new("Environment", "D01F2E", 0.2f, baseMap: "Fabric_Albedo", normalMap: "Fabric_Normal", tiling: 2f, bumpScale: 0.6f),
            ["Arena_Red"] = new("Environment", "D01F2E", 0.55f, normalMap: "Grain_Normal", tiling: 2f, bumpScale: 0.15f),
            ["Arena_Blue"] = new("Environment", "1F4FCF", 0.55f, normalMap: "Grain_Normal", tiling: 2f, bumpScale: 0.15f),
            ["Arena_White"] = new("Environment", "EEF0F4", 0.6f),
            ["Arena_Ground"] = new("Environment", "121A33", 0.55f, baseMap: "Tiles_Albedo", normalMap: "Tiles_Normal", tiling: 0.5f),
            ["Arena_Concrete"] = new("Environment", "4A505E", 0.15f, baseMap: "Concrete_Albedo", normalMap: "Concrete_Normal", tiling: 0.5f),
            ["Arena_Truss"] = new("Environment", "B8BCC4", 0.7f, metallic: 0.85f),
            ["Arena_LampBody"] = new("Environment", "1A1B1F", 0.5f),
            ["Arena_LampLens"] = new("Environment", "FFF1D6", 0.8f, "FFF1D6", 4f),
            ["Arena_Dark"] = new("Environment", "2A2C31", 0.45f),
            ["Floor"] = new("Environment", "5A5C66", 0.15f),
        };

        private const string TextureFolder = "Assets/Textures/Environment";

        private readonly struct MaterialSpec
        {
            public readonly string Category, Color, Emission, BaseMap, NormalMap;
            public readonly float Smoothness, EmissionIntensity, Metallic, Tiling, BumpScale;

            public MaterialSpec(string category, string color, float smoothness, string emission = null, float emissionIntensity = 0f,
                float metallic = 0f, string baseMap = null, string normalMap = null, float tiling = 1f, float bumpScale = 1f)
            {
                Category = category;
                Color = color;
                Smoothness = smoothness;
                Emission = emission;
                EmissionIntensity = emissionIntensity;
                Metallic = metallic;
                BaseMap = baseMap;
                NormalMap = normalMap;
                Tiling = tiling;
                BumpScale = bumpScale;
            }
        }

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

        public static bool IsDefaultModel(string assetPath) => Array.IndexOf(Models, assetPath) >= 0;

        [MenuItem("Sports Mayhem/Rebuild Default Prefabs")]
        public static void RebuildMenu()
        {
            if (!EditorUtility.DisplayDialog("Rebuild Default Prefabs",
                    "This overwrites PlayerRobot, OpponentRobot, BoxingRing, TableTennisTable, Floor and the table tennis props " +
                    "(and their materials) with the defaults. The robots, ring and floor come from the models in Assets/Models.\n\n" +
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

            // Re-import so DefaultModelImport's settings apply to models imported before it existed.
            if (overwrite)
            {
                foreach (var model in Models)
                {
                    if (File.Exists(model)) AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceUpdate);
                }
                if (AssetDatabase.IsValidFolder(TextureFolder))
                {
                    AssetDatabase.ImportAsset(TextureFolder, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ImportRecursive);
                }
            }

            GetOrCreateGhostMaterial(overwrite);
            SavePrefab(PlayerRobotPath, overwrite, () => BuildCharacter(PlayerRobotModel, "PlayerRobot", 0.5f, 0.34f, 0.34f));
            SavePrefab(OpponentRobotPath, overwrite, () => BuildCharacter(OpponentRobotModel, "OpponentRobot", 0.54f, 0.3f, 0.3f));
            SavePrefab(BoxingRingPath, overwrite, BuildBoxingRing);
            SavePrefab(FloorPath, overwrite, () => BuildEnvironment(FloorModel, "Floor"));
            SavePrefab(TableTennisTablePath, overwrite, BuildTableTennisTable);
            SavePrefab(PingPongBallPath, overwrite, BuildPingPongBall);
            SavePrefab(PaddlePlayerPath, overwrite, () => BuildPaddle("PaddlePlayer", new Color(0.9f, 0.15f, 0.15f), new Color(0.1f, 0.1f, 0.12f)));
            SavePrefab(PaddleOpponentPath, overwrite, () => BuildPaddle("PaddleOpponent", new Color(0.15f, 0.35f, 0.95f), new Color(0.1f, 0.1f, 0.12f)));
            SavePrefab(BounceMarkerPath, overwrite, BuildBounceMarker);
            AssetDatabase.SaveAssets();
        }

        // ---------- Characters ----------

        /// <summary>
        /// Copy of a robot model with a CharacterRig. Proportions must match Blender/build_models.py
        /// (shoulder width and arm lengths the arm meshes were modeled for).
        /// </summary>
        private static GameObject BuildCharacter(string modelPath, string objectName, float shoulderWidth, float upperArm, float forearm)
        {
            var root = InstantiateModel(modelPath, objectName);
            if (root == null) return null;

            var rig = root.AddComponent<CharacterRig>();
            rig.shoulderWidth = shoulderWidth;
            rig.upperArmLength = upperArm;
            rig.forearmLength = forearm;
            rig.torso = Part(root, "Torso");
            rig.head = Part(root, "Torso/Head");
            rig.leftGlove = Part(root, "Left Glove");
            rig.rightGlove = Part(root, "Right Glove");
            rig.leftUpperArm = Part(root, "Left Upper Arm");
            rig.leftForearm = Part(root, "Left Forearm");
            rig.rightUpperArm = Part(root, "Right Upper Arm");
            rig.rightForearm = Part(root, "Right Forearm");

            var problem = rig.FindProblem();
            if (problem != null) Debug.LogError($"[Sports Mayhem] {modelPath}: {problem}.");
            return root;
        }

        // ---------- Environment ----------

        private static GameObject BuildEnvironment(string modelPath, string objectName) => InstantiateModel(modelPath, objectName);

        /// <summary>
        /// The ring model plus a spot light in each stage lamp. Each "Lamp N Head" in the model is aimed at
        /// the ring along its +Z; the light sits just in front of the lens (LENS_Z in build_models.py).
        /// </summary>
        private static GameObject BuildBoxingRing()
        {
            var root = InstantiateModel(BoxingRingModel, "BoxingRing");
            if (root == null) return null;

            var lamps = 0;
            foreach (var part in root.GetComponentsInChildren<Transform>(true))
            {
                if (!part.name.StartsWith("Lamp ") || !part.name.EndsWith(" Head")) continue;
                var spot = new GameObject("Spot Light");
                spot.transform.SetParent(part, false);
                spot.transform.localPosition = new Vector3(0f, 0f, 0.15f);
                var light = spot.AddComponent<Light>();
                light.type = LightType.Spot;
                light.color = new Color(1f, 0.94f, 0.84f);
                light.intensity = 20f;
                light.range = 15f;
                light.spotAngle = 60f;
                light.innerSpotAngle = 30f;
                light.shadows = LightShadows.Soft;
                lamps++;
            }
            if (lamps == 0) Debug.LogWarning($"[Sports Mayhem] {BoxingRingModel}: no 'Lamp N Head' objects, so no spot lights.");

            // The lights sit inside the lamps: keep the truss and lamps from shadowing them.
            var truss = root.transform.Find("Light Truss");
            if (truss != null)
            {
                foreach (var renderer in truss.GetComponentsInChildren<Renderer>(true))
                {
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                }
            }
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

        /// <summary>An unlinked copy of a model, named <paramref name="objectName"/>, with the project's materials.</summary>
        private static GameObject InstantiateModel(string modelPath, string objectName)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (model == null)
            {
                Debug.LogError($"[Sports Mayhem] Missing model {modelPath}. Run Blender/build_models.py to create it.");
                return null;
            }

            var root = Object.Instantiate(model);
            root.name = objectName;
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            ApplyMaterials(root, modelPath);
            return root;
        }

        private static void ApplyMaterials(GameObject root, string modelPath)
        {
            var cache = new Dictionary<string, Material>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                for (var i = 0; i < materials.Length; i++)
                {
                    var source = materials[i] != null ? materials[i].name : "";
                    if (!cache.TryGetValue(source, out var material))
                    {
                        material = MaterialSpecs.TryGetValue(source, out var spec) ? Mat(source, spec) : null;
                        if (material == null) Debug.LogWarning($"[Sports Mayhem] {modelPath}: no material settings for '{source}' (on {renderer.name}).");
                        cache[source] = material;
                    }
                    if (material != null) materials[i] = material;
                }
                renderer.sharedMaterials = materials;
            }
        }

        private static Material Mat(string materialName, MaterialSpec spec)
        {
            var path = $"Assets/Materials/{spec.Category}/{materialName}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            var created = material == null;
            if (created) material = new Material(LitShader()) { name = materialName };

            material.color = Hex(spec.Color);
            material.SetFloat("_Smoothness", spec.Smoothness);
            material.SetFloat("_Metallic", spec.Metallic);
            var tiling = new Vector2(spec.Tiling, spec.Tiling);
            material.SetTexture("_BaseMap", LoadTexture(spec.BaseMap));
            material.SetTextureScale("_BaseMap", tiling);
            var normalMap = LoadTexture(spec.NormalMap);
            material.SetTexture("_BumpMap", normalMap);
            material.SetFloat("_BumpScale", spec.BumpScale);
            if (normalMap != null) material.EnableKeyword("_NORMALMAP");
            else material.DisableKeyword("_NORMALMAP");
            if (spec.Emission != null)
            {
                material.EnableKeyword("_EMISSION");
                var emission = Hex(spec.Emission) * spec.EmissionIntensity;
                emission.a = 1f;
                material.SetColor("_EmissionColor", emission);
                material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            else
            {
                material.DisableKeyword("_EMISSION");
                material.SetColor("_EmissionColor", Color.black);
                material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            }

            if (created) AssetDatabase.CreateAsset(material, path);
            else EditorUtility.SetDirty(material);
            return material;
        }

        private static Texture2D LoadTexture(string textureName)
        {
            if (textureName == null) return null;
            var path = $"{TextureFolder}/{textureName}.png";
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null) Debug.LogWarning($"[Sports Mayhem] Missing texture {path}. Run Blender/build_models.py to create it.");
            return texture;
        }

        private static Color Hex(string hex) => ColorUtility.TryParseHtmlString("#" + hex, out var color) ? color : Color.magenta;

        private static Transform Part(GameObject root, string path)
        {
            var part = root.transform.Find(path);
            if (part == null) Debug.LogError($"[Sports Mayhem] '{root.name}' model has no '{path}'.");
            return part;
        }

        private static CharacterRig LoadRig(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            return prefab != null ? prefab.GetComponent<CharacterRig>() : null;
        }

        private static void SavePrefab(string path, bool overwrite, Func<GameObject> build)
        {
            if (!overwrite && File.Exists(path)) return;
            var instance = build();
            if (instance == null) return;
            PrefabUtility.SaveAsPrefabAsset(instance, path);
            Object.DestroyImmediate(instance);
        }

        /// <summary>A plain URP Lit material in the given color (used by the primitive-built table tennis prefabs).</summary>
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

        /// <summary>A Unity primitive (without its collider) as a child of <paramref name="parent"/>.</summary>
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

        private static Shader LitShader() => Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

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

using System;
using System.Collections.Generic;
using System.IO;
using SportsMayhem.Avatar;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SportsMayhem.EditorTools
{
    /// <summary>
    /// Creates the game's default models as prefabs (and their materials), organized by category:
    ///
    ///   Assets/Prefabs/Characters    PlayerRobot, OpponentRobot
    ///   Assets/Prefabs/Environment   BoxingRing, Floor
    ///   Assets/Materials/Characters  | Environment | Effects
    ///   Assets/Models/Characters     | Environment   (FBX models; the defaults come from Blender/build_models.py)
    ///
    /// Each prefab is a copy of its FBX model with the right materials, plus a CharacterRig for the robots.
    /// Scene builders call <see cref="EnsureAll"/>, which only creates what's missing. The menu item
    /// "Rebuild Default Prefabs" overwrites the defaults (your own prefabs are never touched).
    /// </summary>
    public static class PrefabLibrary
    {
        public const string PlayerRobotPath = "Assets/Prefabs/Characters/PlayerRobot.prefab";
        public const string OpponentRobotPath = "Assets/Prefabs/Characters/OpponentRobot.prefab";
        public const string BoxingRingPath = "Assets/Prefabs/Environment/BoxingRing.prefab";
        public const string FloorPath = "Assets/Prefabs/Environment/Floor.prefab";
        public const string GhostMaterialPath = "Assets/Materials/Effects/AvatarGhost.mat";

        public const string PlayerRobotModel = "Assets/Models/Characters/PlayerRobot.fbx";
        public const string OpponentRobotModel = "Assets/Models/Characters/OpponentRobot.fbx";
        public const string BoxingRingModel = "Assets/Models/Environment/BoxingRing.fbx";
        public const string FloorModel = "Assets/Models/Environment/Floor.fbx";

        private static readonly string[] Models = { PlayerRobotModel, OpponentRobotModel, BoxingRingModel, FloorModel };

        private static readonly string[] Folders =
        {
            "Assets/Prefabs/Characters", "Assets/Prefabs/Environment",
            "Assets/Materials/Characters", "Assets/Materials/Environment", "Assets/Materials/Effects",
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

            // Environment: greybox ("skeleton") arena.
            ["Skeleton_Light"] = new("Environment", "C8CACF", 0.3f),
            ["Skeleton_Mid"] = new("Environment", "8A8D94", 0.25f),
            ["Skeleton_Dark"] = new("Environment", "45474D", 0.2f),
            ["Skeleton_Floor"] = new("Environment", "2C2D31", 0.1f),
            ["Floor"] = new("Environment", "5A5C66", 0.15f),
        };

        private readonly struct MaterialSpec
        {
            public readonly string Category, Color, Emission;
            public readonly float Smoothness, EmissionIntensity;

            public MaterialSpec(string category, string color, float smoothness, string emission = null, float emissionIntensity = 0f)
            {
                Category = category;
                Color = color;
                Smoothness = smoothness;
                Emission = emission;
                EmissionIntensity = emissionIntensity;
            }
        }

        public static CharacterRig PlayerRobot => LoadRig(PlayerRobotPath);
        public static CharacterRig OpponentRobot => LoadRig(OpponentRobotPath);
        public static GameObject BoxingRing => AssetDatabase.LoadAssetAtPath<GameObject>(BoxingRingPath);
        public static GameObject Floor => AssetDatabase.LoadAssetAtPath<GameObject>(FloorPath);
        public static Material GhostMaterial => AssetDatabase.LoadAssetAtPath<Material>(GhostMaterialPath);

        public static bool IsDefaultModel(string assetPath) => Array.IndexOf(Models, assetPath) >= 0;

        [MenuItem("Sports Mayhem/Rebuild Default Prefabs")]
        public static void RebuildMenu()
        {
            if (!EditorUtility.DisplayDialog("Rebuild Default Prefabs",
                    "This overwrites PlayerRobot, OpponentRobot, BoxingRing and Floor (and their materials) with the defaults " +
                    "from the models in Assets/Models.\n\nYour own prefabs are not touched.", "Rebuild", "Cancel"))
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
            }

            GetOrCreateGhostMaterial(overwrite);
            SavePrefab(PlayerRobotPath, overwrite, () => BuildCharacter(PlayerRobotModel, "PlayerRobot", 0.5f, 0.34f, 0.34f));
            SavePrefab(OpponentRobotPath, overwrite, () => BuildCharacter(OpponentRobotModel, "OpponentRobot", 0.54f, 0.3f, 0.3f));
            SavePrefab(BoxingRingPath, overwrite, () => BuildEnvironment(BoxingRingModel, "BoxingRing"));
            SavePrefab(FloorPath, overwrite, () => BuildEnvironment(FloorModel, "Floor"));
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
            material.SetFloat("_Metallic", 0f);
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

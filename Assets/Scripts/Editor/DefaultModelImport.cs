using UnityEditor;

namespace SportsMayhem.EditorTools
{
    /// <summary>
    /// Import settings for the default models made by Blender/build_models.py: plain static meshes
    /// (no animation, cameras or lights) at their real size. Materials are replaced by
    /// <see cref="PrefabLibrary"/> when it builds the prefabs.
    /// </summary>
    public sealed class DefaultModelImport : AssetPostprocessor
    {
        private void OnPreprocessModel()
        {
            if (!PrefabLibrary.IsDefaultModel(assetPath)) return;

            var importer = (ModelImporter)assetImporter;
            importer.globalScale = 1f;
            importer.useFileScale = true;
            importer.preserveHierarchy = false;
            importer.animationType = ModelImporterAnimationType.None;
            importer.importAnimation = false;
            importer.importCameras = false;
            importer.importLights = false;
            importer.importVisibility = false;
            importer.importBlendShapes = false;
            importer.addCollider = false;
            importer.importNormals = ModelImporterNormals.Import;
        }
    }
}

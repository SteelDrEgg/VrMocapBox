#if VMB_VRC
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VrMocapBox.Integrations
{
    internal static class AvatarBuild
    {
        internal static Func<GameObject, string, bool> BuildCopy;

        // Consume generated assets synchronously. Both the preview scene and the
        // NDMF container must outlive analysis and dependency migration.
        internal static T WithBuildCopy<T>(GameObject source, Func<GameObject, string, T> consume)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            string assets = null;
            try
            {
                var guid = AssetDatabase.CreateFolder("Assets", "VmbAnalysis_" + Guid.NewGuid().ToString("N"));
                assets = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(assets)) throw new IOException("Cannot create analysis folder.");
                var parent = EditorUtility.CreateGameObjectWithHideFlags("Analysis", HideFlags.HideAndDontSave);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(parent, scene);
                var copy = UnityEngine.Object.Instantiate(source, parent.transform);
                copy.transform.SetParent(null, true);
                copy.SetActive(true);
                if (BuildCopy != null && !BuildCopy(copy, assets)) throw new InvalidOperationException("NDMF build failed.");
                return consume(copy, assets);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if (!string.IsNullOrEmpty(assets) && AssetDatabase.IsValidFolder(assets) && !AssetDatabase.DeleteAsset(assets))
                    Debug.LogWarning("[VMB] Could not remove analysis folder: " + assets);
            }
        }
    }
}
#endif

using System.Collections.Generic;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Attached to a runtime-imported avatar so the Unity objects that were created for
    /// it (Material instances from renderer.materials, importer-created Materials,
    /// Textures and Meshes) are destroyed together with the avatar GameObject.
    ///
    /// Why this exists: Destroy(GameObject) does NOT destroy Material/Texture/Mesh
    /// objects. renderer.materials instantiates per-renderer Material copies, and those
    /// copies (plus everything the GLB importer builds) stay alive until an explicit
    /// Destroy or Resources.UnloadUnusedAssets, so swapping avatars leaks them.
    /// </summary>
    [DisallowMultipleComponent]
    public class AvatarOwnedAssets : MonoBehaviour
    {
        readonly List<Material> materials = new List<Material>();
        readonly List<Texture> textures = new List<Texture>();
        readonly List<Mesh> meshes = new List<Mesh>();

        public void RegisterMaterials(IEnumerable<Material> items)
        {
            if (items == null) return;

            foreach (Material item in items)
            {
                if (item != null && !materials.Contains(item))
                    materials.Add(item);
            }
        }

        public void RegisterTextures(IEnumerable<Texture> items)
        {
            if (items == null) return;

            foreach (Texture item in items)
            {
                if (item != null && !textures.Contains(item))
                    textures.Add(item);
            }
        }

        public void RegisterMeshes(IEnumerable<Mesh> items)
        {
            if (items == null) return;

            foreach (Mesh item in items)
            {
                if (item != null && !meshes.Contains(item))
                    meshes.Add(item);
            }
        }

        /// <summary>
        /// Lifecycle-aware asset destruction (Issue 23). UnityEngine.Object.Destroy is
        /// deferred and rejected in the editor's EditMode ("Destroy may not be called
        /// from edit mode!"), so EditMode uses DestroyImmediate while PlayMode keeps
        /// deferred Destroy. Unity's overloaded == null also covers already-destroyed
        /// objects, preventing double destruction. The registered assets are always
        /// runtime-created (renderer.materials copies, importer Mesh/Material/Texture)
        /// — never persistent disk assets.
        /// </summary>
        static void DestroyNow(UnityEngine.Object obj)
        {
            if (obj == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(obj);
                return;
            }
#endif
            UnityEngine.Object.Destroy(obj);
        }

        void OnDestroy()
        {
            for (int i = 0; i < materials.Count; i++)
            {
                if (materials[i] != null) DestroyNow(materials[i]);
            }
            materials.Clear();

            for (int i = 0; i < textures.Count; i++)
            {
                if (textures[i] != null) DestroyNow(textures[i]);
            }
            textures.Clear();

            for (int i = 0; i < meshes.Count; i++)
            {
                if (meshes[i] != null) DestroyNow(meshes[i]);
            }
            meshes.Clear();
        }
    }
}
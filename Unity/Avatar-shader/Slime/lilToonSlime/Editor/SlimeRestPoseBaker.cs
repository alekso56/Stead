#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace lilToonSlime
{
    // Stores each vertex's rest-pose position (metres, relative to the avatar root) in UV2 (x, y) and UV3 (z) of a
    // copy of the mesh. The slime shader reads it so bubbles and lava stay fixed to the body and bend with each bone.
    public static class SlimeRestPoseBaker
    {
        public const string FollowProperty = "_SlimeFollowMesh";
        private const string BakedFolder = "Assets/lilToonSlime Baked Meshes";
        private const string BakedSuffix = " (slime rest pose)";

        // Bakes every renderer in the open scenes that uses one of these materials. Returns how many were baked.
        public static int Bake(IEnumerable<Material> materials)
        {
            var wanted = new HashSet<Material>(materials.Where(material => material != null));
            var bakedBySource = new Dictionary<Mesh, Mesh>();
            int baked = 0;
            foreach(Renderer renderer in Object.FindObjectsOfType<Renderer>(true))
            {
                if(!renderer.sharedMaterials.Any(material => material != null && wanted.Contains(material))) continue;
                if(BakeRenderer(renderer, bakedBySource)) baked++;
            }
            if(baked > 0)
            {
                foreach(Material material in wanted)
                {
                    if(!material.HasProperty(FollowProperty)) continue;
                    Undo.RecordObject(material, "Slime follows the body");
                    material.SetInt(FollowProperty, 1);
                    EditorUtility.SetDirty(material);
                }
            }
            AssetDatabase.SaveAssets();
            return baked;
        }

        private static bool BakeRenderer(Renderer renderer, Dictionary<Mesh, Mesh> bakedBySource)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            MeshFilter filter = skinned == null ? renderer.GetComponent<MeshFilter>() : null;
            Mesh source = skinned != null ? skinned.sharedMesh : (filter != null ? filter.sharedMesh : null);
            if(source == null) return false;

            Mesh target;
            if(!bakedBySource.TryGetValue(source, out target))
            {
                Vector3[] posed;
                Matrix4x4 toWorld;
                if(skinned != null)
                {
                    // The mesh as it stands right now (bones and blendshapes applied), in metres.
                    var snapshot = new Mesh();
                    skinned.BakeMesh(snapshot, true);
                    posed = snapshot.vertices;
                    Object.DestroyImmediate(snapshot);
                    toWorld = Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one);
                }
                else
                {
                    posed = source.vertices;
                    toWorld = renderer.transform.localToWorldMatrix;
                }
                if(posed.Length != source.vertexCount) return false;

                Transform root = FindRoot(renderer.transform);
                Matrix4x4 toRest = Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse * toWorld;
                var restXY = new List<Vector2>(posed.Length);
                var restZ = new List<Vector2>(posed.Length);
                foreach(Vector3 vertex in posed)
                {
                    Vector3 rest = toRest.MultiplyPoint3x4(vertex);
                    restXY.Add(new Vector2(rest.x, rest.y));
                    restZ.Add(new Vector2(rest.z, 1f));
                }

                bool alreadyBaked = AssetDatabase.GetAssetPath(source).StartsWith(BakedFolder);
                target = source;
                if(!alreadyBaked)
                {
                    target = Object.Instantiate(source);
                    target.name = source.name + BakedSuffix;
                    if(!AssetDatabase.IsValidFolder(BakedFolder)) AssetDatabase.CreateFolder("Assets", BakedFolder.Substring("Assets/".Length));
                    string fileName = string.Concat(target.name.Select(letter => System.IO.Path.GetInvalidFileNameChars().Contains(letter) ? '_' : letter));
                    AssetDatabase.CreateAsset(target, AssetDatabase.GenerateUniqueAssetPath(BakedFolder + "/" + fileName + ".asset"));
                }
                target.SetUVs(2, restXY);
                target.SetUVs(3, restZ);
                EditorUtility.SetDirty(target);
                bakedBySource[source] = target;
                bakedBySource[target] = target;
            }

            if(target != source)
            {
                Object owner = skinned != null ? (Object)skinned : filter;
                Undo.RecordObject(owner, "Use slime rest pose mesh");
                if(skinned != null) skinned.sharedMesh = target;
                else filter.sharedMesh = target;
                PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
                EditorUtility.SetDirty(owner);
            }
            return true;
        }

        // The avatar this renderer belongs to: its VRChat descriptor if there is one, else its top Animator, else the top object.
        private static Transform FindRoot(Transform from)
        {
            Transform animatorRoot = null;
            for(Transform current = from; current != null; current = current.parent)
            {
                if(current.GetComponents<Component>().Any(component => component != null && component.GetType().Name == "VRCAvatarDescriptor")) return current;
                if(current.GetComponent<Animator>() != null) animatorRoot = current;
            }
            return animatorRoot != null ? animatorRoot : from.root;
        }
    }
}
#endif

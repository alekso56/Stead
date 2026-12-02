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
        private const string SkinTouchMaskUVProperty = "_DST_MaskUV";

        // Bakes every renderer in the open scenes that uses one of these materials. Returns how many were baked.
        public static int Bake(IEnumerable<Material> materials)
        {
            var wanted = new HashSet<Material>(materials.Where(material => material != null));
            var bakedBySource = new Dictionary<Mesh, Mesh>();
            var skipped = new List<string>();
            int baked = 0;
            foreach(Renderer renderer in Object.FindObjectsOfType<Renderer>(true))
            {
                if(!renderer.sharedMaterials.Any(material => material != null && wanted.Contains(material)))
                {
                    continue;
                }
                string problem = UVConflict(renderer);
                if(problem != null)
                {
                    skipped.Add(renderer.name + ": " + problem);
                    continue;
                }
                if(BakeRenderer(renderer, bakedBySource))
                {
                    baked++;
                }
            }
            if(baked > 0)
            {
                foreach(Material material in wanted)
                {
                    if(!material.HasProperty(FollowProperty))
                    {
                        continue;
                    }
                    Undo.RecordObject(material, "Slime follows the body");
                    material.SetInt(FollowProperty, 1);
                    EditorUtility.SetDirty(material);
                }
            }
            if(skipped.Count > 0)
            {
                Debug.LogWarning("lilToonSlime rest pose bake skipped:\n" + string.Join("\n", skipped));
                EditorUtility.DisplayDialog("Slime", "Not baked (UV2 and UV3 are needed for the rest pose):\n\n" + string.Join("\n", skipped), "OK");
            }
            AssetDatabase.SaveAssets();
            return baked;
        }

        // The rest pose overwrites UV2 and UV3, so a mesh that already uses them for something else is left alone.
        private static string UVConflict(Renderer renderer)
        {
            foreach(Material material in renderer.sharedMaterials)
            {
                if(material != null && material.HasProperty(SkinTouchMaskUVProperty) && material.GetFloat(SkinTouchMaskUVProperty) > 1.5f)
                {
                    return "material '" + material.name + "' reads its Skin Touch mask from UV" + Mathf.RoundToInt(material.GetFloat(SkinTouchMaskUVProperty));
                }
            }
            Mesh mesh = SourceMesh(renderer);
            if(mesh == null || AssetDatabase.GetAssetPath(mesh).StartsWith(BakedFolder) || mesh.name.EndsWith(BakedSuffix))
            {
                return null;
            }
            var uvs = new List<Vector4>();
            for(int channel = 2; channel <= 3; channel++)
            {
                mesh.GetUVs(channel, uvs);
                if(uvs.Count > 0 && uvs.Any(uv => uv != Vector4.zero))
                {
                    return "mesh '" + mesh.name + "' already has data in UV" + channel;
                }
            }
            return null;
        }

        private static Mesh SourceMesh(Renderer renderer)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            if(skinned != null)
            {
                return skinned.sharedMesh;
            }
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        private static bool BakeRenderer(Renderer renderer, Dictionary<Mesh, Mesh> bakedBySource)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            MeshFilter filter = skinned == null ? renderer.GetComponent<MeshFilter>() : null;
            Mesh source = SourceMesh(renderer);
            if(source == null)
            {
                return false;
            }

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
                if(posed.Length != source.vertexCount)
                {
                    return false;
                }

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

                // A mesh this tool (or another AstraAva tool) already made is updated in place; anything else is copied.
                string sourcePath = AssetDatabase.GetAssetPath(source);
                bool ownCopy = sourcePath.StartsWith(BakedFolder) || (sourcePath.EndsWith(".asset") && source.name.EndsWith(BakedSuffix));
                target = source;
                if(!ownCopy)
                {
                    target = Object.Instantiate(source);
                    target.name = source.name + BakedSuffix;
                    if(!AssetDatabase.IsValidFolder(BakedFolder))
                    {
                        AssetDatabase.CreateFolder("Assets", BakedFolder.Substring("Assets/".Length));
                    }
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
                if(skinned != null)
                {
                    skinned.sharedMesh = target;
                }
                else
                {
                    filter.sharedMesh = target;
                }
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
                if(current.GetComponents<Component>().Any(component => component != null && component.GetType().Name == "VRCAvatarDescriptor"))
                {
                    return current;
                }
                if(current.GetComponent<Animator>() != null)
                {
                    animatorRoot = current;
                }
            }
            return animatorRoot != null ? animatorRoot : from.root;
        }
    }
}
#endif

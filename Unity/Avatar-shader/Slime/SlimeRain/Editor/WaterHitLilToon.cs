// WaterHit inside lilToonSlime — no extra material slot, no duplicate mesh, no new unwrap.
// The capture is done by each mesh's OWN lilToonSlime forward pass (see the WaterHit part of SlimeFunctions.lilblock).
// Each covered mesh gets a Material Variant of its current material that only overrides the
// WaterHit values (atlas placement differs per mesh even when meshes share a material).

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstraAva.WaterHit
{
    public static class WaterHitLilToon
    {
        public const string VariantTag = "_WaterHit_";

        public static bool Supports(Material m) { return m && m.HasProperty("_WaterHitEnabled"); }

        public static List<SkinnedMeshRenderer> Detect(GameObject avatar, out List<string> skipped)
        {
            skipped = new List<string>();
            var ok = new List<SkinnedMeshRenderer>();
            foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!smr.sharedMesh || !smr.gameObject.activeInHierarchy) continue;
                if (!smr.sharedMaterials.Any(m => Supports(BaseOf(m)))) continue;
                if (IsPassThrough(smr)) { skipped.Add(smr.name + " (lets water through)"); continue; }
                ok.Add(smr);
            }
            return ok;
        }

        static Material BaseOf(Material m)
        {
            return (m && m.parent && m.name.Contains(VariantTag)) ? m.parent : m;
        }

        public static string Setup(GameObject avatar, List<SkinnedMeshRenderer> meshes)
        {
            if (!avatar) return "No avatar.";
            meshes = meshes.Where(m => m && m.sharedMesh && m.sharedMaterials.Any(x => Supports(BaseOf(x))) && !IsPassThrough(m)).Distinct().ToList();
            if (meshes.Count == 0) return "No single-submesh renderers with a WaterHit-capable material.";
            var dropShader = Shader.Find(WaterHitInstaller.DropShader);
            if (!dropShader) return "Debug drop shader missing.";
            var anim = avatar.GetComponent<Animator>();
            Transform chest = (anim && anim.isHuman) ? (anim.GetBoneTransform(HumanBodyBones.Chest) ?? anim.GetBoneTransform(HumanBodyBones.Spine)) : null;
            if (!chest) return "Needs a humanoid avatar (chest bone).";

            WaterHitInstaller.RemoveProbe(avatar);   // older extra-slot probe + camera
            Remove(avatar);                          // older variants
            string folder = WaterHitInstaller.Folder(avatar);
            var log = new List<string>();
            Undo.SetCurrentGroupName("WaterHit (lilToon)");
            int group = Undo.GetCurrentGroup();

            // ---- atlas placement
            var uvRects = meshes.Select(m => WaterHitInstaller.UVBounds(m.sharedMesh)).ToArray();
            var density = meshes.Select(m => Mathf.Sqrt(WaterHitInstaller.WorldArea(m) / Mathf.Max(WaterHitInstaller.UVArea(m.sharedMesh), 1e-6f))).ToArray();
            var atlas = WaterHitInstaller.Pack(uvRects, density, WaterHitInstaller.GapTexels / WaterHitInstaller.AtlasRes);
            if (atlas == null) return "Atlas packing failed.";

            // ---- capture target + debug drops
            int res = WaterHitInstaller.AtlasRes;
            var velRT = AssetDatabase.LoadAssetAtPath<RenderTexture>(folder + "/DownhillVelocity.renderTexture");
            if (velRT && (velRT.width != res * 2 || velRT.height != res)) { AssetDatabase.DeleteAsset(folder + "/DownhillVelocity.renderTexture"); velRT = null; }
            if (!velRT)
            {
                velRT = new RenderTexture(res * 2, res, 16, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                AssetDatabase.CreateAsset(velRT, folder + "/DownhillVelocity.renderTexture");
            }
            velRT.filterMode = FilterMode.Point; velRT.wrapMode = TextureWrapMode.Clamp; velRT.useMipMap = false;
            EditorUtility.SetDirty(velRT);

            var dropMat = WaterHitInstaller.LoadOrCreateMaterial(folder + "/DebugDrop.mat", dropShader);
            dropMat.SetTexture("_VelTex", velRT);
            EditorUtility.SetDirty(dropMat);
            var crt = AssetDatabase.LoadAssetAtPath<CustomRenderTexture>(folder + "/DebugDrop.asset");
            if (!crt)
            {
                crt = new CustomRenderTexture(WaterHitInstaller.DebugDrops, 1, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                AssetDatabase.CreateAsset(crt, folder + "/DebugDrop.asset");
            }
            crt.material = dropMat;
            crt.initializationMode = CustomRenderTextureUpdateMode.OnLoad;
            crt.initializationSource = CustomRenderTextureInitializationSource.TextureAndColor;
            crt.initializationColor = new Color(0, 0, 0, 0);
            crt.updateMode = CustomRenderTextureUpdateMode.Realtime;
            crt.doubleBuffered = true;
            crt.filterMode = FilterMode.Point;
            crt.wrapMode = TextureWrapMode.Clamp;
            EditorUtility.SetDirty(crt);

            // ---- one material variant per mesh
            for (int i = 0; i < meshes.Count; i++)
            {
                var smr = meshes[i];
                Material baseMat = null;
                var slots = smr.sharedMaterials;
                var made = new Dictionary<Material, Material>();
                float[] subArea = SubmeshAreas(smr.sharedMesh);
                float totalArea = subArea.Sum();
                Undo.RecordObject(smr, "WaterHit (lilToon)");
                for (int j = 0; j < slots.Length; j++)
                {
                    var bm = BaseOf(slots[j]);
                    if (!Supports(bm)) continue;
                    // tiny overlay submeshes (eye effects etc.) keep their material: their UVs overlap themselves
                    if (slots.Length > 1 && j < subArea.Length && subArea[j] < totalArea * 0.08f) continue;
                    Material v;
                    if (!made.TryGetValue(bm, out v))
                    {
                        v = MakeVariant(bm, folder, smr.name);
                        v.SetFloat("_WaterHitEnabled", 1f);
                        v.SetFloat("_WaterHitPassThrough", 0f);
                        v.SetVector("_WaterHitAtlasRect", new Vector4(atlas[i].x, atlas[i].y, atlas[i].width, atlas[i].height));
                        v.SetVector("_WaterHitUVRect", new Vector4(uvRects[i].x, uvRects[i].y, uvRects[i].width, uvRects[i].height));
                        v.SetFloat("_WaterHitCaptureFar", WaterHitInstaller.CaptureFar);
                        v.SetFloat("_WaterHitCaptureMode", 0f);
                        v.SetTexture("_WaterHitDrops", crt);
                        v.SetFloat("_WaterHitDropCount", WaterHitInstaller.DebugDrops);
                        v.SetFloat("_WaterHitDebugDots", 0f);
                        EditorUtility.SetDirty(v);
                        made[bm] = v;
                    }
                    slots[j] = v;
                    if (!baseMat) baseMat = bm;
                }
                if (!baseMat) continue;
                var mats = slots;
                smr.sharedMaterials = mats;

                var root = smr.rootBone ? smr.rootBone : smr.transform;   // keep it visible to the chest camera
                var b = smr.localBounds;
                b.Encapsulate(root.InverseTransformPoint(chest.position) + Vector3.one * 0.05f);
                b.Encapsulate(root.InverseTransformPoint(chest.position) - Vector3.one * 0.05f);
                smr.localBounds = b;
                PrefabUtility.RecordPrefabInstancePropertyModifications(smr);

                log.Add(smr.name + ": variant of '" + baseMat.name + "', atlas " + (atlas[i].width * res).ToString("0") + "x" + (atlas[i].height * res).ToString("0") + " px");
            }

            // ---- hair (overlapping / tiled UVs can't hold water): let nozzle water pass through it
            foreach (var hair in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!hair.sharedMesh || !hair.gameObject.activeInHierarchy || !IsPassThrough(hair)) continue;
                var hs = hair.sharedMaterials; bool any = false;
                for (int j = 0; j < hs.Length; j++)
                {
                    var bm = BaseOf(hs[j]);
                    if (!Supports(bm)) continue;
                    var hv = MakeVariant(bm, folder, hair.name);
                    hv.SetFloat("_WaterHitEnabled", 0f);
                    hv.SetFloat("_WaterHitPassThrough", 1f);
                    EditorUtility.SetDirty(hv);
                    hs[j] = hv; any = true;
                }
                if (!any) continue;
                Undo.RecordObject(hair, "WaterHit (lilToon)");
                hair.sharedMaterials = hs;
                PrefabUtility.RecordPrefabInstancePropertyModifications(hair);
                log.Add(hair.name + ": lets water through to the skin under it");
            }

            // ---- capture camera: 1 cm frustum inside the chest
            var go = new GameObject(WaterHitInstaller.CaptureName);
            Undo.RegisterCreatedObjectUndo(go, "WaterHit Capture");
            go.transform.SetParent(chest, false);
            var cam = go.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 0.005f;
            cam.nearClipPlane = 0.001f;
            cam.farClipPlane = WaterHitInstaller.CaptureFar;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.cullingMask = (1 << 0) | (1 << 9) | (1 << 10);
            cam.depth = -100;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;     // a texture camera, never a headset eye: in VR, 'Both' lets the headset take over its view
            cam.targetTexture = velRT;

            log.Add(WaterHitSpout.Build(avatar, chest, folder, velRT, meshes));

            Undo.CollapseUndoOperations(group);
            AssetDatabase.SaveAssets();
            return string.Join("\n", log);
        }

        static Material MakeVariant(Material bm, string folder, string meshName)
        {
            string path = folder + "/" + WaterHitInstaller.Sanitize(bm.name) + VariantTag + WaterHitInstaller.Sanitize(meshName) + ".mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(path)) AssetDatabase.DeleteAsset(path);
            var v = new Material(bm);
            v.name = bm.name + VariantTag + meshName;
            AssetDatabase.CreateAsset(v, path);
            v.parent = bm;
            return v;
        }

        // Hair-like meshes: tiled or heavily overlapping UVs, so they can't carry their own water
        public static bool IsPassThrough(SkinnedMeshRenderer smr)
        {
            if (smr.name.ToLowerInvariant().Contains("hair")) return true;
            var r = WaterHitInstaller.UVBounds(smr.sharedMesh);
            return r.xMin < -0.05f || r.yMin < -0.05f || r.xMax > 1.05f || r.yMax > 1.05f;
        }

        static float[] SubmeshAreas(Mesh m)
        {
            var v = m.vertices; var res = new float[m.subMeshCount];
            for (int sm = 0; sm < m.subMeshCount; sm++)
            {
                var t = m.GetTriangles(sm);
                for (int i = 0; i < t.Length; i += 3) res[sm] += Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude * 0.5f;
            }
            return res;
        }

        // Put the original materials back and remove the capture camera
        public static string Remove(GameObject avatar)
        {
            int n = 0;
            foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mats = smr.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                    if (mats[i] && mats[i].parent && mats[i].name.Contains(VariantTag)) { mats[i] = mats[i].parent; changed = true; }
                if (!changed) continue;
                Undo.RecordObject(smr, "Remove WaterHit");
                smr.sharedMaterials = mats;
                PrefabUtility.RecordPrefabInstancePropertyModifications(smr);
                n++;
            }
            WaterHitSpout.Remove(avatar);
            var cams = avatar.GetComponentsInChildren<Transform>(true).Where(t => t.name == WaterHitInstaller.CaptureName).ToList();
            foreach (var t in cams) Undo.DestroyObjectImmediate(t.gameObject);
            return "Restored original materials on " + n + " renderer(s), removed " + cams.Count + " capture camera(s).";
        }
    }
}

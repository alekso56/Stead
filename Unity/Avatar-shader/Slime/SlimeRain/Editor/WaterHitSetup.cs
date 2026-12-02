// WaterHit Setup — Tools > AstraAva > WaterHit Setup
// Script-free droplet system, built in small verified stages.
//
// Stage 1 (verified in VRChat): an extra "Probe" material slot on the ORIGINAL renderer + a capture
//   camera with a ~1 cm frustum inside the chest. Only the Probe reacts to that camera: it draws the
//   mesh unwrapped in its existing UV0 and writes the downhill velocity for the current pose.
// Stage 2: coverage. Several single-submesh renderers (body + clothes) share ONE capture texture:
//   each mesh's UV0 bounding box is packed into its own atlas region (texel density by surface area).
//   No duplicate geometry, no new unwrap. 16 debug drops respawn anywhere and slide downhill.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstraAva.WaterHit
{
    public static class WaterHitInstaller
    {
        public const string GeneratedRoot = "Assets/SlimeRain/Generated";
        public const string CaptureName   = "WaterHit_Capture";
        public const string ProbeShader   = "AstraAva/WaterHit/Probe";
        public const string DropShader    = "AstraAva/WaterHit/DebugDrop";
        public const float  CaptureFar    = 0.0137f;   // magic value the Probe shader looks for
        public const int    AtlasRes      = 1024;
        public const int    DebugDrops    = 16;
        public const float GapTexels = 4f;

        public static string Folder(GameObject avatar)
        {
            return EnsureFolder(GeneratedRoot + "/" + Sanitize(avatar.name) + "/WaterHitProbe");
        }

        // ------------------------------------------------------------------ detection
        // Single-submesh renderers only (an extra material slot covers the whole mesh), UV0 must not overlap.
        public static List<SkinnedMeshRenderer> DetectMeshes(GameObject avatar, out List<string> skipped)
        {
            skipped = new List<string>();
            var list = new List<SkinnedMeshRenderer>();
            foreach (var r in AstraAva.SlimeRain.SlimeRainInstaller.AutoDetect(avatar, true))
            {
                var smr = r as SkinnedMeshRenderer;
                if (!smr || !smr.sharedMesh) continue;
                if (smr.sharedMesh.subMeshCount > 1) { skipped.Add(smr.name + " (" + smr.sharedMesh.subMeshCount + " submeshes)"); continue; }
                list.Add(smr);
            }
            return list;
        }

        // ------------------------------------------------------------------ setup
        public static string SetupProbe(GameObject avatar, List<SkinnedMeshRenderer> meshes)
        {
            if (!avatar) return "No avatar.";
            meshes = meshes.Where(m => m && m.sharedMesh && m.sharedMesh.subMeshCount == 1).Distinct().ToList();
            if (meshes.Count == 0) return "No single-submesh renderers selected.";
            var probeShader = Shader.Find(ProbeShader);
            var dropShader  = Shader.Find(DropShader);
            if (!probeShader || !dropShader) return "WaterHit shaders not found.";
            var anim = avatar.GetComponent<Animator>();
            Transform chest = (anim && anim.isHuman) ? (anim.GetBoneTransform(HumanBodyBones.Chest) ?? anim.GetBoneTransform(HumanBodyBones.Spine)) : null;
            if (!chest) return "Needs a humanoid avatar (chest bone).";

            RemoveProbe(avatar);
            string folder = Folder(avatar);
            var log = new List<string>();
            Undo.SetCurrentGroupName("WaterHit Probe");
            int group = Undo.GetCurrentGroup();

            // ---- pack every mesh's UV0 bounding box into the shared atlas
            var uvRects = meshes.Select(m => UVBounds(m.sharedMesh)).ToArray();
            var density = meshes.Select((m, i) => Mathf.Sqrt(WorldArea(m) / Mathf.Max(UVArea(m.sharedMesh), 1e-6f))).ToArray();
            var atlas = Pack(uvRects, density, GapTexels / AtlasRes);
            if (atlas == null) return "Atlas packing failed.";

            // ---- capture target
            var velRT = AssetDatabase.LoadAssetAtPath<RenderTexture>(folder + "/DownhillVelocity.renderTexture");
            if (velRT && velRT.width != AtlasRes) { AssetDatabase.DeleteAsset(folder + "/DownhillVelocity.renderTexture"); velRT = null; }
            if (!velRT)
            {
                velRT = new RenderTexture(AtlasRes, AtlasRes, 16, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                AssetDatabase.CreateAsset(velRT, folder + "/DownhillVelocity.renderTexture");
            }
            velRT.filterMode = FilterMode.Point;
            velRT.wrapMode = TextureWrapMode.Clamp;
            velRT.useMipMap = false;
            EditorUtility.SetDirty(velRT);

            // ---- debug drops
            var dropMat = LoadOrCreateMaterial(folder + "/DebugDrop.mat", dropShader);
            dropMat.SetTexture("_VelTex", velRT);
            EditorUtility.SetDirty(dropMat);
            var crt = AssetDatabase.LoadAssetAtPath<CustomRenderTexture>(folder + "/DebugDrop.asset");
            if (crt && crt.width != DebugDrops) { AssetDatabase.DeleteAsset(folder + "/DebugDrop.asset"); crt = null; }
            if (!crt)
            {
                crt = new CustomRenderTexture(DebugDrops, 1, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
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

            // ---- one probe material per mesh, added as an extra slot on the original renderer
            for (int i = 0; i < meshes.Count; i++)
            {
                var smr = meshes[i];
                var probe = LoadOrCreateMaterial(folder + "/Probe_" + Sanitize(smr.name) + ".mat", probeShader);
                probe.SetTexture("_DropTex", crt);
                probe.SetFloat("_DropCount", DebugDrops);
                probe.SetVector("_AtlasRect", new Vector4(atlas[i].x, atlas[i].y, atlas[i].width, atlas[i].height));
                probe.SetVector("_UVRect", new Vector4(uvRects[i].x, uvRects[i].y, uvRects[i].width, uvRects[i].height));
                probe.SetFloat("_CaptureFar", CaptureFar);
                probe.SetFloat("_CaptureMode", 0f);
                probe.SetFloat("_ShowDrop", 1f);
                probe.SetFloat("_DotSize", 0.005f);
                int q = smr.sharedMaterial ? smr.sharedMaterial.renderQueue : 2000;
                probe.renderQueue = Mathf.Max(q + 10, 2010);   // debug dots draw after the mesh
                EditorUtility.SetDirty(probe);

                Undo.RecordObject(smr, "WaterHit Probe");
                var mats = smr.sharedMaterials.Where(m => !(m && m.shader == probeShader)).ToList();
                mats.Add(probe);
                smr.sharedMaterials = mats.ToArray();

                // The capture camera sits in the chest: make sure this renderer isn't culled for it
                var root = smr.rootBone ? smr.rootBone : smr.transform;
                var b = smr.localBounds;
                b.Encapsulate(root.InverseTransformPoint(chest.position) + Vector3.one * 0.05f);
                b.Encapsulate(root.InverseTransformPoint(chest.position) - Vector3.one * 0.05f);
                smr.localBounds = b;
                PrefabUtility.RecordPrefabInstancePropertyModifications(smr);

                log.Add(smr.name + ": atlas " + (atlas[i].width * AtlasRes).ToString("0") + "x" + (atlas[i].height * AtlasRes).ToString("0") + " px");
            }

            // ---- capture camera: 1 cm frustum inside the chest
            var go = new GameObject(CaptureName);
            Undo.RegisterCreatedObjectUndo(go, "WaterHit Capture");
            go.transform.SetParent(chest, false);
            var cam = go.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 0.005f;
            cam.nearClipPlane = 0.001f;
            cam.farClipPlane = CaptureFar;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.cullingMask = (1 << 0) | (1 << 9) | (1 << 10);   // Default, Player, PlayerLocal
            cam.depth = -100;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;     // a texture camera, never a headset eye: in VR, 'Both' lets the headset take over its view
            cam.targetTexture = velRT;

            Undo.CollapseUndoOperations(group);
            AssetDatabase.SaveAssets();
            return string.Join("\n", log);
        }

        public static string RemoveProbe(GameObject avatar)
        {
            var probeShader = Shader.Find(ProbeShader);
            int slots = 0;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                if (!mats.Any(m => m && m.shader == probeShader)) continue;
                Undo.RecordObject(r, "Remove WaterHit Probe");
                r.sharedMaterials = mats.Where(m => !(m && m.shader == probeShader)).ToArray();
                PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                slots++;
            }
            var cams = avatar.GetComponentsInChildren<Transform>(true).Where(t => t.name == CaptureName).ToList();
            foreach (var t in cams) Undo.DestroyObjectImmediate(t.gameObject);
            return "Removed " + slots + " probe slot(s) and " + cams.Count + " capture camera(s).";
        }

        // ------------------------------------------------------------------ atlas packing
        public static Rect UVBounds(Mesh m)
        {
            var uv = new List<Vector2>(); m.GetUVs(0, uv);
            var t = m.triangles;
            float x0 = 9, y0 = 9, x1 = -9, y1 = -9;
            foreach (int i in t) { var p = uv[i]; x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y); x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y); }
            float pad = 0.002f;
            return Rect.MinMaxRect(x0 - pad, y0 - pad, x1 + pad, y1 + pad);
        }

        public static float UVArea(Mesh m)
        {
            var uv = new List<Vector2>(); m.GetUVs(0, uv);
            var t = m.triangles; float a = 0;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector2 p = uv[t[i]], q = uv[t[i + 1]], r = uv[t[i + 2]];
                a += Mathf.Abs((q.x - p.x) * (r.y - p.y) - (r.x - p.x) * (q.y - p.y)) * 0.5f;
            }
            return a;
        }

        public static float WorldArea(SkinnedMeshRenderer smr)
        {
            var v = smr.sharedMesh.vertices; var t = smr.sharedMesh.triangles; float a = 0;
            for (int i = 0; i < t.Length; i += 3) a += Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude * 0.5f;
            var s = smr.transform.lossyScale; float sc = (Mathf.Abs(s.x) + Mathf.Abs(s.y) + Mathf.Abs(s.z)) / 3f;
            return a * sc * sc;
        }

        // rect size = uvBox * k * density; shelf pack; binary-search the largest k that fits
        public static Rect[] Pack(Rect[] uvRects, float[] density, float gap)
        {
            int n = uvRects.Length;
            var order = Enumerable.Range(0, n).OrderByDescending(i => uvRects[i].height * density[i]).ToArray();
            float lo = 0, hi = 50; Rect[] best = null;
            for (int it = 0; it < 50; it++)
            {
                float k = (lo + hi) * 0.5f;
                var res = new Rect[n]; float x = gap, y = gap, rowH = 0; bool ok = true;
                foreach (int i in order)
                {
                    float w = uvRects[i].width * density[i] * k, h = uvRects[i].height * density[i] * k;
                    if (x + w + gap > 1f) { x = gap; y += rowH + gap; rowH = 0; }
                    if (w + 2 * gap > 1f || y + h + gap > 1f) { ok = false; break; }
                    res[i] = new Rect(x, y, w, h);
                    x += w + gap; rowH = Mathf.Max(rowH, h);
                }
                if (ok) { lo = k; best = res; } else hi = k;
            }
            return best;
        }

        // ------------------------------------------------------------------ test helpers
        public static Color[] ReadAll(RenderTexture rt)
        {
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false); t.Apply();
            RenderTexture.active = prev;
            var c = t.GetPixels(); Object.DestroyImmediate(t);
            return c;
        }

        // Atlas position -> which probe material / mesh owns it -> mesh UV0
        public static bool AtlasToMeshUV(GameObject avatar, Vector2 a, out SkinnedMeshRenderer smr, out Vector2 uv)
        {
            smr = null; uv = Vector2.zero;
            var probeShader = Shader.Find(ProbeShader);
            foreach (var r in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var m = r.sharedMaterials.FirstOrDefault(x => x && x.shader == probeShader);
                if (!m) continue;
                var ar = m.GetVector("_AtlasRect"); var ur = m.GetVector("_UVRect");
                if (a.x < ar.x || a.y < ar.y || a.x > ar.x + ar.z || a.y > ar.y + ar.w) continue;
                smr = r;
                uv = new Vector2(ur.x + (a.x - ar.x) / ar.z * ur.z, ur.y + (a.y - ar.y) / ar.w * ur.w);
                return true;
            }
            return false;
        }

        // World position of a UV0 point on the CURRENT pose (CPU, for verification only)
        public static bool UVToWorld(SkinnedMeshRenderer smr, Vector2 uv, out Vector3 world)
        {
            world = Vector3.zero;
            var baked = new Mesh();
            smr.BakeMesh(baked);
            var v = baked.vertices;
            var uvs = new List<Vector2>(); smr.sharedMesh.GetUVs(0, uvs);
            var t = smr.sharedMesh.triangles;
            bool found = false;
            for (int i = 0; i < t.Length && !found; i += 3)
            {
                Vector2 a = uvs[t[i]], b = uvs[t[i + 1]], c = uvs[t[i + 2]];
                float d = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
                if (Mathf.Abs(d) < 1e-12f) continue;
                float w0 = ((b.y - c.y) * (uv.x - c.x) + (c.x - b.x) * (uv.y - c.y)) / d;
                float w1 = ((c.y - a.y) * (uv.x - c.x) + (a.x - c.x) * (uv.y - c.y)) / d;
                float w2 = 1f - w0 - w1;
                if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;
                world = smr.transform.localToWorldMatrix.MultiplyPoint3x4(v[t[i]] * w0 + v[t[i + 1]] * w1 + v[t[i + 2]] * w2);
                found = true;
            }
            Object.DestroyImmediate(baked);
            return found;
        }

        // ------------------------------------------------------------------ helpers
        public static Material LoadOrCreateMaterial(string path, Shader shader)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m) { m = new Material(shader); AssetDatabase.CreateAsset(m, path); }
            else if (m.shader != shader) m.shader = shader;
            return m;
        }

        public static string Sanitize(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n.Trim();
        }

        public static string EnsureFolder(string path)
        {
            var parts = path.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
            return path;
        }
    }

    // ====================================================================== installer window
    public class WaterHitWindow : EditorWindow
    {
        GameObject avatar;
        List<SkinnedMeshRenderer> meshes = new List<SkinnedMeshRenderer>();
        List<string> skipped = new List<string>();
        string status = "";
        bool skinTouch;
        Vector2 scroll;

        [MenuItem("Tools/AstraAva/WaterHit Installer")]
        public static void Open()
        {
            var w = GetWindow<WaterHitWindow>("WaterHit");
            w.minSize = new Vector2(380, 480);
            if (Selection.activeGameObject) w.SetAvatar(AstraAva.SlimeRain.SlimeRainInstaller.FindAvatarRoot(Selection.activeGameObject));
        }

        void SetAvatar(GameObject go)
        {
            avatar = go;
            skipped = new List<string>();
            meshes = avatar ? WaterHitLilToon.Detect(avatar, out skipped) : new List<SkinnedMeshRenderer>();
            status = "";
            tintLoaded = false;
        }

        string[] shaderFolders;
        Color tint = new Color(0.55f, 1f, 0.35f, 1f);
        float tintAmount;
        bool tintLoaded;

        // Every material on the avatar that shows water: the WaterHit surfaces and the falling drops.
        List<Material> TintMaterials()
        {
            var list = new List<Material>();
            if (!avatar) return list;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials)
                {
                    if (!m || list.Contains(m)) continue;
                    bool surface = m.HasProperty("_WaterHitColor") && m.HasProperty("_WaterHitEnabled") && m.GetFloat("_WaterHitEnabled") > 0.5f;
                    bool stream = m.shader && m.shader.name == "AstraAva/WaterHit/Stream";
                    if (surface || stream) list.Add(m);
                }
            return list;
        }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("WaterHit Installer", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Water that lands on the avatar, runs down the skin, crosses onto neighbouring surfaces and drips off undersides. " +
                "No scripts or colliders at runtime.\n\n" +
                "Needs: a humanoid avatar whose skin and clothes use the lilToonSlime / Slime Transparent shader (included, requires lilToon). " +
                "VRCFury is optional and adds the menu toggles. PC only.", MessageType.Info);

            // A project that already had the slime shader ends up with its files split over two folders.
            if (shaderFolders == null)
                shaderFolders = AssetDatabase.FindAssets("SlimeTransparent")
                    .Select(g => AssetDatabase.GUIDToAssetPath(g))
                    .Where(x => x.EndsWith(".lilcontainer"))
                    .Select(x => Path.GetDirectoryName(x).Replace('\\', '/'))
                    .Distinct().ToArray();
            if (shaderFolders.Length > 1)
                EditorGUILayout.HelpBox(
                    "The slime shader is spread over more than one folder, so parts of it will not compile:\n" +
                    string.Join("\n", shaderFolders) +
                    "\n\nDelete the folder that is not under Assets/SlimeRain, then import WaterHit.unitypackage again.", MessageType.Error);

            EditorGUI.BeginChangeCheck();
            var a = (GameObject)EditorGUILayout.ObjectField("Avatar Root", avatar, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck()) SetAvatar(a ? AstraAva.SlimeRain.SlimeRainInstaller.FindAvatarRoot(a) : null);

            if (avatar)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Meshes that hold water", EditorStyles.boldLabel);
                for (int i = 0; i < meshes.Count; i++)
                {
                    EditorGUILayout.BeginHorizontal();
                    meshes[i] = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(meshes[i], typeof(SkinnedMeshRenderer), true);
                    if (GUILayout.Button("X", GUILayout.Width(22))) { meshes.RemoveAt(i); i--; }
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("+ Add Mesh")) meshes.Add(null);
                if (GUILayout.Button("Auto-detect")) SetAvatar(avatar);
                EditorGUILayout.EndHorizontal();
                if (meshes.Count == 0)
                    EditorGUILayout.HelpBox("No mesh on this avatar uses a material with WaterHit support (lilToonSlime / Slime Transparent).", MessageType.Warning);
                if (skipped.Count > 0)
                    EditorGUILayout.HelpBox("Not holding water: " + string.Join(", ", skipped.ToArray()), MessageType.None);

                EditorGUILayout.Space();
                using (new EditorGUI.DisabledScope(!meshes.Any(m => m)))
                {
                    if (GUILayout.Button("Install / Update", GUILayout.Height(32)))
                    {
                        status = WaterHitLilToon.Setup(avatar, meshes);
                        if (skinTouch) status += "\n" + WaterHitSkinTouch.Setup(avatar);
                    }
                }
                // optional Skin Touch (by DocMe)
                string stWhy;
                bool stOk = WaterHitSkinTouch.Available(out stWhy);
                using (new EditorGUI.DisabledScope(!stOk))
                    skinTouch = EditorGUILayout.ToggleLeft(new GUIContent("Also set up Skin Touch (by DocMe)", "Skin dents under other players' hands. Switches the slime materials to the Skin Touch variant of the shader and adds DocMe's prefab."), skinTouch && stOk);
                if (!stOk) EditorGUILayout.HelpBox(stWhy, MessageType.None);
                else if (WaterHitSkinTouch.IsOn(avatar) && GUILayout.Button("Remove Skin Touch"))
                    status = WaterHitSkinTouch.Remove(avatar);

                if (GUILayout.Button("Remove"))
                    status = WaterHitLilToon.Remove(avatar) + "\n" + WaterHitInstaller.RemoveProbe(avatar);

                // one tint for the water on the body and the falling drops
                var tintMats = TintMaterials();
                if (tintMats.Count > 0)
                {
                    if (!tintLoaded)
                    {
                        var first = tintMats.FirstOrDefault(m => m.HasProperty("_WaterHitColor"));
                        if (first) { tint = first.GetColor("_WaterHitColor"); tintAmount = first.GetFloat("_WaterHitSlime"); }
                        tintLoaded = true;
                    }
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField("Water colour", EditorStyles.boldLabel);
                    EditorGUI.BeginChangeCheck();
                    tint = EditorGUILayout.ColorField(new GUIContent("Tint", "Colour of the water on the body and of the falling drops."), tint);
                    tintAmount = EditorGUILayout.Slider(new GUIContent("Clear water <-> Tint", "0 = clear water, 1 = fully tinted."), tintAmount, 0f, 1f);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObjects(tintMats.ToArray(), "WaterHit tint");
                        foreach (var m in tintMats)
                        {
                            if (m.HasProperty("_WaterHitColor")) { m.SetColor("_WaterHitColor", tint); m.SetFloat("_WaterHitSlime", tintAmount); }
                            else { m.SetColor("_SlimeColor", tint); m.SetFloat("_SlimeAmount", tintAmount); }
                            EditorUtility.SetDirty(m);
                        }
                    }
                }

                EditorGUILayout.Space();
                EditorGUILayout.HelpBox(
                    "After installing: the avatar gets 'Shower' and 'Water Shooter' menu toggles (off by default). " +
                    "Tune the water on Water.mat, and each nozzle on Marker_*.mat / Stream_*.mat, in\n" +
                    WaterHitInstaller.GeneratedRoot + "/<avatar>/WaterHitProbe.\n" +
                    "Run Install / Update again after changing the avatar's meshes or materials.", MessageType.None);
            }
            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, MessageType.Info);
            EditorGUILayout.EndScrollView();
        }
    }
}

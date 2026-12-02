// WaterHit spouts: shower above the head + shooter on the right hand, the water simulation, and toggles.
// Called by WaterHitLilToon.Setup after the material variants and velocity capture exist.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstraAva.WaterHit
{
    public static class WaterHitSpout
    {
        public const string PosCamName    = "WaterHit_PositionCapture";
        public const string MarkerCamName = "WaterHit_MarkerCapture";
        public const string ShooterName   = "WaterHit_Shooter";
        public const string ShowerName    = "WaterHit_Shower";
        public const string SpigotName    = "WaterHit_Spigot";
        public const string DripName      = "WaterHit_Drip";
        public const string ToggleSpigot  = "WaterHit_Toggle_Spigot";
        public const string ToggleShooter = "WaterHit_Toggle_Shooter";
        public const string ToggleShower  = "WaterHit_Toggle_Shower";
        public const float  PosFar = 0.0139f, MarkerFar = 0.0141f;
        public const int    WaterRes = 1024;

        public static string Build(GameObject avatar, Transform chest, string folder, RenderTexture velRT, List<SkinnedMeshRenderer> meshes)
        {
            var log = new List<string>();
            var anim = avatar.GetComponent<Animator>();

            // ---- position + normal capture (same layout as the velocity capture)
            var posRT = LoadOrCreateRT(folder + "/PositionCapture.renderTexture", velRT.width, velRT.height, 16, RenderTextureFormat.ARGBFloat);
            MakeCaptureCamera(PosCamName, chest, PosFar, posRT);

            // ---- nozzle markers (12 x 1)
            var markerRT = LoadOrCreateRT(folder + "/Markers.renderTexture", 16, 1, 0, RenderTextureFormat.ARGBFloat);
            MakeCaptureCamera(MarkerCamName, chest, MarkerFar, markerRT);

            // ---- water simulation CRT
            var waterMat = WaterHitInstaller.LoadOrCreateMaterial(folder + "/Water.mat", Shader.Find("AstraAva/WaterHit/Water"));
            waterMat.SetTexture("_VelTex", velRT);
            waterMat.SetTexture("_PosTex", posRT);
            waterMat.SetTexture("_MarkerTex", markerRT);
            EditorUtility.SetDirty(waterMat);
            var water = AssetDatabase.LoadAssetAtPath<CustomRenderTexture>(folder + "/Water.asset");
            if (!water)
            {
                water = new CustomRenderTexture(WaterRes, WaterRes, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                AssetDatabase.CreateAsset(water, folder + "/Water.asset");
            }
            water.material = waterMat;
            water.initializationMode = CustomRenderTextureUpdateMode.OnLoad;
            water.initializationSource = CustomRenderTextureInitializationSource.TextureAndColor;
            water.initializationColor = new Color(0, 0, 0, 0);
            water.updateMode = CustomRenderTextureUpdateMode.Realtime;
            water.doubleBuffered = true;
            water.filterMode = FilterMode.Bilinear;
            water.wrapMode = TextureWrapMode.Clamp;
            EditorUtility.SetDirty(water);

            // ---- dripping: top-down views of what lets water go and where it lands
            var dripSrc = LoadOrCreateRT(folder + "/DripSource.renderTexture", 512, 512, 24, RenderTextureFormat.ARGBFloat);
            var dripRcv = LoadOrCreateRT(folder + "/DripLanding.renderTexture", 512, 512, 24, RenderTextureFormat.ARGBFloat);
            waterMat.SetTexture("_DripTex", dripRcv);
            EditorUtility.SetDirty(waterMat);

            foreach (var smr in meshes)
            {
                foreach (var v in smr.sharedMaterials)
                {
                    if (!v || !v.name.Contains(WaterHitLilToon.VariantTag) || !v.HasProperty("_WaterHitWater")) continue;
                    v.SetTexture("_WaterHitWater", water);
                    v.SetTexture("_WaterHitDripSrc", dripSrc);
                    EditorUtility.SetDirty(v);
                }
            }

            // ---- nozzles
            var markerMesh = MarkerMesh(folder);
            var markerShader = Shader.Find("AstraAva/WaterHit/Marker");
            var streamShader = Shader.Find("AstraAva/Slime Rain Drop Particle");
            var streamMat = streamShader ? WaterHitInstaller.LoadOrCreateMaterial(folder + "/WaterStream.mat", streamShader) : null;
            if (streamMat)
            {
                streamMat.SetFloat("_SlimeAmount", 0f);
                streamMat.SetFloat("_SpecIntensity", 3f);
                EditorUtility.SetDirty(streamMat);
            }

            Transform head = anim && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
            Transform hand = anim && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.RightHand) : null;
            Transform lower = anim && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.RightLowerArm) : null;

            // Shower: above the head, pointing down
            var shower = new GameObject(ShowerName);
            Undo.RegisterCreatedObjectUndo(shower, "WaterHit Shower");
            shower.transform.SetParent(avatar.transform, false);
            float headY = head ? avatar.transform.InverseTransformPoint(head.position).y : 1.4f;
            shower.transform.localPosition = new Vector3(0f, headY + 0.40f, 0.20f);
            Vector3 showerDir = (-avatar.transform.up * 0.35f - avatar.transform.forward * 0.14f).normalized;   // tilted toward the face and chest
            shower.transform.rotation = Quaternion.LookRotation(showerDir, avatar.transform.forward);
            AddMarker(shower, markerMesh, MarkerMaterial(folder, "Shower", markerShader, 1, 0.04f, 0.176f, 2.0037f, 260f, 0.40f));
            var showerDepth = AddDepthView(shower, folder + "/DepthView_Shower.renderTexture", 0.40f, 2.0037f);
            waterMat.SetTexture("_Depth1", showerDepth);
            AddStream(shower, StreamMaterial(folder, "Shower", 1, showerDepth, markerRT) ?? streamMat, 1.4f, 10f, 0.04f, 0.3f, 0.7f, 260f);
            BuildShowerProp(shower, folder, avatar.transform);

            // Shooter: on the right hand, along the fingers
            var shooter = new GameObject(ShooterName);
            Undo.RegisterCreatedObjectUndo(shooter, "WaterHit Shooter");
            shooter.transform.SetParent(hand ? hand : avatar.transform, false);
            Vector3 dir = (hand && lower) ? (hand.position - lower.position).normalized : avatar.transform.forward;
            shooter.transform.position = (hand ? hand.position : avatar.transform.position + Vector3.up) + dir * 0.1f;
            shooter.transform.rotation = Quaternion.LookRotation(dir, avatar.transform.up);
            AddMarker(shooter, markerMesh, MarkerMaterial(folder, "Shooter", markerShader, 0, 0.012f, 0.07f, 1.3037f, 220f, 0.11f));
            var shooterDepth = AddDepthView(shooter, folder + "/DepthView_Shooter.renderTexture", 0.11f, 1.3037f);
            waterMat.SetTexture("_Depth0", shooterDepth);
            AddStream(shooter, StreamMaterial(folder, "Shooter", 0, shooterDepth, markerRT) ?? streamMat, 3.2f, 4f, 0.006f, 0.3f, 0.45f, 220f);
            EditorUtility.SetDirty(waterMat);

            shower.SetActive(false);
            shooter.SetActive(false);

            var drip = new GameObject(DripName);
            Undo.RegisterCreatedObjectUndo(drip, "WaterHit Drip");
            drip.transform.SetParent(avatar.transform, false);
            drip.transform.localPosition = new Vector3(0f, headY + 0.6f, 0f);
            drip.transform.rotation = Quaternion.LookRotation(-avatar.transform.up, avatar.transform.forward);
            AddMarker(drip, markerMesh, MarkerMaterial(folder, "Drip", markerShader, 3, 0f, 0f, 2.5f, 0f, 0.9f));
            AddOrthoCam(drip, "Source", 0.9f, 2.5053f, -105, dripSrc);
            AddOrthoCam(drip, "Landing", 0.9f, 2.5059f, -104, dripRcv);

            // ---- menu toggles (VRCFury). Each toggle also switches on the cameras every nozzle needs (skin capture, markers,
            // dripping), so none of them render while both the shower and the shooter are off. Without those cameras the
            // simulation has no heartbeat and shows no water, so the water goes away when the last nozzle is switched off.
            var shared = new List<GameObject> { drip };
            foreach (var n in new[] { WaterHitInstaller.CaptureName, PosCamName, MarkerCamName })
            {
                var t = chest ? chest.Find(n) : null;
                if (t) shared.Add(t.gameObject);
            }
            var clipShower = ActiveClip(avatar, new[] { shower }.Concat(shared), folder + "/Toggle_Shower.anim");
            var clipShooter = ActiveClip(avatar, new[] { shooter }.Concat(shared), folder + "/Toggle_Shooter.anim");
            string msg;
            bool okShower = AstraAva.SlimeRain.SlimeRainInstaller.TryAddVRCFuryToggle(avatar, ToggleShower, "Shower", clipShower, false, out msg); log.Add(msg);
            bool okShooter = AstraAva.SlimeRain.SlimeRainInstaller.TryAddVRCFuryToggle(avatar, ToggleShooter, "Water Shooter", clipShooter, false, out msg); log.Add(msg);
            bool gated = okShower && okShooter;      // no VRCFury = nothing would switch them back on, so leave them running
            foreach (var g in shared) g.SetActive(!gated);
            if (gated) log.Add("The water cameras only run while the shower or the shooter is on.");

            string seamInfo;
            var jump = WaterHitSeams.Bake(avatar, folder, out seamInfo);
            if (jump) { waterMat.SetTexture("_JumpTex", jump); EditorUtility.SetDirty(waterMat); }
            log.Add(seamInfo);

            log.Add("Water simulation " + WaterRes + "², shower above the head, shooter on the right hand.");
            return string.Join("\n", log);
        }

        public static int Remove(GameObject avatar)
        {
            var names = new HashSet<string> { PosCamName, MarkerCamName, ShooterName, ShowerName, SpigotName, DripName, ToggleShooter, ToggleShower, ToggleSpigot };
            var found = avatar.GetComponentsInChildren<Transform>(true).Where(t => names.Contains(t.name)).ToList();
            foreach (var t in found) if (t) Undo.DestroyObjectImmediate(t.gameObject);
            return found.Count;
        }

        // ------------------------------------------------------------------ helpers
        static RenderTexture LoadOrCreateRT(string path, int w, int h, int depth, RenderTextureFormat fmt)
        {
            var rt = AssetDatabase.LoadAssetAtPath<RenderTexture>(path);
            if (rt && (rt.width != w || rt.height != h || rt.format != fmt)) { rt.Release(); rt.width = w; rt.height = h; rt.format = fmt; rt.depth = depth; }
            if (!rt)
            {
                rt = new RenderTexture(w, h, depth, fmt, RenderTextureReadWrite.Linear);
                AssetDatabase.CreateAsset(rt, path);
            }
            rt.filterMode = FilterMode.Point;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.useMipMap = false;
            EditorUtility.SetDirty(rt);
            return rt;
        }

        static void MakeCaptureCamera(string name, Transform chest, float far, RenderTexture target)
        {
            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, name);
            go.transform.SetParent(chest, false);
            var cam = go.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 0.005f;
            cam.nearClipPlane = 0.001f;
            cam.farClipPlane = far;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.cullingMask = (1 << 0) | (1 << 9) | (1 << 10);
            cam.depth = -100;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;     // a texture camera, never a headset eye: in VR, 'Both' lets the headset take over its view
            cam.targetTexture = target;
        }

        static Mesh MarkerMesh(string folder)
        {
            string path = folder + "/MarkerQuad.asset";
            var m = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (m) return m;
            m = new Mesh { name = "WaterHitMarkerQuad" };
            m.vertices = new[] { new Vector3(-0.001f, -0.001f, 0), new Vector3(0.001f, -0.001f, 0), new Vector3(0.001f, 0.001f, 0), new Vector3(-0.001f, 0.001f, 0) };
            m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 10f);   // always passes the chest camera's culling
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static Material MarkerMaterial(string folder, string name, Shader shader, int id, float radius, float spread, float range, float rate, float viewSize, float continuous = 0f)
        {
            var m = WaterHitInstaller.LoadOrCreateMaterial(folder + "/Marker_" + name + ".mat", shader);
            m.SetFloat("_MarkerId", id);
            m.SetFloat("_Radius", radius);
            m.SetFloat("_Spread", spread);
            m.SetFloat("_Range", range);
            m.SetFloat("_Rate", rate);
            m.SetFloat("_ViewSize", viewSize);
            m.SetFloat("_Continuous", continuous);
            EditorUtility.SetDirty(m);
            return m;
        }

        // Depth view along the stream: the water only wets the FIRST surface it reaches
        static RenderTexture AddDepthView(GameObject nozzle, string rtPath, float halfSize, float range)
        {
            var rt = LoadOrCreateRT(rtPath, 256, 256, 24, RenderTextureFormat.Depth);
            var go = new GameObject("DepthView");
            go.transform.SetParent(nozzle.transform, false);
            var cam = go.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = halfSize;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = range;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.cullingMask = (1 << 0) | (1 << 9) | (1 << 10);
            cam.depth = -101;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;     // a texture camera, never a headset eye: in VR, 'Both' lets the headset take over its view
            cam.targetTexture = rt;
            return rt;
        }

        // Visible drops that stop at the first surface (same depth view + marker as the water sim)
        static Material StreamMaterial(string folder, string name, int id, RenderTexture depth, RenderTexture markers)
        {
            var sh = Shader.Find("AstraAva/WaterHit/Stream");
            if (!sh) return null;
            var m = WaterHitInstaller.LoadOrCreateMaterial(folder + "/Stream_" + name + ".mat", sh);
            m.SetTexture("_MarkerTex", markers);
            m.SetTexture("_DepthTex", depth);
            m.SetFloat("_MarkerId", id);
            EditorUtility.SetDirty(m);
            return m;
        }

        static void AddOrthoCam(GameObject parent, string name, float halfSize, float far, int depth, RenderTexture target)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            var cam = go.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = halfSize;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = far;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.cullingMask = (1 << 0) | (1 << 9) | (1 << 10);
            cam.depth = depth;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;     // a texture camera, never a headset eye: in VR, 'Both' lets the headset take over its view
            cam.targetTexture = target;
        }

        static void AddMarker(GameObject parent, Mesh mesh, Material mat)
        {
            var go = new GameObject("Marker");
            go.transform.SetParent(parent.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        // Visual water stream (no collisions: the body hides drops that enter it)
        static void AddStream(GameObject parent, Material mat, float speed, float angle, float radius, float gravity, float lifetime, float rate, float size = 0.005f)
        {
            if (!mat) return;
            var go = new GameObject("Stream");
            go.transform.SetParent(parent.transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.8f, lifetime);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.9f, speed * 1.1f);
            main.startSize = new ParticleSystem.MinMaxCurve(size * 0.6f, size * 1.4f);
            main.gravityModifier = gravity;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = 600;
            var em = ps.emission; em.rateOverTime = rate;
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Cone;
            sh.angle = angle;
            sh.radius = radius;
            sh.rotation = Vector3.zero;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                      new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.1f), new GradientAlphaKey(1, 0.8f), new GradientAlphaKey(0, 1) });
            col.color = new ParticleSystem.MinMaxGradient(g);
            var pr = go.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Stretch;
            pr.velocityScale = 0.015f;
            pr.lengthScale = 1.5f;
            pr.sharedMaterial = mat;
            // the stream shader needs each drop's centre and a random value to bounce it off the surface
            pr.SetActiveVertexStreams(new List<ParticleSystemVertexStream> {
                ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV,
                ParticleSystemVertexStream.Center, ParticleSystemVertexStream.StableRandomXY });
            pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pr.receiveShadows = false;
            ps.Play();
        }

        static void BuildShowerProp(GameObject shower, string folder, Transform avatarRoot)
        {
            var shader = Shader.Find("Standard");
            var chrome = WaterHitInstaller.LoadOrCreateMaterial(folder + "/ShowerChrome.mat", shader);
            chrome.color = new Color(0.78f, 0.8f, 0.83f); chrome.SetFloat("_Metallic", 1f); chrome.SetFloat("_Glossiness", 0.88f);
            var face = WaterHitInstaller.LoadOrCreateMaterial(folder + "/ShowerFace.mat", shader);
            face.color = new Color(0.12f, 0.12f, 0.13f); face.SetFloat("_Metallic", 0.6f); face.SetFloat("_Glossiness", 0.6f);
            EditorUtility.SetDirty(chrome); EditorUtility.SetDirty(face);

            var root = new GameObject("ShowerHead");
            root.transform.SetParent(shower.transform, false);
            root.transform.rotation = Quaternion.FromToRotation(-avatarRoot.up, shower.transform.forward) * avatarRoot.rotation;   // head faces along the spray
            root.transform.position = shower.transform.position;
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.016f, 0f), Vector3.zero, new Vector3(0.17f, 0.012f, 0.17f), chrome);
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.003f, 0f), Vector3.zero, new Vector3(0.14f, 0.002f, 0.14f), face);
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.055f, 0f), Vector3.zero, new Vector3(0.05f, 0.03f, 0.05f), chrome);
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.22f, 0f), Vector3.zero, new Vector3(0.022f, 0.15f, 0.022f), chrome);
            Part(root, PrimitiveType.Sphere, new Vector3(0f, 0.37f, 0f), Vector3.zero, new Vector3(0.03f, 0.03f, 0.03f), chrome);
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.37f, -0.13f), new Vector3(90f, 0f, 0f), new Vector3(0.022f, 0.13f, 0.022f), chrome);
        }

        static void BuildSpigotProp(GameObject spigot, string folder)
        {
            var chrome = WaterHitInstaller.LoadOrCreateMaterial(folder + "/ShowerChrome.mat", Shader.Find("Standard"));
            var root = new GameObject("Tap");
            root.transform.SetParent(spigot.transform, false);
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0f, -0.004f), new Vector3(90f, 0f, 0f), new Vector3(0.028f, 0.004f, 0.028f), chrome);  // lip
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0f, -0.05f),  new Vector3(90f, 0f, 0f), new Vector3(0.022f, 0.05f, 0.022f), chrome);   // spout
            Part(root, PrimitiveType.Sphere,   new Vector3(0f, 0f, -0.10f),  Vector3.zero,             new Vector3(0.032f, 0.032f, 0.032f), chrome);  // elbow
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.06f, -0.10f), Vector3.zero,           new Vector3(0.018f, 0.06f, 0.018f), chrome);   // riser
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.125f, -0.10f), new Vector3(0f, 0f, 90f), new Vector3(0.012f, 0.03f, 0.012f), chrome); // handle
        }

        static void Part(GameObject root, PrimitiveType type, Vector3 pos, Vector3 euler, Vector3 scale, Material m)
        {
            var g = GameObject.CreatePrimitive(type);
            Object.DestroyImmediate(g.GetComponent<Collider>());
            g.name = type.ToString();
            g.transform.SetParent(root.transform, false);
            g.transform.localPosition = pos;
            g.transform.localEulerAngles = euler;
            g.transform.localScale = scale;
            g.GetComponent<MeshRenderer>().sharedMaterial = m;
        }

        static AnimationClip ActiveClip(GameObject avatar, IEnumerable<GameObject> targets, string path)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (!clip) { clip = new AnimationClip(); AssetDatabase.CreateAsset(clip, path); }
            clip.ClearCurves();
            foreach (var target in targets)
            {
                var b = EditorCurveBinding.FloatCurve(AnimationUtility.CalculateTransformPath(target.transform, avatar.transform), typeof(GameObject), "m_IsActive");
                AnimationUtility.SetEditorCurve(clip, b, AnimationCurve.Constant(0f, 1f / 60f, 1f));
            }
            EditorUtility.SetDirty(clip);
            return clip;
        }
    }
}

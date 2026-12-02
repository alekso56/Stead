// Slime Rain Setup — Tools > AstraAva > Slime Rain Setup
//
// What it builds on an avatar:
//  * Slime overlay on the body AND clothes (raymarched drips, tiny beads, wet gloss).
//  * Capsule colliders auto-fitted to the body so particles can hit it.
//  * Rain emitter above the head and a Shooter on the right hand (aim with your hand).
//    Every drop that hits spawns sticky beads that cling where they landed and
//    slowly slide down, on skin and clothes alike.
//  * On/Off clips + VRCFury menu toggles ("Slime Rain", "Slime Shooter").
// No hard VRChat SDK / VRCFury dependency: VRCFury is used via reflection if present.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstraAva.SlimeRain
{
    public enum RainSource { Plain, ShowerHead, Cloud }

    [System.Serializable]
    public class SlimeRainSettings
    {
        // Look
        public float slimeAmount = 0.6f;     // 0 = clear water, 1 = thick slime
        public Color slimeColor = new Color(0.55f, 1f, 0.35f, 1f);
        public Color deepColor  = new Color(0.1f, 0.55f, 0.12f, 1f);
        public Color glowColor  = new Color(0.6f, 1f, 0.25f, 1f);
        public float refraction = 0.06f;
        public float wetFilm    = 0.5f;
        public float microBeads = 0.7f;
        public int   raySteps   = 10;

        // Drips on skin / clothes
        public bool  includeClothes = true;
        public float amount     = 0.6f;      // rain wetness when the rain toggle is on
        public float shooterWet = 0.3f;      // light overall sheen when only the shooter is on
        public float density    = 60f;
        public float dropSize   = 0.4f;
        public float speed      = 0.5f;
        public float viscosity  = 0.7f;
        public float lifetime   = 7f;
        public float trail      = 0.7f;
        public bool  worldSpaceGravity = false;

        // Hits
        public bool  addColliders    = true;
        public float colliderPadding = 0.006f;
        public float beadLifetime    = 6f;
        public float beadSize        = 0.006f;
        public float beadSlide       = 0.06f;   // gravity on stuck beads (how fast they slide)

        // Rain
        public bool  addParticles = true;
        public float emitHeight   = 0.35f;
        public float emitArea     = 0.45f;
        public float emitRate     = 35f;
        public float particleSize = 0.012f;
        public bool  killOnCollision = true;
        public RainSource rainSource = RainSource.ShowerHead;

        // Shooter
        public bool  addShooter    = true;
        public float shooterRate   = 120f;
        public float shooterSpeed  = 3.5f;
        public float shooterSpread = 4f;

        // Output
        public bool   makeClips = true;
        public bool   addVRCFuryToggle = true;
        public string toggleName = "Slime Rain";
        public string shooterToggleName = "Slime Shooter";
        public bool   toggleDefaultOn = false;
    }

    public static class SlimeRainInstaller
    {
        public const string OverlayShaderName  = "AstraAva/Slime Rain Overlay";
        public const string ParticleShaderName = "AstraAva/Slime Rain Drop Particle";
        public const string EmitterName        = "SlimeRain_Emitter";
        public const string ShooterName        = "SlimeRain_Shooter";
        public const string ColliderName       = "SlimeRain_Col";
        public const string ToggleHolderName   = "SlimeRain_Toggle";
        public const string ShooterToggleName  = "SlimeRain_ShooterToggle";
        public const string GeneratedRoot      = "Assets/SlimeRain/Generated";

        static readonly HashSet<string> ExcludeTokens = new HashSet<string>
            { "ear", "ears", "pin", "star", "face", "eye", "eyes", "teeth", "tongue", "head", "nail", "nails", "core" };
        static readonly string[] ExcludeContains = { "hair", "glow", "lash", "brow", "eyeball", "effect" };

        // ------------------------------------------------------------------ detection
        public static SkinnedMeshRenderer FindBody(GameObject avatar)
        {
            if (!avatar) return null;
            var smrs = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                             .Where(s => s.sharedMesh && s.gameObject.activeInHierarchy).ToList();
            var body = smrs.Where(s => s.name.ToLowerInvariant().Contains("body"))
                           .OrderByDescending(s => s.sharedMesh.vertexCount).FirstOrDefault();
            return body ? body : smrs.OrderByDescending(s => s.sharedMesh.vertexCount).FirstOrDefault();
        }

        public static List<Renderer> AutoDetect(GameObject avatar, bool includeClothes = true)
        {
            var result = new List<Renderer>();
            var body = FindBody(avatar);
            if (!body) return result;
            result.Add(body);
            if (!includeClothes) return result;

            foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == body || !smr.sharedMesh || !smr.gameObject.activeInHierarchy) continue;
                if (smr.sharedMesh.vertexCount < 200) continue;
                string n = smr.name.ToLowerInvariant();
                if (n.Contains("body") || ExcludeContains.Any(n.Contains)) continue;
                var tokens = System.Text.RegularExpressions.Regex.Split(n, "[^a-z]+");
                if (tokens.Any(ExcludeTokens.Contains)) continue;
                result.Add(smr);
            }
            return result;
        }

        public static GameObject FindAvatarRoot(GameObject go)
        {
            if (!go) return null;
            Transform best = go.transform.root;
            for (var p = go.transform; p; p = p.parent)
                if (p.GetComponent<Animator>()) best = p;
            return best.gameObject;
        }

        // ------------------------------------------------------------------ apply
        public static string Apply(GameObject avatar, IEnumerable<Renderer> targets, SlimeRainSettings s)
        {
            if (!avatar) return "No avatar selected.";
            var list = targets.Where(r => r).Distinct().ToList();
            if (list.Count == 0) return "No renderers selected.";

            var overlayShader  = Shader.Find(OverlayShaderName);
            var particleShader = Shader.Find(ParticleShaderName);
            if (!overlayShader) return "Shader '" + OverlayShaderName + "' not found. Is the package imported?";

            string folder = EnsureFolder(GeneratedRoot + "/" + Sanitize(avatar.name));
            var log = new List<string>();

            Undo.SetCurrentGroupName("Apply Slime Rain");
            int group = Undo.GetCurrentGroup();

            // ---- Overlay material on body + clothes
            var overlay = LoadOrCreateMaterial(folder + "/SlimeRainOverlay.mat", overlayShader);
            overlay.SetFloat("_SlimeAmount", s.slimeAmount);
            overlay.SetColor("_SlimeColor", s.slimeColor);
            overlay.SetColor("_DeepColor", s.deepColor);
            overlay.SetColor("_SSSColor", s.glowColor);
            overlay.SetFloat("_Amount", s.amount);
            overlay.SetFloat("_ShooterWet", 0f);
            overlay.SetFloat("_MicroBeads", s.microBeads);
            overlay.SetFloat("_DropDensity", s.density);
            overlay.SetFloat("_DropSize", s.dropSize);
            overlay.SetFloat("_Speed", s.speed);
            overlay.SetFloat("_Viscosity", s.viscosity);
            overlay.SetFloat("_Lifetime", s.lifetime);
            overlay.SetFloat("_TrailLength", s.trail);
            overlay.SetFloat("_WetAmount", s.wetFilm);
            overlay.SetFloat("_Refraction", s.refraction);
            overlay.SetFloat("_RaymarchSteps", s.raySteps);
            overlay.SetFloat("_WorldSpace", s.worldSpaceGravity ? 1f : 0f);
            EditorUtility.SetDirty(overlay);

            foreach (var r in list)
            {
                Undo.RecordObject(r, "Apply Slime Rain");
                var mats = r.sharedMaterials.ToList();
                mats.RemoveAll(m => m && m.shader == overlayShader);
                mats.Add(overlay);
                r.sharedMaterials = mats.ToArray();
                PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                int sub = GetSubMeshCount(r);
                log.Add("Overlay on '" + r.name + "'" + (sub > 1 ? " (last of " + sub + " submeshes)" : ""));
            }

            // ---- Colliders so drops can hit the body
            RemoveColliders(avatar);
            if (s.addColliders)
            {
                int n = FitColliders(avatar, BodyMeshes(avatar), s.colliderPadding);
                log.Add(n > 0 ? n + " capsule colliders fitted to the body." : "Colliders skipped (avatar is not humanoid).");
            }

            // ---- Particle materials
            Material streamMat = null, beadMat = null;
            if (particleShader)
            {
                streamMat = LoadOrCreateMaterial(folder + "/SlimeRainDrop.mat", particleShader);
                beadMat   = LoadOrCreateMaterial(folder + "/SlimeRainBead.mat", particleShader);
                foreach (var m in new[] { streamMat, beadMat })
                {
                    m.SetFloat("_SlimeAmount", s.slimeAmount);
                    m.SetColor("_SlimeColor", s.slimeColor);
                    m.SetColor("_DeepColor", s.deepColor);
                    EditorUtility.SetDirty(m);
                }
                beadMat.SetFloat("_Refraction", 0.15f);
                beadMat.SetFloat("_Absorption", 0.8f);     // beads stay light and glassy
                beadMat.SetFloat("_SpecIntensity", 3f);
                beadMat.SetFloat("_EdgeSoftness", 0.12f);
            }
            else log.Add("Particle shader missing: emitters skipped.");

            // ---- Rain
            RemoveNamed(avatar, EmitterName);
            GameObject rain = null;
            if (s.addParticles && streamMat)
            {
                rain = CreateRain(avatar, streamMat, beadMat, s);
                BuildRainProp(rain, s, folder);
                log.Add("Rain emitter above the head (hits leave sticky beads).");
            }

            // ---- Shooter
            RemoveNamed(avatar, ShooterName);
            GameObject shooter = null;
            if (s.addShooter && streamMat)
            {
                shooter = CreateShooter(avatar, streamMat, beadMat, s);
                log.Add("Shooter on the right hand (points along your fingers).");
            }

            // ---- Clips + toggles
            AnimationClip rainOn = null, shootOn = null;
            if (s.makeClips || s.addVRCFuryToggle)
            {
                rainOn  = CreateClipPair(avatar, list, rain, "_Amount", s.amount, folder, "SlimeRain");
                shootOn = shooter ? CreateClipPair(avatar, list, shooter, "_ShooterWet", s.shooterWet, folder, "SlimeShooter") : null;
                log.Add("Clips written to " + folder);
            }

            RemoveNamed(avatar, ToggleHolderName);
            RemoveNamed(avatar, ShooterToggleName);
            if (s.addVRCFuryToggle)
            {
                string msg;
                bool ok = TryAddVRCFuryToggle(avatar, ToggleHolderName, s.toggleName, rainOn, s.toggleDefaultOn, out msg);
                log.Add(msg);
                if (shootOn)
                {
                    TryAddVRCFuryToggle(avatar, ShooterToggleName, s.shooterToggleName, shootOn, false, out msg);
                    log.Add(msg);
                }
                if (ok)
                {
                    // Animator drives these at runtime; rest state = everything off.
                    if (!s.toggleDefaultOn)
                    {
                        overlay.SetFloat("_Amount", 0f);
                        if (rain) rain.SetActive(false);
                    }
                    if (shooter) shooter.SetActive(false);
                    EditorUtility.SetDirty(overlay);
                }
            }

            Undo.CollapseUndoOperations(group);
            AssetDatabase.SaveAssets();
            return string.Join("\n", log);
        }

        // ------------------------------------------------------------------ remove
        public static string Remove(GameObject avatar)
        {
            if (!avatar) return "No avatar selected.";
            var overlayShader = Shader.Find(OverlayShaderName);
            int count = 0;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                if (!mats.Any(m => m && m.shader == overlayShader)) continue;
                Undo.RecordObject(r, "Remove Slime Rain");
                r.sharedMaterials = mats.Where(m => !(m && m.shader == overlayShader)).ToArray();
                PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                count++;
            }
            int removed = RemoveNamed(avatar, EmitterName) + RemoveNamed(avatar, ShooterName)
                        + RemoveNamed(avatar, ToggleHolderName) + RemoveNamed(avatar, ShooterToggleName)
                        + RemoveColliders(avatar);
            return "Removed overlay from " + count + " renderer(s) and " + removed + " helper object(s).";
        }

        // ------------------------------------------------------------------ colliders
        struct Seg { public Transform bone; public Vector3 a, b; }

        // Skin meshes used for fitting: the main body plus any separate face/head mesh
        static List<SkinnedMeshRenderer> BodyMeshes(GameObject avatar)
        {
            var list = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => r.sharedMesh && r.gameObject.activeInHierarchy)
                .Where(r => { string n = r.name.ToLowerInvariant(); return !n.Contains("hair") && (n.Contains("body") || n.Contains("face") || n.Contains("head")); })
                .ToList();
            var main = FindBody(avatar);
            if (main && !list.Contains(main)) list.Add(main);
            return list;
        }

        static int FitColliders(GameObject avatar, List<SkinnedMeshRenderer> bodies, float padding)
        {
            var anim = avatar.GetComponent<Animator>();
            if (!anim || !anim.isHuman || bodies == null || bodies.Count == 0) return 0;
            System.Func<HumanBodyBones, Transform> B = anim.GetBoneTransform;

            var segs = new List<Seg>();
            System.Action<Transform, Vector3> add = (bone, end) =>
            {
                if (bone && (end - bone.position).sqrMagnitude > 1e-6f) segs.Add(new Seg { bone = bone, a = bone.position, b = end });
            };
            System.Func<Transform[], Transform> first = arr => arr.FirstOrDefault(t => t);

            var hips = B(HumanBodyBones.Hips);
            var spine = B(HumanBodyBones.Spine);
            var chest = first(new[] { B(HumanBodyBones.Chest), B(HumanBodyBones.UpperChest) });
            var neck = B(HumanBodyBones.Neck);
            var head = B(HumanBodyBones.Head);
            Vector3 up = avatar.transform.up, fwd = avatar.transform.forward;

            if (hips && spine) add(hips, spine.position);
            if (spine) add(spine, (chest ? chest : (neck ? neck : head)).position);
            if (chest && (neck || head)) add(chest, (neck ? neck : head).position);
            if (neck && head) add(neck, head.position);
            if (head) add(head, head.position + up * 0.16f);

            foreach (var side in new[] { 0, 1 })
            {
                bool L = side == 0;
                var ua = B(L ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
                var la = B(L ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                var hd = B(L ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                var mp = B(L ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
                var ul = B(L ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
                var ll = B(L ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
                var ft = B(L ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
                var to = B(L ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
                if (ua && la) add(ua, la.position);
                if (la && hd) add(la, hd.position);
                if (hd) add(hd, mp ? hd.position + (mp.position - hd.position) * 1.8f
                                   : hd.position + (la ? (hd.position - la.position).normalized : fwd) * 0.1f);
                if (ul && ll) add(ul, ll.position);
                if (ll && ft) add(ll, ft.position);
                if (ft) add(ft, to ? to.position : ft.position + fwd * 0.12f);
            }
            if (segs.Count == 0) return 0;

            // Fit radii to the actual skin (baked, posed meshes)
            var dists = segs.Select(_ => new List<float>()).ToList();
            foreach (var body in bodies)
            {
                var baked = new Mesh();
                body.BakeMesh(baked, true);
                var verts = baked.vertices;
                var l2w = body.transform.localToWorldMatrix;
                int step = Mathf.Max(1, verts.Length / 12000);
                for (int i = 0; i < verts.Length; i += step)
                {
                    Vector3 p = l2w.MultiplyPoint3x4(verts[i]);
                    int best = -1; float bd = float.MaxValue;
                    for (int k = 0; k < segs.Count; k++)
                    {
                        float d = DistToSeg(p, segs[k].a, segs[k].b);
                        if (d < bd) { bd = d; best = k; }
                    }
                    if (best >= 0) dists[best].Add(bd);
                }
                Object.DestroyImmediate(baked);
            }

            int made = 0;
            for (int k = 0; k < segs.Count; k++)
            {
                var d = dists[k];
                if (d.Count < 8) continue;
                d.Sort();
                float r = Mathf.Clamp(d[(int)(d.Count * 0.55f)] + padding, 0.015f, 0.25f);
                var sg = segs[k];
                Vector3 dir = sg.b - sg.a;
                float len = dir.magnitude;

                var go = new GameObject(ColliderName);
                Undo.RegisterCreatedObjectUndo(go, "Slime Rain Collider");
                go.transform.SetParent(sg.bone, false);
                go.transform.position = (sg.a + sg.b) * 0.5f;
                go.transform.rotation = Quaternion.FromToRotation(Vector3.up, dir / len);
                float scale = Mathf.Max(1e-4f, Mathf.Abs(go.transform.lossyScale.x));

                var cap = go.AddComponent<CapsuleCollider>();
                cap.direction = 1;
                cap.radius = r / scale;
                cap.height = (len + r * 2f) / scale;
                made++;
            }
            return made;
        }

        static float DistToSeg(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-8f));
            return Vector3.Distance(p, a + ab * t);
        }

        static int RemoveColliders(GameObject avatar)
        {
            return RemoveNamed(avatar, ColliderName);
        }

        // ------------------------------------------------------------------ particles
        static GameObject CreateRain(GameObject avatar, Material mat, Material beadMat, SlimeRainSettings s)
        {
            var go = new GameObject(EmitterName);
            Undo.RegisterCreatedObjectUndo(go, "Slime Rain Emitter");
            go.transform.SetParent(avatar.transform, false);

            float headY = 1.5f;
            var anim = avatar.GetComponent<Animator>();
            Transform head = (anim && anim.isHuman) ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
            if (head) headY = avatar.transform.InverseTransformPoint(head.position).y;
            float extra = s.rainSource == RainSource.Cloud ? 0.2f : (s.rainSource == RainSource.ShowerHead ? 0.05f : 0f);
            go.transform.localPosition = new Vector3(0f, headY + s.emitHeight + extra, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 5f; main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.0f, 1.6f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f, 0.2f);
            main.startSize = new ParticleSystem.MinMaxCurve(s.particleSize * 0.6f, s.particleSize * 1.2f);
            main.gravityModifier = 1f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = 300;
            var em = ps.emission; em.rateOverTime = s.emitRate;
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Box;
            sh.rotation = Vector3.zero;
            sh.scale = new Vector3(s.emitArea, 0.01f, s.emitArea);

            if (s.rainSource == RainSource.ShowerHead)
            {
                sh.shapeType = ParticleSystemShapeType.Cone;
                sh.angle = 18f;
                sh.radius = 0.055f;
                sh.rotation = new Vector3(90f, 0f, 0f);   // spray straight down
                main.startSpeed = new ParticleSystem.MinMaxCurve(0.8f, 1.5f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.006f, 0.012f);
                main.maxParticles = 700;
                em.rateOverTime = Mathf.Max(s.emitRate * 7f, 240f);
            }
            else if (s.rainSource == RainSource.Cloud)
            {
                em.rateOverTime = Mathf.Max(s.emitRate * 1.5f, 50f);
                sh.scale = new Vector3(s.emitArea * 1.2f, 0.01f, s.emitArea);
            }

            SetupStream(ps, mat, s);
            AttachBeads(avatar, ps, beadMat, s);
            ps.Play();
            return go;
        }

        // Visible prop for the rain: a chrome shower head or a little cloud (no colliders)
        static void BuildRainProp(GameObject emitter, SlimeRainSettings s, string folder)
        {
            if (!emitter || s.rainSource == RainSource.Plain) return;
            var root = new GameObject(s.rainSource == RainSource.Cloud ? "Cloud" : "ShowerHead");
            Undo.RegisterCreatedObjectUndo(root, "Slime Rain Prop");
            root.transform.SetParent(emitter.transform, false);
            var shader = Shader.Find("Standard");

            if (s.rainSource == RainSource.ShowerHead)
            {
                var chrome = LoadOrCreateMaterial(folder + "/SlimeShowerChrome.mat", shader);
                chrome.color = new Color(0.78f, 0.8f, 0.83f);
                chrome.SetFloat("_Metallic", 1f);
                chrome.SetFloat("_Glossiness", 0.88f);
                var face = LoadOrCreateMaterial(folder + "/SlimeShowerFace.mat", shader);
                face.color = new Color(0.12f, 0.12f, 0.13f);
                face.SetFloat("_Metallic", 0.6f);
                face.SetFloat("_Glossiness", 0.6f);
                EditorUtility.SetDirty(chrome); EditorUtility.SetDirty(face);

                Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.016f, 0f),   Vector3.zero,            new Vector3(0.17f, 0.012f, 0.17f), chrome); // head
                Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.003f, 0f),   Vector3.zero,            new Vector3(0.14f, 0.002f, 0.14f), face);   // nozzle plate
                Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.055f, 0f),   Vector3.zero,            new Vector3(0.05f, 0.03f, 0.05f),  chrome); // neck
                Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.22f, 0f),    Vector3.zero,            new Vector3(0.022f, 0.15f, 0.022f), chrome); // pipe
                Part(root, PrimitiveType.Sphere,   new Vector3(0f, 0.37f, 0f),    Vector3.zero,            new Vector3(0.03f, 0.03f, 0.03f),  chrome); // elbow
                Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.37f, -0.13f), new Vector3(90f, 0f, 0f), new Vector3(0.022f, 0.13f, 0.022f), chrome); // arm
            }
            else
            {
                var cloud = LoadOrCreateMaterial(folder + "/SlimeCloud.mat", shader);
                cloud.color = Color.Lerp(new Color(0.93f, 0.95f, 0.98f), s.slimeColor, s.slimeAmount * 0.2f);
                cloud.SetFloat("_Metallic", 0f);
                cloud.SetFloat("_Glossiness", 0.1f);
                EditorUtility.SetDirty(cloud);

                var rnd = new System.Random(7);
                float w = s.emitArea * 0.65f;
                for (int i = 0; i < 14; i++)
                {
                    float x = (float)(rnd.NextDouble() * 2 - 1) * w;
                    float z = (float)(rnd.NextDouble() * 2 - 1) * w * 0.7f;
                    float edge = 1f - Mathf.Clamp01(new Vector2(x / w, z / (w * 0.7f)).magnitude);
                    float d = Mathf.Lerp(0.2f, 0.36f, edge) * (0.8f + (float)rnd.NextDouble() * 0.4f);
                    float y = 0.05f + d * 0.35f + edge * 0.05f;
                    Part(root, PrimitiveType.Sphere, new Vector3(x, y, z), Vector3.zero, new Vector3(d, d * 0.8f, d), cloud);
                }
            }
        }

        static void Part(GameObject root, PrimitiveType type, Vector3 pos, Vector3 euler, Vector3 scale, Material m)
        {
            var g = GameObject.CreatePrimitive(type);
            Object.DestroyImmediate(g.GetComponent<Collider>());   // drops must not hit the prop
            g.name = type.ToString();
            g.transform.SetParent(root.transform, false);
            g.transform.localPosition = pos;
            g.transform.localEulerAngles = euler;
            g.transform.localScale = scale;
            g.GetComponent<MeshRenderer>().sharedMaterial = m;
        }

        static GameObject CreateShooter(GameObject avatar, Material mat, Material beadMat, SlimeRainSettings s)
        {
            var anim = avatar.GetComponent<Animator>();
            Transform hand = (anim && anim.isHuman) ? anim.GetBoneTransform(HumanBodyBones.RightHand) : null;
            Transform lower = (anim && anim.isHuman) ? anim.GetBoneTransform(HumanBodyBones.RightLowerArm) : null;

            var go = new GameObject(ShooterName);
            Undo.RegisterCreatedObjectUndo(go, "Slime Shooter");
            go.transform.SetParent(hand ? hand : avatar.transform, false);
            Vector3 dir = (hand && lower) ? (hand.position - lower.position).normalized : avatar.transform.forward;
            go.transform.position = (hand ? hand.position : avatar.transform.position + Vector3.up) + dir * 0.12f;
            go.transform.rotation = Quaternion.LookRotation(dir, avatar.transform.up);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 5f; main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.7f, 1.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(s.shooterSpeed * 0.85f, s.shooterSpeed * 1.1f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.004f, 0.009f);
            main.gravityModifier = 0.8f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = 400;
            var em = ps.emission; em.rateOverTime = s.shooterRate;
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Cone;
            sh.angle = s.shooterSpread;
            sh.radius = 0.004f;
            sh.rotation = Vector3.zero;

            SetupStream(ps, mat, s);
            AttachBeads(avatar, ps, beadMat, s);
            ps.Play();
            return go;
        }

        // Falling drops: die on hit, rendered as stretched lenses
        static void SetupStream(ParticleSystem ps, Material mat, SlimeRainSettings s)
        {
            var col = ps.colorOverLifetime;
            col.enabled = true;
            col.color = new ParticleSystem.MinMaxGradient(FadeGradient(0.08f, 0.85f));

            var c = ps.collision;
            c.enabled = true;
            c.type = ParticleSystemCollisionType.World;
            c.mode = ParticleSystemCollisionMode.Collision3D;
            c.quality = ParticleSystemCollisionQuality.Medium;
            c.lifetimeLoss = s.killOnCollision ? 1f : 0f;
            c.bounce = 0f;
            c.radiusScale = 0.5f;

            var pr = ps.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Stretch;
            pr.velocityScale = 0.012f;
            pr.lengthScale = 1.3f;
            pr.sharedMaterial = mat;
            pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pr.receiveShadows = false;
        }

        // Beads: spawned where a drop hits, stick to the body and slowly slide down
        static void AttachBeads(GameObject avatar, ParticleSystem parent, Material beadMat, SlimeRainSettings s)
        {
            if (!beadMat) return;
            var go = new GameObject("Beads");
            Undo.RegisterCreatedObjectUndo(go, "Slime Beads");
            go.transform.SetParent(parent.transform, false);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var anim = avatar.GetComponent<Animator>();
            Transform hips = (anim && anim.isHuman) ? anim.GetBoneTransform(HumanBodyBones.Hips) : null;

            var main = ps.main;
            main.duration = 5f; main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(s.beadLifetime * 0.6f, s.beadLifetime * 1.3f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(s.beadSize * 0.4f, s.beadSize * 1.3f);
            main.gravityModifier = s.beadSlide;
            main.simulationSpace = hips ? ParticleSystemSimulationSpace.Custom : ParticleSystemSimulationSpace.World;
            if (hips) main.customSimulationSpace = hips;   // beads ride along with the body
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = 800;

            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 1, 1) });

            var sh = ps.shape; sh.enabled = false;

            var c = ps.collision;   // rest on the surface and creep down it
            c.enabled = true;
            c.type = ParticleSystemCollisionType.World;
            c.mode = ParticleSystemCollisionMode.Collision3D;
            c.quality = ParticleSystemCollisionQuality.Medium;
            c.dampen = 1f;
            c.bounce = 0f;
            c.lifetimeLoss = 0f;
            c.radiusScale = 0.3f;

            var lv = ps.limitVelocityOverLifetime;
            lv.enabled = true;
            lv.limit = 0.1f;
            lv.dampen = 0.4f;

            var col = ps.colorOverLifetime;
            col.enabled = true;
            col.color = new ParticleSystem.MinMaxGradient(FadeGradient(0.03f, 0.75f));

            var sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.6f), new Keyframe(0.1f, 1f), new Keyframe(1f, 0.7f)));

            var pr = go.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Billboard;
            pr.sharedMaterial = beadMat;
            pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pr.receiveShadows = false;
            pr.minParticleSize = 0f;

            var subs = parent.subEmitters;
            subs.enabled = true;
            subs.AddSubEmitter(ps, ParticleSystemSubEmitterType.Collision, ParticleSystemSubEmitterProperties.InheritNothing, 0.5f);
        }

        static Gradient FadeGradient(float inT, float outT)
        {
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, inT), new GradientAlphaKey(1f, outT), new GradientAlphaKey(0f, 1f) });
            return g;
        }

        // ------------------------------------------------------------------ clips / toggles
        static AnimationClip CreateClipPair(GameObject avatar, List<Renderer> targets, GameObject emitter,
                                            string property, float onValue, string folder, string prefix)
        {
            AnimationClip onClip = null;
            for (int on = 0; on < 2; on++)
            {
                string path = folder + "/" + prefix + (on == 1 ? "_On.anim" : "_Off.anim");
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (!clip) { clip = new AnimationClip(); AssetDatabase.CreateAsset(clip, path); }
                clip.ClearCurves();
                foreach (var r in targets)
                {
                    string rp = AnimationUtility.CalculateTransformPath(r.transform, avatar.transform);
                    var b = EditorCurveBinding.FloatCurve(rp, r.GetType(), "material." + property);
                    AnimationUtility.SetEditorCurve(clip, b, AnimationCurve.Constant(0f, 1f / 60f, on == 1 ? onValue : 0f));
                }
                if (emitter)
                {
                    string ep = AnimationUtility.CalculateTransformPath(emitter.transform, avatar.transform);
                    var b = EditorCurveBinding.FloatCurve(ep, typeof(GameObject), "m_IsActive");
                    AnimationUtility.SetEditorCurve(clip, b, AnimationCurve.Constant(0f, 1f / 60f, on));
                }
                EditorUtility.SetDirty(clip);
                if (on == 1) onClip = clip;
            }
            return onClip;
        }

        static System.Type FindType(string fullName)
        {
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = a.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        static void SetField(object o, string name, object v)
        {
            var f = o.GetType().GetField(name);
            if (f != null) f.SetValue(o, v);
        }

        public static bool TryAddVRCFuryToggle(GameObject avatar, string holderName, string menuName, AnimationClip onClip, bool defaultOn, out string msg)
        {
            var vrcfT   = FindType("VF.Model.VRCFury");
            var toggleT = FindType("VF.Model.Feature.Toggle");
            var stateT  = FindType("VF.Model.State");
            var actT    = FindType("VF.Model.StateAction.AnimationClipAction");
            var guidT   = FindType("VF.Model.GuidAnimationClip");
            if (vrcfT == null || toggleT == null || stateT == null || actT == null || guidT == null)
            { msg = "VRCFury not installed: skipped '" + menuName + "' toggle (use the clips manually)."; return false; }
            if (!onClip) { msg = "No On clip: skipped '" + menuName + "'."; return false; }

            var holder = new GameObject(holderName);
            Undo.RegisterCreatedObjectUndo(holder, "Slime Rain Toggle");
            holder.transform.SetParent(avatar.transform, false);
            var comp = Undo.AddComponent(holder, vrcfT);

            var toggle = System.Activator.CreateInstance(toggleT);
            SetField(toggle, "name", menuName);
            SetField(toggle, "saved", true);
            SetField(toggle, "defaultOn", defaultOn);

            var stateField = toggleT.GetField("state");
            var state = stateField.GetValue(toggle) ?? System.Activator.CreateInstance(stateT);
            var actionsField = stateT.GetField("actions");
            var actions = actionsField.GetValue(state) as System.Collections.IList;
            if (actions == null)
            {
                actions = (System.Collections.IList)System.Activator.CreateInstance(actionsField.FieldType);
                actionsField.SetValue(state, actions);
            }
            var act  = System.Activator.CreateInstance(actT);
            var conv = guidT.GetMethod("op_Implicit", new[] { typeof(AnimationClip) });
            actT.GetField("clip").SetValue(act, conv.Invoke(null, new object[] { onClip }));
            actions.Add(act);
            stateField.SetValue(toggle, state);

            vrcfT.GetField("content").SetValue(comp, toggle);
            EditorUtility.SetDirty(comp);
            PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            msg = "VRCFury toggle '" + menuName + "' added (saved, " + (defaultOn ? "on" : "off") + " by default).";
            return true;
        }

        // ------------------------------------------------------------------ helpers
        static int RemoveNamed(GameObject avatar, string name)
        {
            var found = avatar.GetComponentsInChildren<Transform>(true).Where(t => t && t.name == name && t != avatar.transform).ToList();
            foreach (var t in found) if (t) Undo.DestroyObjectImmediate(t.gameObject);
            return found.Count;
        }

        static Material LoadOrCreateMaterial(string path, Shader shader)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m) { m = new Material(shader); AssetDatabase.CreateAsset(m, path); }
            else if (m.shader != shader) m.shader = shader;
            return m;
        }

        public static int GetSubMeshCount(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr && smr.sharedMesh) return smr.sharedMesh.subMeshCount;
            var mf = r.GetComponent<MeshFilter>();
            return mf && mf.sharedMesh ? mf.sharedMesh.subMeshCount : 1;
        }

        static string Sanitize(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n.Trim();
        }

        static string EnsureFolder(string path)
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

    // ====================================================================== window
    public class SlimeRainSetupWindow : EditorWindow
    {
        GameObject avatar;
        List<Renderer> targets = new List<Renderer>();
        SlimeRainSettings s = new SlimeRainSettings();
        Vector2 scroll;
        string status = "";
        bool foldLook = true, foldDrips = false, foldHits = true, foldRain = true, foldShooter = true, foldOut = true;

        // (menu entry removed: replaced by Tools > AstraAva > WaterHit Installer)
        public static void Open()
        {
            var w = GetWindow<SlimeRainSetupWindow>("Slime Rain");
            w.minSize = new Vector2(380, 560);
            if (Selection.activeGameObject) w.SetAvatar(SlimeRainInstaller.FindAvatarRoot(Selection.activeGameObject));
        }

        void SetAvatar(GameObject go)
        {
            avatar = go;
            targets = SlimeRainInstaller.AutoDetect(avatar, s.includeClothes);
            status = "";
        }

        static bool Fold(bool f, string label) { return EditorGUILayout.Foldout(f, label, true, EditorStyles.foldoutHeader); }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);

            EditorGUILayout.LabelField("Slime Rain", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Drops that hit the body or clothes leave beads that cling and slowly slide down. Raymarched drips, refraction, wet gloss. PC only (GrabPass).", MessageType.None);

            EditorGUI.BeginChangeCheck();
            var a = (GameObject)EditorGUILayout.ObjectField("Avatar Root", avatar, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck()) SetAvatar(a ? SlimeRainInstaller.FindAvatarRoot(a) : null);
            if (GUILayout.Button("Use Selected Object") && Selection.activeGameObject)
                SetAvatar(SlimeRainInstaller.FindAvatarRoot(Selection.activeGameObject));

            if (avatar)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Meshes that get wet (body + clothes)", EditorStyles.boldLabel);
                for (int i = 0; i < targets.Count; i++)
                {
                    EditorGUILayout.BeginHorizontal();
                    targets[i] = (Renderer)EditorGUILayout.ObjectField(targets[i], typeof(Renderer), true);
                    if (GUILayout.Button("X", GUILayout.Width(22))) { targets.RemoveAt(i); i--; }
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("+ Add Renderer")) targets.Add(null);
                if (GUILayout.Button("Auto-detect")) targets = SlimeRainInstaller.AutoDetect(avatar, s.includeClothes);
                EditorGUILayout.EndHorizontal();
                EditorGUI.BeginChangeCheck();
                s.includeClothes = EditorGUILayout.Toggle("Include Clothes", s.includeClothes);
                if (EditorGUI.EndChangeCheck()) targets = SlimeRainInstaller.AutoDetect(avatar, s.includeClothes);
                if (targets.Any(r => r && SlimeRainInstaller.GetSubMeshCount(r) > 1))
                    EditorGUILayout.HelpBox("Meshes with several submeshes only get the effect on their last submesh.", MessageType.Info);
            }

            EditorGUILayout.Space();
            foldLook = Fold(foldLook, "Look");
            if (foldLook)
            {
                EditorGUI.indentLevel++;
                s.slimeAmount = EditorGUILayout.Slider("Water  ↔  Slime", s.slimeAmount, 0f, 1f);
                s.slimeColor  = EditorGUILayout.ColorField("Slime Tint", s.slimeColor);
                s.deepColor   = EditorGUILayout.ColorField("Thick Color", s.deepColor);
                s.glowColor   = EditorGUILayout.ColorField("Subsurface Glow", s.glowColor);
                s.refraction  = EditorGUILayout.Slider("Refraction", s.refraction, 0f, 0.3f);
                s.wetFilm     = EditorGUILayout.Slider("Wet Gloss", s.wetFilm, 0f, 1f);
                s.microBeads  = EditorGUILayout.Slider("Tiny Beads", s.microBeads, 0f, 1f);
                s.raySteps    = EditorGUILayout.IntSlider("Raymarch Steps", s.raySteps, 1, 24);
                EditorGUI.indentLevel--;
            }

            foldDrips = Fold(foldDrips, "Drips on Skin & Clothes");
            if (foldDrips)
            {
                EditorGUI.indentLevel++;
                s.amount     = EditorGUILayout.Slider("Rain Wetness", s.amount, 0f, 1f);
                s.shooterWet = EditorGUILayout.Slider("Shooter Wetness", s.shooterWet, 0f, 1f);
                s.density    = EditorGUILayout.Slider("Drop Density", s.density, 1f, 200f);
                s.dropSize   = EditorGUILayout.Slider("Drop Size", s.dropSize, 0.1f, 0.9f);
                s.speed      = EditorGUILayout.Slider("Slide Speed", s.speed, 0f, 4f);
                s.viscosity  = EditorGUILayout.Slider("Viscosity", s.viscosity, 0f, 1f);
                s.lifetime   = EditorGUILayout.Slider("Droplet Lifetime", s.lifetime, 0.5f, 20f);
                s.trail      = EditorGUILayout.Slider("Trail Length", s.trail, 0f, 1f);
                s.worldSpaceGravity = EditorGUILayout.Toggle(new GUIContent("World Space Mode", "Drips stay in world space (they swim when you move). Off = stick to skin."), s.worldSpaceGravity);
                EditorGUI.indentLevel--;
            }

            foldHits = Fold(foldHits, "Hits & Sticky Beads");
            if (foldHits)
            {
                EditorGUI.indentLevel++;
                s.addColliders    = EditorGUILayout.Toggle(new GUIContent("Fit Body Colliders", "Capsules on the bones, sized to the mesh, so drops can hit you."), s.addColliders);
                s.colliderPadding = EditorGUILayout.Slider("Collider Padding", s.colliderPadding, 0f, 0.03f);
                s.beadLifetime    = EditorGUILayout.Slider("Bead Lifetime", s.beadLifetime, 0.5f, 20f);
                s.beadSize        = EditorGUILayout.Slider("Bead Size", s.beadSize, 0.002f, 0.05f);
                s.beadSlide       = EditorGUILayout.Slider("Bead Slide Speed", s.beadSlide, 0f, 0.5f);
                EditorGUI.indentLevel--;
            }

            foldRain = Fold(foldRain, "Rain From Above");
            if (foldRain)
            {
                EditorGUI.indentLevel++;
                s.addParticles = EditorGUILayout.Toggle("Add Rain", s.addParticles);
                using (new EditorGUI.DisabledScope(!s.addParticles))
                    s.rainSource = (RainSource)EditorGUILayout.EnumPopup("Rain Source", s.rainSource);
                using (new EditorGUI.DisabledScope(!s.addParticles))
                {
                    s.emitHeight   = EditorGUILayout.Slider("Height Above Head", s.emitHeight, 0f, 2f);
                    s.emitArea     = EditorGUILayout.Slider("Area Size", s.emitArea, 0.1f, 3f);
                    s.emitRate     = EditorGUILayout.Slider("Drops per Second", s.emitRate, 1f, 200f);
                    s.particleSize = EditorGUILayout.Slider("Drop Size", s.particleSize, 0.005f, 0.1f);
                }
                EditorGUI.indentLevel--;
            }

            foldShooter = Fold(foldShooter, "Shooter (Right Hand)");
            if (foldShooter)
            {
                EditorGUI.indentLevel++;
                s.addShooter = EditorGUILayout.Toggle("Add Shooter", s.addShooter);
                using (new EditorGUI.DisabledScope(!s.addShooter))
                {
                    s.shooterRate   = EditorGUILayout.Slider("Drops per Second", s.shooterRate, 10f, 400f);
                    s.shooterSpeed  = EditorGUILayout.Slider("Stream Speed", s.shooterSpeed, 0.5f, 10f);
                    s.shooterSpread = EditorGUILayout.Slider("Spread (deg)", s.shooterSpread, 0f, 30f);
                }
                EditorGUI.indentLevel--;
            }

            foldOut = Fold(foldOut, "Menu Toggles");
            if (foldOut)
            {
                EditorGUI.indentLevel++;
                s.makeClips = EditorGUILayout.Toggle("Make On/Off Clips", s.makeClips);
                s.addVRCFuryToggle = EditorGUILayout.Toggle(new GUIContent("Add VRCFury Toggles", "Saved menu toggles (needs VRCFury). Everything starts off."), s.addVRCFuryToggle);
                using (new EditorGUI.DisabledScope(!s.addVRCFuryToggle))
                {
                    s.toggleName        = EditorGUILayout.TextField("Rain Menu Name", s.toggleName);
                    s.shooterToggleName = EditorGUILayout.TextField("Shooter Menu Name", s.shooterToggleName);
                    s.toggleDefaultOn   = EditorGUILayout.Toggle("Rain On by Default", s.toggleDefaultOn);
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(!avatar || !targets.Any(r => r)))
            {
                if (GUILayout.Button("Apply Slime Rain", GUILayout.Height(32)))
                    status = SlimeRainInstaller.Apply(avatar, targets, s);
            }
            using (new EditorGUI.DisabledScope(!avatar))
            {
                if (GUILayout.Button("Remove Slime Rain"))
                    status = SlimeRainInstaller.Remove(avatar);
            }
            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, MessageType.Info);

            EditorGUILayout.EndScrollView();
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using AstraAva.SlimeLiquid.Editor;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace AstraAva.SlimeDissolve.Editor
{
    public sealed class SlimeDissolveResult
    {
        public bool Succeeded { get; private set; }
        public string Message { get; private set; }
        public GameObject Root { get; private set; }

        public static SlimeDissolveResult Done(string message, GameObject root = null)
        {
            return new SlimeDissolveResult { Succeeded = true, Message = message, Root = root };
        }

        public static SlimeDissolveResult Failed(string message)
        {
            return new SlimeDissolveResult { Succeeded = false, Message = message };
        }
    }

    [System.Serializable]
    public struct SlimeDissolveSettings
    {
        [Tooltip("Seconds a prop has to stay inside the slime to dissolve away completely.")]
        public float secondsToDigest;

        [Tooltip("How much of the part inside the slime is eaten away at once (the rest goes as it is digested).")]
        public float surfaceBite;

        [Tooltip("Colour of the glowing edge where the prop is dissolving.")]
        public Color edgeColor;

        [Tooltip("lilToon props get 2 material slots: their materials merged into one look, plus the depth slot. The other " +
                 "parts keep their colour but take the main material's shading, and the part inside the slime is hidden " +
                 "instead of shown tinted.")]
        public bool fewestMaterials;

        public static SlimeDissolveSettings Default => new SlimeDissolveSettings
        {
            secondsToDigest = 8f, surfaceBite = 0.3f, edgeColor = new Color(0.45f, 2.2f, 0.8f, 1f), fewestMaterials = true,
        };
    }

    /// <summary>
    /// Puts Slime Dissolve on an avatar: props switch to the dissolving shader (plus a depth slot), the slime body gets
    /// the volume mask slot, contacts tell the FX layer when a prop is inside, and VRCFury merges the controller.
    /// Every renderer it changes is backed up and Remove puts it back.
    /// </summary>
    public static class SlimeDissolveInstaller
    {
        public const string RootName = "SlimeDissolve";
        public const string MenuName = "Slime Dissolve";
        public const string PropShaderName = "AstraAva/Slime Dissolve";
        public const string DepthShaderName = "AstraAva/Slime Dissolve Depth";
        public const string MaskShaderName = "AstraAva/Slime Volume Mask";
        public const int MaxProps = 8;

        private const string GeneratedRoot = "Assets/SlimeDissolve/Generated";
        private const string BackupSuffix = " slime dissolve backup.json";
        private const string UndoName = "Slime Dissolve";
        private const int SyncBitBudget = 256;

        [System.Serializable]
        private class RendererBackup
        {
            public string rendererPath;
            public string mesh;
            public List<string> materials = new List<string>();
        }

        public static GameObject FindInstalled(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return null;
            }
            Transform existing = avatarRoot.transform.Find(RootName);
            return existing != null ? existing.gameObject : null;
        }

        public static SlimeDissolveResult Install(GameObject avatarRoot, IList<Renderer> bodies, IList<Renderer> props, SlimeDissolveSettings settings)
        {
            bodies = (bodies ?? new List<Renderer>()).Where(r => r != null).Distinct().ToList();
            props = (props ?? new List<Renderer>()).Where(r => r != null).Distinct().ToList();
            if (avatarRoot == null || bodies.Count == 0 || props.Count == 0)
            {
                return SlimeDissolveResult.Failed("Choose the avatar, its slime body and at least one prop first.");
            }
            if (props.Count > MaxProps)
            {
                return SlimeDissolveResult.Failed("At most " + MaxProps + " props (each one syncs " + SlimeDissolveAnimator.SyncBitsPerProp + " bits).");
            }
            foreach (Renderer r in bodies.Concat(props))
            {
                if (!r.transform.IsChildOf(avatarRoot.transform))
                {
                    return SlimeDissolveResult.Failed("'" + r.name + "' isn't part of the chosen avatar.");
                }
                if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer))
                {
                    return SlimeDissolveResult.Failed("'" + r.name + "' is a " + r.GetType().Name + "; only mesh renderers can dissolve.");
                }
            }
            Renderer both = props.FirstOrDefault(bodies.Contains);
            if (both != null)
            {
                return SlimeDissolveResult.Failed("'" + both.name + "' is chosen as both slime body and prop.");
            }
            if (!VrcFuryFullController.IsAvailable)
            {
                return SlimeDissolveResult.Failed("VRCFury is needed to add the digesting to the avatar. Install VRCFury first.");
            }
            Shader propShader = Shader.Find(PropShaderName);
            Shader depthShader = Shader.Find(DepthShaderName);
            Shader maskShader = Shader.Find(MaskShaderName);
            if (propShader == null || depthShader == null || maskShader == null)
            {
                return SlimeDissolveResult.Failed("The Slime Dissolve shaders aren't imported yet. Wait for Unity to finish importing and try again.");
            }
            var animator = avatarRoot.GetComponent<Animator>();
            if (animator == null || !animator.isHuman || animator.GetBoneTransform(HumanBodyBones.Hips) == null)
            {
                return SlimeDissolveResult.Failed("The avatar needs a humanoid rig (the contacts are placed along its spine).");
            }

            // Put back anything a previous install changed first, so everything is copied as it really is.
            Remove(avatarRoot);
            string folder = EnsureFolder(SafeName(avatarRoot.name));
            Transform avatar = avatarRoot.transform;

            var root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, UndoName);
            root.transform.SetParent(avatar, false);

            int senders = SlimeDissolveContacts.CreateSenders(animator, bodies, UndoName);
            if (senders == 0)
            {
                Undo.DestroyObjectImmediate(root);
                return SlimeDissolveResult.Failed("Couldn't fit the body contacts: none of the slime body's vertices follow the spine or head bones.");
            }

            Material mask = CreateMaskMaterial(maskShader, bodies, folder + "/Slime Volume Mask.mat");
            var notes = new List<string>();
            foreach (Renderer body in bodies)
            {
                Backup(avatar, body, folder);
                Mesh mesh = EnsureWholeSubmesh(body, folder, " (slime volume)");
                AppendMaterial(body, mask);
                if (mesh == null)
                {
                    notes.Add("'" + body.name + "' has no mesh, so it isn't part of the volume.");
                }
            }

            var animated = new List<SlimeDissolveProp>();
            for (int i = 0; i < props.Count; i++)
            {
                Renderer prop = props[i];
                Backup(avatar, prop, folder);
                Material[] originals = prop.sharedMaterials;
                bool lilToon = originals.Length > 0 && originals.All(IsLilToon);
                var replacements = new List<Material>();
                Material merged = null;
                if (lilToon && settings.fewestMaterials)
                {
                    string problem;
                    merged = CreateMergedLilToonLook(prop, originals, settings, folder, out problem);
                    if (merged == null)
                    {
                        notes.Add("'" + prop.name + "' keeps one slot per material: " + problem);
                    }
                }
                if (merged != null)
                {
                    // One look drawn only outside the slime (the part inside is hidden), plus the depth slot.
                    replacements.Add(merged);
                    Material depth = CreateDepthMaterial(originals[0], depthShader, null, folder + "/" + SafeName(prop.name) + " Dissolve Depth.mat");
                    depth.SetFloat("_OutsideFrom", 0.999f);
                    replacements.Add(depth);
                }
                else if (lilToon)
                {
                    // Keep the prop's own lilToon look (matcap and all): each material is drawn twice, once where the prop
                    // is outside the slime and once where it is inside, each dissolved by lilToon's own dissolve.
                    int count = Mathf.Min(originals.Length, MeshOf(prop).subMeshCount);
                    BuildOutsideInsideMesh(prop, folder, " (slime dissolve)", count);
                    var masks = EnsureMasks();
                    var outside = new List<Material>();
                    var inside = new List<Material>();
                    for (int slot = 0; slot < count; slot++)
                    {
                        string name = SafeName(prop.name) + (count > 1 ? " " + slot : "");
                        outside.Add(CreateLilToonCopy(originals[slot], false, masks.Value, settings, folder + "/" + name + " Outside.mat"));
                        inside.Add(CreateLilToonCopy(originals[slot], true, masks.Key, settings, folder + "/" + name + " Inside.mat"));
                    }
                    replacements.AddRange(outside);
                    replacements.AddRange(inside);
                    Material depth = CreateDepthMaterial(originals[0], depthShader, null, folder + "/" + SafeName(prop.name) + " Dissolve Depth.mat");
                    // lilToon's pattern lives in the prop's UVs, not in this shader's: lay depth until fully gone.
                    depth.SetFloat("_OutsideFrom", 0.999f);
                    replacements.Add(depth);
                }
                else
                {
                    EnsureWholeSubmesh(prop, folder, " (slime dissolve)");
                    originals = SlotMaterials(prop);
                    for (int slot = 0; slot < originals.Length; slot++)
                    {
                        string path = folder + "/" + SafeName(prop.name) + (originals.Length > 1 ? " " + slot : "") + " Dissolve.mat";
                        replacements.Add(CreatePropMaterial(originals[slot], propShader, settings, path));
                    }
                    replacements.Add(CreateDepthMaterial(originals.FirstOrDefault(), depthShader, replacements[0], folder + "/" + SafeName(prop.name) + " Dissolve Depth.mat"));
                }
                Undo.RecordObject(prop, UndoName);
                prop.sharedMaterials = replacements.ToArray();
                EditorUtility.SetDirty(prop);

                SlimeDissolveContacts.CreateReceiver(prop, SlimeDissolveAnimator.InsideParam(i), UndoName);
                animated.Add(new SlimeDissolveProp { RendererPath = AnimationUtility.CalculateTransformPath(prop.transform, avatar), RendererType = prop.GetType(), LilToon = lilToon });
            }

            var controller = SlimeDissolveAnimator.CreateController(folder + "/SlimeDissolve FX.controller", animated, settings.secondsToDigest);
            var parameters = SlimeDissolveAnimator.CreateParameters(folder + "/SlimeDissolve Parameters.asset", animated.Count);
            var menu = SlimeDissolveAnimator.CreateMenu(folder + "/SlimeDissolve Menu.asset");
            VrcFuryFullController.Add(root, controller, menu, MenuName, parameters, SlimeDissolveAnimator.GlobalParameters(animated.Count));
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            return SlimeDissolveResult.Done(
                "Installed on " + props.Count + " prop(s). Where a prop is inside the slime it dissolves with a glowing edge; " +
                "kept inside, it is digested away in about " + settings.secondsToDigest.ToString("0.#") + " s and stays gone until " +
                MenuName + " ▸ Restore props. " + senders + " body contact(s) fill the torso and head. " +
                SyncBudgetNote(avatarRoot, animated.Count * SlimeDissolveAnimator.SyncBitsPerProp) +
                (notes.Count > 0 ? " " + string.Join(" ", notes) : ""),
                root);
        }

        public static SlimeDissolveResult Remove(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return SlimeDissolveResult.Failed("Choose the avatar first.");
            }
            GameObject existing = FindInstalled(avatarRoot);
            string folder = GeneratedRoot + "/" + SafeName(avatarRoot.name);
            int restored = 0;
            if (AssetDatabase.IsValidFolder(folder))
            {
                foreach (string file in System.IO.Directory.GetFiles(folder, "*" + BackupSuffix))
                {
                    if (Restore(avatarRoot.transform, file.Replace('\\', '/')))
                    {
                        restored++;
                    }
                }
            }
            int contacts = SlimeDissolveContacts.RemoveAll(avatarRoot.transform, "Remove " + UndoName);
            if (existing == null)
            {
                return restored > 0 || contacts > 0
                    ? SlimeDissolveResult.Done("Restored " + restored + " renderer(s).")
                    : SlimeDissolveResult.Failed("There's no " + RootName + " on this avatar.");
            }
            Undo.DestroyObjectImmediate(existing);
            return SlimeDissolveResult.Done("Removed Slime Dissolve and restored " + restored + " renderer(s). Generated files are still in " + GeneratedRoot + ".");
        }

        /// <summary>The empty object at the avatar's root that holds the props to dissolve (made on request, never removed).</summary>
        public const string PropsContainerName = "Slime Dissolve Props";

        public static GameObject EnsurePropsContainer(GameObject avatarRoot)
        {
            Transform existing = avatarRoot.transform.Find(PropsContainerName);
            if (existing != null)
            {
                return existing.gameObject;
            }
            var container = new GameObject(PropsContainerName);
            Undo.RegisterCreatedObjectUndo(container, "Make " + PropsContainerName);
            container.transform.SetParent(avatarRoot.transform, false);
            return container;
        }

        /// <summary>Every mesh renderer under the props container (empty when there is none).</summary>
        public static List<Renderer> PropsInContainer(GameObject avatarRoot)
        {
            Transform container = avatarRoot != null ? avatarRoot.transform.Find(PropsContainerName) : null;
            return container == null
                ? new List<Renderer>()
                : container.GetComponentsInChildren<Renderer>(true).Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).Take(MaxProps).ToList();
        }

        /// <summary>Renderers in the avatar that look like its slime body: skinned meshes on a lilToonSlime material named like a body or face.</summary>
        public static List<Renderer> GuessBodies(GameObject avatarRoot)
        {
            var found = new List<Renderer>();
            if (avatarRoot == null)
            {
                return found;
            }
            foreach (SkinnedMeshRenderer candidate in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                string name = candidate.name.ToLowerInvariant();
                bool slime = candidate.sharedMaterials.Any(m => m != null && m.shader != null && m.shader.name.StartsWith("lilToonSlime/"));
                if (slime && (name.Contains("body") || name.Contains("face") || name.Contains("head")))
                {
                    found.Add(candidate);
                }
            }
            return found;
        }

        // ---------------------------------------------------------------------------------------------------------

        private static Material CreateMaskMaterial(Shader maskShader, IList<Renderer> bodies, string path)
        {
            var material = new Material(maskShader) { name = "Slime Volume Mask" };
            // The volume wobbles like the slime surface: take the wobble from the first body material that has it.
            Material slime = bodies.SelectMany(b => b.sharedMaterials).FirstOrDefault(m => m != null && m.HasProperty("_SlimeWobbleAmount"));
            if (slime != null)
            {
                foreach (string property in new[] { "_SlimeEnabled", "_SlimeWobbleAmount", "_SlimeWobbleScale", "_SlimeWobbleSpeed" })
                {
                    if (slime.HasProperty(property))
                    {
                        material.SetFloat(property, slime.GetFloat(property));
                    }
                }
            }
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static Material CreatePropMaterial(Material original, Shader shader, SlimeDissolveSettings settings, string path)
        {
            var material = new Material(shader) { name = (original != null ? original.name : "Prop") + " Dissolve" };
            CopyLook(original, material);
            material.SetFloat("_SurfaceBite", settings.surfaceBite);
            material.SetColor("_EdgeColor", settings.edgeColor);
            material.SetFloat("_Digest", 0f);
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static Material CreateDepthMaterial(Material original, Shader shader, Material prop, string path)
        {
            var material = new Material(shader) { name = (original != null ? original.name : "Prop") + " Dissolve Depth" };
            CopyLook(original, material);
            if (prop != null)
            {
                foreach (string property in new[] { "_NoiseScale", "_OutsideFrom", "_Cull" })
                {
                    material.SetFloat(property, prop.GetFloat(property));
                }
            }
            material.SetFloat("_Digest", 0f);
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        // ---- lilToon props ----------------------------------------------------------------------------------------

        private const int StencilBit = 128;
        private const string InsideMaskPath = "Assets/SlimeDissolve/Generated/Slime Dissolve Inside Mask.asset";
        private const string OutsideMaskPath = "Assets/SlimeDissolve/Generated/Slime Dissolve Outside Mask.asset";
        private const int MaskSize = 256;
        private const float MaskTiling = 3f;

        private static bool IsLilToon(Material material)
        {
            return material != null && material.shader != null && material.HasProperty("_DissolveParams") && material.HasProperty("_DissolveMask") &&
                   material.HasProperty("_StencilComp") && material.HasProperty("_TransparentMode");
        }

        /// <summary>
        /// A copy of a lilToon material drawn only outside (or only inside) the slime, cut by lilToon's own dissolve. An opaque
        /// material becomes cutout so the dissolve can open holes; everything else about its look is kept.
        /// </summary>
        private static Material CreateLilToonCopy(Material original, bool inside, Texture2D mask, SlimeDissolveSettings settings, string path)
        {
            var material = new Material(original) { name = original.name + (inside ? " Inside" : " Outside") };
            material.parent = null;
            if (original.GetFloat("_TransparentMode") < 0.5f)
            {
                Shader cutout = Shader.Find("Hidden/lilToonCutout");
                if (cutout != null)
                {
                    material.shader = cutout;
                    material.SetFloat("_TransparentMode", 1f);
                    material.SetFloat("_Cutoff", 0.5f);
                    // An opaque material ignored its alpha (colour or texture); cutout would cut it. lilToon's alpha mask in
                    // "replace" mode with no texture (white) makes it solid again, so only the dissolve opens holes.
                    if (material.HasProperty("_AlphaMaskMode"))
                    {
                        material.SetFloat("_AlphaMaskMode", 1f);
                        material.SetTexture("_AlphaMask", null);
                        material.SetFloat("_AlphaMaskScale", 1f);
                        material.SetFloat("_AlphaMaskValue", 0f);
                    }
                }
            }
            // Mode 1 (by mask): a pixel stays while its mask value is above the threshold z, which the FX layer sets to the digest.
            material.SetVector("_DissolveParams", new Vector4(1f, 0f, 0f, SlimeDissolveProp.LilToonDissolveBorder));
            material.SetTexture("_DissolveMask", mask);
            material.SetTextureScale("_DissolveMask", new Vector2(MaskTiling, MaskTiling));
            material.SetColor("_DissolveColor", settings.edgeColor);
            material.SetFloat("_StencilRef", StencilBit);
            material.SetFloat("_StencilReadMask", StencilBit);
            material.SetFloat("_StencilWriteMask", 0f);
            material.SetFloat("_StencilComp", (float)(inside ? UnityEngine.Rendering.CompareFunction.Equal : UnityEngine.Rendering.CompareFunction.NotEqual));
            material.SetFloat("_StencilPass", (float)UnityEngine.Rendering.StencilOp.Keep);
            material.SetFloat("_StencilFail", (float)UnityEngine.Rendering.StencilOp.Keep);
            material.SetFloat("_StencilZFail", (float)UnityEngine.Rendering.StencilOp.Keep);
            if (inside && material.HasProperty("_Color"))
            {
                // A little of the slime's colour on the part inside it.
                material.SetColor("_Color", material.GetColor("_Color") * new Color(0.72f, 1f, 0.78f, 1f));
            }
            // After the props' depth (2450) and the body's volume mask (2451), before the slime body (2460).
            material.renderQueue = 2452;
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        /// <summary>
        /// The two dissolve masks, made once. Both come from the same tiling noise n (0..1). With the threshold z = digest:
        /// inside, (n - bite) / (1 - bite): the lowest part is gone at once, the rest as it is digested;
        /// outside, 0.6 + 0.4 n: nothing goes until 60% digested, then all of it by the end.
        /// </summary>
        private static KeyValuePair<Texture2D, Texture2D> EnsureMasks()
        {
            var inside = AssetDatabase.LoadAssetAtPath<Texture2D>(InsideMaskPath);
            var outside = AssetDatabase.LoadAssetAtPath<Texture2D>(OutsideMaskPath);
            if (inside != null && outside != null)
            {
                return new KeyValuePair<Texture2D, Texture2D>(inside, outside);
            }
            const float bite = 0.3f;
            const float outsideFrom = 0.6f;
            var insidePixels = new Color[MaskSize * MaskSize];
            var outsidePixels = new Color[MaskSize * MaskSize];
            for (int y = 0; y < MaskSize; y++)
            {
                for (int x = 0; x < MaskSize; x++)
                {
                    float n = TilingNoise(x / (float)MaskSize, y / (float)MaskSize);
                    float a = Mathf.Clamp01((n - bite) / (1f - bite));
                    float b = outsideFrom + (1f - outsideFrom) * n;
                    insidePixels[y * MaskSize + x] = new Color(a, a, a, 1f);
                    outsidePixels[y * MaskSize + x] = new Color(b, b, b, 1f);
                }
            }
            inside = SaveMask(insidePixels, InsideMaskPath, "Slime Dissolve Inside Mask");
            outside = SaveMask(outsidePixels, OutsideMaskPath, "Slime Dissolve Outside Mask");
            return new KeyValuePair<Texture2D, Texture2D>(inside, outside);
        }

        private static Texture2D SaveMask(Color[] pixels, string path, string name)
        {
            var texture = new Texture2D(MaskSize, MaskSize, TextureFormat.RGBA32, false, true) { name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            if (!AssetDatabase.IsValidFolder(GeneratedRoot))
            {
                AssetDatabase.CreateFolder("Assets/SlimeDissolve", "Generated");
            }
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(texture, path);
            return texture;
        }

        /// <summary>Three octaves of value noise that tiles across 0..1, stretched so its values spread fairly evenly over 0..1.</summary>
        private static float TilingNoise(float u, float v)
        {
            float n = ValueNoise(u, v, 8) * 0.6f + ValueNoise(u, v, 16) * 0.3f + ValueNoise(u, v, 32) * 0.1f;
            return Mathf.Clamp01((n - 0.5f) * 1.9f + 0.5f);
        }

        private static float ValueNoise(float u, float v, int cells)
        {
            float x = u * cells, y = v * cells;
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            float a = LatticeHash(x0, y0, cells), b = LatticeHash(x0 + 1, y0, cells);
            float c = LatticeHash(x0, y0 + 1, cells), d = LatticeHash(x0 + 1, y0 + 1, cells);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        private static float LatticeHash(int x, int y, int cells)
        {
            x = ((x % cells) + cells) % cells;
            y = ((y % cells) + cells) % cells;
            uint h = (uint)(x * 374761393 + y * 668265263 + cells * 2246822519u);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0xFFFFFF;
        }

        /// <summary>
        /// The prop's mesh copied with its submeshes twice over (outside materials, then inside ones) and one more holding every
        /// triangle (the depth slot). The renderer is switched to the copy.
        /// </summary>
        private static void BuildOutsideInsideMesh(Renderer renderer, string folder, string suffix, int materialCount)
        {
            Mesh mesh = MeshOf(renderer);
            Mesh copy = Object.Instantiate(mesh);
            copy.name = mesh.name + suffix;
            int count = Mathf.Min(materialCount, mesh.subMeshCount);
            var all = new List<int>();
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) == MeshTopology.Triangles)
                {
                    all.AddRange(mesh.GetTriangles(sub));
                }
            }
            copy.subMeshCount = count * 2 + 1;
            for (int sub = 0; sub < count; sub++)
            {
                int[] triangles = mesh.GetTriangles(sub);
                copy.SetTriangles(triangles, sub, false);
                copy.SetTriangles(triangles, count + sub, false);
            }
            copy.SetTriangles(all, count * 2, false);
            copy.RecalculateBounds();
            string path = folder + "/" + SafeName(renderer.name) + suffix + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(copy, path);
            SetMesh(renderer, copy);
        }

        // ---- lilToon props merged into one material ---------------------------------------------------------------

        private const int PatchGrid = 32;
        private const int LayerSampleSize = 128;
        private const float NeutralLayer = 0.02f;

        /// <summary>
        /// One outside-only lilToon material for the whole prop. The material with the most triangles gives the look; every
        /// other part keeps its colour through a patch painted into a free spot of a copy of the main texture (one its own
        /// triangles never sample and its colour layers leave alone), with that part's UVs pointed at the patch. The prop's
        /// mesh is switched to a copy with two slots: all triangles for the look, all again for depth.
        /// Returns null, with the reason, when no free spot is found.
        /// </summary>
        private static Material CreateMergedLilToonLook(Renderer prop, Material[] originals, SlimeDissolveSettings settings, string folder, out string problem)
        {
            problem = null;
            Mesh mesh = MeshOf(prop);
            int count = Mathf.Min(originals.Length, mesh.subMeshCount);
            int main = 0;
            for (int sub = 1; sub < count; sub++)
            {
                if (TriangleCount(mesh, sub) > TriangleCount(mesh, main))
                {
                    main = sub;
                }
            }
            Material look = originals[main];
            string name = SafeName(prop.name);
            var patchUvs = new Dictionary<int, Vector2>();
            Texture2D lookTexture = null;

            if (count > 1)
            {
                Texture source = look.GetTexture("_MainTex");
                int width = source != null ? source.width : 64;
                int height = source != null ? source.height : 64;
                Color32[] pixels = source != null ? ReadTexture(source, width, height) : Enumerable.Repeat(new Color32(255, 255, 255, 255), width * height).ToArray();
                Vector4 st = MainST(look);
                bool[,] used = UsedCells(mesh, main, st);
                var layers = NeutralLayerTest(look);

                var free = new List<Vector2Int>();
                for (int y = 1; y < PatchGrid - 1; y++)
                {
                    for (int x = 1; x < PatchGrid - 1; x++)
                    {
                        if (BlockFree(used, x, y) && layers(new Vector2((x + 0.5f) / PatchGrid, (y + 0.5f) / PatchGrid)))
                        {
                            free.Add(new Vector2Int(x, y));
                        }
                    }
                }
                var chosen = new List<Vector2Int>();
                foreach (Vector2Int cell in free)
                {
                    // Patches 3 cells apart, so each one's 3x3 block of paint doesn't touch another's.
                    if (chosen.All(c => Mathf.Abs(c.x - cell.x) >= 3 || Mathf.Abs(c.y - cell.y) >= 3))
                    {
                        chosen.Add(cell);
                    }
                    if (chosen.Count == count - 1)
                    {
                        break;
                    }
                }
                if (chosen.Count < count - 1)
                {
                    problem = "no free spot in the main texture of '" + look.name + "' for the other parts' colours.";
                    return null;
                }

                Color lookColor = look.HasProperty("_Color") ? look.GetColor("_Color").linear : Color.white;
                int next = 0;
                for (int sub = 0; sub < count; sub++)
                {
                    if (sub == main)
                    {
                        continue;
                    }
                    Vector2Int cell = chosen[next++];
                    Color target = PartColor(originals[sub]);
                    // lilToon multiplies the texture by the material colour: paint target / colour so the part comes out right.
                    var paint = new Color(
                        Mathf.Clamp01(target.r / Mathf.Max(lookColor.r, 0.001f)),
                        Mathf.Clamp01(target.g / Mathf.Max(lookColor.g, 0.001f)),
                        Mathf.Clamp01(target.b / Mathf.Max(lookColor.b, 0.001f)), 1f).gamma;
                    PaintBlock(pixels, width, height, cell, paint);
                    Vector2 patch = new Vector2((cell.x + 0.5f) / PatchGrid, (cell.y + 0.5f) / PatchGrid);
                    // The shader samples uv * tiling + offset; undo that so the part lands on the patch.
                    patchUvs[sub] = new Vector2(Mathf.Abs(st.x) > 0.0001f ? (patch.x - st.z) / st.x : patch.x,
                                                Mathf.Abs(st.y) > 0.0001f ? (patch.y - st.w) / st.y : patch.y);
                }
                lookTexture = SaveLookTexture(pixels, width, height, source, folder + "/" + name + " Look.png");
            }

            BuildMergedMesh(prop, folder, " (slime dissolve)", count, patchUvs);
            var masks = EnsureMasks();
            Material material = CreateLilToonCopy(look, false, masks.Value, settings, folder + "/" + name + " Look.mat");
            if (lookTexture != null)
            {
                material.SetTexture("_MainTex", lookTexture);
                EditorUtility.SetDirty(material);
            }
            return material;
        }

        private static int TriangleCount(Mesh mesh, int sub)
        {
            return mesh.GetTopology(sub) == MeshTopology.Triangles ? (int)mesh.GetIndexCount(sub) / 3 : 0;
        }

        private static Vector4 MainST(Material material)
        {
            Vector2 scale = material.GetTextureScale("_MainTex");
            Vector2 offset = material.GetTextureOffset("_MainTex");
            return new Vector4(scale.x, scale.y, offset.x, offset.y);
        }

        /// <summary>Cells of a PatchGrid x PatchGrid grid over the main texture that the given submesh's triangles may sample.</summary>
        private static bool[,] UsedCells(Mesh mesh, int sub, Vector4 st)
        {
            var used = new bool[PatchGrid, PatchGrid];
            var uvs = new List<Vector2>();
            mesh.GetUVs(0, uvs);
            if (uvs.Count == 0)
            {
                // No UVs: every pixel samples the corner texel.
                used[0, 0] = true;
                return used;
            }
            int[] triangles = mesh.GetTriangles(sub);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Vector2 a = Transform(uvs[triangles[t]], st), b = Transform(uvs[triangles[t + 1]], st), c = Transform(uvs[triangles[t + 2]], st);
                float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float minY = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), maxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                int x0 = Mathf.FloorToInt(minX * PatchGrid), x1 = Mathf.FloorToInt(maxX * PatchGrid);
                int y0 = Mathf.FloorToInt(minY * PatchGrid), y1 = Mathf.FloorToInt(maxY * PatchGrid);
                if (x1 - x0 >= PatchGrid)
                {
                    x1 = x0 + PatchGrid - 1;
                }
                if (y1 - y0 >= PatchGrid)
                {
                    y1 = y0 + PatchGrid - 1;
                }
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        used[((x % PatchGrid) + PatchGrid) % PatchGrid, ((y % PatchGrid) + PatchGrid) % PatchGrid] = true;
                    }
                }
            }
            return used;
        }

        private static Vector2 Transform(Vector2 uv, Vector4 st)
        {
            return new Vector2(uv.x * st.x + st.z, uv.y * st.y + st.w);
        }

        /// <summary>A cell is usable when it and its eight neighbours are free: the paint covers all nine, so mipmaps don't bleed.</summary>
        private static bool BlockFree(bool[,] used, int x, int y)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (used[x + dx, y + dy])
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// A test for spots (in main-texture UV) where lilToon's 2nd and 3rd colour layers add nothing, so a painted patch
        /// keeps its colour. Layers that read other UV channels follow the part's original UVs and are let through.
        /// </summary>
        private static System.Func<Vector2, bool> NeutralLayerTest(Material material)
        {
            var tests = new List<System.Func<Vector2, bool>>();
            foreach (string layer in new[] { "Main2nd", "Main3rd" })
            {
                string use = "_Use" + layer + "Tex", tex = "_" + layer + "Tex";
                if (!material.HasProperty(use) || material.GetFloat(use) < 0.5f || !material.HasProperty(tex))
                {
                    continue;
                }
                if (material.HasProperty(tex + "_UVMode") && material.GetFloat(tex + "_UVMode") > 0.5f)
                {
                    continue;
                }
                Texture texture = material.GetTexture(tex);
                Color tint = material.HasProperty("_Color" + layer.Substring(4)) ? material.GetColor("_Color" + layer.Substring(4)) : Color.white;
                int mode = material.HasProperty(tex + "BlendMode") ? Mathf.RoundToInt(material.GetFloat(tex + "BlendMode")) : 0;
                Vector2 scale = material.GetTextureScale(tex), offset = material.GetTextureOffset(tex);
                Color32[] pixels = texture != null ? ReadTexture(texture, LayerSampleSize, LayerSampleSize) : null;
                tests.Add(uv =>
                {
                    Color c = tint;
                    if (pixels != null)
                    {
                        Vector2 p = new Vector2(uv.x * scale.x + offset.x, uv.y * scale.y + offset.y);
                        int x = ((Mathf.FloorToInt(p.x * LayerSampleSize) % LayerSampleSize) + LayerSampleSize) % LayerSampleSize;
                        int y = ((Mathf.FloorToInt(p.y * LayerSampleSize) % LayerSampleSize) + LayerSampleSize) % LayerSampleSize;
                        c *= (Color)pixels[y * LayerSampleSize + x];
                    }
                    if (c.a < NeutralLayer)
                    {
                        return true;
                    }
                    switch (mode)
                    {
                        case 1:
                        case 2:
                            return Mathf.Max(c.r, Mathf.Max(c.g, c.b)) * c.a < NeutralLayer;
                        case 3:
                            return Mathf.Min(c.r, Mathf.Min(c.g, c.b)) > 1f - NeutralLayer;
                        default:
                            return false;
                    }
                });
            }
            return uv => tests.All(test => test(uv));
        }

        /// <summary>The colour a part shows (linear): its main texture's average times its colour.</summary>
        private static Color PartColor(Material material)
        {
            Color color = material.HasProperty("_Color") ? material.GetColor("_Color").linear : Color.white;
            Texture texture = material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
            if (texture == null)
            {
                return color;
            }
            Color32[] pixels = ReadTexture(texture, 16, 16);
            Color sum = Color.clear;
            foreach (Color32 p in pixels)
            {
                sum += ((Color)p).linear;
            }
            return sum / pixels.Length * color;
        }

        private static void PaintBlock(Color32[] pixels, int width, int height, Vector2Int cell, Color paint)
        {
            Color32 value = paint;
            int x0 = (cell.x - 1) * width / PatchGrid, x1 = (cell.x + 2) * width / PatchGrid;
            int y0 = (cell.y - 1) * height / PatchGrid, y1 = (cell.y + 2) * height / PatchGrid;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    pixels[y * width + x] = value;
                }
            }
        }

        /// <summary>The texture's pixels (sRGB values) at the given size, readable or not.</summary>
        private static Color32[] ReadTexture(Texture texture, int width, int height)
        {
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(texture, rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            copy.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            Color32[] pixels = copy.GetPixels32();
            Object.DestroyImmediate(copy);
            return pixels;
        }

        private static Texture2D SaveLookTexture(Color32[] pixels, int width, int height, Texture source, string path)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            System.IO.File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            var sourceImporter = source != null ? AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(source)) as TextureImporter : null;
            importer.sRGBTexture = true;
            importer.mipmapEnabled = true;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.maxTextureSize = sourceImporter != null ? sourceImporter.maxTextureSize : Mathf.Max(width, height);
            importer.textureCompression = sourceImporter != null ? sourceImporter.textureCompression : TextureImporterCompression.Compressed;
            importer.crunchedCompression = sourceImporter != null && sourceImporter.crunchedCompression;
            importer.wrapMode = source != null ? source.wrapMode : TextureWrapMode.Repeat;
            importer.filterMode = source != null ? source.filterMode : FilterMode.Bilinear;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>
        /// The prop's mesh copied with two slots, each holding every triangle (the look, then depth). Vertices of the parts in
        /// patchUvs are duplicated with their first UV moved onto that part's patch.
        /// </summary>
        private static void BuildMergedMesh(Renderer renderer, string folder, string suffix, int materialCount, Dictionary<int, Vector2> patchUvs)
        {
            Mesh mesh = MeshOf(renderer);
            int original = mesh.vertexCount;
            var positions = new List<Vector3>(mesh.vertices);
            var normals = new List<Vector3>(mesh.normals);
            var tangents = new List<Vector4>(mesh.tangents);
            var colors = new List<Color32>(mesh.colors32);
            var weights = new List<BoneWeight>(mesh.boneWeights);
            var uvs = new List<Vector4>[4];
            for (int channel = 0; channel < 4; channel++)
            {
                uvs[channel] = new List<Vector4>();
                mesh.GetUVs(channel, uvs[channel]);
            }
            if (uvs[0].Count == 0 && patchUvs.Count > 0)
            {
                uvs[0].AddRange(Enumerable.Repeat(Vector4.zero, original));
            }
            var sources = new List<int>();
            var duplicates = new Dictionary<long, int>();
            var all = new List<int>();
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                {
                    continue;
                }
                bool moved = sub < materialCount && patchUvs.ContainsKey(sub);
                foreach (int v in mesh.GetTriangles(sub))
                {
                    if (!moved)
                    {
                        all.Add(v);
                        continue;
                    }
                    long key = ((long)sub << 32) | (uint)v;
                    if (!duplicates.TryGetValue(key, out int index))
                    {
                        index = positions.Count;
                        duplicates[key] = index;
                        sources.Add(v);
                        positions.Add(positions[v]);
                        if (normals.Count > 0) { normals.Add(normals[v]); }
                        if (tangents.Count > 0) { tangents.Add(tangents[v]); }
                        if (colors.Count > 0) { colors.Add(colors[v]); }
                        if (weights.Count > 0) { weights.Add(weights[v]); }
                        for (int channel = 0; channel < 4; channel++)
                        {
                            if (uvs[channel].Count > 0)
                            {
                                uvs[channel].Add(uvs[channel][v]);
                            }
                        }
                        Vector2 patch = patchUvs[sub];
                        uvs[0][index] = new Vector4(patch.x, patch.y, 0f, 0f);
                    }
                    all.Add(index);
                }
            }

            var copy = new Mesh { name = mesh.name + suffix };
            copy.indexFormat = positions.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            copy.SetVertices(positions);
            if (normals.Count > 0) { copy.SetNormals(normals); }
            if (tangents.Count > 0) { copy.SetTangents(tangents); }
            if (colors.Count > 0) { copy.SetColors(colors); }
            for (int channel = 0; channel < 4; channel++)
            {
                if (uvs[channel].Count > 0)
                {
                    copy.SetUVs(channel, uvs[channel]);
                }
            }
            if (weights.Count > 0)
            {
                copy.boneWeights = weights.ToArray();
                copy.bindposes = mesh.bindposes;
            }
            CopyBlendShapes(mesh, copy, original, sources);
            copy.subMeshCount = 2;
            copy.SetTriangles(all, 0, false);
            copy.SetTriangles(all, 1, false);
            copy.RecalculateBounds();
            string path = folder + "/" + SafeName(renderer.name) + suffix + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(copy, path);
            SetMesh(renderer, copy);
        }

        private static void CopyBlendShapes(Mesh from, Mesh to, int original, List<int> sources)
        {
            var deltas = new Vector3[original];
            var normals = new Vector3[original];
            var tangents = new Vector3[original];
            for (int shape = 0; shape < from.blendShapeCount; shape++)
            {
                for (int frame = 0; frame < from.GetBlendShapeFrameCount(shape); frame++)
                {
                    from.GetBlendShapeFrameVertices(shape, frame, deltas, normals, tangents);
                    var d = new Vector3[original + sources.Count];
                    var n = new Vector3[original + sources.Count];
                    var t = new Vector3[original + sources.Count];
                    System.Array.Copy(deltas, d, original);
                    System.Array.Copy(normals, n, original);
                    System.Array.Copy(tangents, t, original);
                    for (int i = 0; i < sources.Count; i++)
                    {
                        d[original + i] = deltas[sources[i]];
                        n[original + i] = normals[sources[i]];
                        t[original + i] = tangents[sources[i]];
                    }
                    to.AddBlendShapeFrame(from.GetBlendShapeName(shape), from.GetBlendShapeFrameWeight(shape, frame), d, n, t);
                }
            }
        }

        /// <summary>Takes over the original's texture, colour, cutout, emission and culling (lilToon, Poiyomi and Standard names).</summary>
        private static void CopyLook(Material original, Material target)
        {
            if (original == null)
            {
                return;
            }
            if (original.HasProperty("_MainTex") && target.HasProperty("_MainTex"))
            {
                target.SetTexture("_MainTex", original.GetTexture("_MainTex"));
                target.SetTextureScale("_MainTex", original.GetTextureScale("_MainTex"));
                target.SetTextureOffset("_MainTex", original.GetTextureOffset("_MainTex"));
            }
            if (original.HasProperty("_Color") && target.HasProperty("_Color"))
            {
                Color colour = original.GetColor("_Color");
                colour.a = 1f;
                target.SetColor("_Color", colour);
            }
            bool cutout = original.HasProperty("_Cutoff") && (original.IsKeywordEnabled("_ALPHATEST_ON") || original.renderQueue >= 2450 && original.renderQueue < 2500 ||
                                                              original.HasProperty("_TransparentMode") && Mathf.Approximately(original.GetFloat("_TransparentMode"), 1f));
            target.SetFloat("_Cutoff", cutout ? original.GetFloat("_Cutoff") : 0f);
            if (original.HasProperty("_Cull") && target.HasProperty("_Cull"))
            {
                target.SetFloat("_Cull", original.GetFloat("_Cull"));
            }
            if (target.HasProperty("_EmissionColor") && original.HasProperty("_EmissionColor"))
            {
                bool on;
                if (original.HasProperty("_UseEmission"))
                {
                    on = original.GetFloat("_UseEmission") > 0.5f;
                }
                else if (original.HasProperty("_EnableEmission"))
                {
                    on = original.GetFloat("_EnableEmission") > 0.5f;
                }
                else
                {
                    on = original.IsKeywordEnabled("_EMISSION");
                }
                if (on)
                {
                    target.SetColor("_EmissionColor", original.GetColor("_EmissionColor"));
                    if (original.HasProperty("_EmissionMap") && original.GetTexture("_EmissionMap") != null)
                    {
                        target.SetTexture("_EmissionMap", original.GetTexture("_EmissionMap"));
                    }
                }
            }
        }

        /// <summary>
        /// An extra material slot draws only the mesh's last submesh, so a mesh with several gets a copy with one more
        /// submesh that holds all its triangles, for the extra slot. Returns the mesh the renderer now uses.
        /// </summary>
        private static Mesh EnsureWholeSubmesh(Renderer renderer, string folder, string suffix)
        {
            Mesh mesh = MeshOf(renderer);
            if (mesh == null || mesh.subMeshCount <= 1)
            {
                return mesh;
            }
            Mesh copy = Object.Instantiate(mesh);
            copy.name = mesh.name + suffix;
            var all = new List<int>();
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) == MeshTopology.Triangles)
                {
                    all.AddRange(mesh.GetTriangles(sub));
                }
            }
            copy.subMeshCount = mesh.subMeshCount + 1;
            copy.SetTriangles(all, mesh.subMeshCount, false);
            string path = folder + "/" + SafeName(renderer.name) + suffix + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(copy, path);
            SetMesh(renderer, copy);
            // Keep one material per real submesh; the extra slot is added by the caller.
            Material[] materials = renderer.sharedMaterials;
            if (materials.Length > mesh.subMeshCount)
            {
                System.Array.Resize(ref materials, mesh.subMeshCount);
                renderer.sharedMaterials = materials;
            }
            return copy;
        }

        /// <summary>The renderer's own materials (after <see cref="EnsureWholeSubmesh"/>, one per real submesh).</summary>
        private static Material[] SlotMaterials(Renderer renderer)
        {
            return renderer.sharedMaterials;
        }

        private static void AppendMaterial(Renderer renderer, Material material)
        {
            Undo.RecordObject(renderer, UndoName);
            renderer.sharedMaterials = renderer.sharedMaterials.Concat(new[] { material }).ToArray();
            EditorUtility.SetDirty(renderer);
        }

        private static Mesh MeshOf(Renderer renderer)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            if (skinned != null)
            {
                return skinned.sharedMesh;
            }
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        private static void SetMesh(Renderer renderer, Mesh mesh)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            if (skinned != null)
            {
                Undo.RecordObject(skinned, UndoName);
                skinned.sharedMesh = mesh;
                EditorUtility.SetDirty(skinned);
                return;
            }
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter != null)
            {
                Undo.RecordObject(filter, UndoName);
                filter.sharedMesh = mesh;
                EditorUtility.SetDirty(filter);
            }
        }

        private static void Backup(Transform avatar, Renderer renderer, string folder)
        {
            Mesh mesh = MeshOf(renderer);
            var backup = new RendererBackup
            {
                rendererPath = AnimationUtility.CalculateTransformPath(renderer.transform, avatar),
                mesh = mesh != null ? GlobalId(mesh) : "",
            };
            foreach (Material material in renderer.sharedMaterials)
            {
                backup.materials.Add(material != null ? GlobalId(material) : "");
            }
            System.IO.File.WriteAllText(BackupPath(folder, renderer), JsonUtility.ToJson(backup, true));
        }

        private static bool Restore(Transform avatar, string backupPath)
        {
            var backup = JsonUtility.FromJson<RendererBackup>(System.IO.File.ReadAllText(backupPath));
            Transform target = backup != null ? avatar.Find(backup.rendererPath) : null;
            Renderer renderer = target != null ? target.GetComponent<Renderer>() : null;
            if (renderer == null)
            {
                Debug.LogWarning("[Slime Dissolve] Couldn't find '" + (backup != null ? backup.rendererPath : "?") + "' to restore; its backup is kept at " + backupPath + ".");
                return false;
            }
            var materials = new Material[backup.materials.Count];
            for (int slot = 0; slot < materials.Length; slot++)
            {
                materials[slot] = backup.materials[slot].Length > 0 ? FromGlobalId(backup.materials[slot]) as Material : null;
                if (backup.materials[slot].Length > 0 && materials[slot] == null)
                {
                    Debug.LogWarning("[Slime Dissolve] The original material " + slot + " of '" + renderer.name + "' is missing; its backup is kept at " + backupPath + ".");
                    return false;
                }
            }
            if (backup.mesh.Length > 0)
            {
                var mesh = FromGlobalId(backup.mesh) as Mesh;
                if (mesh == null)
                {
                    Debug.LogWarning("[Slime Dissolve] The original mesh of '" + renderer.name + "' is missing; its backup is kept at " + backupPath + ".");
                    return false;
                }
                if (MeshOf(renderer) != mesh)
                {
                    SetMesh(renderer, mesh);
                }
            }
            Undo.RecordObject(renderer, "Remove " + UndoName);
            renderer.sharedMaterials = materials;
            EditorUtility.SetDirty(renderer);
            if (!AssetDatabase.DeleteAsset(backupPath))
            {
                // Written moments ago and not imported yet.
                System.IO.File.Delete(backupPath);
            }
            return true;
        }

        private static string SyncBudgetNote(GameObject avatarRoot, int addedBits)
        {
            var descriptor = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            int existing = descriptor != null && descriptor.expressionParameters != null ? descriptor.expressionParameters.CalcTotalCost() : 0;
            int total = existing + addedBits;
            string note = "Sync: this adds " + addedBits + " bits; the avatar's own parameters use " + existing +
                          " (plus anything VRCFury adds, such as stocking tears), about " + total + " of " + SyncBitBudget + ".";
            return total > SyncBitBudget ? note + " That's over VRChat's limit, so the upload will fail." : note;
        }

        private static string GlobalId(Object asset)
        {
            return GlobalObjectId.GetGlobalObjectIdSlow(asset).ToString();
        }

        private static Object FromGlobalId(string id)
        {
            return GlobalObjectId.TryParse(id, out GlobalObjectId parsed) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) : null;
        }

        private static string BackupPath(string folder, Renderer renderer)
        {
            // By path, so two renderers with the same name don't share a backup.
            return folder + "/" + SafeName(AnimationUtility.CalculateTransformPath(renderer.transform, renderer.transform.root).Replace('/', '_')) + BackupSuffix;
        }

        private static string EnsureFolder(string avatarFolderName)
        {
            if (!AssetDatabase.IsValidFolder(GeneratedRoot))
            {
                AssetDatabase.CreateFolder("Assets/SlimeDissolve", "Generated");
            }
            string folder = GeneratedRoot + "/" + avatarFolderName;
            if (!AssetDatabase.IsValidFolder(folder))
            {
                AssetDatabase.CreateFolder(GeneratedRoot, avatarFolderName);
            }
            return folder;
        }

        private static string SafeName(string name)
        {
            foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            return name.Replace(' ', '_');
        }
    }
}

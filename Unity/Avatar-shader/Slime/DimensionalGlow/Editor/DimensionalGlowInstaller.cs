using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AstraAva.DimensionalGlow.Editor
{
    /// <summary>Result of installing or removing the glow, with a message for the user.</summary>
    public sealed class GlowInstallResult
    {
        public bool Succeeded { get; private set; }
        public string Message { get; private set; }
        public SkinnedMeshRenderer Renderer { get; private set; }

        public static GlowInstallResult Done(string message, SkinnedMeshRenderer renderer = null) =>
            new GlowInstallResult { Succeeded = true, Message = message, Renderer = renderer };

        public static GlowInstallResult Failed(string message) =>
            new GlowInstallResult { Succeeded = false, Message = message };
    }

    /// <summary>
    /// Puts the under-hem DimensionalGlow on an avatar: builds its glow skin from the body and the
    /// garment's hem, saves it as a mesh asset, and adds a renderer next to the body that shares the
    /// body's bones and blendshape settings. Running it again updates the existing glow in place.
    /// </summary>
    public static class DimensionalGlowInstaller
    {
        public const string GlowObjectName = "DimensionalGlow";
        public const string DefaultMaterialPath = "Assets/DimensionalGlow/DimensionalGlow.mat";
        private const string GeneratedFolder = "Assets/DimensionalGlow/Generated";
        private const string UndoName = "Install Dimensional Glow";

        public static SkinnedMeshRenderer FindInstalledGlow(SkinnedMeshRenderer body)
        {
            if (body == null)
            {
                return null;
            }
            Transform parent = body.transform.parent;
            Transform existing = parent != null ? parent.Find(GlowObjectName) : null;
            return existing != null ? existing.GetComponent<SkinnedMeshRenderer>() : null;
        }

        public static GlowInstallResult Install(
            GameObject avatarRoot,
            SkinnedMeshRenderer body,
            SkinnedMeshRenderer garment,
            Material material,
            UnderHemGlowSettings settings,
            bool followBodyShapeAnimations)
        {
            if (material == null)
            {
                return GlowInstallResult.Failed("Choose the glow material (DimensionalGlow.mat).");
            }
            if (avatarRoot != null && body != null && !body.transform.IsChildOf(avatarRoot.transform))
            {
                return GlowInstallResult.Failed("The body mesh isn't part of the chosen avatar.");
            }

            UnderHemGlowBuildResult build = UnderHemGlowBuilder.Build(
                avatarRoot != null ? avatarRoot.transform : null, body, garment, settings);
            if (!build.Succeeded)
            {
                return GlowInstallResult.Failed(build.Error);
            }

            Mesh meshAsset = SaveMesh(build.Mesh, MeshAssetPath(avatarRoot, garment));
            SkinnedMeshRenderer glow = FindInstalledGlow(body);
            bool updating = glow != null;
            if (glow == null)
            {
                glow = CreateGlowObject(body);
            }

            Undo.RecordObject(glow, UndoName);
            glow.sharedMesh = meshAsset;
            glow.sharedMaterials = new[] { material };
            glow.bones = body.bones;
            glow.rootBone = body.rootBone;
            glow.localBounds = body.localBounds;
            glow.updateWhenOffscreen = false;
            glow.shadowCastingMode = ShadowCastingMode.Off;
            glow.receiveShadows = false;
            for (int shape = 0; shape < meshAsset.blendShapeCount; shape++)
            {
                glow.SetBlendShapeWeight(shape, body.GetBlendShapeWeight(shape));
            }
            EditorUtility.SetDirty(glow);

            // Bone scaling (and VRChat's avatar scaling) already reaches the glow, because it shares the
            // body's bones. Shape-key animations on the body don't, unless they're linked.
            string animationNote = followBodyShapeAnimations
                ? " " + VrcFuryBlendshapeLink.LinkToBody(glow, body)
                : "";

            string verb = updating ? "Updated" : "Installed";
            return GlowInstallResult.Done(
                verb + " the glow on '" + avatarRoot.name + "': " + meshAsset.vertexCount + " vertices along a " +
                Mathf.RoundToInt(build.HemHalfSpan * 200f) + " cm hem. Mesh saved to " + AssetDatabase.GetAssetPath(meshAsset) + "." +
                animationNote,
                glow);
        }

        public static GlowInstallResult Remove(SkinnedMeshRenderer body)
        {
            SkinnedMeshRenderer glow = FindInstalledGlow(body);
            if (glow == null)
            {
                return GlowInstallResult.Failed("There's no " + GlowObjectName + " next to this body to remove.");
            }
            Undo.DestroyObjectImmediate(glow.gameObject);
            return GlowInstallResult.Done("Removed the glow. Its mesh asset is still in " + GeneratedFolder + ".");
        }

        private static SkinnedMeshRenderer CreateGlowObject(SkinnedMeshRenderer body)
        {
            var glowObject = new GameObject(GlowObjectName);
            Undo.RegisterCreatedObjectUndo(glowObject, UndoName);
            Transform bodyTransform = body.transform;
            glowObject.transform.SetParent(bodyTransform.parent, false);
            glowObject.transform.localPosition = bodyTransform.localPosition;
            glowObject.transform.localRotation = bodyTransform.localRotation;
            glowObject.transform.localScale = bodyTransform.localScale;
            glowObject.transform.SetSiblingIndex(bodyTransform.GetSiblingIndex() + 1);
            return glowObject.AddComponent<SkinnedMeshRenderer>();
        }

        private static string MeshAssetPath(GameObject avatarRoot, SkinnedMeshRenderer garment)
        {
            string fileName = SafeFileName(avatarRoot.name + "_" + garment.name) + "_UnderHemGlow.asset";
            return GeneratedFolder + "/" + fileName;
        }

        private static string SafeFileName(string name)
        {
            foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            return name.Replace(' ', '_');
        }

        /// <summary>Saves the mesh, updating an existing asset in place so references to it stay valid.</summary>
        private static Mesh SaveMesh(Mesh mesh, string path)
        {
            if (!AssetDatabase.IsValidFolder(GeneratedFolder))
            {
                AssetDatabase.CreateFolder("Assets/DimensionalGlow", "Generated");
            }
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(mesh, path);
                AssetDatabase.SaveAssets();
                return mesh;
            }

            Undo.RecordObject(existing, UndoName);
            string assetName = existing.name;
            EditorUtility.CopySerialized(mesh, existing);
            existing.name = assetName;
            Object.DestroyImmediate(mesh);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssets();
            return existing;
        }
    }
}

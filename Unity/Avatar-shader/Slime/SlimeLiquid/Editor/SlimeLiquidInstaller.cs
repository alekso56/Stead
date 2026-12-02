using System.Collections.Generic;
using AstraAva.DimensionalGlow.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Rendering;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Contact.Components;

namespace AstraAva.SlimeLiquid.Editor
{
    /// <summary>Which shoulder the straw comes out of.</summary>
    public enum StrawSide
    {
        Left,
        Right,
    }

    /// <summary>Result of installing or removing the slime liquid, with a message for the user.</summary>
    public sealed class SlimeLiquidResult
    {
        public bool Succeeded { get; private set; }
        public string Message { get; private set; }
        public GameObject Root { get; private set; }

        public static SlimeLiquidResult Done(string message, GameObject root = null) =>
            new SlimeLiquidResult { Succeeded = true, Message = message, Root = root };

        public static SlimeLiquidResult Failed(string message) =>
            new SlimeLiquidResult { Succeeded = false, Message = message };
    }

    /// <summary>
    /// Fills a slime avatar's body with drinkable liquid:
    ///   SlimeLiquid            VRCFury Full Controller (FX layers, synced parameters, menu)
    ///   ├── LiquidSkin         the body shrunk slightly inward, drawn with the SlimeLiquid shader,
    ///   │                      bound to the body's bones and linked to its blendshapes
    ///   └── Straw              a short straw out of the top of one shoulder, held to that shoulder
    ///       └── Tip            contact receiver: another player's head here drinks
    /// Running it again replaces the previous install.
    /// </summary>
    public static class SlimeLiquidInstaller
    {
        public const string RootName = "SlimeLiquid";
        public const string BaseMaterialPath = "Assets/SlimeLiquid/SlimeLiquid.mat";
        public const string StrawMaterialPath = "Assets/SlimeLiquid/SlimeStraw.mat";
        private const string GeneratedRoot = "Assets/SlimeLiquid/Generated";
        private const string UndoName = "Install Slime Liquid";
        private const string MenuName = "Slime Liquid";

        // The liquid skin matches the body's surface exactly: its depth must equal the body's so the
        // body (drawn after it) still passes its depth test.
        private const float LiquidInset = 0f;
        private const float StrawRadius = 0.0045f;
        // Where the straw leaves the shoulder: this far out from the shoulder (collarbone) bone.
        private const float StrawOutFromShoulderBone = 0.03f;
        private const float ShoulderSearchRadius = 0.012f;
        private const float ShoulderSearchHeight = 0.08f;
        private const float ShoulderFallbackHeight = 0.025f;
        private const float DrinkContactRadius = 0.05f;
        // A finger's width above the floor counts as empty, so the feet don't look full at 0.
        private const float EmptyAboveFloor = 0.01f;
        // Full reaches just under the top edge of a body mesh that ends at the neck (the head is a separate mesh)...
        private const float FullBelowNeckTop = 0.002f;
        // ...and stops at the head bone on a body mesh that goes on into the head (more than this above the bone).
        private const float HeadInBodyMargin = 0.05f;

        public static GameObject FindInstalled(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return null;
            }
            Transform existing = avatarRoot.transform.Find(RootName);
            return existing != null ? existing.gameObject : null;
        }

        public static SlimeLiquidResult Install(GameObject avatarRoot, SkinnedMeshRenderer body, SlimeLiquidTiming timing, StrawSide strawSide)
        {
            if (avatarRoot == null || body == null)
            {
                return SlimeLiquidResult.Failed("Choose the avatar and its body mesh first.");
            }
            if (!body.transform.IsChildOf(avatarRoot.transform))
            {
                return SlimeLiquidResult.Failed("The body mesh isn't part of the chosen avatar.");
            }
            if (!VrcFuryFullController.IsAvailable)
            {
                return SlimeLiquidResult.Failed("VRCFury is needed to add the drink/refill logic to the avatar. Install VRCFury first.");
            }
            var animator = avatarRoot.GetComponent<Animator>();
            HumanBodyBones shoulderBone = strawSide == StrawSide.Left ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder;
            Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            Transform neck = animator != null ? animator.GetBoneTransform(HumanBodyBones.Neck) : null;
            Transform head = animator != null ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            Transform shoulder = animator != null ? animator.GetBoneTransform(shoulderBone) : null;
            if (hips == null || neck == null || shoulder == null)
            {
                return SlimeLiquidResult.Failed("The avatar needs a humanoid rig with hips, neck and a " + strawSide.ToString().ToLowerInvariant() + " shoulder.");
            }
            if (body.rootBone != hips)
            {
                return SlimeLiquidResult.Failed("The body's root bone should be the hips; the liquid level is measured from it.");
            }
            var baseMaterial = AssetDatabase.LoadAssetAtPath<Material>(BaseMaterialPath);
            var strawMaterial = AssetDatabase.LoadAssetAtPath<Material>(StrawMaterialPath);
            if (baseMaterial == null || strawMaterial == null)
            {
                return SlimeLiquidResult.Failed("Missing " + BaseMaterialPath + " or " + StrawMaterialPath + ".");
            }

            Remove(avatarRoot);
            string folder = EnsureFolder(SafeName(avatarRoot.name));

            var root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, UndoName);
            root.transform.SetParent(avatarRoot.transform, false);

            Material liquidMaterial = CreateLiquidMaterial(baseMaterial, folder + "/SlimeLiquid.mat", body, hips, neck, head);
            SkinnedMeshRenderer liquid = CreateLiquidSkin(root, body, liquidMaterial, folder + "/LiquidSkin.asset");
            CreateStraw(root, avatarRoot.transform, body, shoulder, strawSide, strawMaterial, folder + "/Straw.asset");

            var controller = SlimeLiquidAnimator.CreateController(folder + "/SlimeLiquid FX.controller", timing);
            var parameters = SlimeLiquidAnimator.CreateParameters(folder + "/SlimeLiquid Parameters.asset");
            var menu = SlimeLiquidAnimator.CreateMenu(folder + "/SlimeLiquid Menu.asset");
            VrcFuryFullController.Add(root, controller, menu, MenuName, parameters, SlimeLiquidAnimator.GlobalParameters);
            string linkNote = VrcFuryBlendshapeLink.LinkToBody(liquid, body);
            string stencilProblem = BodyStencil.Apply(body.sharedMaterial, (int)liquidMaterial.GetFloat("_DrainedStencilBit"), StencilBackupPath(folder));
            AssetDatabase.SaveAssets();

            return SlimeLiquidResult.Done(
                "Installed. Another player's head at the straw tip drinks; it refills on its own. " +
                "Menu: " + MenuName + " ▸ Straw. Generated files are in " + folder + ". " + linkNote +
                (stencilProblem != null ? " Note: " + stencilProblem : ""),
                root);
        }

        public static SlimeLiquidResult Remove(GameObject avatarRoot)
        {
            GameObject existing = FindInstalled(avatarRoot);
            string folder = GeneratedRoot + "/" + SafeName(avatarRoot != null ? avatarRoot.name : "");
            string restoreNote = BodyStencil.Restore(StencilBackupPath(folder));
            if (existing == null)
            {
                return restoreNote != null
                    ? SlimeLiquidResult.Done(restoreNote)
                    : SlimeLiquidResult.Failed("There's no " + RootName + " on this avatar.");
            }
            Undo.DestroyObjectImmediate(existing);
            return SlimeLiquidResult.Done("Removed the slime liquid. " + (restoreNote ?? "") +
                " Generated files are still in " + GeneratedRoot + ".");
        }

        private static string StencilBackupPath(string folder)
        {
            return folder + "/Body stencil backup.json";
        }

        /// <summary>A per-avatar copy of the liquid material with the level range measured from this body.</summary>
        private static Material CreateLiquidMaterial(Material template, string path, SkinnedMeshRenderer body, Transform hips, Transform neck, Transform head)
        {
            var baked = new Mesh();
            body.BakeMesh(baked, true);
            // BakeMesh(useScale: true) already applies the renderer's scale; only position and rotation remain.
            Matrix4x4 toWorld = Matrix4x4.TRS(body.transform.position, body.transform.rotation, Vector3.one);
            float lowest = float.PositiveInfinity;
            float highest = float.NegativeInfinity;
            foreach (Vector3 v in baked.vertices)
            {
                float y = toWorld.MultiplyPoint3x4(v).y;
                lowest = Mathf.Min(lowest, y);
                highest = Mathf.Max(highest, y);
            }
            Object.DestroyImmediate(baked);

            // Full fills the whole neck: up to just under the body mesh's top edge where the head is a separate mesh,
            // or up to the head bone where the body mesh carries on into the head.
            float full;
            if (head == null)
            {
                full = neck.position.y;
            }
            else if (highest > head.position.y + HeadInBodyMargin)
            {
                full = head.position.y;
            }
            else
            {
                full = Mathf.Max(neck.position.y, highest - FullBelowNeckTop);
            }

            float hipsScale = hips.lossyScale.x;
            var material = new Material(template) { name = "SlimeLiquid" };
            material.SetFloat("_EmptyLevel", (lowest + EmptyAboveFloor - hips.position.y) / hipsScale);
            material.SetFloat("_FullLevel", (full - hips.position.y) / hipsScale);
            CopyBodyWobble(body.sharedMaterial, material);
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        /// <summary>
        /// lilToonSlime bodies wobble their vertices; the liquid has to wobble the same way to stay on
        /// the body's drawn surface. Bodies without that shader get no wobble.
        /// </summary>
        private static void CopyBodyWobble(Material bodyMaterial, Material liquid)
        {
            bool slimeOn = bodyMaterial != null && bodyMaterial.HasProperty("_SlimeEnabled") && bodyMaterial.GetFloat("_SlimeEnabled") > 0.5f;
            bool hasWobble = slimeOn && bodyMaterial.HasProperty("_SlimeWobbleAmount");
            liquid.SetFloat("_BodyWobbleAmount", hasWobble ? bodyMaterial.GetFloat("_SlimeWobbleAmount") : 0f);
            if (hasWobble)
            {
                liquid.SetFloat("_BodyWobbleScale", bodyMaterial.GetFloat("_SlimeWobbleScale"));
                liquid.SetFloat("_BodyWobbleSpeed", bodyMaterial.GetFloat("_SlimeWobbleSpeed"));
            }
            // The drained silhouette takes the slime's own edge colour, so it still reads as her.
            if (slimeOn && bodyMaterial.HasProperty("_SlimeEdgeColor"))
            {
                Color edge = bodyMaterial.GetColor("_SlimeEdgeColor");
                liquid.SetColor("_EmptyColor", new Color(edge.r, edge.g, edge.b, 1f));
            }
        }

        private static SkinnedMeshRenderer CreateLiquidSkin(GameObject root, SkinnedMeshRenderer body, Material material, string meshPath)
        {
            Mesh mesh = SlimeLiquidMeshes.BuildLiquidSkin(body, LiquidInset);
            AssetDatabase.DeleteAsset(meshPath);
            AssetDatabase.CreateAsset(mesh, meshPath);

            var skinObject = new GameObject(SlimeLiquidAnimator.LiquidSkinPath);
            skinObject.transform.SetParent(root.transform, false);
            var skin = skinObject.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh = mesh;
            skin.sharedMaterials = new[] { material };
            skin.bones = body.bones;
            skin.rootBone = body.rootBone;
            skin.localBounds = body.localBounds;
            skin.shadowCastingMode = ShadowCastingMode.Off;
            skin.receiveShadows = false;
            for (int shape = 0; shape < mesh.blendShapeCount; shape++)
            {
                skin.SetBlendShapeWeight(shape, body.GetBlendShapeWeight(shape));
            }
            return skin;
        }

        /// <summary>
        /// A short straw that comes up out of the top of the shoulder, toward its outer edge (clear
        /// of hair falling past the neck), and bends forward a few centimetres above the skin.
        /// Measured from the avatar's shoulder bone and body surface, in the avatar's own frame.
        /// </summary>
        private static void CreateStraw(GameObject root, Transform avatar, SkinnedMeshRenderer body, Transform shoulder, StrawSide strawSide, Material material, string meshPath)
        {
            // +X is the avatar's right, so outward is -X on the left shoulder.
            float outward = strawSide == StrawSide.Left ? -1f : 1f;
            Vector3 s = avatar.InverseTransformPoint(shoulder.position);
            var exit = new Vector3(s.x + outward * StrawOutFromShoulderBone, 0f, s.z);
            exit.y = SkinTopAbove(body, avatar, exit, s.y);

            var path = new List<Vector3>
            {
                exit + new Vector3(-outward * 0.005f, -0.035f, 0f),        // inside the shoulder
                exit + new Vector3(0f, 0.004f, 0f),                        // out through the skin
                exit + new Vector3(outward * 0.012f, 0.032f, 0.012f),      // rising
                exit + new Vector3(outward * 0.02f, 0.048f, 0.045f),       // tip, pointing forward
            };
            Vector3 origin = path[0];
            for (int i = 0; i < path.Count; i++)
            {
                path[i] -= origin;
            }

            Mesh mesh = SlimeLiquidMeshes.BuildStraw(path, StrawRadius);
            AssetDatabase.DeleteAsset(meshPath);
            AssetDatabase.CreateAsset(mesh, meshPath);

            var straw = new GameObject(SlimeLiquidAnimator.StrawPath);
            straw.transform.SetParent(root.transform, false);
            straw.transform.position = avatar.TransformPoint(origin);
            straw.transform.rotation = avatar.rotation;
            straw.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = straw.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;

            // Held to the shoulder bone so it moves with the shoulder.
            var constraint = straw.AddComponent<ParentConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = shoulder, weight = 1f });
            constraint.SetTranslationOffset(0, Quaternion.Inverse(shoulder.rotation) * (straw.transform.position - shoulder.position));
            constraint.SetRotationOffset(0, (Quaternion.Inverse(shoulder.rotation) * straw.transform.rotation).eulerAngles);
            constraint.locked = true;
            constraint.constraintActive = true;

            var tip = new GameObject("Tip");
            tip.transform.SetParent(straw.transform, false);
            tip.transform.localPosition = path[path.Count - 1];
            var receiver = tip.AddComponent<VRCContactReceiver>();
            receiver.shapeType = ContactBase.ShapeType.Sphere;
            receiver.radius = DrinkContactRadius;
            receiver.collisionTags = new List<string> { "Head" };
            receiver.allowSelf = false;
            receiver.allowOthers = true;
            receiver.localOnly = false;
            receiver.receiverType = ContactReceiver.ReceiverType.Constant;
            receiver.parameter = SlimeLiquidAnimator.DrinkingParam;
        }

        /// <summary>Height (avatar space) of the body's top surface right above a point near the shoulder.</summary>
        private static float SkinTopAbove(SkinnedMeshRenderer body, Transform avatar, Vector3 point, float shoulderBoneY)
        {
            var baked = new Mesh();
            body.BakeMesh(baked, true);
            Matrix4x4 toAvatar = avatar.worldToLocalMatrix * body.transform.localToWorldMatrix;
            float top = float.NegativeInfinity;
            foreach (Vector3 v in baked.vertices)
            {
                Vector3 p = toAvatar.MultiplyPoint3x4(v);
                bool aboveTheShoulder = Mathf.Abs(p.y - shoulderBoneY) < ShoulderSearchHeight;
                bool atThePoint = new Vector2(p.x - point.x, p.z - point.z).magnitude < ShoulderSearchRadius;
                if (aboveTheShoulder && atThePoint && p.y > top)
                {
                    top = p.y;
                }
            }
            Object.DestroyImmediate(baked);
            return float.IsNegativeInfinity(top) ? shoulderBoneY + ShoulderFallbackHeight : top;
        }

        private static string EnsureFolder(string avatarFolderName)
        {
            if (!AssetDatabase.IsValidFolder(GeneratedRoot))
            {
                AssetDatabase.CreateFolder("Assets/SlimeLiquid", "Generated");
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

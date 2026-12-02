using System.Collections.Generic;
using System.Linq;
using AstraAva.SlimeLiquid.Editor;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>Result of installing or removing stocking tears, with a message for the user.</summary>
    public sealed class StockingTearResult
    {
        public bool Succeeded { get; private set; }
        public string Message { get; private set; }
        public GameObject Root { get; private set; }

        public static StockingTearResult Done(string message, GameObject root = null) =>
            new StockingTearResult { Succeeded = true, Message = message, Root = root };

        public static StockingTearResult Failed(string message) =>
            new StockingTearResult { Succeeded = false, Message = message };
    }

    /// <summary>
    /// Makes a pair of stockings tearable. The tear is drawn by the stockings themselves:
    ///   each stocking gets a copy of its mesh carrying every vertex's avatar-space rest position in its vertex colour,
    ///   refined and skinned around each tear spot to that spot's grab bone (see <see cref="StockingTearTentMesh"/>),
    ///   and a copy of its material switched to "lilToonSlime/Slime Transparent Skin Touch Tearable", blended so the
    ///   stretched fabric can turn sheer and drawn right after the body;
    ///   StockingTears Grab 0..11   on the leg bones: a grabbable PhysBone per tear spot (see <see cref="StockingTearGrabBones"/>);
    ///                              another player grabs it and pulls it away from the leg to tear there
    ///   StockingTears              VRCFury Full Controller (FX layers that drive the stockings' _Tear values, Repair button)
    /// Remove deletes the grab bones and puts the stockings' own mesh, bones and materials back; it also undoes installs
    /// of the earlier designs. Running Install again replaces the previous install.
    /// </summary>
    public static class StockingTearInstaller
    {
        public const string RootName = "StockingTears";
        public const string TearableShaderName = "lilToonSlime/Slime Transparent Skin Touch Tearable";
        /// <summary>The shader the tearable one is built on; the stockings must use it.</summary>
        public const string BaseShaderName = "lilToonSlime/Slime Transparent Skin Touch";
        /// <summary>
        /// After the slime body (2460), so sheer fabric blends over it, and before the straw (2462), which doesn't write
        /// depth and has to blend over the stockings where it's in front of them. Shared with DimensionalGlow (additive).
        /// </summary>
        public const int TearableQueue = 2461;
        private const string GeneratedRoot = "Assets/StockingTears/Generated";
        private const string UndoName = "Install Stocking Tears";
        private const string MenuName = "Stockings";
        private const string StockingBackupSuffix = " tearable backup.json";
        private const string LegacyStencilBackupPattern = "* stencil backup.json";
        private const int SyncBitsPerSpot = 8;
        private const int SyncBitBudget = 256;

        /// <summary>What a stocking renderer had before it was made tearable, kept next to the generated files.</summary>
        [System.Serializable]
        private sealed class StockingBackup
        {
            public string rendererPath;
            public string mesh;
            /// <summary>How many bones the renderer had; the grab bone tips were appended after them (0: none were).</summary>
            public int boneCount;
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

        public static StockingTearResult Install(GameObject avatarRoot, SkinnedMeshRenderer leftStocking, SkinnedMeshRenderer rightStocking, StockingTearTiming timing)
        {
            if (avatarRoot == null || leftStocking == null || rightStocking == null)
            {
                return StockingTearResult.Failed("Choose the avatar and both stockings first.");
            }
            if (!leftStocking.transform.IsChildOf(avatarRoot.transform) || !rightStocking.transform.IsChildOf(avatarRoot.transform))
            {
                return StockingTearResult.Failed("Both stockings must be part of the chosen avatar.");
            }
            if (!VrcFuryFullController.IsAvailable)
            {
                return StockingTearResult.Failed("VRCFury is needed to add the tearing logic to the avatar. Install VRCFury first.");
            }
            Shader tearableShader = Shader.Find(TearableShaderName);
            if (tearableShader == null)
            {
                return StockingTearResult.Failed("The tearable stocking shader isn't imported yet (" + TearableShaderName + "). Wait for Unity to finish importing and try again.");
            }
            var animator = avatarRoot.GetComponent<Animator>();
            var legs = new[]
            {
                new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot },
                new[] { HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot },
            };
            foreach (HumanBodyBones[] leg in legs)
            {
                foreach (HumanBodyBones bone in leg)
                {
                    if (animator == null || animator.GetBoneTransform(bone) == null)
                    {
                        return StockingTearResult.Failed("The avatar needs a humanoid rig with both legs (upper leg, lower leg, foot).");
                    }
                }
            }

            // Put back anything a previous install changed first, so the stockings are measured and copied as they really are.
            Remove(avatarRoot);
            var stockings = new[] { leftStocking, rightStocking };
            foreach (SkinnedMeshRenderer stocking in stockings)
            {
                foreach (Material material in stocking.sharedMaterials)
                {
                    if (material == null || material.shader == null || material.shader.name != BaseShaderName)
                    {
                        return StockingTearResult.Failed("'" + stocking.name + "' must use the '" + BaseShaderName + "' shader (the tearable shader is built on it); it uses '" +
                            (material != null && material.shader != null ? material.shader.name : "nothing") + "'.");
                    }
                }
            }
            string folder = EnsureFolder(SafeName(avatarRoot.name));
            AvatarPerformanceStats performanceBefore = MeasurePerformance(avatarRoot);

            var root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, UndoName);
            root.transform.SetParent(avatarRoot.transform, false);

            Transform avatar = avatarRoot.transform;
            var allSpots = new List<TearSpot>();
            var tearableMaterials = new List<Material>();
            var rendererPaths = new List<string>();
            // One pair of tights can be a single mesh covering both legs: then it is given as both stockings, converted
            // once, and each leg's spots are placed on its own half (avatar space +X is her right).
            bool oneMesh = leftStocking == rightStocking;
            for (int side = 0; side < stockings.Length; side++)
            {
                SkinnedMeshRenderer stocking = stockings[side];
                if (oneMesh && side == 1)
                {
                    break;
                }
                Vector3[] points = StockingTearSpots.BakePoints(stocking, avatar);
                var spots = new List<TearSpot>();
                for (int leg = oneMesh ? 0 : side; leg <= (oneMesh ? 1 : side); leg++)
                {
                    float outward = leg == 0 ? -1f : 1f;
                    Vector3[] legPoints = oneMesh ? points.Where(point => point.x * outward > 0f).ToArray() : points;
                    List<TearSpot> legSpots = StockingTearSpots.Place(legPoints, allSpots.Count + spots.Count, outward,
                        animator.GetBoneTransform(legs[leg][0]), animator.GetBoneTransform(legs[leg][1]), animator.GetBoneTransform(legs[leg][2]), avatar);
                    if (legSpots.Count == 0)
                    {
                        Undo.DestroyObjectImmediate(root);
                        return StockingTearResult.Failed("Couldn't place tear spots on '" + stocking.name + "'" + (oneMesh ? " (" + (leg == 0 ? "left" : "right") + " leg)" : "") + ".");
                    }
                    spots.AddRange(legSpots);
                }
                allSpots.AddRange(spots);
                rendererPaths.Add(AnimationUtility.CalculateTransformPath(stocking.transform, avatar));

                var tents = new List<StockingTearTentMesh.TentBone>();
                foreach (TearSpot spot in spots)
                {
                    tents.Add(new StockingTearTentMesh.TentBone { Spot = spot, Tip = StockingTearGrabBones.Create(avatar, spot, UndoName) });
                }
                Transform[] originalBones = stocking.bones;
                var backup = new StockingBackup { rendererPath = rendererPaths[rendererPaths.Count - 1], mesh = GlobalId(stocking.sharedMesh), boneCount = originalBones.Length };
                Mesh tearableMesh = StockingTearTentMesh.Build(stocking.sharedMesh, points, originalBones, tents);
                tearableMesh.name = stocking.sharedMesh.name + " Tearable";
                string meshPath = folder + "/" + SafeName(stocking.name) + " Tearable.asset";
                AssetDatabase.DeleteAsset(meshPath);
                AssetDatabase.CreateAsset(tearableMesh, meshPath);

                Material[] originals = stocking.sharedMaterials;
                var replacements = new Material[originals.Length];
                for (int slot = 0; slot < originals.Length; slot++)
                {
                    backup.materials.Add(GlobalId(originals[slot]));
                    string materialPath = folder + "/" + SafeName(stocking.name) + (originals.Length > 1 ? " " + slot : "") + " Tearable.mat";
                    replacements[slot] = CreateTearableMaterial(originals[slot], tearableShader, materialPath);
                    tearableMaterials.Add(replacements[slot]);
                }
                System.IO.File.WriteAllText(StockingBackupPath(folder, stocking), JsonUtility.ToJson(backup, true));

                var bones = new List<Transform>(originalBones);
                foreach (StockingTearTentMesh.TentBone tent in tents)
                {
                    bones.Add(tent.Tip);
                }
                Undo.RecordObject(stocking, UndoName);
                stocking.bones = bones.ToArray();
                stocking.sharedMesh = tearableMesh;
                stocking.sharedMaterials = replacements;
                EditorUtility.SetDirty(stocking);
            }

            string spotPath = folder + "/Tear Spots.asset";
            AssetDatabase.DeleteAsset(spotPath);
            Texture2D spotTexture = StockingTearSpots.BuildSpotTexture(allSpots, StockingTearSpots.MaxSpots);
            AssetDatabase.CreateAsset(spotTexture, spotPath);
            foreach (Material material in tearableMaterials)
            {
                material.SetTexture("_SpotData", spotTexture);
                EditorUtility.SetDirty(material);
            }

            var controller = StockingTearAnimator.CreateController(folder + "/StockingTears FX.controller", allSpots.Count, timing, rendererPaths);
            var parameters = StockingTearAnimator.CreateParameters(folder + "/StockingTears Parameters.asset", allSpots.Count);
            var menu = StockingTearAnimator.CreateMenu(folder + "/StockingTears Menu.asset");
            VrcFuryFullController.Add(root, controller, menu, MenuName, parameters, StockingTearAnimator.GlobalParameters(allSpots.Count));
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            return StockingTearResult.Done(
                "Installed " + allSpots.Count + " tear spots. Another player grabs the stocking at a spot and pulls it away from the leg to tear it; " +
                "tears heal on their own. Menu: " + MenuName + " ▸ Repair stockings. The stockings now use copies of their mesh and " +
                "material (in " + folder + "); Remove puts the originals back. " + SyncBudgetNote(avatarRoot, allSpots.Count * SyncBitsPerSpot) + " " +
                PerformanceNote(performanceBefore, MeasurePerformance(avatarRoot)),
                root);
        }

        public static StockingTearResult Remove(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return StockingTearResult.Failed("Choose the avatar first.");
            }
            GameObject existing = FindInstalled(avatarRoot);
            string folder = GeneratedRoot + "/" + SafeName(avatarRoot.name);
            int restored = 0;
            if (AssetDatabase.IsValidFolder(folder))
            {
                foreach (string file in System.IO.Directory.GetFiles(folder, "*" + StockingBackupSuffix))
                {
                    if (RestoreStocking(avatarRoot.transform, file.Replace('\\', '/')))
                    {
                        restored++;
                    }
                }
                // Installs from before the tear moved into the stockings' own shader changed their stencil instead.
                foreach (string file in System.IO.Directory.GetFiles(folder, LegacyStencilBackupPattern))
                {
                    if (BodyStencil.Restore(file.Replace('\\', '/')) != null)
                    {
                        restored++;
                    }
                }
            }
            int grabBones = StockingTearGrabBones.RemoveAll(avatarRoot.transform, "Remove Stocking Tears");
            if (existing == null)
            {
                return restored > 0 || grabBones > 0
                    ? StockingTearResult.Done("Restored " + restored + " stocking(s).")
                    : StockingTearResult.Failed("There's no " + RootName + " on this avatar.");
            }
            Undo.DestroyObjectImmediate(existing);
            return StockingTearResult.Done("Removed stocking tears and restored " + restored + " stocking(s). Generated files are still in " + GeneratedRoot + ".");
        }

        /// <summary>Puts a stocking's own mesh and materials back from its backup, then deletes the backup.</summary>
        private static bool RestoreStocking(Transform avatar, string backupPath)
        {
            var backup = JsonUtility.FromJson<StockingBackup>(System.IO.File.ReadAllText(backupPath));
            Transform target = backup != null ? avatar.Find(backup.rendererPath) : null;
            var stocking = target != null ? target.GetComponent<SkinnedMeshRenderer>() : null;
            if (stocking == null)
            {
                Debug.LogWarning("[Stocking Tears] Couldn't find '" + (backup != null ? backup.rendererPath : "?") + "' to restore; its backup is kept at " + backupPath + ".");
                return false;
            }
            var mesh = FromGlobalId(backup.mesh) as Mesh;
            var materials = new Material[backup.materials.Count];
            for (int slot = 0; slot < materials.Length; slot++)
            {
                materials[slot] = FromGlobalId(backup.materials[slot]) as Material;
                if (materials[slot] == null)
                {
                    Debug.LogWarning("[Stocking Tears] The original material " + slot + " of '" + stocking.name + "' is missing; its backup is kept at " + backupPath + ".");
                    return false;
                }
            }
            if (mesh == null)
            {
                Debug.LogWarning("[Stocking Tears] The original mesh of '" + stocking.name + "' is missing; its backup is kept at " + backupPath + ".");
                return false;
            }
            Undo.RecordObject(stocking, "Remove Stocking Tears");
            if (backup.boneCount > 0 && stocking.bones.Length > backup.boneCount)
            {
                Transform[] bones = stocking.bones;
                System.Array.Resize(ref bones, backup.boneCount);
                stocking.bones = bones;
            }
            stocking.sharedMesh = mesh;
            stocking.sharedMaterials = materials;
            EditorUtility.SetDirty(stocking);
            if (!AssetDatabase.DeleteAsset(backupPath))
            {
                // Written moments ago and not imported yet.
                System.IO.File.Delete(backupPath);
            }
            return true;
        }

        /// <summary>
        /// A standalone copy of a stocking material on the tearable shader. The stockings' materials are usually
        /// variants of a material their other clothes share, and a variant can't change shader, so the copy is
        /// flattened: it keeps every value the original has now, but no longer follows later changes to its parent.
        /// </summary>
        private static Material CreateTearableMaterial(Material original, Shader tearableShader, string path)
        {
            var material = new Material(original) { name = original.name + " Tearable" };
            material.parent = null;
            material.shader = tearableShader;
            material.renderQueue = TearableQueue;
            // Untouched fabric still comes out with alpha 1, so it looks exactly as it did with (One, Zero).
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            string colourProperty = original.HasProperty("_SlimeEdgeColor") ? "_SlimeEdgeColor" : original.HasProperty("_Color") ? "_Color" : null;
            if (colourProperty != null)
            {
                Color c = original.GetColor(colourProperty);
                material.SetColor("_TearEdgeColor", new Color(Mathf.Lerp(c.r, 1f, 0.15f) * 0.6f, Mathf.Lerp(c.g, 1f, 0.15f) * 0.6f, Mathf.Lerp(c.b, 1f, 0.15f) * 0.6f, 0.55f));
                material.SetColor("_TearStretchColor", new Color(Mathf.Lerp(c.r, 1f, 0.35f), Mathf.Lerp(c.g, 1f, 0.35f), Mathf.Lerp(c.b, 1f, 0.35f), 0.45f));
                material.SetColor("_TearStrandColor", new Color(Mathf.Lerp(c.r, 1f, 0.45f), Mathf.Lerp(c.g, 1f, 0.45f), Mathf.Lerp(c.b, 1f, 0.45f), 0.75f));
            }
            for (int i = 0; i < StockingTearSpots.MaxSpots; i++)
            {
                material.SetFloat("_Tear" + i, 0f);
            }
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static AvatarPerformanceStats MeasurePerformance(GameObject avatarRoot)
        {
            var stats = new AvatarPerformanceStats(false);
            AvatarPerformance.CalculatePerformanceStats(avatarRoot.name, avatarRoot, stats, false);
            stats.CalculateAllPerformanceRatings(false);
            return stats;
        }

        /// <summary>The PC performance rank of the PhysBone categories before and after, flagging any that got worse.</summary>
        private static string PerformanceNote(AvatarPerformanceStats before, AvatarPerformanceStats after)
        {
            var categories = new[]
            {
                new KeyValuePair<AvatarPerformanceCategory, string>(AvatarPerformanceCategory.PhysBoneComponentCount, "PhysBone components"),
                new KeyValuePair<AvatarPerformanceCategory, string>(AvatarPerformanceCategory.PhysBoneTransformCount, "PhysBone transforms"),
                new KeyValuePair<AvatarPerformanceCategory, string>(AvatarPerformanceCategory.ContactCount, "contacts"),
                new KeyValuePair<AvatarPerformanceCategory, string>(AvatarPerformanceCategory.PolyCount, "polygons"),
                new KeyValuePair<AvatarPerformanceCategory, string>(AvatarPerformanceCategory.Overall, "overall"),
            };
            var parts = new List<string>();
            var worse = new List<string>();
            foreach (KeyValuePair<AvatarPerformanceCategory, string> category in categories)
            {
                PerformanceRating was = before.GetPerformanceRatingForCategory(category.Key);
                PerformanceRating now = after.GetPerformanceRatingForCategory(category.Key);
                string name = category.Value;
                parts.Add(name + " " + AvatarPerformanceStats.GetPerformanceRatingDisplayName(now));
                if (now > was)
                {
                    worse.Add(name + " dropped from " + AvatarPerformanceStats.GetPerformanceRatingDisplayName(was) + " to " + AvatarPerformanceStats.GetPerformanceRatingDisplayName(now));
                }
            }
            string counts = after.physBone.HasValue
                ? " PhysBones: " + after.physBone.Value.componentCount + " components, " + after.physBone.Value.transformCount + " transforms."
                : "";
            counts += " Polygons: " + after.polyCount + ".";
            return "PC performance: " + string.Join(", ", parts) + "." + counts +
                (worse.Count > 0 ? " The grab bones lowered the rank: " + string.Join("; ", worse) + "." : " No rank changed.");
        }

        private static string SyncBudgetNote(GameObject avatarRoot, int addedBits)
        {
            var descriptor = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            int existing = descriptor != null && descriptor.expressionParameters != null ? descriptor.expressionParameters.CalcTotalCost() : 0;
            int total = existing + addedBits;
            string note = "Sync: the tears add " + addedBits + " bits; the avatar's own parameters use " + existing +
                          " (plus anything VRCFury adds), about " + total + " of " + SyncBitBudget + ".";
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

        private static string StockingBackupPath(string folder, SkinnedMeshRenderer stocking)
        {
            return folder + "/" + SafeName(stocking.name) + StockingBackupSuffix;
        }

        private static string EnsureFolder(string avatarFolderName)
        {
            if (!AssetDatabase.IsValidFolder(GeneratedRoot))
            {
                AssetDatabase.CreateFolder("Assets/StockingTears", "Generated");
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

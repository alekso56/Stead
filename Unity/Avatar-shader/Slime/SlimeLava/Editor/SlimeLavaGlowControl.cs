using System.Collections.Generic;
using System.Linq;
using AstraAva.SlimeLiquid.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace AstraAva.SlimeLava.Editor
{
    /// <summary>
    /// A "Lava glow" radial slider in the avatar's menu. It drives the slime material's _SlimeLavaGlow (how brightly the lava
    /// lamp's blobs glow) on the chosen slime renderers, through a small FX controller that VRCFury merges in (a Full
    /// Controller on an object at the avatar's root). The value is saved and synced, so everyone sees the same glow.
    /// Only this avatar's renderers are animated; a material shared with other avatars is left as it is.
    /// </summary>
    public static class SlimeLavaGlowControl
    {
        public const string Parameter = "SlimeLava/Glow";
        public const string MenuName = "Slime Lava";
        public const string HostName = "Slime Lava Glow";
        public const string GlowProperty = "_SlimeLavaGlow";
        /// <summary>The shader's own limit for the glow.</summary>
        public const float ShaderMaxGlow = 4f;
        private const string GeneratedFolder = "Assets/SlimeLava/Generated";

        /// <summary>Slime renderers on the avatar whose material has the lava lamp turned on.</summary>
        public static List<Renderer> FindLavaRenderers(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return new List<Renderer>();
            }
            return avatarRoot.GetComponentsInChildren<Renderer>(true)
                .Where(r => (r is SkinnedMeshRenderer || r is MeshRenderer) && r.sharedMaterials.Any(HasLava))
                .ToList();
        }

        public static bool HasLava(Material material)
        {
            return material != null && material.HasProperty(GlowProperty) && material.HasProperty("_SlimeLavaAmount") &&
                   material.GetFloat("_SlimeLavaAmount") > 0f;
        }

        /// <summary>The glow the renderers' materials have now (the brightest of them).</summary>
        public static float CurrentGlow(IEnumerable<Renderer> renderers)
        {
            float glow = 0f;
            foreach (Renderer renderer in renderers.Where(r => r != null))
            {
                foreach (Material material in renderer.sharedMaterials.Where(HasLava))
                {
                    glow = Mathf.Max(glow, material.GetFloat(GlowProperty));
                }
            }
            return glow;
        }

        public static GameObject FindInstalled(GameObject avatarRoot)
        {
            Transform host = avatarRoot != null ? avatarRoot.transform.Find(HostName) : null;
            return host != null ? host.gameObject : null;
        }

        /// <summary>
        /// Adds (or rebuilds) the slider. Its left end is no glow, its right end maxGlow; it starts at the materials' current
        /// glow. Returns a message for the window.
        /// </summary>
        public static string Add(GameObject avatarRoot, IList<Renderer> renderers, float maxGlow)
        {
            renderers = (renderers ?? new List<Renderer>()).Where(r => r != null).Distinct().ToList();
            if (avatarRoot == null || renderers.Count == 0)
            {
                return "Choose the avatar and at least one slime renderer with the lava lamp on.";
            }
            if (!VrcFuryFullController.IsAvailable)
            {
                return "VRCFury isn't installed, so the slider can't be added to the menu.";
            }
            Renderer outside = renderers.FirstOrDefault(r => !r.transform.IsChildOf(avatarRoot.transform));
            if (outside != null)
            {
                return "'" + outside.name + "' isn't part of the chosen avatar.";
            }
            Renderer noLava = renderers.FirstOrDefault(r => !r.sharedMaterials.Any(m => m != null && m.HasProperty(GlowProperty)));
            if (noLava != null)
            {
                return "'" + noLava.name + "' has no slime material with a lava glow (update lilToonSlime first).";
            }

            maxGlow = Mathf.Clamp(maxGlow, 0.05f, ShaderMaxGlow);
            float start = Mathf.Clamp01(CurrentGlow(renderers) / maxGlow);

            Remove(avatarRoot);
            var host = new GameObject(HostName);
            Undo.RegisterCreatedObjectUndo(host, "Add Slime Lava glow slider");
            host.transform.SetParent(avatarRoot.transform, false);

            string prefix = GeneratedFolder + "/" + SafeName(avatarRoot.name) + " Lava Glow";
            var targets = renderers.Select(r => (path: AnimationUtility.CalculateTransformPath(r.transform, avatarRoot.transform), type: r.GetType())).ToList();
            AnimatorController controller = CreateController(prefix + " FX.controller", targets, maxGlow, start);
            VRCExpressionParameters parameters = CreateParameters(prefix + " Parameters.asset", start);
            VRCExpressionsMenu menu = CreateMenu(prefix + " Menu.asset");
            VrcFuryFullController.Add(host, controller, menu, MenuName, parameters, new[] { Parameter });
            AssetDatabase.SaveAssets();
            return "Menu: " + MenuName + " ▸ Lava glow (a radial slider from no glow to " + maxGlow.ToString("0.##") +
                   "; it starts at the current " + (start * maxGlow).ToString("0.##") + "). Saved and synced (8 bits). Animates " +
                   renderers.Count + " renderer(s).";
        }

        /// <summary>Takes the slider off (its generated files stay).</summary>
        public static bool Remove(GameObject avatarRoot)
        {
            GameObject host = FindInstalled(avatarRoot);
            if (host == null)
            {
                return false;
            }
            Undo.DestroyObjectImmediate(host);
            return true;
        }

        private static AnimatorController CreateController(string path, List<(string path, System.Type type)> targets, float maxGlow, float start)
        {
            EnsureFolder();
            AssetDatabase.DeleteAsset(path);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            controller.AddParameter(new AnimatorControllerParameter { name = Parameter, type = AnimatorControllerParameterType.Float, defaultFloat = start });

            var tree = new BlendTree
            {
                name = "Lava glow",
                blendType = BlendTreeType.Simple1D,
                blendParameter = Parameter,
                useAutomaticThresholds = false,
                hideFlags = HideFlags.HideInHierarchy,
            };
            AssetDatabase.AddObjectToAsset(tree, controller);
            tree.children = new[]
            {
                new ChildMotion { motion = GlowClip(controller, "Lava glow off", targets, 0f), threshold = 0f, timeScale = 1f },
                new ChildMotion { motion = GlowClip(controller, "Lava glow full", targets, maxGlow), threshold = 1f, timeScale = 1f },
            };

            AnimatorControllerLayer[] layers = controller.layers;
            layers[0].name = "Slime Lava Glow";
            // Once VRCFury merges it into the FX controller it is an ordinary layer, so its weight must be 1.
            layers[0].defaultWeight = 1f;
            controller.layers = layers;
            AnimatorStateMachine machine = controller.layers[0].stateMachine;
            AnimatorState state = machine.AddState("Glow", new Vector3(300, 0));
            state.motion = tree;
            state.writeDefaultValues = true;
            machine.defaultState = state;
            EditorUtility.SetDirty(controller);
            return controller;
        }

        private static AnimationClip GlowClip(AnimatorController controller, string name, List<(string path, System.Type type)> targets, float glow)
        {
            var clip = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
            foreach (var target in targets)
            {
                var binding = EditorCurveBinding.FloatCurve(target.path, target.type, "material." + GlowProperty);
                AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f / 60f, glow));
            }
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }

        private static VRCExpressionParameters CreateParameters(string path, float start)
        {
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            parameters.parameters = new[]
            {
                new VRCExpressionParameters.Parameter
                {
                    name = Parameter, valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = start, saved = true, networkSynced = true,
                },
            };
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(parameters, path);
            return parameters;
        }

        private static VRCExpressionsMenu CreateMenu(string path)
        {
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            menu.controls = new List<VRCExpressionsMenu.Control>
            {
                new VRCExpressionsMenu.Control
                {
                    name = "Lava glow",
                    type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                    subParameters = new[] { new VRCExpressionsMenu.Control.Parameter { name = Parameter } },
                },
            };
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(menu, path);
            return menu;
        }

        private static void EnsureFolder()
        {
            if (!AssetDatabase.IsValidFolder("Assets/SlimeLava"))
            {
                AssetDatabase.CreateFolder("Assets", "SlimeLava");
            }
            if (!AssetDatabase.IsValidFolder(GeneratedFolder))
            {
                AssetDatabase.CreateFolder("Assets/SlimeLava", "Generated");
            }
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

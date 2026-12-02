using System.Collections.Generic;
using AstraAva.SlimeLiquid.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace AstraAva.DimensionalGlow.Editor
{
    /// <summary>
    /// A "Glow position" radial slider in the avatar's menu that slides the glow along the skin, toward the hem
    /// (forward, for an under-bust hem) or away from it (back). It drives the glow material's _HemShift on this
    /// avatar's glow renderer only, through a small FX controller merged by VRCFury (a Full Controller on the glow
    /// object). The value is saved and synced, so everyone sees the same position.
    /// </summary>
    public static class DimensionalGlowPositionControl
    {
        public const string Parameter = "DimensionalGlow/Position";
        public const string MenuName = "Dimensional Glow";
        public const float MaxShift = 0.6f;
        private const string GeneratedFolder = "Assets/DimensionalGlow/Generated";

        /// <summary>Adds (or rebuilds) the slider for this glow. Returns a message for the installer window.</summary>
        public static string Add(GameObject avatarRoot, SkinnedMeshRenderer glow, float startPosition = 0.5f)
        {
            if (avatarRoot == null || glow == null)
            {
                return "Choose the avatar and its glow first.";
            }
            if (!VrcFuryFullController.IsAvailable)
            {
                return "VRCFury isn't installed, so there's no menu slider for the glow position.";
            }
            if (!glow.transform.IsChildOf(avatarRoot.transform))
            {
                return "The glow isn't part of the chosen avatar.";
            }
            if (glow.sharedMaterial == null || !glow.sharedMaterial.HasProperty("_HemShift"))
            {
                return "The glow's material has no position setting (update DimensionalGlow.shader first).";
            }

            RemoveFrom(glow);
            string prefix = GeneratedFolder + "/" + SafeName(avatarRoot.name) + " Glow Position";
            string rendererPath = AnimationUtility.CalculateTransformPath(glow.transform, avatarRoot.transform);
            AnimatorController controller = CreateController(prefix + " FX.controller", rendererPath, startPosition);
            VRCExpressionParameters parameters = CreateParameters(prefix + " Parameters.asset", startPosition);
            VRCExpressionsMenu menu = CreateMenu(prefix + " Menu.asset");
            VrcFuryFullController.Add(glow.gameObject, controller, menu, MenuName, parameters, new[] { Parameter });
            AssetDatabase.SaveAssets();
            return "Menu: " + MenuName + " ▸ Glow position (a radial slider; the middle is the installed position, " +
                   "left moves the glow forward toward the hem, right moves it back). Syncs 8 bits.";
        }

        /// <summary>Takes the slider's VRCFury component off the glow (its generated files stay).</summary>
        public static void RemoveFrom(SkinnedMeshRenderer glow)
        {
            if (glow == null)
            {
                return;
            }
            foreach (Component component in glow.GetComponents<Component>())
            {
                if (component != null && component.GetType().FullName == "VF.Model.VRCFury" && UsesOurController(component))
                {
                    Undo.DestroyObjectImmediate(component);
                }
            }
        }

        private static bool UsesOurController(Component vrcFury)
        {
            var serialized = new SerializedObject(vrcFury);
            SerializedProperty property = serialized.GetIterator();
            while (property.NextVisible(true))
            {
                if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue != null &&
                    AssetDatabase.GetAssetPath(property.objectReferenceValue).EndsWith(" Glow Position FX.controller"))
                {
                    return true;
                }
            }
            return false;
        }

        private static AnimatorController CreateController(string path, string rendererPath, float startPosition)
        {
            EnsureFolder();
            AssetDatabase.DeleteAsset(path);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            controller.AddParameter(new AnimatorControllerParameter { name = Parameter, type = AnimatorControllerParameterType.Float, defaultFloat = startPosition });

            var tree = new BlendTree
            {
                name = "Glow position",
                blendType = BlendTreeType.Simple1D,
                blendParameter = Parameter,
                useAutomaticThresholds = false,
                hideFlags = HideFlags.HideInHierarchy,
            };
            AssetDatabase.AddObjectToAsset(tree, controller);
            tree.children = new[]
            {
                new ChildMotion { motion = ShiftClip(controller, "Glow forward", rendererPath, -MaxShift), threshold = 0f, timeScale = 1f },
                new ChildMotion { motion = ShiftClip(controller, "Glow back", rendererPath, MaxShift), threshold = 1f, timeScale = 1f },
            };

            AnimatorControllerLayer[] layers = controller.layers;
            layers[0].name = "DimensionalGlow Position";
            layers[0].defaultWeight = 1f;
            controller.layers = layers;
            AnimatorStateMachine machine = controller.layers[0].stateMachine;
            AnimatorState state = machine.AddState("Position", new Vector3(300, 0));
            state.motion = tree;
            state.writeDefaultValues = true;
            machine.defaultState = state;
            EditorUtility.SetDirty(controller);
            return controller;
        }

        private static AnimationClip ShiftClip(AnimatorController controller, string name, string rendererPath, float shift)
        {
            var clip = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
            var binding = EditorCurveBinding.FloatCurve(rendererPath, typeof(SkinnedMeshRenderer), "material._HemShift");
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f / 60f, shift));
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }

        private static VRCExpressionParameters CreateParameters(string path, float startPosition)
        {
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            parameters.parameters = new[]
            {
                new VRCExpressionParameters.Parameter
                {
                    name = Parameter, valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = startPosition, saved = true, networkSynced = true,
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
                    name = "Glow position",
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
            if (!AssetDatabase.IsValidFolder(GeneratedFolder))
            {
                AssetDatabase.CreateFolder("Assets/DimensionalGlow", "Generated");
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

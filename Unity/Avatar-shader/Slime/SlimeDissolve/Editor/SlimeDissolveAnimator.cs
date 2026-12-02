using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace AstraAva.SlimeDissolve.Editor
{
    /// <summary>One dissolving prop as the FX controller sees it: its renderer's path from the avatar root and type.</summary>
    public struct SlimeDissolveProp
    {
        public string RendererPath;
        public Type RendererType;
        /// <summary>The prop kept its lilToon materials: their dissolve threshold (_DissolveParams.z) follows the digest too.</summary>
        public bool LilToon;

        /// <summary>Width of lilToon's glowing dissolve border on such props.</summary>
        public const float LilToonDissolveBorder = 0.06f;
    }

    /// <summary>
    /// FX controller, parameters and menu for Slime Dissolve. Per prop: a contact receiver on the prop reports
    /// whether it is inside the slime body (Prop{i}_Inside); while it is, the owner's parameter drivers raise the
    /// prop's synced Digest value until it is gone. It stays gone until "Restore props". A visual layer maps every
    /// Digest value onto the prop's materials as material._Digest. Paths are from the avatar root: VRCFury looks a
    /// path up from the SlimeDissolve object first and then from each parent up to the avatar, so they resolve there.
    /// </summary>
    public static class SlimeDissolveAnimator
    {
        public const string Prefix = "SlimeDissolve/";
        public const string RestoreParam = Prefix + "Restore";
        public const string OneParam = Prefix + "One";
        public const int SyncBitsPerProp = 8;

        private const float DigestTick = 0.1f;
        private const float Gone = 0.999f;

        public static string DigestParam(int prop) => Prefix + "Digest" + prop;
        public static string InsideParam(int prop) => Prefix + "Prop" + prop + "_Inside";

        public static IReadOnlyList<string> GlobalParameters(int propCount)
        {
            var names = new List<string> { RestoreParam, OneParam };
            for (int i = 0; i < propCount; i++)
            {
                names.Add(DigestParam(i));
                names.Add(InsideParam(i));
            }
            return names;
        }

        public static AnimatorController CreateController(string path, IReadOnlyList<SlimeDissolveProp> props, float secondsToDigest)
        {
            AssetDatabase.DeleteAsset(path);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AddParameter(controller, RestoreParam, AnimatorControllerParameterType.Bool, 0f);
            AddParameter(controller, OneParam, AnimatorControllerParameterType.Float, 1f);
            for (int i = 0; i < props.Count; i++)
            {
                AddParameter(controller, DigestParam(i), AnimatorControllerParameterType.Float, 0f);
                AddParameter(controller, InsideParam(i), AnimatorControllerParameterType.Bool, 0f);
            }

            float step = DigestTick / Mathf.Max(secondsToDigest, 0.5f);
            for (int i = 0; i < props.Count; i++)
            {
                AnimatorStateMachine machine;
                if (i == 0)
                {
                    machine = controller.layers[0].stateMachine;
                }
                else
                {
                    machine = new AnimatorStateMachine { hideFlags = HideFlags.HideInHierarchy };
                    AssetDatabase.AddObjectToAsset(machine, controller);
                }
                machine.name = "SlimeDissolve Prop " + i;
                AnimationClip tick = TickClip(controller, "Digest tick " + i, DigestTick, props[i]);
                BuildProp(machine, i, tick, step);
                if (i == 0)
                {
                    AnimatorControllerLayer[] layers = controller.layers;
                    layers[0].name = machine.name;
                    layers[0].defaultWeight = 1f;
                    controller.layers = layers;
                }
                else
                {
                    controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine, defaultWeight = 1f });
                }
            }

            BuildVisualLayer(controller, props);
            BuildRestoreLayer(controller, props);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return controller;
        }

        public static VRCExpressionParameters CreateParameters(string path, int propCount)
        {
            var list = new List<VRCExpressionParameters.Parameter>
            {
                new VRCExpressionParameters.Parameter
                {
                    name = RestoreParam, valueType = VRCExpressionParameters.ValueType.Bool,
                    defaultValue = 0f, saved = false, networkSynced = false,
                },
            };
            for (int i = 0; i < propCount; i++)
            {
                list.Add(new VRCExpressionParameters.Parameter
                {
                    name = DigestParam(i), valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = 0f, saved = false, networkSynced = true,
                });
            }
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            parameters.parameters = list.ToArray();
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(parameters, path);
            return parameters;
        }

        public static VRCExpressionsMenu CreateMenu(string path)
        {
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            menu.controls = new List<VRCExpressionsMenu.Control>
            {
                new VRCExpressionsMenu.Control
                {
                    name = "Restore props",
                    type = VRCExpressionsMenu.Control.ControlType.Button,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = RestoreParam },
                    value = 1f,
                },
            };
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(menu, path);
            return menu;
        }

        private static void BuildProp(AnimatorStateMachine machine, int prop, AnimationClip tick, float step)
        {
            string digest = DigestParam(prop);
            string inside = InsideParam(prop);

            AnimatorState idle = AddState(machine, "Outside", tick, new Vector3(300, 0));
            AnimatorState digestA = AddState(machine, "Digesting A", tick, new Vector3(600, -80));
            AnimatorState digestB = AddState(machine, "Digesting B", tick, new Vector3(850, -80));
            AnimatorState gone = AddState(machine, "Gone", tick, new Vector3(600, 120));
            machine.defaultState = idle;
            AddDriver(digestA, digest, VRC_AvatarParameterDriver.ChangeType.Add, step);
            AddDriver(digestB, digest, VRC_AvatarParameterDriver.ChangeType.Add, step);
            AddDriver(gone, digest, VRC_AvatarParameterDriver.ChangeType.Set, 1f);

            AnimatorStateTransition start = Instant(idle, digestA);
            start.AddCondition(AnimatorConditionMode.If, 0f, inside);
            start.AddCondition(AnimatorConditionMode.Less, Gone, digest);
            LoopBetween(digestA, digestB);
            foreach (AnimatorState digesting in new[] { digestA, digestB })
            {
                // Taken out: the digesting pauses where it is.
                Instant(digesting, idle).AddCondition(AnimatorConditionMode.IfNot, 0f, inside);
                Instant(digesting, gone).AddCondition(AnimatorConditionMode.Greater, Gone, digest);
            }
            // Fully digested, but restored from the menu.
            Instant(gone, idle).AddCondition(AnimatorConditionMode.Less, 0.5f, digest);
            Instant(idle, gone).AddCondition(AnimatorConditionMode.Greater, Gone, digest);
        }

        private static void BuildVisualLayer(AnimatorController controller, IReadOnlyList<SlimeDissolveProp> props)
        {
            var machine = new AnimatorStateMachine { name = "SlimeDissolve Visual", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);
            var direct = new BlendTree { name = "SlimeDissolve Visual", blendType = BlendTreeType.Direct, hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(direct, controller);

            var children = new List<ChildMotion>();
            for (int i = 0; i < props.Count; i++)
            {
                var tree = new BlendTree
                {
                    name = "Digest " + i,
                    blendType = BlendTreeType.Simple1D,
                    blendParameter = DigestParam(i),
                    useAutomaticThresholds = false,
                    hideFlags = HideFlags.HideInHierarchy,
                };
                AssetDatabase.AddObjectToAsset(tree, controller);
                tree.children = new[]
                {
                    new ChildMotion { motion = DigestClip(controller, i, 0f, props[i]), threshold = 0f, timeScale = 1f },
                    new ChildMotion { motion = DigestClip(controller, i, 1f, props[i]), threshold = 1f, timeScale = 1f },
                };
                children.Add(new ChildMotion { motion = tree, directBlendParameter = OneParam, timeScale = 1f });
            }
            direct.children = children.ToArray();

            AnimatorState state = machine.AddState("Visual", new Vector3(300, 0));
            state.motion = direct;
            state.writeDefaultValues = true;
            machine.defaultState = state;
            controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine, defaultWeight = 1f });
        }

        private static void BuildRestoreLayer(AnimatorController controller, IReadOnlyList<SlimeDissolveProp> props)
        {
            var machine = new AnimatorStateMachine { name = "SlimeDissolve Restore", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);
            AnimationClip tick = TickClip(controller, "Restore tick", 0.1f, props[0]);
            AnimatorState idle = AddState(machine, "Idle", tick, new Vector3(300, 0));
            AnimatorState restore = AddState(machine, "Restore", tick, new Vector3(300, 120));
            machine.defaultState = idle;

            var driver = restore.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>();
            for (int i = 0; i < props.Count; i++)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Set, name = DigestParam(i), value = 0f,
                });
            }
            Instant(idle, restore).AddCondition(AnimatorConditionMode.If, 0f, RestoreParam);
            Instant(restore, idle).AddCondition(AnimatorConditionMode.IfNot, 0f, RestoreParam);

            controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine, defaultWeight = 1f });
        }

        private static AnimationClip DigestClip(AnimatorController controller, int prop, float value, SlimeDissolveProp target)
        {
            var clip = new AnimationClip { name = "Digest " + prop + " = " + value, hideFlags = HideFlags.HideInHierarchy };
            var digest = EditorCurveBinding.FloatCurve(target.RendererPath, target.RendererType, "material._Digest");
            AnimationUtility.SetEditorCurve(clip, digest, AnimationCurve.Constant(0f, 1f / 60f, value));
            if (target.LilToon)
            {
                // lilToon's dissolve: a pixel stays while its mask value is above the threshold z (see SlimeDissolveInstaller's
                // masks). Every component is written: animating one alone sets the others to 0, which turns the dissolve off.
                var components = new[] { 1f, 0f, value, SlimeDissolveProp.LilToonDissolveBorder };
                for (int c = 0; c < components.Length; c++)
                {
                    var binding = EditorCurveBinding.FloatCurve(target.RendererPath, target.RendererType, "material._DissolveParams." + "xyzw"[c]);
                    AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f / 60f, components[c]));
                }
            }
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }

        /// <summary>
        /// A clip that only sets the pace of a looping state; the property isn't used. It's bound to a real renderer so
        /// VRCFury keeps the curve (an empty clip would have no length and the loop would step every frame).
        /// </summary>
        private static AnimationClip TickClip(AnimatorController controller, string name, float seconds, SlimeDissolveProp target)
        {
            var clip = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
            var binding = EditorCurveBinding.FloatCurve(target.RendererPath, target.RendererType, "material._Tick");
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, seconds, 0f));
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }

        private static void AddParameter(AnimatorController controller, string name, AnimatorControllerParameterType type, float value)
        {
            controller.AddParameter(new AnimatorControllerParameter { name = name, type = type, defaultFloat = value, defaultBool = value > 0.5f });
        }

        private static void AddDriver(AnimatorState state, string parameter, VRC_AvatarParameterDriver.ChangeType change, float value)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter { type = change, name = parameter, value = value },
            };
        }

        private static AnimatorState AddState(AnimatorStateMachine machine, string name, Motion motion, Vector3 position)
        {
            AnimatorState state = machine.AddState(name, position);
            state.motion = motion;
            state.writeDefaultValues = true;
            return state;
        }

        private static AnimatorStateTransition Instant(AnimatorState from, AnimatorState to)
        {
            AnimatorStateTransition transition = from.AddTransition(to);
            transition.hasExitTime = false;
            transition.duration = 0f;
            transition.hasFixedDuration = true;
            return transition;
        }

        private static void LoopBetween(AnimatorState a, AnimatorState b)
        {
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                AnimatorStateTransition transition = from.AddTransition(to);
                transition.hasExitTime = true;
                transition.exitTime = 1f;
                transition.duration = 0f;
                transition.hasFixedDuration = true;
            }
        }
    }
}

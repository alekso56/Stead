using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace AstraAva.SlimeLiquid.Editor
{
    /// <summary>Timing of drinking and refilling.</summary>
    [System.Serializable]
    public struct SlimeLiquidTiming
    {
        [Tooltip("Seconds of continuous drinking to go from full to empty.")]
        public float secondsToEmpty;

        [Tooltip("Seconds to refill from empty to full when nobody is drinking.")]
        public float secondsToRefill;

        public static SlimeLiquidTiming Default => new SlimeLiquidTiming { secondsToEmpty = 20f, secondsToRefill = 60f };
    }

    /// <summary>
    /// Creates the FX controller, expression parameters and menu for the slime liquid.
    /// Animation paths are relative to the SlimeLiquid object (where VRCFury's Full Controller sits).
    ///
    /// Level layer: while the straw's contact is touched and there's liquid left, the owner's
    /// parameter drivers lower Level a step at a time; otherwise they raise it back toward full. Each tick
    /// copies Level into Fill. Only the owner runs the drivers (localOnly); Fill is synced and saved, so
    /// everyone sees the same level, and Level starts from the saved Fill.
    /// Visual layer: a direct blend tree lets FillShown glide after Fill (smoothing its synced steps) and maps
    /// FillShown, VRChat's VelocityX/Z and Drinking to material properties on the liquid and the straw.
    /// </summary>
    public static class SlimeLiquidAnimator
    {
        public const string FillParam = "SlimeLiquid/Fill";
        public const string DrinkingParam = "SlimeLiquid/Drinking";
        public const string StrawParam = "SlimeLiquid/Straw";
        public const string OneParam = "SlimeLiquid/One";
        /// <summary>The level drawn: follows Fill smoothly. Animated by the controller itself, never synced.</summary>
        public const string FillShownParam = "SlimeLiquid/FillShown";
        public const string VelocityXParam = "VelocityX";
        public const string VelocityZParam = "VelocityZ";

        public const string LiquidSkinPath = "LiquidSkin";
        public const string StrawPath = "Straw";

        /// <summary>
        /// The owner's own, unsynced copy of the level at full precision. A synced float only holds steps of 1/127, so small
        /// amounts added to it straight away can be lost (the level then stops moving); they are added here instead and the
        /// result copied into Fill, which carries it to everyone else and is saved.
        /// </summary>
        public const string LevelParam = "SlimeLiquid/Level";

        private const float DrinkTickSeconds = 0.1f;
        private const float RefillTickSeconds = 0.25f;
        /// <summary>Wait after loading before taking the saved Fill as the level, so the saved value has arrived.</summary>
        private const float LoadWaitSeconds = 0.5f;
        /// <summary>
        /// Share of the shown level kept each frame. At a typical 72 fps it settles with a time constant of about 0.8 s,
        /// long enough to blend the refill's steps (one every ~0.5 s) into a steady rise.
        /// </summary>
        private const float SmoothingKeep = 0.983f;
        private const float WalkingSpeedForFullSlosh = 4f;
        private const float AlmostEmpty = 0.01f;
        private const float AlmostFull = 0.995f;

        public static IReadOnlyList<string> GlobalParameters => new[] { FillParam, DrinkingParam, StrawParam, OneParam, LevelParam };

        public static AnimatorController CreateController(string path, SlimeLiquidTiming timing)
        {
            AssetDatabase.DeleteAsset(path);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AddParameter(controller, FillParam, AnimatorControllerParameterType.Float, 1f);
            AddParameter(controller, DrinkingParam, AnimatorControllerParameterType.Float, 0f);
            AddParameter(controller, StrawParam, AnimatorControllerParameterType.Bool, 1f);
            AddParameter(controller, OneParam, AnimatorControllerParameterType.Float, 1f);
            AddParameter(controller, FillShownParam, AnimatorControllerParameterType.Float, 1f);
            AddParameter(controller, LevelParam, AnimatorControllerParameterType.Float, 1f);
            AddParameter(controller, VelocityXParam, AnimatorControllerParameterType.Float, 0f);
            AddParameter(controller, VelocityZParam, AnimatorControllerParameterType.Float, 0f);

            BuildLevelLayer(controller, timing);
            BuildVisualLayer(controller);
            BuildStrawLayer(controller);

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return controller;
        }

        public static VRCExpressionParameters CreateParameters(string path)
        {
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            parameters.parameters = new[]
            {
                new VRCExpressionParameters.Parameter
                {
                    name = FillParam, valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = 1f, saved = true, networkSynced = true,
                },
                new VRCExpressionParameters.Parameter
                {
                    name = StrawParam, valueType = VRCExpressionParameters.ValueType.Bool,
                    defaultValue = 1f, saved = true, networkSynced = true,
                },
            };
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
                    name = "Straw",
                    type = VRCExpressionsMenu.Control.ControlType.Toggle,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = StrawParam },
                    value = 1f,
                },
            };
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(menu, path);
            return menu;
        }

        private static void BuildLevelLayer(AnimatorController controller, SlimeLiquidTiming timing)
        {
            AnimatorControllerLayer layer = controller.layers[0];
            layer.name = "SlimeLiquid Level";
            // Unity treats a base layer as full weight whatever this says, but once VRCFury merges it
            // into the avatar's FX controller it becomes an ordinary layer, so the weight must be 1.
            layer.defaultWeight = 1f;
            FillLevelMachine(controller, layer.stateMachine, timing);

            AnimatorControllerLayer[] layers = controller.layers;
            layers[0] = layer;
            controller.layers = layers;
        }

        /// <summary>
        /// Rebuilds the level layer of an installed controller in place (same asset, so VRCFury's reference to it holds),
        /// for avatars installed before the level moved to the unsynced Level parameter. Returns a message.
        /// </summary>
        public static string UpgradeLevelLayer(AnimatorController controller, SlimeLiquidTiming timing)
        {
            int index = System.Array.FindIndex(controller.layers, l => l.name == "SlimeLiquid Level");
            if (index < 0)
            {
                return "No 'SlimeLiquid Level' layer in " + controller.name + ".";
            }
            AnimatorStateMachine machine = controller.layers[index].stateMachine;
            foreach (ChildAnimatorState child in machine.states)
            {
                machine.RemoveState(child.state);
            }
            if (System.Array.TrueForAll(controller.parameters, p => p.name != LevelParam))
            {
                AddParameter(controller, LevelParam, AnimatorControllerParameterType.Float, 1f);
            }
            FillLevelMachine(controller, machine, timing);
            RemoveUnusedClips(controller);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return "Rebuilt the level layer of " + controller.name + ".";
        }

        /// <summary>Deletes clips stored in the controller asset that no state or blend tree uses any more.</summary>
        private static void RemoveUnusedClips(AnimatorController controller)
        {
            var used = new HashSet<Motion>();
            var pending = new Stack<Motion>();
            foreach (AnimatorControllerLayer layer in controller.layers)
            {
                foreach (ChildAnimatorState child in layer.stateMachine.states)
                {
                    pending.Push(child.state.motion);
                }
            }
            while (pending.Count > 0)
            {
                Motion motion = pending.Pop();
                if (motion == null || !used.Add(motion))
                {
                    continue;
                }
                if (motion is BlendTree tree)
                {
                    foreach (ChildMotion child in tree.children)
                    {
                        pending.Push(child.motion);
                    }
                }
            }
            string path = AssetDatabase.GetAssetPath(controller);
            foreach (AnimationClip clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().ToList())
            {
                if (!used.Contains(clip))
                {
                    Object.DestroyImmediate(clip, true);
                }
            }
        }

        private static void FillLevelMachine(AnimatorController controller, AnimatorStateMachine machine, SlimeLiquidTiming timing)
        {
            // Short clips only set the pace of the loops; the property they touch isn't used.
            AnimationClip drinkTick = Clip(controller, "Drink tick", DrinkTickSeconds,
                Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._Tick", 1f));
            AnimationClip refillTick = Clip(controller, "Refill tick", RefillTickSeconds,
                Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._Tick", 0f));
            AnimationClip loadWait = Clip(controller, "Load wait", LoadWaitSeconds,
                Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._Tick", 0f));

            float drinkStep = -DrinkTickSeconds / Mathf.Max(timing.secondsToEmpty, 0.5f);
            float refillStep = RefillTickSeconds / Mathf.Max(timing.secondsToRefill, 0.5f);

            AnimatorState load = AddState(machine, "Load", loadWait, new Vector3(50, 0));
            AnimatorState takeSaved = AddState(machine, "Take saved level", refillTick, new Vector3(50, 120));
            AnimatorState rest = AddState(machine, "Rest", refillTick, new Vector3(300, 0));
            AnimatorState drinkA = AddState(machine, "Drinking A", drinkTick, new Vector3(550, -120));
            AnimatorState drinkB = AddState(machine, "Drinking B", drinkTick, new Vector3(800, -120));
            AnimatorState refillA = AddState(machine, "Refilling A", refillTick, new Vector3(550, 120));
            AnimatorState refillB = AddState(machine, "Refilling B", refillTick, new Vector3(800, 120));
            machine.defaultState = load;

            // After loading, the level carries on from the saved (synced) Fill.
            AddDriver(takeSaved, Copy(FillParam, LevelParam));
            // A transition needs a condition or an exit time; these have no condition, so they leave when the clip ends.
            AfterClip(load, takeSaved);
            AfterClip(takeSaved, rest);

            foreach (AnimatorState drink in new[] { drinkA, drinkB })
            {
                AddDriver(drink, Add(LevelParam, drinkStep), Copy(LevelParam, FillParam));
            }
            foreach (AnimatorState refill in new[] { refillA, refillB })
            {
                AddDriver(refill, Add(LevelParam, refillStep), Copy(LevelParam, FillParam));
            }

            // Start drinking when the straw is touched and there's something to drink.
            AnimatorStateTransition startDrinking = Instant(rest, drinkA);
            startDrinking.AddCondition(AnimatorConditionMode.Greater, 0.5f, DrinkingParam);
            startDrinking.AddCondition(AnimatorConditionMode.Greater, AlmostEmpty, LevelParam);

            // Start refilling when nobody is drinking and it isn't full.
            AnimatorStateTransition startRefilling = Instant(rest, refillA);
            startRefilling.AddCondition(AnimatorConditionMode.Less, 0.5f, DrinkingParam);
            startRefilling.AddCondition(AnimatorConditionMode.Less, AlmostFull, LevelParam);

            // Each loop alternates between two states so the driver fires once per tick.
            LoopBetween(drinkA, drinkB);
            LoopBetween(refillA, refillB);

            foreach (AnimatorState drink in new[] { drinkA, drinkB })
            {
                Instant(drink, rest).AddCondition(AnimatorConditionMode.Less, 0.5f, DrinkingParam);
                Instant(drink, rest).AddCondition(AnimatorConditionMode.Less, AlmostEmpty, LevelParam);
            }
            foreach (AnimatorState refill in new[] { refillA, refillB })
            {
                Instant(refill, rest).AddCondition(AnimatorConditionMode.Greater, 0.5f, DrinkingParam);
                Instant(refill, rest).AddCondition(AnimatorConditionMode.Greater, AlmostFull, LevelParam);
            }
        }

        private static void BuildVisualLayer(AnimatorController controller)
        {
            var machine = new AnimatorStateMachine { name = "SlimeLiquid Visual", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);

            // Fill moves in steps of 1/127 (several millimetres of liquid at a time). The level shown glides after it instead:
            // each frame, shown = keep * shown + (1 - keep) * Fill, done by two trees that animate the shown parameter.
            BlendTree keepShown = Blend1D(controller, "Smooth keep", FillShownParam,
                (0f, Clip(controller, "Shown keep 0", 0f, Curve("", typeof(Animator), FillShownParam, 0f))),
                (1f, Clip(controller, "Shown keep 1", 0f, Curve("", typeof(Animator), FillShownParam, SmoothingKeep))));
            BlendTree followFill = Blend1D(controller, "Smooth follow", FillParam,
                (0f, Clip(controller, "Shown follow 0", 0f, Curve("", typeof(Animator), FillShownParam, 0f))),
                (1f, Clip(controller, "Shown follow 1", 0f, Curve("", typeof(Animator), FillShownParam, 1f - SmoothingKeep))));
            BlendTree fill = Blend1D(controller, "Fill", FillShownParam,
                (0f, Clip(controller, "Fill 0", 0f,
                    Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._Fill", 0f),
                    Curve(StrawPath, typeof(MeshRenderer), "material._Fill", 0f))),
                (1f, Clip(controller, "Fill 1", 0f,
                    Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._Fill", 1f),
                    Curve(StrawPath, typeof(MeshRenderer), "material._Fill", 1f))));
            BlendTree sloshX = Blend1D(controller, "Slosh X", VelocityXParam,
                (-WalkingSpeedForFullSlosh, Clip(controller, "Slosh X -1", 0f, Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._SloshX", -1f))),
                (WalkingSpeedForFullSlosh, Clip(controller, "Slosh X +1", 0f, Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._SloshX", 1f))));
            BlendTree sloshZ = Blend1D(controller, "Slosh Z", VelocityZParam,
                (-WalkingSpeedForFullSlosh, Clip(controller, "Slosh Z -1", 0f, Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._SloshZ", -1f))),
                (WalkingSpeedForFullSlosh, Clip(controller, "Slosh Z +1", 0f, Curve(LiquidSkinPath, typeof(SkinnedMeshRenderer), "material._SloshZ", 1f))));
            BlendTree flow = Blend1D(controller, "Straw flow", DrinkingParam,
                (0f, Clip(controller, "Flow 0", 0f, Curve(StrawPath, typeof(MeshRenderer), "material._Flow", 0f))),
                (1f, Clip(controller, "Flow 1", 0f, Curve(StrawPath, typeof(MeshRenderer), "material._Flow", 1f))));

            var direct = new BlendTree { name = "SlimeLiquid Visual", blendType = BlendTreeType.Direct, hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(direct, controller);
            var children = new List<ChildMotion>();
            foreach (BlendTree child in new[] { keepShown, followFill, fill, sloshX, sloshZ, flow })
            {
                children.Add(new ChildMotion { motion = child, directBlendParameter = OneParam, timeScale = 1f });
            }
            direct.children = children.ToArray();

            AnimatorState state = machine.AddState("Visual", new Vector3(300, 0));
            state.motion = direct;
            // Direct blend trees need write defaults on.
            state.writeDefaultValues = true;
            machine.defaultState = state;

            controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine, defaultWeight = 1f });
        }

        private static void BuildStrawLayer(AnimatorController controller)
        {
            var machine = new AnimatorStateMachine { name = "SlimeLiquid Straw", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);

            AnimatorState shown = AddState(machine, "Straw shown",
                Clip(controller, "Straw on", 0f, Curve(StrawPath, typeof(GameObject), "m_IsActive", 1f)), new Vector3(300, 0));
            AnimatorState hidden = AddState(machine, "Straw hidden",
                Clip(controller, "Straw off", 0f, Curve(StrawPath, typeof(GameObject), "m_IsActive", 0f)), new Vector3(300, 120));
            machine.defaultState = shown;
            Instant(shown, hidden).AddCondition(AnimatorConditionMode.IfNot, 0f, StrawParam);
            Instant(hidden, shown).AddCondition(AnimatorConditionMode.If, 0f, StrawParam);

            controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine, defaultWeight = 1f });
        }

        private static void AddParameter(AnimatorController controller, string name, AnimatorControllerParameterType type, float defaultValue)
        {
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = name,
                type = type,
                defaultFloat = defaultValue,
                defaultBool = defaultValue > 0.5f,
            });
        }

        /// <summary>A driver run by the owner only; its entries apply in order.</summary>
        private static void AddDriver(AnimatorState state, params VRC_AvatarParameterDriver.Parameter[] entries)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>(entries);
        }

        private static VRC_AvatarParameterDriver.Parameter Add(string parameter, float amount)
        {
            return new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Add, name = parameter, value = amount };
        }

        private static VRC_AvatarParameterDriver.Parameter Copy(string from, string to)
        {
            return new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Copy, source = from, name = to };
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

        private static AnimatorStateTransition AfterClip(AnimatorState from, AnimatorState to)
        {
            AnimatorStateTransition transition = from.AddTransition(to);
            transition.hasExitTime = true;
            transition.exitTime = 1f;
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

        private static BlendTree Blend1D(AnimatorController controller, string name, string parameter, params (float threshold, Motion motion)[] children)
        {
            var tree = new BlendTree
            {
                name = name,
                blendType = BlendTreeType.Simple1D,
                blendParameter = parameter,
                useAutomaticThresholds = false,
                hideFlags = HideFlags.HideInHierarchy,
            };
            AssetDatabase.AddObjectToAsset(tree, controller);
            var motions = new List<ChildMotion>();
            foreach (var (threshold, motion) in children)
            {
                motions.Add(new ChildMotion { motion = motion, threshold = threshold, timeScale = 1f });
            }
            tree.children = motions.ToArray();
            return tree;
        }

        private struct CurveSpec
        {
            public string Path;
            public System.Type Type;
            public string Property;
            public float Value;
        }

        private static CurveSpec Curve(string path, System.Type type, string property, float value)
        {
            return new CurveSpec { Path = path, Type = type, Property = property, Value = value };
        }

        /// <summary>A clip holding constant values; length 0 means a single-frame pose.</summary>
        private static AnimationClip Clip(AnimatorController controller, string name, float length, params CurveSpec[] curves)
        {
            var clip = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
            float end = length > 0f ? length : 1f / 60f;
            foreach (CurveSpec spec in curves)
            {
                var binding = EditorCurveBinding.FloatCurve(spec.Path, spec.Type, spec.Property);
                AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, end, spec.Value));
            }
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }
    }
}

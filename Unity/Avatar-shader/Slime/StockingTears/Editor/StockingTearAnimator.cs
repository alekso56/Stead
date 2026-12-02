using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>How fast stockings tear and heal.</summary>
    [System.Serializable]
    public struct StockingTearTiming
    {
        [Tooltip("Seconds of pulling the fabric holds (stretching) before it breaks through.")]
        public float secondsToBreach;

        [Tooltip("Seconds of pulling after it breaks through until every strand has snapped.")]
        public float secondsToTear;

        [Tooltip("Seconds for a fully torn spot to heal closed again.")]
        public float secondsToHeal;

        public static StockingTearTiming Default => new StockingTearTiming { secondsToBreach = 2.5f, secondsToTear = 6f, secondsToHeal = 150f };
    }

    /// <summary>
    /// FX controller, parameters and menu for stocking tears. Paths are relative to the StockingTears
    /// object (where VRCFury's Full Controller sits).
    ///
    /// Per spot: a grab bone's PhysBone (see <see cref="StockingTearGrabBones"/>) reports whether another player is
    /// holding it (Spot{i}_IsGrabbed) and how far they've stretched it out from the leg (Spot{i}_Stretch, 0..1).
    /// Holding it stretched is a pull: the owner's parameter drivers raise that spot's synced Tear value while it lasts, in two stages
    /// (see StockingTear.cginc): up to <see cref="Breach"/> the fabric only strains, and letting go then
    /// makes it spring back; past it the fabric has broken through and its strands give way one by one.
    /// A broken spot heals slowly when nobody touches it. A visual layer maps every Tear value onto the
    /// stockings' own (tearable) materials as material._Tear{i}. Those bindings use the stockings' paths from the
    /// avatar root: VRCFury looks a path up from the StockingTears object first and then from each parent up to
    /// the avatar, so they resolve there.
    /// </summary>
    public static class StockingTearAnimator
    {
        public const string Prefix = "StockingTears/";
        public const string RepairParam = Prefix + "Repair";
        public const string OneParam = Prefix + "One";

        /// <summary>Tear value where the fabric breaks through. Must match TEAR_BREACH in StockingTear.cginc.</summary>
        public const float Breach = 0.3f;

        /// <summary>Stretch at which holding turns into pulling, and below which it's only holding again (a little lower, so it doesn't flicker).</summary>
        private const float PullingAbove = 0.12f;
        private const float HoldingBelow = 0.08f;
        private const float TornOpen = 0.99f;
        private const float Healed = 0.02f;
        private const float PullTick = 0.1f;
        private const float HealTick = 0.5f;
        private const float SpringBackSeconds = 0.2f;
        private const float JustBelowBreach = Breach - 0.0001f;

        public static string TearParam(int spot) => Prefix + "Tear" + spot;
        public static string GrabbedParam(int spot) => StockingTearGrabBones.ParameterPrefix(spot) + "_IsGrabbed";
        public static string StretchParam(int spot) => StockingTearGrabBones.ParameterPrefix(spot) + "_Stretch";

        public static IReadOnlyList<string> GlobalParameters(int spotCount)
        {
            var names = new List<string> { RepairParam, OneParam };
            for (int i = 0; i < spotCount; i++)
            {
                names.Add(TearParam(i));
                names.Add(GrabbedParam(i));
                names.Add(StretchParam(i));
            }
            return names;
        }

        public static AnimatorController CreateController(string path, int spotCount, StockingTearTiming timing, IReadOnlyList<string> stockingPaths)
        {
            AssetDatabase.DeleteAsset(path);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            AddParameter(controller, RepairParam, AnimatorControllerParameterType.Bool, 0f);
            AddParameter(controller, OneParam, AnimatorControllerParameterType.Float, 1f);
            for (int i = 0; i < spotCount; i++)
            {
                AddParameter(controller, TearParam(i), AnimatorControllerParameterType.Float, 0f);
                AddParameter(controller, GrabbedParam(i), AnimatorControllerParameterType.Bool, 0f);
                AddParameter(controller, StretchParam(i), AnimatorControllerParameterType.Float, 0f);
            }

            AnimationClip pullTick = TickClip(controller, "Pull tick", PullTick, stockingPaths[0]);
            AnimationClip healTick = TickClip(controller, "Heal tick", HealTick, stockingPaths[0]);
            var steps = new SpotSteps
            {
                Strain = Breach * PullTick / Mathf.Max(timing.secondsToBreach, 0.1f),
                Tear = (1f - Breach) * PullTick / Mathf.Max(timing.secondsToTear, 0.2f),
                SpringBack = -Breach * PullTick / SpringBackSeconds,
                Heal = -HealTick / Mathf.Max(timing.secondsToHeal, 1f),
            };

            // The controller starts with one layer; reuse it for spot 0.
            for (int i = 0; i < spotCount; i++)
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
                machine.name = "StockingTears Spot " + i;
                BuildSpot(machine, i, pullTick, healTick, steps);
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

            BuildVisualLayer(controller, spotCount, stockingPaths);
            BuildRepairLayer(controller, spotCount, stockingPaths[0]);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return controller;
        }

        public static VRCExpressionParameters CreateParameters(string path, int spotCount)
        {
            var list = new List<VRCExpressionParameters.Parameter>
            {
                new VRCExpressionParameters.Parameter
                {
                    name = RepairParam, valueType = VRCExpressionParameters.ValueType.Bool,
                    defaultValue = 0f, saved = false, networkSynced = false,
                },
            };
            for (int i = 0; i < spotCount; i++)
            {
                list.Add(new VRCExpressionParameters.Parameter
                {
                    name = TearParam(i), valueType = VRCExpressionParameters.ValueType.Float,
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
                    name = "Repair stockings",
                    type = VRCExpressionsMenu.Control.ControlType.Button,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = RepairParam },
                    value = 1f,
                },
            };
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(menu, path);
            return menu;
        }

        /// <summary>How much each looping state changes a spot's Tear value per tick.</summary>
        private struct SpotSteps
        {
            public float Strain;
            public float Tear;
            public float SpringBack;
            public float Heal;
        }

        private static void BuildSpot(AnimatorStateMachine machine, int spot, AnimationClip pullTick, AnimationClip healTick, SpotSteps steps)
        {
            string tear = TearParam(spot);
            string grabbed = GrabbedParam(spot);
            string stretch = StretchParam(spot);

            AnimatorState rest = AddState(machine, "Rest", healTick, new Vector3(300, 0));
            AnimatorState held = AddState(machine, "Held", pullTick, new Vector3(300, -170));
            AnimatorState strainA = AddState(machine, "Straining A", pullTick, new Vector3(600, -260));
            AnimatorState strainB = AddState(machine, "Straining B", pullTick, new Vector3(850, -260));
            AnimatorState tearA = AddState(machine, "Tearing A", pullTick, new Vector3(600, -140));
            AnimatorState tearB = AddState(machine, "Tearing B", pullTick, new Vector3(850, -140));
            AnimatorState open = AddState(machine, "Torn open", pullTick, new Vector3(600, -380));
            AnimatorState springA = AddState(machine, "Springing back A", pullTick, new Vector3(600, 60));
            AnimatorState springB = AddState(machine, "Springing back B", pullTick, new Vector3(850, 60));
            AnimatorState settled = AddState(machine, "Sprung back", pullTick, new Vector3(1100, 60));
            AnimatorState healA = AddState(machine, "Healing A", healTick, new Vector3(600, 180));
            AnimatorState healB = AddState(machine, "Healing B", healTick, new Vector3(850, 180));
            machine.defaultState = rest;
            AddDriver(strainA, tear, steps.Strain);
            AddDriver(strainB, tear, steps.Strain);
            AddDriver(tearA, tear, steps.Tear);
            AddDriver(tearB, tear, steps.Tear);
            AddDriver(springA, tear, steps.SpringBack);
            AddDriver(springB, tear, steps.SpringBack);
            AddDriver(healA, tear, steps.Heal);
            AddDriver(healB, tear, steps.Heal);

            // Grab: another player takes hold of the grab bone.
            foreach (AnimatorState from in new[] { rest, springA, springB, healA, healB })
            {
                Instant(from, held).AddCondition(AnimatorConditionMode.If, 0f, grabbed);
            }
            // Pull: they stretch it out from the leg. Before the breach the fabric strains, after it it tears.
            AnimatorStateTransition startStrain = Instant(held, strainA);
            startStrain.AddCondition(AnimatorConditionMode.If, 0f, grabbed);
            startStrain.AddCondition(AnimatorConditionMode.Greater, PullingAbove, stretch);
            startStrain.AddCondition(AnimatorConditionMode.Less, Breach, tear);
            AnimatorStateTransition startTear = Instant(held, tearA);
            startTear.AddCondition(AnimatorConditionMode.If, 0f, grabbed);
            startTear.AddCondition(AnimatorConditionMode.Greater, PullingAbove, stretch);
            startTear.AddCondition(AnimatorConditionMode.Greater, JustBelowBreach, tear);
            Instant(held, rest).AddCondition(AnimatorConditionMode.IfNot, 0f, grabbed);

            LoopBetween(strainA, strainB);
            LoopBetween(tearA, tearB);
            foreach (AnimatorState pull in new[] { strainA, strainB, tearA, tearB })
            {
                // Still holding but no longer pulling: the tear waits where it is.
                AnimatorStateTransition slack = Instant(pull, held);
                slack.AddCondition(AnimatorConditionMode.If, 0f, grabbed);
                slack.AddCondition(AnimatorConditionMode.Less, HoldingBelow, stretch);
                Instant(pull, rest).AddCondition(AnimatorConditionMode.IfNot, 0f, grabbed);
            }
            foreach (AnimatorState strain in new[] { strainA, strainB })
            {
                Instant(strain, tearA).AddCondition(AnimatorConditionMode.Greater, Breach, tear);
            }
            foreach (AnimatorState tearing in new[] { tearA, tearB })
            {
                Instant(tearing, open).AddCondition(AnimatorConditionMode.Greater, TornOpen, tear);
            }
            Instant(open, rest).AddCondition(AnimatorConditionMode.IfNot, 0f, grabbed);

            // Let go before the breach: the fabric springs back at once.
            AnimatorStateTransition startSpring = Instant(rest, springA);
            startSpring.AddCondition(AnimatorConditionMode.Greater, Healed, tear);
            startSpring.AddCondition(AnimatorConditionMode.Less, Breach, tear);
            startSpring.AddCondition(AnimatorConditionMode.IfNot, 0f, grabbed);
            LoopBetween(springA, springB);
            foreach (AnimatorState spring in new[] { springA, springB })
            {
                Instant(spring, settled).AddCondition(AnimatorConditionMode.Less, Healed, tear);
            }
            // The last spring-back step can overshoot below 0; put it exactly back.
            AddSetDriver(settled, tear, 0f);
            AnimatorStateTransition backToRest = settled.AddTransition(rest);
            backToRest.hasExitTime = true;
            backToRest.exitTime = 0f;
            backToRest.duration = 0f;
            backToRest.hasFixedDuration = true;

            // Broken through: heals slowly when nobody is holding it (the last strain then springs back).
            AnimatorStateTransition startHeal = Instant(rest, healA);
            startHeal.AddCondition(AnimatorConditionMode.Greater, JustBelowBreach, tear);
            startHeal.AddCondition(AnimatorConditionMode.IfNot, 0f, grabbed);
            LoopBetween(healA, healB);
            foreach (AnimatorState heal in new[] { healA, healB })
            {
                Instant(heal, rest).AddCondition(AnimatorConditionMode.Less, Breach, tear);
            }
        }

        private static void BuildVisualLayer(AnimatorController controller, int spotCount, IReadOnlyList<string> stockingPaths)
        {
            var machine = new AnimatorStateMachine { name = "StockingTears Visual", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);
            var direct = new BlendTree { name = "StockingTears Visual", blendType = BlendTreeType.Direct, hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(direct, controller);

            var children = new List<ChildMotion>();
            for (int i = 0; i < spotCount; i++)
            {
                var tree = new BlendTree
                {
                    name = "Tear " + i,
                    blendType = BlendTreeType.Simple1D,
                    blendParameter = TearParam(i),
                    useAutomaticThresholds = false,
                    hideFlags = HideFlags.HideInHierarchy,
                };
                AssetDatabase.AddObjectToAsset(tree, controller);
                tree.children = new[]
                {
                    new ChildMotion { motion = TearClip(controller, i, 0f, stockingPaths), threshold = 0f, timeScale = 1f },
                    new ChildMotion { motion = TearClip(controller, i, 1f, stockingPaths), threshold = 1f, timeScale = 1f },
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

        private static void BuildRepairLayer(AnimatorController controller, int spotCount, string tickPath)
        {
            var machine = new AnimatorStateMachine { name = "StockingTears Repair", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(machine, controller);
            AnimationClip tick = TickClip(controller, "Repair tick", 0.1f, tickPath);
            AnimatorState idle = AddState(machine, "Idle", tick, new Vector3(300, 0));
            AnimatorState repair = AddState(machine, "Repair", tick, new Vector3(300, 120));
            machine.defaultState = idle;

            var driver = repair.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>();
            for (int i = 0; i < spotCount; i++)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Set, name = TearParam(i), value = 0f,
                });
            }
            Instant(idle, repair).AddCondition(AnimatorConditionMode.If, 0f, RepairParam);
            Instant(repair, idle).AddCondition(AnimatorConditionMode.IfNot, 0f, RepairParam);

            controller.AddLayer(new AnimatorControllerLayer { name = machine.name, stateMachine = machine, defaultWeight = 1f });
        }

        private static AnimationClip TearClip(AnimatorController controller, int spot, float value, IReadOnlyList<string> stockingPaths)
        {
            var clip = new AnimationClip { name = "Tear " + spot + " = " + value, hideFlags = HideFlags.HideInHierarchy };
            foreach (string path in stockingPaths)
            {
                var binding = EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "material._Tear" + spot);
                AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f / 60f, value));
            }
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }

        /// <summary>
        /// A clip that only sets the pace of a looping state; the property isn't used. It's bound to a real renderer so
        /// VRCFury keeps the curve (an empty clip would have no length and the loop would step every frame).
        /// </summary>
        private static AnimationClip TickClip(AnimatorController controller, string name, float seconds, string rendererPath)
        {
            var clip = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
            var binding = EditorCurveBinding.FloatCurve(rendererPath, typeof(SkinnedMeshRenderer), "material._Tick");
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, seconds, 0f));
            AssetDatabase.AddObjectToAsset(clip, controller);
            return clip;
        }

        private static void AddParameter(AnimatorController controller, string name, AnimatorControllerParameterType type, float value)
        {
            controller.AddParameter(new AnimatorControllerParameter { name = name, type = type, defaultFloat = value, defaultBool = value > 0.5f });
        }

        private static void AddDriver(AnimatorState state, string parameter, float step)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Add, name = parameter, value = step },
            };
        }

        private static void AddSetDriver(AnimatorState state, string parameter, float value)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = parameter, value = value },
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

using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>
    /// Tools ▸ AstraAva ▸ Stocking Tears Tester: in Play mode, a stand-in "other player's hand" that grabs a tear spot's
    /// PhysBone through the SDK's PhysBone manager (the same grab a VRChat hand makes, under another player's id),
    /// pulls it away from the leg and lets go, with the live tear values. The small sphere shows where the hand is.
    /// </summary>
    public sealed class StockingTearTesterWindow : EditorWindow
    {
        private const string HandName = "Stocking Tear Test Hand";
        private const float HandRadius = 0.01f;
        /// <summary>How far past the grab bone's rest position a pull takes the hand (metres).</summary>
        private const float PullDistance = 0.045f;
        private const float HandSpeed = 0.5f;          // metres per second
        private const float AutoGrabSeconds = 0.6f;
        private const float AutoPullSeconds = 7f;
        private const float ShortPullSeconds = 0.9f;
        private const float TapSeconds = 0.3f;
        private const float RepairHoldSeconds = 0.5f;

        private enum HandGoal { Parked, Grab, Pull, Manual }

        private int spot;
        private HandGoal goal = HandGoal.Parked;
        private readonly Queue<KeyValuePair<HandGoal, float>> sequence = new Queue<KeyValuePair<HandGoal, float>>();
        private double stepEndsAt;
        private double repairEndsAt = -1;
        private double lastTick;
        private GameObject hand;
        private PhysBoneManager.Grab activeGrab;
        private int activeGrabber;
        private Vector2 scroll;

        [MenuItem("Tools/AstraAva/Stocking Tears Tester")]
        public static void Open()
        {
            GetWindow<StockingTearTesterWindow>("Stocking Tear Tester").minSize = new Vector2(320, 300);
        }

        private void OnEnable()
        {
            EditorApplication.update += Tick;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            LetGo();
        }

        private void OnGUI()
        {
            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox(
                    "Press Play, then use this window. It grabs a tear spot's PhysBone as 'another player' would in VRChat " +
                    "and pulls it away from the leg.", MessageType.Info);
                if (GUILayout.Button("Enter Play mode", GUILayout.Height(28)))
                {
                    EditorApplication.isPlaying = true;
                }
                return;
            }

            Transform root = FindTears();
            if (root == null)
            {
                EditorGUILayout.HelpBox("No avatar with stocking tears is in the scene. Run Tools ▸ AstraAva ▸ Stocking Tears Installer first.", MessageType.Warning);
                return;
            }
            int spotCount = CountSpots(root.parent);
            spot = Mathf.Clamp(spot, 0, Mathf.Max(spotCount - 1, 0));

            EditorGUILayout.LabelField("Avatar", root.parent.name);
            spot = EditorGUILayout.IntSlider(new GUIContent("Tear spot", SpotHint(spot)), spot, 0, spotCount - 1);
            EditorGUILayout.LabelField(" ", SpotHint(spot), EditorStyles.miniLabel);

            EditorGUILayout.Space();
            if (GUILayout.Button("Grab and pull (tears it open)", GUILayout.Height(28)))
            {
                Run(new KeyValuePair<HandGoal, float>(HandGoal.Grab, AutoGrabSeconds),
                    new KeyValuePair<HandGoal, float>(HandGoal.Pull, AutoPullSeconds),
                    new KeyValuePair<HandGoal, float>(HandGoal.Parked, 0f));
            }
            if (GUILayout.Button(new GUIContent("Pull briefly, then let go", "Lets go before the fabric breaks: it should spring back.")))
            {
                Run(new KeyValuePair<HandGoal, float>(HandGoal.Grab, AutoGrabSeconds),
                    new KeyValuePair<HandGoal, float>(HandGoal.Pull, ShortPullSeconds),
                    new KeyValuePair<HandGoal, float>(HandGoal.Parked, 0f));
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Grab"))
                {
                    Run(new KeyValuePair<HandGoal, float>(HandGoal.Grab, 0f));
                }
                if (GUILayout.Button("Pull away"))
                {
                    Run(new KeyValuePair<HandGoal, float>(HandGoal.Pull, 0f));
                }
                if (GUILayout.Button("Let go"))
                {
                    Run(new KeyValuePair<HandGoal, float>(HandGoal.Parked, 0f));
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Quick tap", "Touch and leave: should not tear.")))
                {
                    Run(new KeyValuePair<HandGoal, float>(HandGoal.Grab, TapSeconds), new KeyValuePair<HandGoal, float>(HandGoal.Parked, 0f));
                }
                if (GUILayout.Button(new GUIContent("Move it myself", "Keeps hold of the spot and stops steering the hand: drag the hand sphere in the Scene view and the fabric follows.")))
                {
                    Run(new KeyValuePair<HandGoal, float>(HandGoal.Manual, 0f));
                    Selection.activeGameObject = EnsureHand();
                }
            }
            if (GUILayout.Button("Repair stockings (menu button)"))
            {
                repairEndsAt = EditorApplication.timeSinceStartup + RepairHoldSeconds;
                SetBool(root.parent.gameObject, StockingTearAnimator.RepairParam, true);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Hand: " + goal + (activeGrab != null ? " (holding)" : "") + (goal == HandGoal.Manual ? " (drag it in the Scene view)" : ""), EditorStyles.boldLabel);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            for (int i = 0; i < spotCount; i++)
            {
                float tear = GetFloat(root.parent.gameObject, StockingTearAnimator.TearParam(i));
                float stretch = GetFloat(root.parent.gameObject, StockingTearAnimator.StretchParam(i));
                Rect row = EditorGUILayout.GetControlRect();
                EditorGUI.ProgressBar(row, tear, "Spot " + i + "  torn " + Mathf.RoundToInt(tear * 100f) + "%" +
                    (stretch > 0.001f ? "   stretch " + stretch.ToString("0.00") : ""));
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.HelpBox(
                "Grab = holding the spot's PhysBone. Pull = holding it stretched out from the leg (stretch above 0.12). " +
                "Up to 30% the fabric only stretches and springs back if you let go; past 30% it has broken through, " +
                "strands snap one by one, and it heals slowly once let go. Grabbing with the mouse in the Game view doesn't " +
                "work here: the SDK grabs as the avatar's own player, and only other players may grab these.", MessageType.None);
        }

        private void Run(params KeyValuePair<HandGoal, float>[] steps)
        {
            sequence.Clear();
            foreach (KeyValuePair<HandGoal, float> step in steps)
            {
                sequence.Enqueue(step);
            }
            NextStep();
        }

        private void NextStep()
        {
            if (sequence.Count == 0)
            {
                return;
            }
            KeyValuePair<HandGoal, float> step = sequence.Dequeue();
            goal = step.Key;
            stepEndsAt = step.Value > 0f ? EditorApplication.timeSinceStartup + step.Value : double.MaxValue;
        }

        private void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            float deltaSeconds = Mathf.Min((float)(now - lastTick), 0.1f);
            lastTick = now;
            if (!EditorApplication.isPlaying)
            {
                hand = null;
                activeGrab = null;
                goal = HandGoal.Parked;
                sequence.Clear();
                return;
            }
            Transform root = FindTears();
            if (root == null)
            {
                return;
            }
            if (repairEndsAt > 0 && EditorApplication.timeSinceStartup > repairEndsAt)
            {
                repairEndsAt = -1;
                SetBool(root.parent.gameObject, StockingTearAnimator.RepairParam, false);
            }
            if (EditorApplication.timeSinceStartup > stepEndsAt)
            {
                stepEndsAt = double.MaxValue;
                NextStep();
            }

            VRCPhysBoneBase physBone = SpotPhysBone(root.parent, spot, out Vector3 tipRest, out Vector3 outward);
            if (goal == HandGoal.Parked || physBone == null)
            {
                LetGo();
                if (hand != null)
                {
                    hand.SetActive(false);
                }
                Repaint();
                return;
            }

            GameObject testHand = EnsureHand();
            testHand.SetActive(true);
            Transform t = testHand.transform;
            if (activeGrab == null)
            {
                t.position = tipRest;
                TakeHold(physBone);
            }
            if (goal != HandGoal.Manual)
            {
                Vector3 target = goal == HandGoal.Pull ? tipRest + outward * PullDistance : tipRest;
                t.position = Vector3.MoveTowards(t.position, target, HandSpeed * deltaSeconds);
            }
            if (activeGrab != null)
            {
                // As the SDK's own mouse grab does it: the hand position plus the grab's offset to the bone.
                activeGrab.GlobalPosition = t.position + activeGrab.LocalOffset;
            }
            Repaint();
        }

        /// <summary>Grabs the spot's tip bone as a player other than the avatar's own (the grab bones only allow others).</summary>
        private void TakeHold(VRCPhysBoneBase physBone)
        {
            PhysBoneManager manager = PhysBoneManager.Inst;
            if (manager == null)
            {
                return;
            }
            int owner = physBone.GetPlayerId();
            int grabber = owner + 1;
            while (!physBone.IsGrabAllowed(grabber) && grabber < owner + 16)
            {
                grabber++;
            }
            // A grab holds a bone segment by its far end: segment 0 runs from the root on the leg to the tip, which
            // then follows the hand. (Grabbing the tip itself, the chain's end, moves nothing.)
            activeGrab = manager.AttemptGrab(grabber, physBone.chainId, 0);
            activeGrabber = grabber;
        }

        private void LetGo()
        {
            if (activeGrab != null && PhysBoneManager.Inst != null)
            {
                PhysBoneManager.Inst.ReleaseGrab(activeGrab, false, activeGrabber);
            }
            activeGrab = null;
        }

        private GameObject EnsureHand()
        {
            if (hand != null)
            {
                return hand;
            }
            hand = GameObject.Find(HandName);
            if (hand != null)
            {
                return hand;
            }
            hand = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            hand.name = HandName;
            DestroyImmediate(hand.GetComponent<Collider>());
            hand.transform.localScale = Vector3.one * HandRadius * 2f;
            return hand;
        }

        /// <summary>The avatar the player controls (not the emulator's mirror or shadow copies).</summary>
        private static Transform FindTears()
        {
            foreach (Transform t in Object.FindObjectsOfType<Transform>())
            {
                if (t.name != StockingTearInstaller.RootName || t.parent == null)
                {
                    continue;
                }
                string avatar = t.parent.name;
                if (!avatar.Contains("(MirrorReflection)") && !avatar.Contains("(ShadowClone)"))
                {
                    return t;
                }
            }
            return null;
        }

        private static int CountSpots(Transform avatar)
        {
            int n = 0;
            while (StockingTearGrabBones.FindRoot(avatar, n) != null)
            {
                n++;
            }
            return n;
        }

        private static string SpotHint(int index)
        {
            int perLeg = StockingTearSpots.SpotsPerLeg;
            string leg = index < perLeg ? "left leg" : "right leg";
            int local = index % perLeg;
            string[] heights = { "upper thigh", "lower thigh / knee", "shin" };
            return leg + ", " + heights[Mathf.Min(local / 2, 2)] + ", " + (local % 2 == 0 ? "front" : "outer side");
        }

        /// <summary>A spot's grab PhysBone, where its tip rests now, and the direction away from the leg.</summary>
        private static VRCPhysBoneBase SpotPhysBone(Transform avatar, int index, out Vector3 tipRest, out Vector3 outward)
        {
            tipRest = Vector3.zero;
            outward = Vector3.forward;
            Transform root = StockingTearGrabBones.FindRoot(avatar, index);
            if (root == null)
            {
                return null;
            }
            // The root sits on the leg with its up axis out of it; the tip rests a bone length out along that.
            outward = root.up;
            tipRest = root.position + outward * StockingTearGrabBones.TipLength;
            return root.GetComponent<VRCPhysBoneBase>();
        }

        // The Avatars 3.0 Emulator keeps parameter values in LyumaAv3Runtime.Floats / .Bools (name, value).
        private static IList RuntimeList(GameObject avatar, string field)
        {
            foreach (MonoBehaviour behaviour in avatar.GetComponents<MonoBehaviour>())
            {
                if (behaviour != null && behaviour.GetType().Name == "LyumaAv3Runtime")
                {
                    return behaviour.GetType().GetField(field)?.GetValue(behaviour) as IList;
                }
            }
            return null;
        }

        private static object FindEntry(IList list, string name, out FieldInfo valueField)
        {
            valueField = null;
            if (list == null)
            {
                return null;
            }
            foreach (object entry in list)
            {
                if ((string)entry.GetType().GetField("name")?.GetValue(entry) == name)
                {
                    valueField = entry.GetType().GetField("value");
                    return entry;
                }
            }
            return null;
        }

        private static float GetFloat(GameObject avatar, string name)
        {
            object entry = FindEntry(RuntimeList(avatar, "Floats"), name, out FieldInfo value);
            return entry != null && value != null ? (float)value.GetValue(entry) : 0f;
        }

        private static void SetBool(GameObject avatar, string name, bool on)
        {
            object entry = FindEntry(RuntimeList(avatar, "Bools"), name, out FieldInfo value);
            value?.SetValue(entry, on);
        }
    }
}

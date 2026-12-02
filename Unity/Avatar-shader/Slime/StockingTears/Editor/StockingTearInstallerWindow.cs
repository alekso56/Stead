using UnityEditor;
using UnityEngine;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>Tools ▸ AstraAva ▸ Stocking Tears Installer.</summary>
    public sealed class StockingTearInstallerWindow : EditorWindow
    {
        private static readonly string[] StockingHints = { "tight", "stocking", "thigh", "pantyhose" };

        [SerializeField] private GameObject avatarRoot;
        [SerializeField] private SkinnedMeshRenderer leftStocking;
        [SerializeField] private SkinnedMeshRenderer rightStocking;
        [SerializeField] private StockingTearTiming timing = StockingTearTiming.Default;

        private string status;
        private MessageType statusType = MessageType.None;

        [MenuItem("Tools/AstraAva/Stocking Tears Installer")]
        public static void Open()
        {
            var window = GetWindow<StockingTearInstallerWindow>("Stocking Tears");
            window.minSize = new Vector2(340, 260);
            if (Selection.activeGameObject != null)
            {
                window.SetAvatar(Selection.activeGameObject.transform.root.gameObject);
            }
        }

        private void OnEnable()
        {
            // Windows saved before the breach timing existed come back with zeros.
            if (timing.secondsToBreach <= 0f || timing.secondsToTear <= 0f)
            {
                timing = StockingTearTiming.Default;
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField(
                "Other players grab a stocking and pull their hand away to tear it. Tears grow into holes with runs, " +
                "are synced to everyone, and slowly heal.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();

            EditorGUI.BeginChangeCheck();
            var newRoot = (GameObject)EditorGUILayout.ObjectField("Avatar", avatarRoot, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                SetAvatar(newRoot != null ? newRoot.transform.root.gameObject : null);
            }
            leftStocking = (SkinnedMeshRenderer)EditorGUILayout.ObjectField("Left stocking", leftStocking, typeof(SkinnedMeshRenderer), true);
            rightStocking = (SkinnedMeshRenderer)EditorGUILayout.ObjectField("Right stocking", rightStocking, typeof(SkinnedMeshRenderer), true);
            EditorGUILayout.LabelField(leftStocking != null && leftStocking == rightStocking
                ? "One mesh for both legs: each leg gets its own tear spots on its half."
                : "Tights that are one mesh over both legs: put the same mesh in both slots.", EditorStyles.wordWrappedMiniLabel);
            timing.secondsToBreach = EditorGUILayout.Slider(
                new GUIContent("Seconds it holds before breaking", "How long the fabric stretches under a pull before it breaks through. Letting go sooner makes it spring back."),
                timing.secondsToBreach, 0.3f, 6f);
            timing.secondsToTear = EditorGUILayout.Slider(
                new GUIContent("Seconds for the strands to give", "How long, after breaking through, until the last strand across the hole snaps."),
                timing.secondsToTear, 0.5f, 15f);
            timing.secondsToHeal = EditorGUILayout.Slider(
                new GUIContent("Seconds to heal", "How long a fully torn spot takes to close again."), timing.secondsToHeal, 10f, 900f);

            EditorGUILayout.Space();
            bool ready = avatarRoot != null && leftStocking != null && rightStocking != null;
            bool installed = StockingTearInstaller.FindInstalled(avatarRoot) != null;
            using (new EditorGUI.DisabledScope(!ready))
            {
                if (GUILayout.Button(installed ? "Reinstall stocking tears" : "Install stocking tears", GUILayout.Height(28)))
                {
                    Show(StockingTearInstaller.Install(avatarRoot, leftStocking, rightStocking, timing));
                }
            }
            using (new EditorGUI.DisabledScope(avatarRoot == null))
            {
                if (GUILayout.Button("Remove stocking tears"))
                {
                    Show(StockingTearInstaller.Remove(avatarRoot));
                }
            }
            if (!string.IsNullOrEmpty(status))
            {
                EditorGUILayout.HelpBox(status, statusType);
            }
        }

        private void SetAvatar(GameObject root)
        {
            avatarRoot = root;
            status = null;
            leftStocking = null;
            rightStocking = null;
            if (root == null)
            {
                return;
            }
            foreach (SkinnedMeshRenderer candidate in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                string name = candidate.name.ToLowerInvariant();
                bool looksLikeStocking = false;
                foreach (string hint in StockingHints)
                {
                    looksLikeStocking |= name.Contains(hint);
                }
                if (!looksLikeStocking)
                {
                    continue;
                }
                // Avatar space +X is her right. Tights that are one mesh over both legs go in both slots.
                float centreX = root.transform.InverseTransformPoint(candidate.bounds.center).x;
                bool bothLegs = candidate.bounds.extents.x > Mathf.Abs(centreX) + 0.05f;
                bool onRight = centreX > 0f;
                if (bothLegs)
                {
                    if (leftStocking == null && rightStocking == null)
                    {
                        leftStocking = candidate;
                        rightStocking = candidate;
                    }
                }
                else if (onRight && rightStocking == null)
                {
                    rightStocking = candidate;
                }
                else if (!onRight && leftStocking == null)
                {
                    leftStocking = candidate;
                }
            }
        }

        private void Show(StockingTearResult result)
        {
            status = result.Message;
            statusType = result.Succeeded ? MessageType.Info : MessageType.Error;
            if (result.Succeeded && result.Root != null)
            {
                EditorGUIUtility.PingObject(result.Root);
            }
        }
    }
}

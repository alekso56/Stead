using UnityEditor;
using UnityEngine;

namespace AstraAva.SlimeLiquid.Editor
{
    /// <summary>Tools ▸ AstraAva ▸ Slime Liquid Installer.</summary>
    public sealed class SlimeLiquidInstallerWindow : EditorWindow
    {
        [SerializeField] private GameObject avatarRoot;
        [SerializeField] private SkinnedMeshRenderer body;
        [SerializeField] private SlimeLiquidTiming timing = SlimeLiquidTiming.Default;
        [SerializeField] private StrawSide strawSide = StrawSide.Left;

        private string status;
        private MessageType statusType = MessageType.None;

        [MenuItem("Tools/AstraAva/Slime Liquid Installer")]
        public static void Open()
        {
            var window = GetWindow<SlimeLiquidInstallerWindow>("Slime Liquid");
            window.minSize = new Vector2(340, 260);
            if (Selection.activeGameObject != null)
            {
                window.SetAvatar(Selection.activeGameObject.transform.root.gameObject);
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField(
                "Fills the slime body with liquid. Other players drink through a straw on the shoulder; " +
                "it refills on its own.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();

            EditorGUI.BeginChangeCheck();
            var newRoot = (GameObject)EditorGUILayout.ObjectField("Avatar", avatarRoot, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                SetAvatar(newRoot != null ? newRoot.transform.root.gameObject : null);
            }
            body = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                new GUIContent("Body", "The slime body mesh the liquid fills."), body, typeof(SkinnedMeshRenderer), true);

            strawSide = (StrawSide)EditorGUILayout.EnumPopup(
                new GUIContent("Straw shoulder", "Which shoulder the straw comes out of."), strawSide);
            timing.secondsToEmpty = EditorGUILayout.Slider(
                new GUIContent("Seconds to drink empty", "Continuous drinking time from full to empty."), timing.secondsToEmpty, 3f, 120f);
            timing.secondsToRefill = EditorGUILayout.Slider(
                new GUIContent("Seconds to refill", "Time from empty to full when nobody is drinking."), timing.secondsToRefill, 5f, 600f);

            EditorGUILayout.Space();
            bool ready = avatarRoot != null && body != null;
            bool installed = SlimeLiquidInstaller.FindInstalled(avatarRoot) != null;
            using (new EditorGUI.DisabledScope(!ready))
            {
                if (GUILayout.Button(installed ? "Reinstall slime liquid" : "Install slime liquid", GUILayout.Height(28)))
                {
                    Show(SlimeLiquidInstaller.Install(avatarRoot, body, timing, strawSide));
                }
            }
            using (new EditorGUI.DisabledScope(!installed))
            {
                if (GUILayout.Button("Remove slime liquid"))
                {
                    Show(SlimeLiquidInstaller.Remove(avatarRoot));
                }
            }
            if (!string.IsNullOrEmpty(status))
            {
                EditorGUILayout.HelpBox(status, statusType);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(
                "Colour, glow and slosh are on the generated SlimeLiquid material. " +
                "The drink/refill logic is merged in by VRCFury when the avatar is built (Play mode or upload).",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void SetAvatar(GameObject root)
        {
            avatarRoot = root;
            status = null;
            body = null;
            if (root == null)
            {
                return;
            }
            foreach (SkinnedMeshRenderer candidate in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                bool looksLikeBody = candidate.name.ToLowerInvariant().Contains("body") && candidate.sharedMesh != null;
                if (looksLikeBody && (body == null || candidate.sharedMesh.vertexCount > body.sharedMesh.vertexCount))
                {
                    body = candidate;
                }
            }
        }

        private void Show(SlimeLiquidResult result)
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

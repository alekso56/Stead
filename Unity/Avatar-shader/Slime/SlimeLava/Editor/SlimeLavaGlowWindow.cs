using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AstraAva.SlimeLava.Editor
{
    /// <summary>Tools ▸ AstraAva ▸ Slime Lava Glow Slider.</summary>
    public sealed class SlimeLavaGlowWindow : EditorWindow
    {
        [SerializeField] private GameObject avatarRoot;
        [SerializeField] private List<Renderer> renderers = new List<Renderer>();
        [SerializeField] private float maxGlow = 2f;

        private SerializedObject serialized;
        private string status;

        [MenuItem("Tools/AstraAva/Slime Lava Glow Slider")]
        private static void Open()
        {
            var window = GetWindow<SlimeLavaGlowWindow>("Slime Lava Glow");
            if (Selection.activeGameObject != null)
            {
                window.SetAvatar(Selection.activeGameObject.transform.root.gameObject);
            }
        }

        private void OnEnable()
        {
            serialized = new SerializedObject(this);
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField(
                "Adds a radial slider to the avatar's menu that sets how brightly the slime's lava lamp glows. Saved and synced.",
                EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();

            EditorGUI.BeginChangeCheck();
            var newRoot = (GameObject)EditorGUILayout.ObjectField("Avatar", avatarRoot, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                SetAvatar(newRoot != null ? newRoot.transform.root.gameObject : null);
            }

            serialized.Update();
            EditorGUILayout.PropertyField(serialized.FindProperty("renderers"),
                new GUIContent("Slime renderers", "Renderers with the lava lamp on (filled in from the avatar)."), true);
            serialized.ApplyModifiedProperties();
            maxGlow = EditorGUILayout.Slider(new GUIContent("Glow at full slider", "The glow at the right end of the slider; the left end is none."),
                maxGlow, 0.1f, SlimeLavaGlowControl.ShaderMaxGlow);
            EditorGUILayout.LabelField("Glow now: " + SlimeLavaGlowControl.CurrentGlow(renderers).ToString("0.##"), EditorStyles.miniLabel);

            EditorGUILayout.Space();
            bool installed = SlimeLavaGlowControl.FindInstalled(avatarRoot) != null;
            using (new EditorGUI.DisabledScope(avatarRoot == null || renderers.Count == 0))
            {
                if (GUILayout.Button(installed ? "Update glow slider" : "Add glow slider", GUILayout.Height(28)))
                {
                    status = SlimeLavaGlowControl.Add(avatarRoot, renderers, maxGlow);
                }
            }
            using (new EditorGUI.DisabledScope(!installed))
            {
                if (GUILayout.Button("Remove glow slider"))
                {
                    status = SlimeLavaGlowControl.Remove(avatarRoot) ? "Removed the glow slider." : "There's no glow slider on this avatar.";
                }
            }
            if (!string.IsNullOrEmpty(status))
            {
                EditorGUILayout.HelpBox(status, MessageType.Info);
            }
        }

        private void SetAvatar(GameObject root)
        {
            avatarRoot = root;
            renderers = SlimeLavaGlowControl.FindLavaRenderers(root);
            status = null;
            if (serialized != null)
            {
                serialized.Update();
            }
        }
    }
}

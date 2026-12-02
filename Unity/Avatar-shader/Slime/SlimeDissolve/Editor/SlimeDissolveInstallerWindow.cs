using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AstraAva.SlimeDissolve.Editor
{
    public sealed class SlimeDissolveInstallerWindow : EditorWindow
    {
        [SerializeField] private GameObject avatarRoot;
        [SerializeField] private List<Renderer> bodies = new List<Renderer>();
        [SerializeField] private List<Renderer> props = new List<Renderer>();
        [SerializeField] private SlimeDissolveSettings settings = SlimeDissolveSettings.Default;

        private SerializedObject serialized;
        private Vector2 scroll;
        private string status;
        private MessageType statusType;

        [MenuItem("Tools/AstraAva/Slime Dissolve Installer")]
        private static void Open()
        {
            GetWindow<SlimeDissolveInstallerWindow>("Slime Dissolve");
        }

        private void OnEnable()
        {
            serialized = new SerializedObject(this);
            if (settings.secondsToDigest <= 0f)
            {
                settings = SlimeDissolveSettings.Default;
            }
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField(
                "Props on your avatar dissolve where they are inside your slime body, with a glowing edge. Kept inside, they are " +
                "digested away completely and stay gone until you restore them from the menu.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();

            EditorGUI.BeginChangeCheck();
            var newRoot = (GameObject)EditorGUILayout.ObjectField("Avatar", avatarRoot, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                avatarRoot = newRoot != null ? newRoot.transform.root.gameObject : null;
                bodies = SlimeDissolveInstaller.GuessBodies(avatarRoot);
                props = SlimeDissolveInstaller.PropsInContainer(avatarRoot);
                status = null;
                serialized.Update();
            }

            serialized.Update();
            EditorGUILayout.PropertyField(serialized.FindProperty("bodies"), new GUIContent("Slime body", "The meshes that make up the slime body (the body and the head)."), true);
            EditorGUILayout.PropertyField(serialized.FindProperty("props"), new GUIContent("Props", "Things on the avatar that dissolve in the slime (at most " + SlimeDissolveInstaller.MaxProps + ")."), true);
            serialized.ApplyModifiedProperties();
            using (new EditorGUI.DisabledScope(avatarRoot == null))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("Make '" + SlimeDissolveInstaller.PropsContainerName + "' object",
                    "An empty object at the avatar's root: put props under it and they are picked up here.")))
                {
                    EditorGUIUtility.PingObject(SlimeDissolveInstaller.EnsurePropsContainer(avatarRoot));
                }
                if (GUILayout.Button(new GUIContent("Take props from it", "Fills the list with every mesh under the '" + SlimeDissolveInstaller.PropsContainerName + "' object.")))
                {
                    props = SlimeDissolveInstaller.PropsInContainer(avatarRoot);
                    serialized.Update();
                }
                EditorGUILayout.EndHorizontal();
            }

            settings.secondsToDigest = EditorGUILayout.Slider(
                new GUIContent("Seconds to digest", "How long a prop has to stay inside to dissolve away completely."), settings.secondsToDigest, 1f, 60f);
            settings.surfaceBite = EditorGUILayout.Slider(
                new GUIContent("Eaten away at once", "How much of the part inside the slime is gone as soon as it goes in."), settings.surfaceBite, 0f, 0.9f);
            settings.edgeColor = EditorGUILayout.ColorField(new GUIContent("Edge glow"), settings.edgeColor, true, false, true);
            settings.fewestMaterials = EditorGUILayout.ToggleLeft(new GUIContent("Fewest material slots (lilToon props: 2)",
                "Each lilToon prop's materials are merged into one look plus a depth slot. Other parts keep their colour but take " +
                "the main material's shading, and the part inside the slime is hidden instead of shown tinted. Off: every " +
                "material is kept as it is, drawn twice (outside and inside), plus the depth slot."), settings.fewestMaterials);

            EditorGUILayout.Space();
            bool ready = avatarRoot != null && bodies.Exists(b => b != null) && props.Exists(p => p != null);
            bool installed = SlimeDissolveInstaller.FindInstalled(avatarRoot) != null;
            using (new EditorGUI.DisabledScope(!ready))
            {
                if (GUILayout.Button(installed ? "Reinstall Slime Dissolve" : "Install Slime Dissolve", GUILayout.Height(28)))
                {
                    Show(SlimeDissolveInstaller.Install(avatarRoot, bodies, props, settings));
                }
            }
            using (new EditorGUI.DisabledScope(avatarRoot == null))
            {
                if (GUILayout.Button("Remove Slime Dissolve"))
                {
                    Show(SlimeDissolveInstaller.Remove(avatarRoot));
                }
            }
            if (!string.IsNullOrEmpty(status))
            {
                EditorGUILayout.HelpBox(status, statusType);
            }
            EditorGUILayout.EndScrollView();
        }

        private void Show(SlimeDissolveResult result)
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

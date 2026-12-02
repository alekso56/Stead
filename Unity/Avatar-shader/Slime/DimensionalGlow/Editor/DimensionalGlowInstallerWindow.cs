using UnityEditor;
using UnityEngine;

namespace AstraAva.DimensionalGlow.Editor
{
    /// <summary>Tools ▸ AstraAva ▸ Dimensional Glow Installer.</summary>
    public sealed class DimensionalGlowInstallerWindow : EditorWindow
    {
        private static readonly string[] GarmentNameHints = { "camisole", "shirt", "top", "tank", "bra", "crop", "tube" };
        private const float MetresToCentimetres = 100f;

        [SerializeField] private GameObject avatarRoot;
        [SerializeField] private SkinnedMeshRenderer body;
        [SerializeField] private SkinnedMeshRenderer garment;
        [SerializeField] private Material material;
        [SerializeField] private UnderHemGlowSettings settings = UnderHemGlowSettings.Default;
        [SerializeField] private bool showShape;
        [SerializeField] private bool followBodyShapeAnimations = true;
        [SerializeField] private bool positionSlider = true;

        private string status;
        private MessageType statusType = MessageType.None;

        [MenuItem("Tools/AstraAva/Dimensional Glow Installer")]
        public static void Open()
        {
            var window = GetWindow<DimensionalGlowInstallerWindow>("Dimensional Glow");
            window.minSize = new Vector2(340, 300);
            if (Selection.activeGameObject != null)
            {
                window.SetAvatar(Selection.activeGameObject.transform.root.gameObject);
            }
        }

        private void OnEnable()
        {
            if (material == null)
            {
                material = AssetDatabase.LoadAssetAtPath<Material>(DimensionalGlowInstaller.DefaultMaterialPath);
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Glow that spills out from under a top's hem.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();

            EditorGUI.BeginChangeCheck();
            var newRoot = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Avatar", "The avatar's root object in the scene."), avatarRoot, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                SetAvatar(newRoot != null ? newRoot.transform.root.gameObject : null);
            }

            body = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                new GUIContent("Body", "The skin mesh the light falls on."), body, typeof(SkinnedMeshRenderer), true);
            garment = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                new GUIContent("Top", "The garment whose bottom edge the light spills out from."), garment, typeof(SkinnedMeshRenderer), true);
            material = (Material)EditorGUILayout.ObjectField(
                new GUIContent("Material", "Usually DimensionalGlow.mat. Brightness and colours are set on it."), material, typeof(Material), false);

            bool vrcFury = VrcFuryBlendshapeLink.IsVrcFuryInstalled;
            using (new EditorGUI.DisabledScope(!vrcFury))
            {
                followBodyShapeAnimations = EditorGUILayout.ToggleLeft(
                    new GUIContent("Follow body shape-key animations (VRCFury)",
                        "Adds a VRCFury Blendshape Link, so animations that change the body's shape keys " +
                        "(breast size, waist, ...) change the glow the same way."),
                    followBodyShapeAnimations && vrcFury);
                positionSlider = EditorGUILayout.ToggleLeft(
                    new GUIContent("Menu slider for the glow position (VRCFury)",
                        "Adds Dimensional Glow ▸ Glow position to the avatar's menu: a radial slider that moves the glow " +
                        "forward toward the hem or back away from it. Saved and synced (8 bits)."),
                    positionSlider && vrcFury);
            }
            if (!vrcFury)
            {
                EditorGUILayout.HelpBox(
                    "VRCFury isn't installed. Bone and avatar scaling still work; for shape-key animations, " +
                    "add the same changes for DimensionalGlow to those animations.", MessageType.None);
            }

            showShape = EditorGUILayout.Foldout(showShape, "Shape", true);
            if (showShape)
            {
                EditorGUI.indentLevel++;
                settings.belowHem = CentimetreSlider("Reach below hem (cm)", settings.belowHem, 1f, 15f);
                settings.aboveHem = CentimetreSlider("Reach under the top (cm)", settings.aboveHem, 0f, 10f);
                settings.surfaceOffset = CentimetreSlider("Lift off the skin (cm)", settings.surfaceOffset, 0.05f, 1f);
                settings.fullyOpenGap = CentimetreSlider("Gap for full brightness (cm)", settings.fullyOpenGap, 0.5f, 8f);
                if (GUILayout.Button("Reset shape", GUILayout.Width(110)))
                {
                    settings = UnderHemGlowSettings.Default;
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            bool ready = avatarRoot != null && body != null && garment != null && material != null;
            bool installed = DimensionalGlowInstaller.FindInstalledGlow(body) != null;
            if (!ready)
            {
                EditorGUILayout.HelpBox("Choose the avatar, its body mesh, the top, and the material.", MessageType.Info);
            }

            using (new EditorGUI.DisabledScope(!ready))
            {
                if (GUILayout.Button(installed ? "Update glow" : "Install glow", GUILayout.Height(28)))
                {
                    GlowInstallResult result = DimensionalGlowInstaller.Install(
                        avatarRoot, body, garment, material, settings, followBodyShapeAnimations && VrcFuryBlendshapeLink.IsVrcFuryInstalled);
                    if (result.Succeeded && positionSlider && VrcFuryBlendshapeLink.IsVrcFuryInstalled)
                    {
                        result = GlowInstallResult.Done(result.Message + " " + DimensionalGlowPositionControl.Add(avatarRoot, result.Renderer), result.Renderer);
                    }
                    ShowResult(result);
                }
            }
            using (new EditorGUI.DisabledScope(!installed || avatarRoot == null))
            {
                if (GUILayout.Button("Add position slider to the installed glow"))
                {
                    SkinnedMeshRenderer glow = DimensionalGlowInstaller.FindInstalledGlow(body);
                    ShowResult(GlowInstallResult.Done(DimensionalGlowPositionControl.Add(avatarRoot, glow), glow));
                }
            }
            using (new EditorGUI.DisabledScope(!installed))
            {
                if (GUILayout.Button("Remove glow"))
                {
                    ShowResult(DimensionalGlowInstaller.Remove(body));
                }
            }

            if (!string.IsNullOrEmpty(status))
            {
                EditorGUILayout.HelpBox(status, statusType);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(
                "Re-run Update after changing the top or the avatar's pose. Bone and avatar scaling always " +
                "carry over; body shape-key animations carry over through the VRCFury link when the avatar is built.",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void SetAvatar(GameObject root)
        {
            avatarRoot = root;
            status = null;
            if (root == null)
            {
                return;
            }
            body = FindBody(root);
            garment = FindGarment(root);
        }

        /// <summary>The largest active skinned mesh with "body" in its name.</summary>
        private static SkinnedMeshRenderer FindBody(GameObject root)
        {
            SkinnedMeshRenderer best = null;
            foreach (SkinnedMeshRenderer candidate in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                bool looksLikeBody = candidate.name.ToLowerInvariant().Contains("body") && candidate.name != DimensionalGlowInstaller.GlowObjectName;
                if (!looksLikeBody || candidate.sharedMesh == null)
                {
                    continue;
                }
                if (best == null || candidate.sharedMesh.vertexCount > best.sharedMesh.vertexCount)
                {
                    best = candidate;
                }
            }
            return best;
        }

        /// <summary>The first active skinned mesh whose name suggests a top.</summary>
        private static SkinnedMeshRenderer FindGarment(GameObject root)
        {
            foreach (SkinnedMeshRenderer candidate in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                string name = candidate.name.ToLowerInvariant();
                foreach (string hint in GarmentNameHints)
                {
                    if (name.Contains(hint))
                    {
                        return candidate;
                    }
                }
            }
            return null;
        }

        private static float CentimetreSlider(string label, float metres, float minCm, float maxCm)
        {
            return EditorGUILayout.Slider(label, metres * MetresToCentimetres, minCm, maxCm) / MetresToCentimetres;
        }

        private void ShowResult(GlowInstallResult result)
        {
            status = result.Message;
            statusType = result.Succeeded ? MessageType.Info : MessageType.Error;
            if (result.Succeeded && result.Renderer != null)
            {
                EditorGUIUtility.PingObject(result.Renderer.gameObject);
            }
        }
    }
}

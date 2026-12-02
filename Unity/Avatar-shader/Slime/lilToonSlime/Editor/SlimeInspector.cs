#if UNITY_EDITOR
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace lilToonSlime
{
    public class SlimeInspector : lilToon.lilToonInspector
    {
        private static bool isShowSlime = true;

        private MaterialProperty slimeEnabled;
        private MaterialProperty coreColor;
        private MaterialProperty edgeColor;
        private MaterialProperty coreAlpha;
        private MaterialProperty edgeAlpha;
        private MaterialProperty falloff;
        private MaterialProperty matcap;
        private MaterialProperty matcapAmount;
        private MaterialProperty wobbleAmount;
        private MaterialProperty wobbleScale;
        private MaterialProperty wobbleSpeed;
        private MaterialProperty bubbleAmount;
        private MaterialProperty bubbleColor;
        private MaterialProperty bubbleScale;
        private MaterialProperty bubbleDensity;
        private MaterialProperty bubbleSpeed;
        private MaterialProperty bubbleSway;
        private MaterialProperty inside;
        private MaterialProperty insideDepth;
        private MaterialProperty bubbleGlint;
        private MaterialProperty bubbleGlintSize;
        private MaterialProperty translucency;
        private MaterialProperty translucencyColor;
        private MaterialProperty translucencySpread;
        private MaterialProperty lavaAmount;
        private MaterialProperty lavaColor;
        private MaterialProperty lavaScale;
        private MaterialProperty lavaFill;
        private MaterialProperty lavaSpeed;
        private MaterialProperty lavaGlow;
        private MaterialProperty lavaAudioLink;
        private MaterialProperty lavaAudioBand;

        protected override void LoadCustomProperties(MaterialProperty[] props, Material material)
        {
            isCustomShader = true;
            allProps = props;
            isShowRenderMode = false;
            slimeEnabled = FindProperty("_SlimeEnabled", props);
            coreColor = FindProperty("_SlimeCoreColor", props);
            edgeColor = FindProperty("_SlimeEdgeColor", props);
            coreAlpha = FindProperty("_SlimeCoreAlpha", props);
            edgeAlpha = FindProperty("_SlimeEdgeAlpha", props);
            falloff = FindProperty("_SlimeFalloff", props);
            matcap = FindProperty("_SlimeMatcap", props);
            matcapAmount = FindProperty("_SlimeMatcapAmount", props);
            wobbleAmount = FindProperty("_SlimeWobbleAmount", props);
            wobbleScale = FindProperty("_SlimeWobbleScale", props);
            wobbleSpeed = FindProperty("_SlimeWobbleSpeed", props);
            bubbleAmount = FindProperty("_SlimeBubbleAmount", props);
            bubbleColor = FindProperty("_SlimeBubbleColor", props);
            bubbleScale = FindProperty("_SlimeBubbleScale", props);
            bubbleDensity = FindProperty("_SlimeBubbleDensity", props);
            bubbleSpeed = FindProperty("_SlimeBubbleSpeed", props);
            bubbleSway = FindProperty("_SlimeBubbleSway", props);
            inside = FindProperty("_SlimeInside", props);
            insideDepth = FindProperty("_SlimeInsideDepth", props);
            bubbleGlint = FindProperty("_SlimeBubbleGlint", props);
            bubbleGlintSize = FindProperty("_SlimeBubbleGlintSize", props);
            translucency = FindProperty("_SlimeTranslucency", props);
            translucencyColor = FindProperty("_SlimeTranslucencyColor", props);
            translucencySpread = FindProperty("_SlimeTranslucencySpread", props);
            lavaAmount = FindProperty("_SlimeLavaAmount", props);
            lavaColor = FindProperty("_SlimeLavaColor", props);
            lavaScale = FindProperty("_SlimeLavaScale", props);
            lavaFill = FindProperty("_SlimeLavaFill", props);
            lavaSpeed = FindProperty("_SlimeLavaSpeed", props);
            lavaGlow = FindProperty("_SlimeLavaGlow", props);
            lavaAudioLink = FindProperty("_SlimeLavaAudioLink", props);
            lavaAudioBand = FindProperty("_SlimeLavaAudioBand", props);
        }

        private static bool isShowWater = false;
        private static bool isShowTouch = false;
        private MaterialProperty[] allProps;

        private void Prop(string name, string label)
        {
            var p = FindProperty(name, allProps, false);
            if(p != null) m_MaterialEditor.ShaderProperty(p, label);
        }

        // Water on the surface (WaterHit) and, on the Skin Touch variant of the shader, Skin Touch by DocMe.
        private void DrawWaterHit()
        {
            if(allProps == null) return;
            var enabled = FindProperty("_WaterHitEnabled", allProps, false);
            if(enabled != null)
            {
                isShowWater = lilToon.lilEditorGUI.Foldout("WaterHit (water on the surface)", isShowWater);
                if(isShowWater)
                {
                    EditorGUILayout.BeginVertical(lilToon.lilEditorGUI.boxOuter);
                    EditorGUILayout.HelpBox(enabled.floatValue > 0.5f
                        ? "This material holds water. Set the look here; the installer manages the rest. Flow settings are on Water.mat."
                        : "Water is off for this material. Run Tools > AstraAva > WaterHit Installer on the avatar; these look settings are then used by its copies.", MessageType.None);
                    Prop("_WaterHitSlime", "Water <-> Slime");
                    Prop("_WaterHitColor", "Slime colour");
                    Prop("_WaterHitBeadHeight", "Bead height (m)");
                    Prop("_WaterHitDarken", "Wet darkening");
                    Prop("_WaterHitGloss", "Wet gloss");
                    Prop("_WaterHitPassThrough", "Let nozzle water pass through (hair)");
                    EditorGUILayout.EndVertical();
                }
            }
            if(FindProperty("_DocMeSkinTouch", allProps, false) != null)
            {
                isShowTouch = lilToon.lilEditorGUI.Foldout("Skin Touch (by DocMe)", isShowTouch);
                if(isShowTouch)
                {
                    EditorGUILayout.BeginVertical(lilToon.lilEditorGUI.boxOuter);
                    EditorGUILayout.HelpBox("Presets and the other options are on the DocMe Skin Touch component on the avatar.", MessageType.None);
                    Prop("_DocMeSkinTouch", "Enable");
                    Prop("_DST_DepthCM", "Dent depth (cm)");
                    Prop("_DST_ThicknessCM", "Flesh thickness (cm)");
                    Prop("_DST_SpreadCM", "Spread (cm)");
                    Prop("_DST_Mask", "Mask");
                    EditorGUILayout.EndVertical();
                }
            }
        }

        private const int SlimeRenderQueue = 2460;

        private static bool HasOpaqueBlending(Material material)
        {
            return material.GetInt("_DstBlend") != (int)BlendMode.OneMinusSrcAlpha || material.renderQueue < SlimeRenderQueue;
        }

        private static void MakeSeeThrough(Material material)
        {
            Undo.RecordObject(material, "Make slime see-through");
            material.SetInt("_SrcBlend", (int)BlendMode.One);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_AlphaToMask", 0);
            material.SetInt("_ZWrite", 1);
            material.renderQueue = SlimeRenderQueue;
            EditorUtility.SetDirty(material);
        }

        protected override void DrawCustomProperties(Material material)
        {
            Material[] selected = m_MaterialEditor.targets.OfType<Material>().ToArray();
            if(selected.Any(HasOpaqueBlending))
            {
                EditorGUILayout.HelpBox("This material still has opaque settings from its previous shader, so the slime can't be see-through.", MessageType.Warning);
                if(GUILayout.Button("Make it see-through"))
                {
                    foreach(Material target in selected) MakeSeeThrough(target);
                }
            }

            DrawWaterHit();
            isShowSlime = lilToon.lilEditorGUI.Foldout("Slime", isShowSlime);
            if(!isShowSlime) return;

            EditorGUILayout.BeginVertical(lilToon.lilEditorGUI.boxOuter);
            m_MaterialEditor.ShaderProperty(slimeEnabled, "Slime");
            using(new EditorGUI.DisabledScope(slimeEnabled.floatValue == 0))
            {
                EditorGUILayout.HelpBox("The part facing you is the lightest and most see-through; the rim is the darkest and most solid.", MessageType.None);
                m_MaterialEditor.ShaderProperty(coreColor, coreColor.displayName);
                m_MaterialEditor.ShaderProperty(edgeColor, edgeColor.displayName);
                m_MaterialEditor.ShaderProperty(coreAlpha, coreAlpha.displayName);
                m_MaterialEditor.ShaderProperty(edgeAlpha, edgeAlpha.displayName);
                m_MaterialEditor.ShaderProperty(falloff, falloff.displayName);
                lilToon.lilEditorGUI.DrawLine();
                m_MaterialEditor.TexturePropertySingleLine(new GUIContent(matcap.displayName), matcap, matcapAmount);
                lilToon.lilEditorGUI.DrawLine();
                m_MaterialEditor.ShaderProperty(wobbleAmount, wobbleAmount.displayName);
                m_MaterialEditor.ShaderProperty(wobbleScale, wobbleScale.displayName);
                m_MaterialEditor.ShaderProperty(wobbleSpeed, wobbleSpeed.displayName);
                lilToon.lilEditorGUI.DrawLine();
                EditorGUILayout.HelpBox("Inside the mesh: bubbles and lava are real 3D shapes within the slime. On the surface: they only show on its skin (cheaper). Set the depth to about the thickness of the mesh.", MessageType.None);
                m_MaterialEditor.ShaderProperty(inside, inside.displayName);
                using(new EditorGUI.DisabledScope(inside.floatValue == 0))
                {
                    m_MaterialEditor.ShaderProperty(insideDepth, insideDepth.displayName);
                }
                MaterialProperty followMesh = FindProperty("_SlimeFollowMesh", allProps, false);
                if(followMesh != null)
                {
                    EditorGUILayout.HelpBox("On a body that moves, bubbles and lava have to be fixed to the mesh or the limbs slide through them. Baking saves the current pose into a copy of each mesh that uses this material (do it in the rest pose). It uses the mesh's UV2 and UV3.", MessageType.None);
                    m_MaterialEditor.ShaderProperty(followMesh, followMesh.displayName);
                    if(GUILayout.Button("Bake rest pose so they follow the body"))
                    {
                        int baked = SlimeRestPoseBaker.Bake(selected);
                        EditorUtility.DisplayDialog("Slime", baked > 0 ? "Baked " + baked + " renderer(s). Bubbles and lava now follow the body." : "No renderer in the open scene uses this material.", "OK");
                    }
                }
                lilToon.lilEditorGUI.DrawLine();
                EditorGUILayout.HelpBox("Bubbles drift upwards inside the slime. Set Bubbles to 0 to turn them off.", MessageType.None);
                m_MaterialEditor.ShaderProperty(bubbleAmount, bubbleAmount.displayName);
                using(new EditorGUI.DisabledScope(bubbleAmount.floatValue == 0))
                {
                    m_MaterialEditor.ShaderProperty(bubbleColor, bubbleColor.displayName);
                    m_MaterialEditor.ShaderProperty(bubbleScale, bubbleScale.displayName);
                    m_MaterialEditor.ShaderProperty(bubbleDensity, bubbleDensity.displayName);
                    m_MaterialEditor.ShaderProperty(bubbleSpeed, bubbleSpeed.displayName);
                    m_MaterialEditor.ShaderProperty(bubbleSway, bubbleSway.displayName);
                    m_MaterialEditor.ShaderProperty(bubbleGlint, bubbleGlint.displayName);
                    m_MaterialEditor.ShaderProperty(bubbleGlintSize, bubbleGlintSize.displayName);
                }
                lilToon.lilEditorGUI.DrawLine();
                EditorGUILayout.HelpBox("Light from behind glows through the slime, most when you look towards the light.", MessageType.None);
                m_MaterialEditor.ShaderProperty(translucency, translucency.displayName);
                m_MaterialEditor.ShaderProperty(translucencyColor, translucencyColor.displayName);
                m_MaterialEditor.ShaderProperty(translucencySpread, translucencySpread.displayName);
                lilToon.lilEditorGUI.DrawLine();
                EditorGUILayout.HelpBox("Lava lamp: big soft blobs that slowly rise, merge and split inside the slime.", MessageType.None);
                m_MaterialEditor.ShaderProperty(lavaAmount, lavaAmount.displayName);
                using(new EditorGUI.DisabledScope(lavaAmount.floatValue == 0))
                {
                    m_MaterialEditor.ShaderProperty(lavaColor, lavaColor.displayName);
                    m_MaterialEditor.ShaderProperty(lavaScale, lavaScale.displayName);
                    m_MaterialEditor.ShaderProperty(lavaFill, lavaFill.displayName);
                    m_MaterialEditor.ShaderProperty(lavaSpeed, lavaSpeed.displayName);
                    m_MaterialEditor.ShaderProperty(lavaGlow, lavaGlow.displayName);
                    m_MaterialEditor.ShaderProperty(lavaAudioLink, lavaAudioLink.displayName);
                    using(new EditorGUI.DisabledScope(lavaAudioLink.floatValue == 0))
                    {
                        m_MaterialEditor.ShaderProperty(lavaAudioBand, lavaAudioBand.displayName);
                    }
                    EditorGUILayout.HelpBox("With AudioLink in the world, the lava rises faster while the chosen band is loud and keeps its own pace in silence. Without AudioLink it just rises at its speed.", MessageType.None);
                }
            }
            EditorGUILayout.EndVertical();
        }
    }
}
#endif

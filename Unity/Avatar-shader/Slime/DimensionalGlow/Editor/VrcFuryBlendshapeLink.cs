using System;
using System.Collections;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace AstraAva.DimensionalGlow.Editor
{
    /// <summary>
    /// Adds (or updates) a VRCFury "Blendshape Link" on the glow, so every animation that changes a
    /// shape key on the body (breast size, waist, ...) also changes it on the glow when VRCFury
    /// builds the avatar. VRCFury's model types are internal to its assembly, so they're looked up
    /// by name and filled in through reflection; without VRCFury installed this reports that and
    /// does nothing.
    /// </summary>
    public static class VrcFuryBlendshapeLink
    {
        private const string ComponentTypeName = "VF.Model.VRCFury, VRCFury";
        private const string FeatureTypeName = "VF.Model.Feature.BlendShapeLink, VRCFury";
        private const string LinkSkinTypeName = "VF.Model.Feature.BlendShapeLink+LinkSkin, VRCFury";
        private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        public static bool IsVrcFuryInstalled => Type.GetType(ComponentTypeName) != null && Type.GetType(FeatureTypeName) != null;

        /// <summary>Links all of the body's blendshapes to the glow. Returns a message describing the result.</summary>
        public static string LinkToBody(SkinnedMeshRenderer glow, SkinnedMeshRenderer body)
        {
            Type componentType = Type.GetType(ComponentTypeName);
            Type featureType = Type.GetType(FeatureTypeName);
            Type linkSkinType = Type.GetType(LinkSkinTypeName);
            if (componentType == null || featureType == null || linkSkinType == null)
            {
                return "VRCFury isn't installed, so body shape-key animations won't reach the glow. " +
                       "Add the same shape-key changes for DimensionalGlow to those animations by hand.";
            }

            FieldInfo contentField = componentType.GetField("content", Fields);
            if (contentField == null)
            {
                return "This VRCFury version stores features differently; add a Blendshape Link to DimensionalGlow by hand.";
            }

            object feature = FindExistingLink(glow.gameObject, componentType, contentField, featureType);
            Component component = null;
            if (feature == null)
            {
                component = Undo.AddComponent(glow.gameObject, componentType);
                feature = Activator.CreateInstance(featureType);
            }

            SetField(feature, "baseObj", body.name);
            SetField(feature, "includeAll", true);
            SetField(feature, "exactMatch", true);
            var linkSkins = (IList)featureType.GetField("linkSkins", Fields).GetValue(feature);
            linkSkins.Clear();
            object linkSkin = Activator.CreateInstance(linkSkinType);
            SetField(linkSkin, "renderer", glow);
            linkSkins.Add(linkSkin);

            if (component != null)
            {
                contentField.SetValue(component, feature);
                EditorUtility.SetDirty(component);
                return "Added a VRCFury Blendshape Link: body shape-key animations (e.g. breast size) now also drive " + glow.name + ".";
            }
            foreach (Component existing in glow.GetComponents(componentType))
            {
                EditorUtility.SetDirty(existing);
            }
            return "Updated the VRCFury Blendshape Link on " + glow.name + ".";
        }

        private static object FindExistingLink(GameObject glowObject, Type componentType, FieldInfo contentField, Type featureType)
        {
            foreach (Component existing in glowObject.GetComponents(componentType))
            {
                object content = contentField.GetValue(existing);
                if (content != null && featureType.IsInstanceOfType(content))
                {
                    Undo.RecordObject(existing, "Update Blendshape Link");
                    return content;
                }
            }
            return null;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, Fields);
            if (field == null)
            {
                throw new MissingFieldException(target.GetType().FullName, name);
            }
            field.SetValue(target, value);
        }
    }
}

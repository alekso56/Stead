using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace AstraAva.SlimeLiquid.Editor
{
    /// <summary>
    /// Adds a VRCFury "Full Controller" to an object, so VRCFury merges the given FX controller,
    /// menu and parameters into the avatar when it's built, without touching the avatar's own assets.
    /// VRCFury's model types are internal to its assembly, so they're looked up by name and filled in
    /// through reflection.
    /// </summary>
    public static class VrcFuryFullController
    {
        private const string Assembly = ", VRCFury";
        private const string ComponentType = "VF.Model.VRCFury" + Assembly;
        private const string FeatureType = "VF.Model.Feature.FullController" + Assembly;
        private const string ControllerEntryType = "VF.Model.Feature.FullController+ControllerEntry" + Assembly;
        private const string MenuEntryType = "VF.Model.Feature.FullController+MenuEntry" + Assembly;
        private const string ParamsEntryType = "VF.Model.Feature.FullController+ParamsEntry" + Assembly;
        private const string GuidControllerType = "VF.Model.GuidController" + Assembly;
        private const string GuidMenuType = "VF.Model.GuidMenu" + Assembly;
        private const string GuidParamsType = "VF.Model.GuidParams" + Assembly;
        private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        public static bool IsAvailable => Type.GetType(ComponentType) != null && Type.GetType(FeatureType) != null;

        public static void Add(
            GameObject host,
            RuntimeAnimatorController fxController,
            UnityEngine.Object menu,
            string menuPrefix,
            UnityEngine.Object parameters,
            IEnumerable<string> globalParameters)
        {
            Type componentType = Require(ComponentType);
            Type featureType = Require(FeatureType);
            object feature = Activator.CreateInstance(featureType);

            object controllerEntry = Activator.CreateInstance(Require(ControllerEntryType));
            SetField(controllerEntry, "controller", Wrap(GuidControllerType, fxController));
            ((IList)GetField(feature, "controllers")).Add(controllerEntry); // type defaults to FX

            object menuEntry = Activator.CreateInstance(Require(MenuEntryType));
            SetField(menuEntry, "menu", Wrap(GuidMenuType, menu));
            SetField(menuEntry, "prefix", menuPrefix);
            ((IList)GetField(feature, "menus")).Add(menuEntry);

            object paramsEntry = Activator.CreateInstance(Require(ParamsEntryType));
            SetField(paramsEntry, "parameters", Wrap(GuidParamsType, parameters));
            ((IList)GetField(feature, "prms")).Add(paramsEntry);

            var globals = (List<string>)GetField(feature, "globalParams");
            globals.AddRange(globalParameters);

            Component component = Undo.AddComponent(host, componentType);
            componentType.GetField("content", Fields).SetValue(component, feature);
            EditorUtility.SetDirty(component);
        }

        /// <summary>VRCFury stores asset references in small wrapper objects; objRef is the asset itself.</summary>
        private static object Wrap(string wrapperType, UnityEngine.Object asset)
        {
            object wrapper = Activator.CreateInstance(Require(wrapperType));
            SetField(wrapper, "objRef", asset);
            SetField(wrapper, "id", "");
            return wrapper;
        }

        private static Type Require(string typeName)
        {
            Type type = Type.GetType(typeName);
            if (type == null)
            {
                throw new InvalidOperationException("VRCFury type '" + typeName + "' wasn't found. Is VRCFury installed and up to date?");
            }
            return type;
        }

        private static object GetField(object target, string name)
        {
            FieldInfo field = FindField(target.GetType(), name);
            return field.GetValue(target);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = FindField(target.GetType(), name);
            field.SetValue(target, value);
        }

        private static FieldInfo FindField(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo field = t.GetField(name, Fields | BindingFlags.DeclaredOnly);
                if (field != null)
                {
                    return field;
                }
            }
            throw new MissingFieldException(type.FullName, name);
        }
    }
}

// Optional: Skin Touch by DocMe (https://docme.booth.pm) on a WaterHit avatar.
// Switches the avatar's slime materials to the "Slime Transparent Skin Touch" variant of the shader (slime + water +
// Skin Touch), turns Skin Touch on for them, and adds DocMe's prefab. DocMe's own code is used as is, through
// reflection, so this file still compiles when DocMe Skin Touch is not in the project.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstraAva.WaterHit
{
    public static class WaterHitSkinTouch
    {
        public const string VariantShader = "lilToonSlime/Slime Transparent Skin Touch";
        public const string SlimeShader   = "lilToonSlime/Slime Transparent";
        const string ModuleProperty = "_DocMeSkinTouch";
        const string OnKeyword      = "DST_ON";
        const string PrefabVrcFury  = "Assets/DocMe/SkinTouch/Prefabs/With VRCFury/DocMe Skin Touch (VRCFury).prefab";
        const string PrefabPlain    = "Assets/DocMe/SkinTouch/Prefabs/DocMe Skin Touch.prefab";

        static Type Find(string fullName)
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = a.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        // Can Skin Touch be set up in this project? If not, 'why' says what is missing.
        public static bool Available(out string why)
        {
            why = null;
            if (Find("DocMe.SkinTouch.DocMeSkinTouch") == null) why = "DocMe Skin Touch is not in this project.";
            else if (!File.Exists("Packages/com.vrchat.base/ShaderLibrary/VRCContacts.cginc")) why = "Skin Touch needs VRChat SDK 3.10.6 or newer (Material Contacts).";
            else if (!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name.StartsWith("nadena.dev.ndmf"))) why = "Skin Touch needs NDMF (add it through VCC).";
            else
            {
                var sh = Shader.Find(VariantShader);
                if (!sh) why = "The shader '" + VariantShader + "' is missing.";
                else if (ShaderUtil.ShaderHasError(sh)) why = "The shader '" + VariantShader + "' has a compile error.";
            }
            return why == null;
        }

        public static bool IsOn(GameObject avatar)
        {
            return avatar && avatar.GetComponentsInChildren<MonoBehaviour>(true).Any(c => c && c.GetType().FullName == "DocMe.SkinTouch.DocMeSkinTouch");
        }

        // Every material in the variant chains of the avatar's water-holding meshes, and the roots of those chains
        static void Chains(GameObject avatar, out List<Material> all, out List<Material> roots)
        {
            all = new List<Material>(); roots = new List<Material>();
            foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!smr.gameObject.activeInHierarchy) continue;
                foreach (var m in smr.sharedMaterials)
                {
                    if (!m || !m.HasProperty("_WaterHitEnabled") || m.GetFloat("_WaterHitEnabled") < 0.5f) continue;
                    var r = m;
                    while (r.parent) { if (!all.Contains(r)) all.Add(r); r = r.parent; }
                    if (!all.Contains(r)) all.Add(r);
                    if (!roots.Contains(r)) roots.Add(r);
                }
            }
        }

        static void SyncKeywords(Material m, bool on)
        {
            var t = Find("DocMe.SkinTouch.Editor.SkinTouchLilToon");
            var sync = t != null ? t.GetMethod("SyncKeywords", new[] { typeof(Material) }) : null;
            if (on && sync != null && m.HasProperty(ModuleProperty)) sync.Invoke(null, new object[] { m });
            else if (on) m.EnableKeyword(OnKeyword);
            else m.DisableKeyword(OnKeyword);
            EditorUtility.SetDirty(m);
        }

        public static string Setup(GameObject avatar)
        {
            string why;
            if (!avatar) return "No avatar.";
            if (!Available(out why)) return "Skin Touch skipped: " + why;
            var variant = Shader.Find(VariantShader);
            List<Material> all, roots;
            Chains(avatar, out all, out roots);
            if (roots.Count == 0) return "Skin Touch skipped: install WaterHit on the avatar first.";

            Undo.SetCurrentGroupName("Skin Touch on WaterHit avatar");
            int switched = 0;
            foreach (var m in roots)
            {
                if (m.shader.name != SlimeShader && m.shader != variant) continue;
                Undo.RecordObject(m, "Skin Touch shader");
                if (m.shader != variant) { int q = m.renderQueue; m.shader = variant; m.renderQueue = q; switched++; }
                m.SetFloat(ModuleProperty, 1f);
                EditorUtility.SetDirty(m);
            }
            AssetDatabase.SaveAssets();
            foreach (var m in all) SyncKeywords(m, true);

            string added = "";
            if (!IsOn(avatar))
            {
                bool vrcFury = Find("VF.Model.VRCFury") != null;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(vrcFury ? PrefabVrcFury : PrefabPlain) ?? AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPlain);
                if (!prefab) return "Skin Touch: materials switched, but DocMe's prefab was not found. Drag 'DocMe Skin Touch' onto the avatar yourself.";
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, avatar.transform);
                Undo.RegisterCreatedObjectUndo(inst, "Add Skin Touch");
                added = " Added '" + inst.name + "'.";
            }
            AssetDatabase.SaveAssets();
            return "Skin Touch: on for " + roots.Count + " material(s) (" + switched + " switched to the Skin Touch variant)." + added +
                   " Pick a preset on the DocMe Skin Touch component.";
        }

        public static string Remove(GameObject avatar)
        {
            if (!avatar) return "No avatar.";
            var slime = Shader.Find(SlimeShader);
            List<Material> all, roots;
            Chains(avatar, out all, out roots);
            int back = 0;
            if (slime)
                foreach (var m in roots)
                {
                    if (m.shader.name != VariantShader) continue;
                    Undo.RecordObject(m, "Remove Skin Touch shader");
                    int q = m.renderQueue; m.shader = slime; m.renderQueue = q; back++;
                    EditorUtility.SetDirty(m);
                }
            foreach (var m in all) SyncKeywords(m, false);
            int removed = 0;
            foreach (var c in avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c && c.GetType().FullName == "DocMe.SkinTouch.DocMeSkinTouch").ToList())
            {
                Undo.DestroyObjectImmediate(c.gameObject);
                removed++;
            }
            AssetDatabase.SaveAssets();
            return "Skin Touch removed: " + back + " material(s) back on the slime shader, " + removed + " Skin Touch object(s) deleted.";
        }
    }
}

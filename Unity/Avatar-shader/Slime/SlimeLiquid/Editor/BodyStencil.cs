using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AstraAva.SlimeLiquid.Editor
{
    /// <summary>
    /// Makes a lilToon(-based) body material skip the pixels the slime liquid marks as drained, by
    /// setting the material's own stencil test, and puts the original values back on removal.
    /// The original values are kept in a small JSON file next to the generated assets.
    /// </summary>
    public static class BodyStencil
    {
        // Both the main pass (_Stencil*) and lilToon's transparent pre-pass (_PreStencil*).
        private static readonly string[] Prefixes = { "_Stencil", "_PreStencil" };
        private static readonly string[] Fields = { "Ref", "ReadMask", "WriteMask", "Comp", "Pass", "Fail", "ZFail" };

        [System.Serializable]
        private sealed class Backup
        {
            public string materialGuid;
            public List<string> names = new List<string>();
            public List<float> values = new List<float>();
        }

        /// <summary>Returns null on success, or a message explaining why the material can't be changed.</summary>
        public static string Apply(Material body, int drainedBit, string backupPath)
        {
            if (body == null || !body.HasProperty("_StencilComp") || !body.HasProperty("_StencilRef"))
            {
                return "'" + (body != null ? body.name : "?") + "' has no stencil settings (it needs a lilToon-based shader), so it can't skip the marked pixels.";
            }
            if (!IsFree(body))
            {
                return "'" + body.name + "' already uses its stencil for something else; leaving it alone, so it won't skip the marked pixels.";
            }

            var backup = new Backup { materialGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(body)) };
            foreach (string prefix in Prefixes)
            {
                foreach (string field in Fields)
                {
                    string name = prefix + field;
                    if (body.HasProperty(name))
                    {
                        backup.names.Add(name);
                        backup.values.Add(body.GetFloat(name));
                    }
                }
            }
            File.WriteAllText(backupPath, JsonUtility.ToJson(backup, true));
            AssetDatabase.ImportAsset(backupPath);

            Undo.RecordObject(body, "Slime liquid: hide drained body");
            foreach (string prefix in Prefixes)
            {
                // Draw only where the drained bit is NOT set; never write to the stencil.
                SetIfPresent(body, prefix + "Ref", drainedBit);
                SetIfPresent(body, prefix + "ReadMask", drainedBit);
                SetIfPresent(body, prefix + "WriteMask", 0);
                SetIfPresent(body, prefix + "Comp", (float)CompareFunction.NotEqual);
                SetIfPresent(body, prefix + "Pass", (float)StencilOp.Keep);
                SetIfPresent(body, prefix + "Fail", (float)StencilOp.Keep);
                SetIfPresent(body, prefix + "ZFail", (float)StencilOp.Keep);
            }
            EditorUtility.SetDirty(body);
            return null;
        }

        /// <summary>Puts back the values saved by <see cref="Apply"/>. Returns a short note, or null if there was nothing to restore.</summary>
        public static string Restore(string backupPath)
        {
            if (!File.Exists(backupPath))
            {
                return null;
            }
            var backup = JsonUtility.FromJson<Backup>(File.ReadAllText(backupPath));
            var body = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(backup.materialGuid));
            if (body != null)
            {
                Undo.RecordObject(body, "Slime liquid: restore body");
                for (int i = 0; i < backup.names.Count; i++)
                {
                    SetIfPresent(body, backup.names[i], backup.values[i]);
                }
                EditorUtility.SetDirty(body);
            }
            AssetDatabase.DeleteAsset(backupPath);
            return body != null ? "Restored the body material's stencil settings." : null;
        }

        /// <summary>The stencil is unused: always passes, compares against nothing, writes nothing.</summary>
        private static bool IsFree(Material body)
        {
            foreach (string prefix in Prefixes)
            {
                if (!body.HasProperty(prefix + "Comp"))
                {
                    continue;
                }
                bool alwaysPasses = Mathf.Approximately(body.GetFloat(prefix + "Comp"), (float)CompareFunction.Always);
                bool keeps = !body.HasProperty(prefix + "Pass") || Mathf.Approximately(body.GetFloat(prefix + "Pass"), (float)StencilOp.Keep);
                if (!alwaysPasses || !keeps)
                {
                    return false;
                }
            }
            return true;
        }

        private static void SetIfPresent(Material material, string name, float value)
        {
            if (material.HasProperty(name))
            {
                material.SetFloat(name, value);
            }
        }
    }
}

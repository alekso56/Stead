// Install in Assets/Editor. Open Tools > Avatar > Humanoid End Bone Cleaner.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public sealed class HumanoidEndBoneCleaner : EditorWindow
{
    private const string Title = "Humanoid End Bone Cleaner";
    private static readonly Regex EndName = new Regex(
        @"(?:(?:^|[_. -])(?i:end(?:bone)?|tip)|(?<=[a-z0-9])(?:End(?:Bone)?|Tip))(?:[_. -](?i:l|r|left|right))?(?:[_. -]\d+)?$",
        RegexOptions.CultureInvariant);

    private sealed class Row
    {
        public Transform bone;
        public string path;
        public string keepReason;
        public bool selected;
    }

    private Animator avatar;
    private List<Row> rows;
    private string message;
    private Vector2 scroll;

    [MenuItem("Tools/Avatar/Humanoid End Bone Cleaner")]
    private static void Open()
    {
        var window = GetWindow<HumanoidEndBoneCleaner>(Title);
        if (Selection.activeTransform != null)
            window.avatar = Selection.activeTransform.GetComponentInParent<Animator>(true);
        window.rows = null;
        window.message = null;
    }

    private void OnGUI()
    {
        EditorGUI.BeginChangeCheck();
        avatar = (Animator)EditorGUILayout.ObjectField("Humanoid Animator", avatar, typeof(Animator), true);
        if (EditorGUI.EndChangeCheck()) { rows = null; message = null; }

        EditorGUILayout.HelpBox("Preview named leaf bones under Hips. Uncheck any attachment point used by name in a script or by a build tool.", MessageType.Info);
        using (new EditorGUI.DisabledScope(!avatar || EditorApplication.isPlayingOrWillChangePlaymode))
        {
            if (GUILayout.Button("Preview end bones")) Refresh();
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Info);
            if (rows == null) return;

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (var row in rows)
            {
                using (new EditorGUI.DisabledScope(row.keepReason != null || !row.bone))
                {
                    string label = row.keepReason == null ? row.path : row.path + "  (" + row.keepReason + ")";
                    row.selected = EditorGUILayout.ToggleLeft(new GUIContent(label, label), row.selected);
                }
            }
            EditorGUILayout.EndScrollView();
            int count = rows.Count(r => r.selected && r.bone);
            using (new EditorGUI.DisabledScope(count == 0))
                if (GUILayout.Button("Delete checked end bones (" + count + ")")) DeleteChecked();
        }
    }

    private void Refresh()
    {
        rows = null;
        try
        {
            rows = Scan(avatar);
            message = rows.Count == 0 ? "No matching leaf bones under Hips." :
                rows.Count(r => r.keepReason == null) + " eligible of " + rows.Count + " named leaf bones.";
        }
        catch (Exception e) { message = "Scan stopped. " + e.Message; }
    }

    private void DeleteChecked()
    {
        var requested = new HashSet<Transform>(rows.Where(r => r.selected && r.bone).Select(r => r.bone));
        Refresh(); // Recheck references and hierarchy since the preview.
        if (rows == null) return;
        foreach (var row in rows) row.selected = row.keepReason == null && requested.Contains(row.bone);
        var targets = rows.Where(r => r.selected).ToList();
        if (targets.Count == 0) return;
        if (!EditorUtility.DisplayDialog(Title, "Delete " + targets.Count + " checked end bone(s) from " +
            avatar.name + "? You can undo this as one edit.", "Delete", "Cancel")) return;

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Delete humanoid end bones");
        try
        {
            foreach (var row in targets) Undo.DestroyObjectImmediate(row.bone.gameObject);
            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkSceneDirty(avatar.gameObject.scene);
        }
        catch
        {
            Undo.RevertAllDownToGroup(group);
            throw;
        }
        finally { rows = null; }
        message = "Deleted " + targets.Count + " end bone(s).";
    }

    private static List<Row> Scan(Animator animator)
    {
        if (!animator || !animator.gameObject.scene.IsValid() || EditorUtility.IsPersistent(animator))
            throw new InvalidOperationException("Select an Animator in the Hierarchy.");
        if (!animator.avatar || !animator.avatar.isValid || !animator.avatar.isHuman)
            throw new InvalidOperationException("Assign a valid Humanoid Avatar to this Animator.");
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        if (!hips || !hips.IsChildOf(animator.transform))
            throw new InvalidOperationException("The Animator needs an exposed Hips transform in its hierarchy.");

        var matches = hips.GetComponentsInChildren<Transform>(true)
            .Where(t => t != hips && t.childCount == 0 && EndName.IsMatch(t.name))
            .ToDictionary(t => t, t => new Row { bone = t, path = AnimationUtility.CalculateTransformPath(t, animator.transform) });
        if (matches.Count == 0) return new List<Row>();

        void Keep(Transform t, string reason)
        {
            if (t && matches.TryGetValue(t, out var row) && row.keepReason == null) row.keepReason = reason;
        }

        foreach (var t in matches.Keys)
        {
            if (t.GetType() != typeof(Transform) || t.GetComponents<Component>().Length != 1)
                Keep(t, "has components");
            if (t.GetComponentInParent<Animator>(true) != animator) Keep(t, "another Animator");
            if (PrefabUtility.IsPartOfPrefabInstance(t) && PrefabUtility.GetCorrespondingObjectFromSource(t))
                Keep(t, "prefab instance bone");
        }

        // Inspect the whole scene: a PhysBone host or constraint may be outside the avatar.
        foreach (var sceneRoot in animator.gameObject.scene.GetRootGameObjects())
        foreach (var component in sceneRoot.GetComponentsInChildren<Component>(true))
        {
            if (!component)
                throw new InvalidOperationException("A script is missing under " + sceneRoot.name +
                    ". Restore it so its PhysBone settings and references can be checked.");
            if (component is Transform) continue; // Every parent Transform references its children.

            if (component is Animator rig && rig.avatar && rig.avatar.isValid && rig.avatar.isHuman)
                for (int i = 0; i < (int)HumanBodyBones.LastBone; ++i)
                    Keep(rig.GetBoneTransform((HumanBodyBones)i), "humanoid mapping");

            if (component is SkinnedMeshRenderer skin)
            {
                Keep(skin.rootBone, "mesh root bone");
                foreach (var bone in skin.bones) Keep(bone, "skinned mesh bone");
            }

            using (var data = new SerializedObject(component))
            {
                if (IsPhysBone(component))
                {
                    var rootField = data.FindProperty("rootTransform");
                    if (rootField == null || rootField.propertyType != SerializedPropertyType.ObjectReference)
                        throw new InvalidOperationException("Could not read the PhysBone root on " + component.name + ".");
                    var root = rootField.objectReferenceValue as Transform;
                    if (!root) root = component.transform;
                    foreach (var t in matches.Keys)
                        if (t.IsChildOf(root)) Keep(t, "PhysBone chain");
                }

                var clips = new HashSet<AnimationClip>();
                var visited = new HashSet<long>();
                var field = data.GetIterator();
                bool descend = true;
                while (field.Next(descend))
                {
                    descend = field.propertyType == SerializedPropertyType.Generic ||
                        (field.propertyType == SerializedPropertyType.ManagedReference && visited.Add(field.managedReferenceId));
                    if (field.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var value = field.objectReferenceValue;
                    if (value is GameObject go) Keep(go.transform, component.GetType().Name + " reference");
                    else if (value is Component linked) Keep(linked.transform, component.GetType().Name + " reference");
                    else if (value is RuntimeAnimatorController controller) clips.UnionWith(controller.animationClips);
                    else if (value is AnimationClip clip) clips.Add(clip);
                }
                // Includes Animator controllers and controllers serialized on a VRC avatar descriptor.
                if (clips.Count > 0)
                {
                    var paths = new HashSet<string>();
                    foreach (var clip in clips.Where(c => c))
                    {
                        foreach (var b in AnimationUtility.GetCurveBindings(clip)) paths.Add(b.path);
                        foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(clip)) paths.Add(b.path);
                    }
                    foreach (var t in matches.Keys)
                        if (t.IsChildOf(component.transform) &&
                            paths.Contains(AnimationUtility.CalculateTransformPath(t, component.transform)))
                            Keep(t, "animation target");
                }
            }
        }
        foreach (var row in matches.Values) row.selected = row.keepReason == null;
        return matches.Values.OrderBy(r => r.path, StringComparer.Ordinal).ToList();
    }

    private static bool IsPhysBone(Component component)
    {
        // Avoid an SDK assembly dependency for projects that share editor utilities.
        for (var type = component.GetType(); type != null; type = type.BaseType)
            if (type.FullName == "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone" ||
                type.FullName == "VRC.Dynamics.VRCPhysBoneBase") return true;
        return false;
    }
}
#endif

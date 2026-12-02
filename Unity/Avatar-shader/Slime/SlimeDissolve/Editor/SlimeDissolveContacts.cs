using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Contact.Components;

namespace AstraAva.SlimeDissolve.Editor
{
    /// <summary>
    /// The contacts that tell the FX layer a prop is inside the slime: capsule senders filling the torso and head
    /// (fitted to the slime body's own vertices, a little inside its surface), and a small receiver at each prop's
    /// centre. Only the avatar itself can trigger them.
    /// </summary>
    public static class SlimeDissolveContacts
    {
        public const string CollisionTag = "AstraAvaSlimeBody";
        public const string SenderPrefix = "SlimeDissolve Body ";
        public const string ReceiverName = "SlimeDissolve Inside";

        private const float ReceiverRadius = 0.012f;
        private const float RadiusPercentile = 0.4f;

        private static readonly HumanBodyBones[] Chain =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head,
        };

        private static readonly HumanBodyBones[] Limbs =
        {
            HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
        };

        /// <summary>Adds the body's senders; returns how many it made.</summary>
        public static int CreateSenders(Animator animator, IList<Renderer> bodies, string undoName)
        {
            var chain = Chain.Select(bone => animator.GetBoneTransform(bone)).Where(bone => bone != null).ToList();
            if (chain.Count < 2)
            {
                return 0;
            }
            var limbs = new HashSet<Transform>(Limbs.Select(bone => animator.GetBoneTransform(bone)).Where(bone => bone != null));
            Dictionary<Transform, List<Vector3>> pointsByBone = BodyPointsByBone(bodies, chain, limbs);
            int made = 0;
            for (int i = 0; i < chain.Count; i++)
            {
                Transform bone = chain[i];
                List<Vector3> points;
                if (!pointsByBone.TryGetValue(bone, out points) || points.Count < 8)
                {
                    continue;
                }
                Vector3 start = bone.position;
                Vector3 end;
                if (i + 1 < chain.Count)
                {
                    end = chain[i + 1].position;
                }
                else
                {
                    // The head has no bone above it: reach to its highest vertex.
                    Vector3 top = points.OrderByDescending(p => Vector3.Dot(p - start, animator.transform.up)).First();
                    end = start + animator.transform.up * Vector3.Dot(top - start, animator.transform.up);
                }
                Vector3 axis = end - start;
                float length = axis.magnitude;
                if (length < 0.01f)
                {
                    continue;
                }
                axis /= length;
                var distances = new List<float>();
                foreach (Vector3 p in points)
                {
                    float along = Vector3.Dot(p - start, axis);
                    if (along < 0f || along > length)
                    {
                        continue;
                    }
                    distances.Add(Vector3.Distance(p, start + axis * along));
                }
                if (distances.Count < 8)
                {
                    continue;
                }
                distances.Sort();
                float radius = distances[Mathf.FloorToInt(distances.Count * RadiusPercentile)];

                var holder = new GameObject(SenderPrefix + bone.name);
                Undo.RegisterCreatedObjectUndo(holder, undoName);
                holder.transform.SetParent(bone, false);
                holder.transform.position = start + axis * (length * 0.5f);
                holder.transform.rotation = Quaternion.FromToRotation(Vector3.up, axis);
                var sender = holder.AddComponent<VRCContactSender>();
                sender.shapeType = ContactBase.ShapeType.Capsule;
                sender.radius = radius / Mathf.Max(holder.transform.lossyScale.x, 0.0001f);
                sender.height = (length + radius * 2f) / Mathf.Max(holder.transform.lossyScale.y, 0.0001f);
                sender.collisionTags = new List<string> { CollisionTag };
                made++;
            }
            return made;
        }

        /// <summary>A receiver at the prop's centre that is on while that point is inside the body's senders.</summary>
        public static void CreateReceiver(Renderer prop, string parameter, string undoName)
        {
            var skinned = prop as SkinnedMeshRenderer;
            Transform parent = skinned != null && skinned.rootBone != null ? skinned.rootBone : prop.transform;
            var holder = new GameObject(ReceiverName);
            Undo.RegisterCreatedObjectUndo(holder, undoName);
            holder.transform.SetParent(parent, false);
            holder.transform.position = prop.bounds.center;
            var receiver = holder.AddComponent<VRCContactReceiver>();
            receiver.shapeType = ContactBase.ShapeType.Sphere;
            receiver.radius = ReceiverRadius / Mathf.Max(holder.transform.lossyScale.x, 0.0001f);
            receiver.receiverType = ContactReceiver.ReceiverType.Constant;
            receiver.parameter = parameter;
            receiver.allowSelf = true;
            receiver.allowOthers = false;
            receiver.localOnly = true;
            receiver.collisionTags = new List<string> { CollisionTag };
        }

        public static int RemoveAll(Transform avatar, string undoName)
        {
            var doomed = avatar.GetComponentsInChildren<Transform>(true)
                .Where(t => t.name.StartsWith(SenderPrefix) || t.name == ReceiverName)
                .Select(t => t.gameObject).ToList();
            foreach (GameObject holder in doomed)
            {
                Undo.DestroyObjectImmediate(holder);
            }
            return doomed.Count;
        }

        /// <summary>The bodies' posed vertices (world space), grouped by the chain bone that moves each one most.</summary>
        private static Dictionary<Transform, List<Vector3>> BodyPointsByBone(IList<Renderer> bodies, List<Transform> chain, HashSet<Transform> limbs)
        {
            var result = new Dictionary<Transform, List<Vector3>>();
            var chainSet = new HashSet<Transform>(chain);
            foreach (Renderer body in bodies)
            {
                var skinned = body as SkinnedMeshRenderer;
                if (skinned == null || skinned.sharedMesh == null)
                {
                    continue;
                }
                var baked = new Mesh();
                skinned.BakeMesh(baked, true);
                Vector3[] vertices = baked.vertices;
                Object.DestroyImmediate(baked);
                BoneWeight[] weights = skinned.sharedMesh.boneWeights;
                Transform[] bones = skinned.bones;
                Matrix4x4 toWorld = Matrix4x4.TRS(skinned.transform.position, skinned.transform.rotation, Vector3.one);
                if (weights.Length != vertices.Length)
                {
                    continue;
                }
                var owners = new Dictionary<int, Transform>();
                for (int v = 0; v < vertices.Length; v++)
                {
                    int index = weights[v].boneIndex0;
                    Transform owner;
                    if (!owners.TryGetValue(index, out owner))
                    {
                        owner = index >= 0 && index < bones.Length ? ChainOwner(bones[index], chainSet, limbs) : null;
                        owners[index] = owner;
                    }
                    if (owner == null)
                    {
                        continue;
                    }
                    List<Vector3> list;
                    if (!result.TryGetValue(owner, out list))
                    {
                        list = new List<Vector3>();
                        result[owner] = list;
                    }
                    list.Add(toWorld.MultiplyPoint3x4(vertices[v]));
                }
            }
            return result;
        }

        /// <summary>The chain bone a bone belongs to (itself, or its nearest chain ancestor, e.g. a breast bone's chest); null for arms and legs.</summary>
        private static Transform ChainOwner(Transform bone, HashSet<Transform> chain, HashSet<Transform> limbs)
        {
            for (Transform current = bone; current != null; current = current.parent)
            {
                if (limbs.Contains(current))
                {
                    return null;
                }
                if (chain.Contains(current))
                {
                    return current;
                }
            }
            return null;
        }
    }
}

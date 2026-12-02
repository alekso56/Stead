using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>
    /// One grabbable PhysBone per tear spot. Under the spot's leg bone sits a root at the spot centre (on the stocking
    /// surface, its up axis out of the leg) with a short tip bone out along the leg's normal. Other players can grab the
    /// tip and pull it away from the leg (it stretches); the stocking is skinned to the tip around the spot, so the
    /// fabric tents out toward the hand. The PhysBone's parameter reports the grab and the stretch to the animator.
    /// </summary>
    public static class StockingTearGrabBones
    {
        public const string RootPrefix = "StockingTears Grab ";
        public const string TipName = "Tip";
        /// <summary>Rest length of the tip bone (metres).</summary>
        public const float TipLength = 0.015f;
        /// <summary>How far from the tip a hand can grab it (metres).</summary>
        public const float GrabRadius = 0.02f;
        /// <summary>The tip may stretch to this many times its rest length beyond it (VRChat's Max Stretch).</summary>
        public const float MaxStretch = 4f;

        /// <summary>The PhysBone's parameter prefix; VRChat adds _IsGrabbed, _Stretch, _Angle, _Squish and _IsPosed.</summary>
        public static string ParameterPrefix(int spot) => StockingTearAnimator.Prefix + "Spot" + spot;

        public static string RootName(int spot) => RootPrefix + spot;

        /// <summary>Adds the grab bone chain and its PhysBone for one spot; returns the tip the stocking is skinned to.</summary>
        public static Transform Create(Transform avatar, TearSpot spot, string undoName)
        {
            Vector3 centre = avatar.TransformPoint(spot.Centre);
            Vector3 normal = avatar.TransformDirection(spot.Normal).normalized;
            Vector3 along = avatar.TransformDirection(spot.Along).normalized;

            var root = new GameObject(RootName(spot.Index));
            Undo.RegisterCreatedObjectUndo(root, undoName);
            root.transform.SetParent(spot.Bone, false);
            root.transform.SetPositionAndRotation(centre, Quaternion.LookRotation(along, normal));

            var tip = new GameObject(TipName);
            Undo.RegisterCreatedObjectUndo(tip, undoName);
            tip.transform.SetParent(root.transform, false);
            tip.transform.position = centre + normal * TipLength;
            tip.transform.localRotation = Quaternion.identity;

            var physBone = root.AddComponent<VRCPhysBone>();
            physBone.rootTransform = root.transform;
            physBone.integrationType = VRCPhysBoneBase.IntegrationType.Advanced;
            // Springs straight back to rest when let go, and doesn't sway as she moves.
            physBone.pull = 0.9f;
            physBone.spring = 0.05f;
            physBone.stiffness = 0.3f;
            physBone.gravity = 0f;
            physBone.gravityFalloff = 0f;
            physBone.immobileType = VRCPhysBoneBase.ImmobileType.AllMotion;
            physBone.immobile = 1f;
            physBone.limitType = VRCPhysBoneBase.LimitType.None;
            // Grab only: no collisions or posing; only other players can grab it.
            physBone.allowCollision = VRCPhysBoneBase.AdvancedBool.False;
            physBone.radius = GrabRadius;
            physBone.allowGrabbing = VRCPhysBoneBase.AdvancedBool.Other;
            VRCPhysBoneBase.PermissionFilter grabFilter = physBone.grabFilter;
            grabFilter.allowSelf = false;
            grabFilter.allowOthers = true;
            physBone.grabFilter = grabFilter;
            physBone.allowPosing = VRCPhysBoneBase.AdvancedBool.False;
            physBone.snapToHand = false;
            physBone.grabMovement = 1f;
            physBone.maxStretch = MaxStretch;
            physBone.maxSquish = 0f;
            physBone.stretchMotion = 0f;
            physBone.resetWhenDisabled = true;
            physBone.isAnimated = false;
            physBone.parameter = ParameterPrefix(spot.Index);
            EditorUtility.SetDirty(physBone);
            return tip.transform;
        }

        /// <summary>The grab bone root for a spot on this avatar, or null.</summary>
        public static Transform FindRoot(Transform avatar, int spot)
        {
            string name = RootName(spot);
            foreach (Transform t in avatar.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }
            return null;
        }

        /// <summary>Deletes every grab bone chain (and its PhysBone) from the avatar; returns how many.</summary>
        public static int RemoveAll(Transform avatar, string undoName)
        {
            var roots = new List<GameObject>();
            foreach (Transform t in avatar.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith(RootPrefix))
                {
                    roots.Add(t.gameObject);
                }
            }
            foreach (GameObject root in roots)
            {
                Undo.DestroyObjectImmediate(root);
            }
            return roots.Count;
        }
    }
}

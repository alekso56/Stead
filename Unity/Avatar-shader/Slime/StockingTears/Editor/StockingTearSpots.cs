using System.Collections.Generic;
using UnityEngine;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>One place on a stocking that can be torn.</summary>
    public struct TearSpot
    {
        public int Index;
        public Vector3 Centre;     // avatar space, on the stocking surface
        public Vector3 Normal;     // outward from the leg
        public Vector3 Along;      // down the leg
        public Vector3 Across;     // around the leg
        public Transform Bone;     // the leg bone it moves with
    }

    /// <summary>Places tear spots on a stocking and bakes the data the tear shader measures them in.</summary>
    public static class StockingTearSpots
    {
        public const int SpotsPerLeg = 6;
        /// <summary>The tear shaders handle this many spots (_Tear0.._Tear11).</summary>
        public const int MaxSpots = SpotsPerLeg * 2;
        private const float SliceHalfHeight = 0.015f;
        // Spots sit between these fractions of the stocking's height, measured from its top.
        private const float TopMargin = 0.12f;
        private const float BottomMargin = 0.12f;

        /// <summary>
        /// Three heights down the stocking, each with a spot on the front and one on the outer side.
        /// <paramref name="outward"/> is +1 for the right leg and -1 for the left (avatar space +X is her right).
        /// </summary>
        public static List<TearSpot> Place(Vector3[] stockingPoints, int firstIndex, float outward, Transform upperLeg, Transform lowerLeg, Transform foot, Transform avatar)
        {
            float top = float.NegativeInfinity;
            float bottom = float.PositiveInfinity;
            foreach (Vector3 p in stockingPoints)
            {
                top = Mathf.Max(top, p.y);
                bottom = Mathf.Min(bottom, p.y);
            }

            Vector3 knee = avatar.InverseTransformPoint(lowerLeg.position);
            Vector3 hip = avatar.InverseTransformPoint(upperLeg.position);
            Vector3 ankle = avatar.InverseTransformPoint(foot.position);
            // Pantyhose reach up to the waist: keep the spots on the leg.
            top = Mathf.Min(top, hip.y);
            var directions = new[] { Vector3.forward, new Vector3(outward, 0f, 0.35f).normalized };

            var spots = new List<TearSpot>();
            for (int row = 0; row < 3; row++)
            {
                float height = Mathf.Lerp(top - (top - bottom) * TopMargin, bottom + (top - bottom) * BottomMargin, row / 2f);
                Vector3 centroid;
                if (!SliceCentroid(stockingPoints, height, out centroid))
                {
                    continue;
                }
                bool belowKnee = height < knee.y;
                Vector3 axis = belowKnee ? (ankle - knee).normalized : (knee - hip).normalized;
                foreach (Vector3 direction in directions)
                {
                    Vector3 best = centroid;
                    float bestDot = float.NegativeInfinity;
                    foreach (Vector3 p in stockingPoints)
                    {
                        if (Mathf.Abs(p.y - height) > SliceHalfHeight)
                        {
                            continue;
                        }
                        float d = Vector3.Dot(p - centroid, direction);
                        if (d > bestDot)
                        {
                            bestDot = d;
                            best = p;
                        }
                    }
                    Vector3 normal = Vector3.ProjectOnPlane(best - centroid, axis).normalized;
                    spots.Add(new TearSpot
                    {
                        Index = firstIndex + spots.Count,
                        Centre = best,
                        Normal = normal,
                        Along = axis,
                        Across = Vector3.Cross(axis, normal).normalized,
                        Bone = belowKnee ? lowerLeg : upperLeg,
                    });
                }
            }
            return spots;
        }

        /// <summary>
        /// The spots for the tear shaders: one column per spot index, rows centre / down the leg / out of the leg.
        /// Unused columns sit far away so they never match.
        /// </summary>
        public static Texture2D BuildSpotTexture(IList<TearSpot> spots, int columns)
        {
            var texture = new Texture2D(columns, 3, TextureFormat.RGBAFloat, false, true)
            {
                name = "Tear Spots",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            for (int x = 0; x < columns; x++)
            {
                texture.SetPixel(x, 0, new Color(1000f, 1000f, 1000f, 0f));
                texture.SetPixel(x, 1, new Color(0f, -1f, 0f, 0f));
                texture.SetPixel(x, 2, new Color(0f, 0f, 1f, 0f));
            }
            foreach (TearSpot spot in spots)
            {
                texture.SetPixel(spot.Index, 0, new Color(spot.Centre.x, spot.Centre.y, spot.Centre.z, 1f));
                texture.SetPixel(spot.Index, 1, new Color(spot.Along.x, spot.Along.y, spot.Along.z, 0f));
                texture.SetPixel(spot.Index, 2, new Color(spot.Normal.x, spot.Normal.y, spot.Normal.z, 0f));
            }
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>A skinned renderer's current shape (pose and blendshapes applied), in avatar space.</summary>
        public static Vector3[] BakePoints(SkinnedMeshRenderer renderer, Transform avatar)
        {
            var baked = new Mesh();
            renderer.BakeMesh(baked, true);
            Vector3[] points = baked.vertices;
            Object.DestroyImmediate(baked);
            Matrix4x4 toAvatar = avatar.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = toAvatar.MultiplyPoint3x4(points[i]);
            }
            return points;
        }

        private static bool SliceCentroid(Vector3[] points, float height, out Vector3 centroid)
        {
            centroid = Vector3.zero;
            int n = 0;
            foreach (Vector3 p in points)
            {
                if (Mathf.Abs(p.y - height) <= SliceHalfHeight)
                {
                    centroid += p;
                    n++;
                }
            }
            if (n == 0)
            {
                return false;
            }
            centroid /= n;
            return true;
        }
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace AstraAva.DimensionalGlow.Editor
{
    /// <summary>Distances (metres) that shape the glow skin around a garment's hem.</summary>
    [System.Serializable]
    public struct UnderHemGlowSettings
    {
        [Tooltip("How far down the stomach the glow skin reaches below the hem.")]
        public float belowHem;

        [Tooltip("How far up under the garment the glow skin reaches above the hem.")]
        public float aboveHem;

        [Tooltip("How far the glow skin floats above the body surface.")]
        public float surfaceOffset;

        [Tooltip("A fabric-to-skin gap this wide counts as fully open (brightest).")]
        public float fullyOpenGap;

        public static UnderHemGlowSettings Default => new UnderHemGlowSettings
        {
            belowHem = 0.05f,
            aboveHem = 0.04f,
            surfaceOffset = 0.0015f,
            fullyOpenGap = 0.03f,
        };
    }

    /// <summary>Outcome of building a glow skin: either a mesh or an explanation of what was missing.</summary>
    public sealed class UnderHemGlowBuildResult
    {
        public Mesh Mesh { get; private set; }
        public string Error { get; private set; }
        public int HemPointCount { get; private set; }
        public float HemHalfSpan { get; private set; }

        public bool Succeeded => Mesh != null;

        public static UnderHemGlowBuildResult Failure(string error) => new UnderHemGlowBuildResult { Error = error };

        public static UnderHemGlowBuildResult Success(Mesh mesh, int hemPoints, float halfSpan) =>
            new UnderHemGlowBuildResult { Mesh = mesh, HemPointCount = hemPoints, HemHalfSpan = halfSpan };
    }

    /// <summary>
    /// Builds the thin skinned "glow skin" the DimensionalGlow shader is drawn on: the patch of body
    /// skin around and below the front hem of a garment, lifted slightly off the body, sharing the
    /// body's bones, bind poses and blendshapes so it follows the body exactly.
    /// Everything is measured in the avatar root's space (forward = +Z, up = +Y), in the current pose.
    /// </summary>
    public static class UnderHemGlowBuilder
    {
        // The hem is the garment's open edge in the lowest part of the garment, on its front half.
        private const float HemBandFraction = 0.3f;
        private const float HemBinWidth = 0.005f;

        // How the fabric-to-skin gap is measured along the hem.
        private const int GapSampleCount = 31;
        private const float GapProbeBelowHem = 0.008f;
        private const float GapProbeRadius = 0.006f;

        // Body triangles must be on the front and not face backwards.
        private const float MinForwardNormal = -0.3f;
        private const float HemEndMargin = 0.01f;
        private const float MaxAcrossCoordinate = 1.2f;

        public static UnderHemGlowBuildResult Build(
            Transform avatarRoot,
            SkinnedMeshRenderer body,
            SkinnedMeshRenderer garment,
            UnderHemGlowSettings settings)
        {
            if (avatarRoot == null || body == null || garment == null)
            {
                return UnderHemGlowBuildResult.Failure("Choose the avatar, its body mesh and the garment first.");
            }
            if (body.sharedMesh == null || garment.sharedMesh == null)
            {
                return UnderHemGlowBuildResult.Failure("The body or garment renderer has no mesh.");
            }

            // Avatar space without scale, so distances stay in metres.
            Matrix4x4 worldToAvatar = Matrix4x4.TRS(avatarRoot.position, avatarRoot.rotation, Vector3.one).inverse;

            List<Vector3> hem = TraceFrontHem(garment, worldToAvatar);
            if (hem.Count < 2)
            {
                return UnderHemGlowBuildResult.Failure(
                    "Couldn't find an open hem on the front of '" + garment.name + "'. " +
                    "The garment needs a bottom edge on the side the avatar faces.");
            }

            BakedSurface surface = BakedSurface.FromRenderer(body, worldToAvatar);
            float hemMinX = hem[0].x;
            float hemMaxX = hem[hem.Count - 1].x;
            float halfSpan = Mathf.Max(-hemMinX, hemMaxX);
            float[] gaps = MeasureGaps(hem, surface, settings.fullyOpenGap);

            List<int> sourceVertices;
            List<int> triangles;
            SelectSkinUnderHem(body.sharedMesh, surface, hem, settings, out sourceVertices, out triangles);
            if (sourceVertices.Count == 0)
            {
                return UnderHemGlowBuildResult.Failure(
                    "No body skin was found under the hem of '" + garment.name + "'. " +
                    "Check that the body and garment are on the same avatar and the avatar faces +Z.");
            }

            Mesh mesh = CreateGlowMesh(body.sharedMesh, surface, hem, gaps, sourceVertices, triangles, settings, halfSpan);
            mesh.name = avatarRoot.name + " " + garment.name + " UnderHemGlow";
            return UnderHemGlowBuildResult.Success(mesh, hem.Count, halfSpan);
        }

        /// <summary>The garment's front hem as points sorted left to right, one per narrow X bin.</summary>
        private static List<Vector3> TraceFrontHem(SkinnedMeshRenderer garment, Matrix4x4 worldToAvatar)
        {
            var baked = new Mesh();
            garment.BakeMesh(baked, true);
            Vector3[] local = baked.vertices;
            Matrix4x4 toAvatar = worldToAvatar * garment.transform.localToWorldMatrix;
            var points = new Vector3[local.Length];
            var bounds = new Bounds(toAvatar.MultiplyPoint3x4(local[0]), Vector3.zero);
            for (int i = 0; i < local.Length; i++)
            {
                points[i] = toAvatar.MultiplyPoint3x4(local[i]);
                bounds.Encapsulate(points[i]);
            }
            Object.DestroyImmediate(baked);

            float hemTop = bounds.min.y + bounds.size.y * HemBandFraction;
            var frontMostPerBin = new Dictionary<int, Vector3>();
            foreach (int index in OpenEdgeVertices(garment.sharedMesh.triangles))
            {
                Vector3 p = points[index];
                if (p.y > hemTop || p.z < bounds.center.z)
                {
                    continue;
                }
                int bin = Mathf.RoundToInt(p.x / HemBinWidth);
                Vector3 existing;
                if (!frontMostPerBin.TryGetValue(bin, out existing) || p.z > existing.z)
                {
                    frontMostPerBin[bin] = p;
                }
            }

            var hem = new List<Vector3>(frontMostPerBin.Values);
            hem.Sort((a, b) => a.x.CompareTo(b.x));
            return hem;
        }

        /// <summary>Vertices on edges used by only one triangle, i.e. the mesh's open edges.</summary>
        private static HashSet<int> OpenEdgeVertices(int[] triangles)
        {
            var useCount = new Dictionary<long, int>();
            for (int t = 0; t < triangles.Length; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    long key = EdgeKey(triangles[t + e], triangles[t + (e + 1) % 3]);
                    int count;
                    useCount.TryGetValue(key, out count);
                    useCount[key] = count + 1;
                }
            }

            var vertices = new HashSet<int>();
            foreach (KeyValuePair<long, int> edge in useCount)
            {
                if (edge.Value == 1)
                {
                    vertices.Add((int)(edge.Key >> 32));
                    vertices.Add((int)(edge.Key & 0xffffffff));
                }
            }
            return vertices;
        }

        private static long EdgeKey(int a, int b)
        {
            return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        }

        private static Vector3 HemAt(List<Vector3> hem, float x)
        {
            if (x <= hem[0].x)
            {
                return hem[0];
            }
            for (int i = 1; i < hem.Count; i++)
            {
                if (x <= hem[i].x)
                {
                    return Vector3.Lerp(hem[i - 1], hem[i], Mathf.InverseLerp(hem[i - 1].x, hem[i].x, x));
                }
            }
            return hem[hem.Count - 1];
        }

        /// <summary>How far the fabric stands off the skin along the hem, 0..1 (1 = fully open).</summary>
        private static float[] MeasureGaps(List<Vector3> hem, BakedSurface surface, float fullyOpenGap)
        {
            var gaps = new float[GapSampleCount];
            float minX = hem[0].x;
            float maxX = hem[hem.Count - 1].x;
            for (int g = 0; g < GapSampleCount; g++)
            {
                float x = Mathf.Lerp(minX, maxX, g / (float)(GapSampleCount - 1));
                Vector3 hemPoint = HemAt(hem, x);
                float probeY = hemPoint.y - GapProbeBelowHem;
                float skinZ = float.NegativeInfinity;
                foreach (Vector3 p in surface.Positions)
                {
                    if (Mathf.Abs(p.x - x) < GapProbeRadius && Mathf.Abs(p.y - probeY) < GapProbeRadius && p.z > skinZ)
                    {
                        skinZ = p.z;
                    }
                }
                gaps[g] = float.IsNegativeInfinity(skinZ) ? 0f : Mathf.Clamp01((hemPoint.z - skinZ) / fullyOpenGap);
            }
            return gaps;
        }

        private static float GapAt(float[] gaps, List<Vector3> hem, float x)
        {
            float f = Mathf.InverseLerp(hem[0].x, hem[hem.Count - 1].x, x) * (gaps.Length - 1);
            int a = Mathf.Clamp(Mathf.FloorToInt(f), 0, gaps.Length - 1);
            int b = Mathf.Min(a + 1, gaps.Length - 1);
            return Mathf.Lerp(gaps[a], gaps[b], f - a);
        }

        private static void SelectSkinUnderHem(
            Mesh bodyMesh,
            BakedSurface surface,
            List<Vector3> hem,
            UnderHemGlowSettings settings,
            out List<int> sourceVertices,
            out List<int> triangles)
        {
            float minX = hem[0].x - HemEndMargin;
            float maxX = hem[hem.Count - 1].x + HemEndMargin;
            var selected = new bool[surface.Positions.Length];
            for (int i = 0; i < selected.Length; i++)
            {
                Vector3 p = surface.Positions[i];
                if (p.x < minX || p.x > maxX || p.z < surface.CenterZ || surface.Normals[i].z < MinForwardNormal)
                {
                    continue;
                }
                float hemY = HemAt(hem, p.x).y;
                selected[i] = p.y <= hemY + settings.aboveHem && p.y >= hemY - settings.belowHem;
            }

            var remap = new Dictionary<int, int>();
            sourceVertices = new List<int>();
            triangles = new List<int>();
            int[] bodyTriangles = bodyMesh.triangles;
            for (int t = 0; t < bodyTriangles.Length; t += 3)
            {
                int a = bodyTriangles[t];
                int b = bodyTriangles[t + 1];
                int c = bodyTriangles[t + 2];
                if (!selected[a] || !selected[b] || !selected[c])
                {
                    continue;
                }
                foreach (int source in new[] { a, b, c })
                {
                    int copy;
                    if (!remap.TryGetValue(source, out copy))
                    {
                        copy = sourceVertices.Count;
                        remap[source] = copy;
                        sourceVertices.Add(source);
                    }
                    triangles.Add(copy);
                }
            }
        }

        private static Mesh CreateGlowMesh(
            Mesh bodyMesh,
            BakedSurface surface,
            List<Vector3> hem,
            float[] gaps,
            List<int> sourceVertices,
            List<int> triangles,
            UnderHemGlowSettings settings,
            float halfSpan)
        {
            Vector3[] bindPositions = bodyMesh.vertices;
            Vector3[] bindNormals = bodyMesh.normals;
            BoneWeight[] bodyWeights = bodyMesh.boneWeights;
            float bindUnitsPerMetre = bodyMesh.bounds.size.magnitude / Mathf.Max(1e-6f, surface.Bounds.size.magnitude);

            int count = sourceVertices.Count;
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var hemCoordinates = new Vector2[count];
            var gapCoordinates = new Vector2[count];
            var weights = new BoneWeight[count];
            for (int i = 0; i < count; i++)
            {
                int source = sourceVertices[i];
                Vector3 p = surface.Positions[source];
                positions[i] = bindPositions[source] + bindNormals[source] * settings.surfaceOffset * bindUnitsPerMetre;
                normals[i] = bindNormals[source];
                weights[i] = bodyWeights[source];
                // UV0: x = across the hem (-1..1 between its ends), y = distance below the hem
                // (0 at the hem, 1 at the bottom of the patch). UV1.x = fabric gap there.
                hemCoordinates[i] = new Vector2(
                    Mathf.Clamp(p.x / halfSpan, -MaxAcrossCoordinate, MaxAcrossCoordinate),
                    (HemAt(hem, p.x).y - p.y) / settings.belowHem);
                gapCoordinates[i] = new Vector2(GapAt(gaps, hem, p.x), 0f);
            }

            var mesh = new Mesh();
            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.uv = hemCoordinates;
            mesh.uv2 = gapCoordinates;
            mesh.triangles = triangles.ToArray();
            mesh.boneWeights = weights;
            mesh.bindposes = bodyMesh.bindposes;
            CopyBlendShapes(bodyMesh, mesh, sourceVertices);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Copies every blendshape for the chosen vertices, so body reshapes carry over.</summary>
        internal static void CopyBlendShapes(Mesh from, Mesh to, List<int> sourceVertices)
        {
            var deltaPositions = new Vector3[from.vertexCount];
            var deltaNormals = new Vector3[from.vertexCount];
            var deltaTangents = new Vector3[from.vertexCount];
            for (int shape = 0; shape < from.blendShapeCount; shape++)
            {
                for (int frame = 0; frame < from.GetBlendShapeFrameCount(shape); frame++)
                {
                    from.GetBlendShapeFrameVertices(shape, frame, deltaPositions, deltaNormals, deltaTangents);
                    var positions = new Vector3[sourceVertices.Count];
                    var normals = new Vector3[sourceVertices.Count];
                    for (int i = 0; i < sourceVertices.Count; i++)
                    {
                        positions[i] = deltaPositions[sourceVertices[i]];
                        normals[i] = deltaNormals[sourceVertices[i]];
                    }
                    to.AddBlendShapeFrame(from.GetBlendShapeName(shape), from.GetBlendShapeFrameWeight(shape, frame), positions, normals, null);
                }
            }
        }

        /// <summary>A skinned renderer's current shape (pose and blendshapes applied), in avatar space.</summary>
        private sealed class BakedSurface
        {
            public Vector3[] Positions { get; private set; }
            public Vector3[] Normals { get; private set; }
            public Bounds Bounds { get; private set; }
            public float CenterZ => Bounds.center.z;

            public static BakedSurface FromRenderer(SkinnedMeshRenderer renderer, Matrix4x4 worldToAvatar)
            {
                var baked = new Mesh();
                renderer.BakeMesh(baked, true);
                Vector3[] local = baked.vertices;
                Vector3[] localNormals = baked.normals;
                Object.DestroyImmediate(baked);

                Matrix4x4 toAvatar = worldToAvatar * renderer.transform.localToWorldMatrix;
                var positions = new Vector3[local.Length];
                var normals = new Vector3[local.Length];
                var bounds = new Bounds(toAvatar.MultiplyPoint3x4(local[0]), Vector3.zero);
                for (int i = 0; i < local.Length; i++)
                {
                    positions[i] = toAvatar.MultiplyPoint3x4(local[i]);
                    normals[i] = toAvatar.MultiplyVector(localNormals[i]).normalized;
                    bounds.Encapsulate(positions[i]);
                }
                return new BakedSurface { Positions = positions, Normals = normals, Bounds = bounds };
            }
        }
    }
}

using System.Collections.Generic;
using AstraAva.DimensionalGlow.Editor;
using UnityEngine;

namespace AstraAva.SlimeLiquid.Editor
{
    /// <summary>Builds the meshes for the slime liquid: the liquid skin inside the body, and the straw.</summary>
    public static class SlimeLiquidMeshes
    {
        private const int StrawSides = 12;
        private const int StrawSamples = 48;

        /// <summary>
        /// A copy of the whole body, pulled inward by <paramref name="insetMetres"/> along its normals,
        /// sharing the body's bones, bind poses and blendshapes. All of the body's sub-meshes are merged.
        /// </summary>
        public static Mesh BuildLiquidSkin(SkinnedMeshRenderer body, float insetMetres)
        {
            Mesh source = body.sharedMesh;
            int vertexCount = source.vertexCount;
            Vector3[] positions = source.vertices;
            Vector3[] normals = source.normals;
            float bindUnitsPerMetre = BindUnitsPerMetre(body);

            var inset = new Vector3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                inset[i] = positions[i] - normals[i] * insetMetres * bindUnitsPerMetre;
            }

            var allTriangles = new List<int>();
            for (int sub = 0; sub < source.subMeshCount; sub++)
            {
                allTriangles.AddRange(source.GetTriangles(sub));
            }

            var allVertices = new List<int>(vertexCount);
            for (int i = 0; i < vertexCount; i++)
            {
                allVertices.Add(i);
            }

            var mesh = new Mesh { name = body.name + " LiquidSkin" };
            mesh.indexFormat = vertexCount > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = inset;
            mesh.normals = normals;
            mesh.triangles = allTriangles.ToArray();
            mesh.boneWeights = source.boneWeights;
            mesh.bindposes = source.bindposes;
            UnderHemGlowBuilder.CopyBlendShapes(source, mesh, allVertices);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// An open tube through the given points (Catmull-Rom smoothed). UV0.y runs 0 at the first point
        /// to 1 at the last; UV0.x goes around the tube.
        /// </summary>
        public static Mesh BuildStraw(IList<Vector3> points, float radius)
        {
            var centres = new Vector3[StrawSamples];
            for (int s = 0; s < StrawSamples; s++)
            {
                centres[s] = SampleSpline(points, s / (float)(StrawSamples - 1));
            }

            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            Vector3 previousSide = Vector3.zero;
            for (int s = 0; s < StrawSamples; s++)
            {
                Vector3 tangent = (centres[Mathf.Min(s + 1, StrawSamples - 1)] - centres[Mathf.Max(s - 1, 0)]).normalized;
                // Parallel transport keeps the rings from twisting along the bend.
                Vector3 side = s == 0
                    ? Vector3.Cross(tangent, Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right).normalized
                    : Vector3.ProjectOnPlane(previousSide, tangent).normalized;
                previousSide = side;
                Vector3 up = Vector3.Cross(side, tangent);

                for (int k = 0; k <= StrawSides; k++)
                {
                    float angle = k / (float)StrawSides * Mathf.PI * 2f;
                    Vector3 normal = side * Mathf.Cos(angle) + up * Mathf.Sin(angle);
                    vertices.Add(centres[s] + normal * radius);
                    normals.Add(normal);
                    uvs.Add(new Vector2(k / (float)StrawSides, s / (float)(StrawSamples - 1)));
                }
            }

            var triangles = new List<int>();
            int ring = StrawSides + 1;
            for (int s = 0; s < StrawSamples - 1; s++)
            {
                for (int k = 0; k < StrawSides; k++)
                {
                    int a = s * ring + k;
                    int b = a + ring;
                    triangles.Add(a); triangles.Add(b); triangles.Add(a + 1);
                    triangles.Add(a + 1); triangles.Add(b); triangles.Add(b + 1);
                }
            }

            var mesh = new Mesh { name = "SlimeStraw" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Vector3 SampleSpline(IList<Vector3> points, float t)
        {
            int segments = points.Count - 1;
            float scaled = Mathf.Clamp01(t) * segments;
            int i = Mathf.Min(Mathf.FloorToInt(scaled), segments - 1);
            float u = scaled - i;
            Vector3 p0 = points[Mathf.Max(i - 1, 0)];
            Vector3 p1 = points[i];
            Vector3 p2 = points[i + 1];
            Vector3 p3 = points[Mathf.Min(i + 2, points.Count - 1)];
            return 0.5f * (2f * p1 + (-p0 + p2) * u + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u * u + (-p0 + 3f * p1 - 3f * p2 + p3) * u * u * u);
        }

        private static float BindUnitsPerMetre(SkinnedMeshRenderer body)
        {
            var baked = new Mesh();
            body.BakeMesh(baked, true);
            float worldSize = baked.bounds.size.magnitude * body.transform.lossyScale.x;
            Object.DestroyImmediate(baked);
            return body.sharedMesh.bounds.size.magnitude / Mathf.Max(1e-6f, worldSize);
        }
    }
}

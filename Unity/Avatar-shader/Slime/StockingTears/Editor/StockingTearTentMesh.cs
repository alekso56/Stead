using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace AstraAva.StockingTears.Editor
{
    /// <summary>
    /// Builds the tearable copy of a stocking mesh:
    ///   - every vertex's avatar-space rest position (in the pose the avatar was in at install time) in its vertex
    ///     colour, stored as float32; the tear shader measures the tear pattern in it, so the pattern stays on the fabric;
    ///   - the fabric around each tear spot subdivided finer (the stockings are a few cm per triangle, too coarse to
    ///     tent into a cone);
    ///   - that fabric skinned to the spot's grab bone tip, fully at the spot centre and fading out over a few cm,
    ///     so it tents out toward a hand pulling the tip.
    /// Sub-meshes, UVs, normals, tangents, bones, bind poses and every blendshape frame are kept and interpolated.
    /// </summary>
    public static class StockingTearTentMesh
    {
        /// <summary>Half-sizes (metres) of the patch that follows a grab, across and down the leg.</summary>
        public const float TentRadiusAcross = 0.045f;
        public const float TentRadiusAlong = 0.05f;
        /// <summary>Profile of the tent: higher is a sharper peak at the grab point.</summary>
        private const float TentSharpness = 1.6f;
        /// <summary>Only this side of the leg follows (same reach as the tear shader).</summary>
        private const float SideReach = 0.035f;
        /// <summary>
        /// Refinement passes and how far out (in tent patch sizes) each one reaches: the whole patch once, so its slope
        /// is smooth, then once more around the peak, where the cone bends most.
        /// </summary>
        private static readonly float[] RefineReach = { 1.05f, 0.5f };
        private const int MaxAddedVertices = 12000;

        /// <summary>A grab bone the fabric around a spot is skinned to.</summary>
        public struct TentBone
        {
            public TearSpot Spot;
            public Transform Tip;
        }

        /// <summary>The mesh data being refined, one list entry per vertex.</summary>
        private sealed class WorkingMesh
        {
            public readonly List<Vector3> Positions = new List<Vector3>();
            public readonly List<Vector3> Normals = new List<Vector3>();
            public readonly List<Vector4> Tangents = new List<Vector4>();
            public readonly List<Vector3> Rest = new List<Vector3>();
            public readonly List<List<Vector4>> Uvs = new List<List<Vector4>>();
            public readonly List<int> UvChannels = new List<int>();
            public readonly List<BoneWeight> Weights = new List<BoneWeight>();
            /// <summary>Vertices at the same place (split at UV seams) share one id, so neighbours split the same edges.</summary>
            public readonly List<int> PlaceIds = new List<int>();
            public readonly List<BlendShapeFrameData> Frames = new List<BlendShapeFrameData>();
            public readonly List<List<int>> Triangles = new List<List<int>>();
            public int PlaceCount;
            public int OriginalCount;
            public int Count => Positions.Count;
        }

        private sealed class BlendShapeFrameData
        {
            public string Name;
            public float Weight;
            public List<Vector3> Vertices;
            public List<Vector3> Normals;
            public List<Vector3> Tangents;
        }

        /// <summary>
        /// The tearable copy of <paramref name="source"/>. <paramref name="restPositions"/> are its vertices in avatar space
        /// (as the renderer shows them now); <paramref name="currentBones"/> are the renderer's bones. The tips get bone
        /// indices after the existing ones, in order, and their bind poses are appended.
        /// </summary>
        public static Mesh Build(Mesh source, Vector3[] restPositions, Transform[] currentBones, IList<TentBone> tents)
        {
            WorkingMesh working = Load(source, restPositions);
            foreach (float reach in RefineReach)
            {
                if (!Refine(working, tents, reach))
                {
                    break;
                }
            }

            var bindposes = new List<Matrix4x4>(source.bindposes);
            for (int k = 0; k < tents.Count; k++)
            {
                bindposes.Add(TipBindpose(working, source.bindposes, currentBones, tents[k]));
            }
            ApplyTentWeights(working, tents, currentBones.Length);
            return Save(working, source, bindposes);
        }

        private static WorkingMesh Load(Mesh source, Vector3[] restPositions)
        {
            var working = new WorkingMesh();
            source.GetVertices(working.Positions);
            source.GetNormals(working.Normals);
            source.GetTangents(working.Tangents);
            int count = source.vertexCount;
            while (working.Normals.Count < count)
            {
                working.Normals.Add(Vector3.up);
            }
            while (working.Tangents.Count < count)
            {
                working.Tangents.Add(new Vector4(1f, 0f, 0f, 1f));
            }
            working.Rest.AddRange(restPositions);
            for (int channel = 0; channel < 8; channel++)
            {
                if (!source.HasVertexAttribute(VertexAttribute.TexCoord0 + channel))
                {
                    continue;
                }
                var uvs = new List<Vector4>();
                source.GetUVs(channel, uvs);
                working.UvChannels.Add(channel);
                working.Uvs.Add(uvs);
            }
            BoneWeight[] weights = source.boneWeights;
            working.Weights.AddRange(weights.Length == count ? weights : new BoneWeight[count]);

            var places = new Dictionary<Vector3Int, int>();
            foreach (Vector3 p in working.Positions)
            {
                var key = new Vector3Int(Mathf.RoundToInt(p.x * 1e5f), Mathf.RoundToInt(p.y * 1e5f), Mathf.RoundToInt(p.z * 1e5f));
                if (!places.TryGetValue(key, out int id))
                {
                    id = places.Count;
                    places.Add(key, id);
                }
                working.PlaceIds.Add(id);
            }
            working.PlaceCount = places.Count;

            for (int shape = 0; shape < source.blendShapeCount; shape++)
            {
                for (int frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
                {
                    var vertices = new Vector3[count];
                    var normals = new Vector3[count];
                    var tangents = new Vector3[count];
                    source.GetBlendShapeFrameVertices(shape, frame, vertices, normals, tangents);
                    working.Frames.Add(new BlendShapeFrameData
                    {
                        Name = source.GetBlendShapeName(shape),
                        Weight = source.GetBlendShapeFrameWeight(shape, frame),
                        Vertices = new List<Vector3>(vertices),
                        Normals = new List<Vector3>(normals),
                        Tangents = new List<Vector3>(tangents),
                    });
                }
            }
            for (int sub = 0; sub < source.subMeshCount; sub++)
            {
                working.Triangles.Add(new List<int>(source.GetTriangles(sub)));
            }
            working.OriginalCount = count;
            return working;
        }

        /// <summary>
        /// Splits every edge of the triangles near a tent at its midpoint (each such triangle becomes four); a neighbour
        /// with only some of its edges split becomes two or three triangles, so no cracks open. False if nothing changed.
        /// </summary>
        private static bool Refine(WorkingMesh working, IList<TentBone> tents, float reach)
        {
            var splitEdges = new HashSet<long>();
            foreach (List<int> triangles in working.Triangles)
            {
                for (int t = 0; t < triangles.Count; t += 3)
                {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    if (!NearTent(working.Rest[a], tents, reach) && !NearTent(working.Rest[b], tents, reach) && !NearTent(working.Rest[c], tents, reach))
                    {
                        continue;
                    }
                    splitEdges.Add(PlaceEdge(working, a, b));
                    splitEdges.Add(PlaceEdge(working, b, c));
                    splitEdges.Add(PlaceEdge(working, c, a));
                }
            }
            if (splitEdges.Count == 0 || working.Count + splitEdges.Count * 2 > working.OriginalCount + MaxAddedVertices)
            {
                return false;
            }

            var midpoints = new Dictionary<long, int>();
            var midpointPlaces = new Dictionary<long, int>();
            for (int sub = 0; sub < working.Triangles.Count; sub++)
            {
                List<int> triangles = working.Triangles[sub];
                var refined = new List<int>(triangles.Count * 2);
                for (int t = 0; t < triangles.Count; t += 3)
                {
                    var v = new[] { triangles[t], triangles[t + 1], triangles[t + 2] };
                    var split = new bool[3];
                    int splitCount = 0;
                    for (int e = 0; e < 3; e++)
                    {
                        split[e] = splitEdges.Contains(PlaceEdge(working, v[e], v[(e + 1) % 3]));
                        splitCount += split[e] ? 1 : 0;
                    }
                    if (splitCount == 0)
                    {
                        refined.AddRange(v);
                        continue;
                    }
                    // Rotate so the split edges come first (one split: edge 0; two splits: edges 0 and 1).
                    int shift = 0;
                    if (splitCount == 1)
                    {
                        shift = split[0] ? 0 : split[1] ? 1 : 2;
                    }
                    else if (splitCount == 2)
                    {
                        shift = !split[2] ? 0 : !split[0] ? 1 : 2;
                    }
                    int v0 = v[shift], v1 = v[(shift + 1) % 3], v2 = v[(shift + 2) % 3];
                    if (splitCount == 3)
                    {
                        int m01 = Midpoint(working, v0, v1, midpoints, midpointPlaces);
                        int m12 = Midpoint(working, v1, v2, midpoints, midpointPlaces);
                        int m20 = Midpoint(working, v2, v0, midpoints, midpointPlaces);
                        refined.AddRange(new[] { v0, m01, m20, m01, v1, m12, m20, m12, v2, m01, m12, m20 });
                    }
                    else if (splitCount == 2)
                    {
                        int m01 = Midpoint(working, v0, v1, midpoints, midpointPlaces);
                        int m12 = Midpoint(working, v1, v2, midpoints, midpointPlaces);
                        refined.AddRange(new[] { m01, v1, m12, v0, m01, m12, v0, m12, v2 });
                    }
                    else
                    {
                        int m01 = Midpoint(working, v0, v1, midpoints, midpointPlaces);
                        refined.AddRange(new[] { v0, m01, v2, m01, v1, v2 });
                    }
                }
                working.Triangles[sub] = refined;
            }
            return true;
        }

        private static bool NearTent(Vector3 rest, IList<TentBone> tents, float reach)
        {
            foreach (TentBone tent in tents)
            {
                if (TentDistance(rest, tent.Spot) < reach)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Elliptical distance from a spot in units of the tent patch size; large off this side of the leg.</summary>
        private static float TentDistance(Vector3 rest, TearSpot spot)
        {
            Vector3 offset = rest - spot.Centre;
            if (Mathf.Abs(Vector3.Dot(offset, spot.Normal)) > SideReach)
            {
                return float.PositiveInfinity;
            }
            float across = Vector3.Dot(offset, spot.Across) / TentRadiusAcross;
            float along = Vector3.Dot(offset, spot.Along) / TentRadiusAlong;
            return Mathf.Sqrt(across * across + along * along);
        }

        private static long PlaceEdge(WorkingMesh working, int a, int b)
        {
            long pa = working.PlaceIds[a];
            long pb = working.PlaceIds[b];
            return pa < pb ? (pa << 32) | pb : (pb << 32) | pa;
        }

        /// <summary>The vertex halfway along edge a-b (shared by both triangles on that edge), made on first use.</summary>
        private static int Midpoint(WorkingMesh working, int a, int b, Dictionary<long, int> midpoints, Dictionary<long, int> midpointPlaces)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (midpoints.TryGetValue(key, out int existing))
            {
                return existing;
            }
            int index = working.Count;
            working.Positions.Add((working.Positions[a] + working.Positions[b]) * 0.5f);
            working.Normals.Add((working.Normals[a] + working.Normals[b]).normalized);
            Vector4 ta = working.Tangents[a];
            Vector4 tb = working.Tangents[b];
            Vector3 tangent = ((Vector3)ta + (Vector3)tb).normalized;
            working.Tangents.Add(new Vector4(tangent.x, tangent.y, tangent.z, ta.w));
            working.Rest.Add((working.Rest[a] + working.Rest[b]) * 0.5f);
            foreach (List<Vector4> uvs in working.Uvs)
            {
                uvs.Add((uvs[a] + uvs[b]) * 0.5f);
            }
            working.Weights.Add(BlendWeights(working.Weights[a], working.Weights[b]));
            foreach (BlendShapeFrameData frame in working.Frames)
            {
                frame.Vertices.Add((frame.Vertices[a] + frame.Vertices[b]) * 0.5f);
                frame.Normals.Add((frame.Normals[a] + frame.Normals[b]) * 0.5f);
                frame.Tangents.Add((frame.Tangents[a] + frame.Tangents[b]) * 0.5f);
            }
            long placeKey = PlaceEdge(working, a, b);
            if (!midpointPlaces.TryGetValue(placeKey, out int place))
            {
                place = working.PlaceCount++;
                midpointPlaces.Add(placeKey, place);
            }
            working.PlaceIds.Add(place);
            midpoints.Add(key, index);
            return index;
        }

        private static BoneWeight BlendWeights(BoneWeight a, BoneWeight b)
        {
            var influences = new Dictionary<int, float>();
            AddInfluences(influences, a, 0.5f);
            AddInfluences(influences, b, 0.5f);
            return ToBoneWeight(influences);
        }

        private static void AddInfluences(Dictionary<int, float> influences, BoneWeight weight, float scale)
        {
            AddInfluence(influences, weight.boneIndex0, weight.weight0 * scale);
            AddInfluence(influences, weight.boneIndex1, weight.weight1 * scale);
            AddInfluence(influences, weight.boneIndex2, weight.weight2 * scale);
            AddInfluence(influences, weight.boneIndex3, weight.weight3 * scale);
        }

        private static void AddInfluence(Dictionary<int, float> influences, int bone, float weight)
        {
            if (weight <= 0f)
            {
                return;
            }
            influences.TryGetValue(bone, out float existing);
            influences[bone] = existing + weight;
        }

        /// <summary>The four strongest influences, renormalised to add up to one.</summary>
        private static BoneWeight ToBoneWeight(Dictionary<int, float> influences)
        {
            var sorted = new List<KeyValuePair<int, float>>(influences);
            sorted.Sort((x, y) => y.Value.CompareTo(x.Value));
            if (sorted.Count > 4)
            {
                sorted.RemoveRange(4, sorted.Count - 4);
            }
            float total = 0f;
            foreach (KeyValuePair<int, float> influence in sorted)
            {
                total += influence.Value;
            }
            var result = new BoneWeight();
            if (total <= 0f)
            {
                result.weight0 = 1f;
                return result;
            }
            for (int i = 0; i < sorted.Count; i++)
            {
                float w = sorted[i].Value / total;
                switch (i)
                {
                    case 0: result.boneIndex0 = sorted[i].Key; result.weight0 = w; break;
                    case 1: result.boneIndex1 = sorted[i].Key; result.weight1 = w; break;
                    case 2: result.boneIndex2 = sorted[i].Key; result.weight2 = w; break;
                    default: result.boneIndex3 = sorted[i].Key; result.weight3 = w; break;
                }
            }
            return result;
        }

        /// <summary>
        /// Bind pose for a tip: the skinning matrix of the vertex nearest the spot centre, seen from the tip as it sits
        /// now. With the tip at rest, the fabric skinned to it stays exactly where the leg's own bones put it.
        /// </summary>
        private static Matrix4x4 TipBindpose(WorkingMesh working, Matrix4x4[] bindposes, Transform[] bones, TentBone tent)
        {
            int nearest = 0;
            float best = float.PositiveInfinity;
            for (int v = 0; v < working.Count; v++)
            {
                float d = (working.Rest[v] - tent.Spot.Centre).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    nearest = v;
                }
            }
            BoneWeight w = working.Weights[nearest];
            Matrix4x4 skin = Scale(SkinMatrix(bones, bindposes, w.boneIndex0), w.weight0);
            skin = Add(skin, Scale(SkinMatrix(bones, bindposes, w.boneIndex1), w.weight1));
            skin = Add(skin, Scale(SkinMatrix(bones, bindposes, w.boneIndex2), w.weight2));
            skin = Add(skin, Scale(SkinMatrix(bones, bindposes, w.boneIndex3), w.weight3));
            return tent.Tip.worldToLocalMatrix * skin;
        }

        private static Matrix4x4 SkinMatrix(Transform[] bones, Matrix4x4[] bindposes, int bone)
        {
            if (bone < 0 || bone >= bones.Length || bone >= bindposes.Length || bones[bone] == null)
            {
                return Matrix4x4.zero;
            }
            return bones[bone].localToWorldMatrix * bindposes[bone];
        }

        private static Matrix4x4 Scale(Matrix4x4 m, float s)
        {
            var result = new Matrix4x4();
            for (int i = 0; i < 16; i++)
            {
                result[i] = m[i] * s;
            }
            return result;
        }

        private static Matrix4x4 Add(Matrix4x4 a, Matrix4x4 b)
        {
            var result = new Matrix4x4();
            for (int i = 0; i < 16; i++)
            {
                result[i] = a[i] + b[i];
            }
            return result;
        }

        /// <summary>Hands each vertex near a spot over to that spot's tip, fully at the centre and less further out.</summary>
        private static void ApplyTentWeights(WorkingMesh working, IList<TentBone> tents, int firstTipBone)
        {
            for (int v = 0; v < working.Count; v++)
            {
                var tipWeights = new Dictionary<int, float>();
                float tipTotal = 0f;
                for (int k = 0; k < tents.Count; k++)
                {
                    float distance = TentDistance(working.Rest[v], tents[k].Spot);
                    if (distance >= 1f)
                    {
                        continue;
                    }
                    float weight = Mathf.Pow(1f - distance, TentSharpness);
                    tipWeights[firstTipBone + k] = weight;
                    tipTotal += weight;
                }
                if (tipTotal <= 0f)
                {
                    continue;
                }
                float tipScale = tipTotal > 1f ? 1f / tipTotal : 1f;
                var influences = new Dictionary<int, float>();
                AddInfluences(influences, working.Weights[v], 1f - Mathf.Min(tipTotal, 1f));
                foreach (KeyValuePair<int, float> tip in tipWeights)
                {
                    AddInfluence(influences, tip.Key, tip.Value * tipScale);
                }
                working.Weights[v] = ToBoneWeight(influences);
            }
        }

        private static Mesh Save(WorkingMesh working, Mesh source, List<Matrix4x4> bindposes)
        {
            var mesh = new Mesh { name = source.name };
            mesh.indexFormat = working.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(working.Positions);
            mesh.SetNormals(working.Normals);
            mesh.SetTangents(working.Tangents);
            for (int i = 0; i < working.UvChannels.Count; i++)
            {
                mesh.SetUVs(working.UvChannels[i], working.Uvs[i]);
            }
            var rest = new List<Color>(working.Count);
            foreach (Vector3 p in working.Rest)
            {
                rest.Add(new Color(p.x, p.y, p.z, 1f));
            }
            mesh.SetColors(rest);
            mesh.boneWeights = working.Weights.ToArray();
            mesh.bindposes = bindposes.ToArray();
            mesh.subMeshCount = working.Triangles.Count;
            for (int sub = 0; sub < working.Triangles.Count; sub++)
            {
                mesh.SetTriangles(working.Triangles[sub], sub, false);
            }
            foreach (BlendShapeFrameData frame in working.Frames)
            {
                mesh.AddBlendShapeFrame(frame.Name, frame.Weight, frame.Vertices.ToArray(), frame.Normals.ToArray(), frame.Tangents.ToArray());
            }
            mesh.RecalculateBounds();
            // The tent pulls the fabric several centimetres off the leg.
            Bounds bounds = mesh.bounds;
            bounds.Expand(0.2f);
            mesh.bounds = bounds;
            return mesh;
        }
    }
}

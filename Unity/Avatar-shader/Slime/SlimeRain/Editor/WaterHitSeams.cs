// WaterHit seam map (baked at setup time, no runtime scripts).
// Water lives in the shared atlas, where the body is cut into UV islands and separate meshes. Water that runs
// off the edge of one island has to continue on whatever surface is at the same place on the body.
// This bakes, for edge texels ("senders"), the texel on another island / mesh that sits at the same world
// position with a similar normal ("receiver"), and stores on the RECEIVER where its sender is.
// The simulation then adds the water its sender loses over the edge.
//   RG = sender atlas position (texel centre), A = 1 when this texel receives from a sender.
// Built from the real GPU position capture, so it matches exactly what the simulation sees.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstraAva.WaterHit
{
    public static class WaterHitSeams
    {
        const float Tolerance = 0.006f;    // metres: how far apart two surfaces may be and still hand water over
        const int   NearTexels = 8;        // same island: must be further apart than this in the atlas (a real seam)

        public static Texture2D Bake(GameObject avatar, string folder, out string info)
        {
            info = "Seams: position capture camera missing.";
            var cam = avatar.GetComponentsInChildren<Camera>(true).FirstOrDefault(c => c.name == WaterHitSpout.PosCamName);
            if (!cam || !cam.targetTexture) return null;
            cam.Render();
            var rt = cam.targetTexture;
            int W = rt.width, R = rt.height, N = R * R;
            var raw = WaterHitInstaller.ReadAll(rt);

            var pos = new Vector3[N]; var nrm = new Vector3[N]; var valid = new bool[N];
            int validCount = 0;
            for (int y = 0; y < R; y++)
                for (int x = 0; x < R; x++)
                {
                    var c = raw[y * W + x];
                    if (c.a < 0.5f) c = raw[y * W + (W - 1 - x)];
                    if (c.a < 0.5f) continue;
                    int i = y * R + x;
                    valid[i] = true; validCount++;
                    pos[i] = new Vector3(c.r, c.g, c.b);
                    nrm[i] = UnpackNormal(c.a);
                }
            if (validCount == 0) { info = "Seams: the position capture came back empty (try Set Up again)."; return null; }

            // connected islands
            var comp = new int[N]; int comps = 0; var stack = new int[N];
            for (int s = 0; s < N; s++)
            {
                if (!valid[s] || comp[s] != 0) continue;
                comps++; int sp = 0; stack[sp++] = s; comp[s] = comps;
                while (sp > 0)
                {
                    int i = stack[--sp]; int x = i % R, y = i / R;
                    if (x > 0     && valid[i - 1] && comp[i - 1] == 0) { comp[i - 1] = comps; stack[sp++] = i - 1; }
                    if (x < R - 1 && valid[i + 1] && comp[i + 1] == 0) { comp[i + 1] = comps; stack[sp++] = i + 1; }
                    if (y > 0     && valid[i - R] && comp[i - R] == 0) { comp[i - R] = comps; stack[sp++] = i - R; }
                    if (y < R - 1 && valid[i + R] && comp[i + R] == 0) { comp[i + R] = comps; stack[sp++] = i + R; }
                }
            }

            // spatial hash of every surface texel
            var head = new Dictionary<long, int>(validCount);
            var next = new int[N];
            for (int i = 0; i < N; i++)
            {
                if (!valid[i]) continue;
                long k = Key(pos[i]);
                int h; next[i] = head.TryGetValue(k, out h) ? h : -1;
                head[k] = i;
            }

            // pair every edge texel with the nearest free texel on another island at the same place
            var senderOf = new int[N];
            for (int i = 0; i < N; i++) senderOf[i] = -1;
            int senders = 0, paired = 0;
            float tol2 = Tolerance * Tolerance;
            for (int p = 0; p < N; p++)
            {
                if (!valid[p]) continue;
                int px = p % R, py = p / R;
                bool edge = px == 0 || py == 0 || px == R - 1 || py == R - 1 || !valid[p - 1] || !valid[p + 1] || !valid[p - R] || !valid[p + R];
                if (!edge) continue;
                senders++;
                int best = -1; float bestD = tol2;
                int cx = Cell(pos[p].x), cy = Cell(pos[p].y), cz = Cell(pos[p].z);
                for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int r;
                    if (!head.TryGetValue(Key(cx + dx, cy + dy, cz + dz), out r)) continue;
                    for (; r >= 0; r = next[r])
                    {
                        if (r == p || senderOf[r] >= 0) continue;
                        if (comp[r] == comp[p] && Mathf.Max(Mathf.Abs(r % R - px), Mathf.Abs(r / R - py)) <= NearTexels) continue;
                        float d = (pos[r] - pos[p]).sqrMagnitude;
                        if (d >= bestD || Vector3.Dot(nrm[r], nrm[p]) < 0.3f) continue;
                        bestD = d; best = r;
                    }
                }
                if (best >= 0) { senderOf[best] = p; paired++; }
            }

            // cloth over skin: a surface lying just outside ANOTHER mesh takes over the water running underneath it.
            // The outer texel becomes a 'soak' receiver of the texel under it; the texel under it is flagged as covered.
            var meshOf = new int[N];
            var rects = new List<Vector4>();
            foreach (var smr in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var m = smr.sharedMaterials.FirstOrDefault(x => x && x.HasProperty("_WaterHitEnabled") && x.GetFloat("_WaterHitEnabled") > 0.5f);
                if (m) rects.Add(m.GetVector("_WaterHitAtlasRect"));
            }
            for (int i = 0; i < N; i++)
            {
                if (!valid[i]) continue;
                float u = (i % R + 0.5f) / R, v = (i / R + 0.5f) / R;
                for (int k = 0; k < rects.Count; k++)
                    if (u >= rects[k].x && v >= rects[k].y && u <= rects[k].x + rects[k].z && v <= rects[k].y + rects[k].w) { meshOf[i] = k + 1; break; }
            }
            var isSoak = new bool[N]; var covered = new bool[N]; int soaked = 0;
            for (int c = 0; c < N; c++)
            {
                if (!valid[c] || senderOf[c] >= 0 || meshOf[c] == 0) continue;
                int best = -1; float bestD = tol2;
                int cx = Cell(pos[c].x), cy = Cell(pos[c].y), cz = Cell(pos[c].z);
                for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int r;
                    if (!head.TryGetValue(Key(cx + dx, cy + dy, cz + dz), out r)) continue;
                    for (; r >= 0; r = next[r])
                    {
                        if (meshOf[r] == 0 || meshOf[r] == meshOf[c] || covered[r]) continue;
                        Vector3 d = pos[c] - pos[r];
                        float d2 = d.sqrMagnitude;
                        if (d2 >= bestD || Vector3.Dot(d, nrm[r]) < 0.0005f || Vector3.Dot(nrm[c], nrm[r]) < 0.3f) continue;
                        bestD = d2; best = r;
                    }
                }
                if (best >= 0) { senderOf[c] = best; isSoak[c] = true; covered[best] = true; soaked++; }
            }

            // write the texture
            var data = new ushort[N * 4];
            for (int i = 0; i < N; i++)
            {
                if (covered[i]) data[i * 4 + 2] = 65535;                 // B: water here soaks into what covers it
                int s = senderOf[i]; if (s < 0) continue;
                data[i * 4 + 0] = (ushort)Mathf.RoundToInt((s % R + 0.5f) / R * 65535f);
                data[i * 4 + 1] = (ushort)Mathf.RoundToInt((s / R + 0.5f) / R * 65535f);
                data[i * 4 + 3] = isSoak[i] ? (ushort)32768 : (ushort)65535;   // A: 1 = across an edge, 0.5 = soaks up from underneath
            }
            string path = folder + "/SeamJump.asset";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex && (tex.width != R || tex.format != TextureFormat.RGBA64)) tex.Reinitialize(R, R, TextureFormat.RGBA64, false);
            if (!tex)
            {
                tex = new Texture2D(R, R, TextureFormat.RGBA64, false, true);
                AssetDatabase.CreateAsset(tex, path);
            }
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.SetPixelData(data, 0);
            tex.Apply(false, false);
            EditorUtility.SetDirty(tex);

            info = "Seams: " + comps + " islands, " + senders + " edge texels, " + paired + " linked to the surface next to them, " + soaked + " cloth texels soak up water from underneath.";
            return tex;
        }

        static int Cell(float v) { return Mathf.FloorToInt(v / Tolerance); }
        static long Key(Vector3 p) { return Key(Cell(p.x), Cell(p.y), Cell(p.z)); }
        static long Key(int x, int y, int z) { return ((long)(x + (1 << 20)) << 42) | ((long)(y + (1 << 20)) << 21) | (long)(z + (1 << 20)); }

        static Vector3 UnpackNormal(float v)
        {
            v -= 1f;
            float qx = Mathf.Floor(v / 4096f), qy = v - qx * 4096f;
            float ox = qx / 4095f * 2f - 1f, oy = qy / 4095f * 2f - 1f;
            var n = new Vector3(ox, oy, 1f - Mathf.Abs(ox) - Mathf.Abs(oy));
            if (n.z < 0f)
            {
                float nx = (1f - Mathf.Abs(n.y)) * (n.x >= 0f ? 1f : -1f);
                float ny = (1f - Mathf.Abs(n.x)) * (n.y >= 0f ? 1f : -1f);
                n.x = nx; n.y = ny;
            }
            return n.normalized;
        }
    }
}

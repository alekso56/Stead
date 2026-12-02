// WaterHit water simulation (Custom Render Texture in the shared atlas space, double buffered).
//   R = water on the surface   G = wetness (slowly dries)   B = impact splash (fades fast)
// A thin-film flow on the skin: water above the "cling" amount is mobile and moves to neighbouring texels
// along the downhill direction of the CURRENT pose (mass-conserving fluxes). Thicker water runs faster,
// the dry front loses water wetting the skin (so thin fronts stall and thick ones keep going: rivulets),
// and mobile water also spreads sideways a little. Nozzles add water only on the first surface they reach:
// drop nozzles add single beads, continuous nozzles (spigot) pour a steady film.
Shader "AstraAva/WaterHit/Water"
{
    Properties
    {
        _VelTex ("Downhill Velocity Capture", 2D) = "black" {}
        _PosTex ("Position Capture", 2D) = "black" {}
        _MarkerTex ("Nozzle Markers", 2D) = "black" {}
        _Depth0 ("Nozzle 0 Depth View (shooter)", 2D) = "black" {}
        _Depth1 ("Nozzle 1 Depth View (shower)", 2D) = "black" {}
        _Depth2 ("Nozzle 2 Depth View (spigot)", 2D) = "black" {}
        _JumpTex ("Seam Map (baked)", 2D) = "black" {}
        _DripTex ("Drip Landing View", 2D) = "black" {}
        _DripRate ("Drip Rate (undersides let go, per s)", Float) = 6
        _SoakRate ("Cloth Soak Rate (per s)", Float) = 8
        _Amount ("Water Amount", Range(0, 3)) = 1
        _BeadMass ("Bead Size", Range(0.2, 3)) = 1.4
        _Stick ("Cling (water below this doesn't run)", Range(0.1, 3)) = 1
        _Viscosity ("Viscosity", Range(0, 1)) = 0.2
        _FlowSpeed ("Run Speed (m/s)", Float) = 0.12
        _Spread ("Sideways Spread", Range(0, 12)) = 3
        _Evaporate ("Water Fade (per s)", Float) = 0.04
        _DryTime ("Wet Skin Dry Time (s)", Float) = 20
    }
    SubShader
    {
        Lighting Off
        Blend One Zero
        Pass
        {
            Name "Update"
            CGPROGRAM
            #include "UnityCustomRenderTexture.cginc"
            #pragma vertex CustomRenderTextureVertexShader
            #pragma fragment frag
            #pragma target 3.5

            sampler2D _VelTex, _PosTex, _MarkerTex, _Depth0, _Depth1, _Depth2, _JumpTex, _DripTex;
            float _Amount, _BeadMass, _Stick, _Viscosity, _FlowSpeed, _Spread, _Evaporate, _DryTime, _DripRate, _SoakRate;

            float hash21(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }

            float4 Capture(sampler2D t, float2 a, bool isPos)
            {
                float4 l = tex2Dlod(t, float4(a.x * 0.5, a.y, 0, 0));
                if ((isPos ? l.a : l.z) > 0.5) return l;
                return tex2Dlod(t, float4(1.0 - a.x * 0.5, a.y, 0, 0));
            }

            float3 UnpackNormal(float v)
            {
                v -= 1.0;
                float2 q = float2(floor(v / 4096.0), fmod(v, 4096.0));
                float2 o = q / 4095.0 * 2.0 - 1.0;
                float3 n = float3(o, 1.0 - abs(o.x) - abs(o.y));
                if (n.z < 0.0) n.xy = (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
                return normalize(n);
            }

            float4 Marker(float i) { return tex2Dlod(_MarkerTex, float4((i + 0.5) / 16.0, 0.5, 0, 0)); }
            // a marker is only real if the marker camera wrote it just now (its 4th pixel carries 2 + time)
            bool Live(float4 q) { return abs(q.a - 2.0 - _Time.y) < 1.5; }
            float4 S(float2 p) { return tex2Dlod(_SelfTexture2D, float4(p, 0, 0)); }

            // how much water clings here (varies a little over the skin, which breaks the flow into rivulets)
            float StickAt(float2 p)
            {
                float2 c = floor(p * _CustomRenderTextureWidth / 3.0);
                return _Stick * lerp(0.6, 1.4, hash21(c + 3.7));
            }

            // xy = how far mobile water at p moves this frame (texels), z = mobile water (-1 = off the surface)
            float3 Flow(float2 p, float dt)
            {
                float4 v = Capture(_VelTex, p, false);
                if (v.z < 0.5) return float3(0, 0, -1);
                float M  = max(S(p).r - StickAt(p), 0.0);
                float sp = _FlowSpeed * (1.0 - 0.7 * _Viscosity) * (0.6 + 0.8 * min(M, 3.0));
                float2 d = clamp(v.xy * _CustomRenderTextureWidth * sp * dt, -0.4, 0.4);
                return float3(d, M);
            }

            float NozzleDepth(int k, float2 uv)
            {
                if (k == 0) return tex2Dlod(_Depth0, float4(uv, 0, 0)).r;
                if (k == 1) return tex2Dlod(_Depth1, float4(uv, 0, 0)).r;
                return tex2Dlod(_Depth2, float4(uv, 0, 0)).r;
            }

            float4 frag (v2f_customrendertexture IN) : COLOR
            {
                float2 a  = IN.localTexcoord.xy;
                // The capture cameras do not run on other players' copies of the avatar (VRChat switches them off), which
                // leaves the capture textures uninitialised. The drip marker is always there when they do run: no heartbeat, no water.
                if (!Live(Marker(15))) return 0;
                float4 vel = Capture(_VelTex, a, false);
                if (vel.z < 0.5) return 0;                       // not on any surface
                float4 pn  = Capture(_PosTex, a, true);
                float3 P = pn.xyz;
                float3 N = pn.a > 0.5 ? UnpackNormal(pn.a) : float3(0, 1, 0);
                float texelArea = vel.w / (_CustomRenderTextureWidth * _CustomRenderTextureHeight);
                float dt = clamp(unity_DeltaTime.x, 0.0, 0.05);
                float tx = 1.0 / _CustomRenderTextureWidth;

                float4 here = S(a);
                float m = here.r, wet = here.g, splash = here.b;

                // ---- flow: mobile water leaves along the downhill direction, and arrives from the neighbours
                float3 fC = Flow(a, dt);
                float3 fL = Flow(a - float2(tx, 0), dt), fR = Flow(a + float2(tx, 0), dt);
                float3 fD = Flow(a - float2(0, tx), dt), fU = Flow(a + float2(0, tx), dt);
                float M = fC.z;
                float outflow = M * (abs(fC.x) + abs(fC.y));
                float inflow  = max(fL.z, 0) * max(fL.x, 0) + max(fR.z, 0) * max(-fR.x, 0)
                              + max(fD.z, 0) * max(fD.y, 0) + max(fU.z, 0) * max(-fU.y, 0);
                float kd = min(0.05, _Spread * dt);
                float spread = 0.0;
                if (fL.z >= 0) spread += fL.z - M;
                if (fR.z >= 0) spread += fR.z - M;
                if (fD.z >= 0) spread += fD.z - M;
                if (fU.z >= 0) spread += fU.z - M;
                float mNew = m - outflow + inflow + kd * spread;

                // ---- water arriving across a UV seam or from another mesh: the baked seam map says which edge
                //      texel sits at this same place on the body; whatever it loses over its edge lands here
                float4 jp = tex2Dlod(_JumpTex, float4(a, 0, 0));
                if (jp.a > 0.75)
                {
                    float2 p = jp.xy;
                    float3 fP = Flow(p, dt);
                    if (fP.z > 0.0)
                    {
                        float lost = 0.0;
                        if (Capture(_VelTex, p + float2(tx, 0), false).z < 0.5) lost += max(fP.x, 0);
                        if (Capture(_VelTex, p - float2(tx, 0), false).z < 0.5) lost += max(-fP.x, 0);
                        if (Capture(_VelTex, p + float2(0, tx), false).z < 0.5) lost += max(fP.y, 0);
                        if (Capture(_VelTex, p - float2(0, tx), false).z < 0.5) lost += max(-fP.y, 0);
                        float ratio = clamp(Capture(_VelTex, p, false).w / max(vel.w, 1e-6), 0.25, 4.0);
                        mNew += fP.z * lost * ratio;
                    }
                }

                // ---- cloth over skin (baked): water running under a garment soaks into the garment instead
                float soak = min(1.0, _SoakRate * dt);
                if (jp.a > 0.25 && jp.a < 0.75)
                {
                    float3 fS = Flow(jp.xy, dt);
                    if (fS.z > 0.0) mNew += fS.z * soak * clamp(Capture(_VelTex, jp.xy, false).w / max(vel.w, 1e-6), 0.25, 4.0);
                }
                if (jp.b > 0.5) mNew -= max(M, 0.0) * soak;

                // ---- dripping: mobile water on an underside lets go and falls straight down...
                float drip = max(M, 0.0) * saturate(-N.y * 2.0 - 0.3) * min(1.0, _DripRate * dt);
                mNew -= drip;
                // ...and lands on the first surface below it (drip camera views, marker slot 3)
                float got = 0.0;
                float4 c0 = Marker(12), c1 = Marker(13), c2 = Marker(14), c3 = Marker(15);
                if (c3.a > 0.5)
                {
                    float3 Dd = normalize(c1.xyz), Ud = normalize(c2.xyz), Rd = cross(Ud, Dd);
                    float3 rl = P - c0.xyz;
                    float2 duv2 = float2(dot(rl, Rd), dot(rl, Ud)) / c2.w * 0.5 + 0.5;
                    if (all(duv2 > 0.0) && all(duv2 < 1.0))
                    {
                        float4 B = tex2Dlod(_DripTex, float4(duv2, 0, 0));
                        if (abs(B.b - 12345.0) < 0.5 && abs(dot(rl, Dd) - B.g) < 0.006) got = B.r * max(abs(N.y), 0.2);
                    }
                }
                mNew += got;

                // ---- water landing on this texel per second, from every nozzle
                float beads = 0.0, pour = 0.0;
                [unroll] for (int k = 0; k < 3; k++)
                {
                    float4 p0 = Marker(4 * k + 0), d0 = Marker(4 * k + 1), u0 = Marker(4 * k + 2), q0 = Marker(4 * k + 3);
                    if (!Live(q0)) continue;
                    float3 D = normalize(d0.xyz), U = normalize(u0.xyz), Rt = cross(U, D);
                    float3 rel = P - p0.xyz;
                    float t = dot(rel, D);
                    if (t <= 0.0 || t > q0.x) continue;
                    float r  = length(rel - D * t);
                    float Rr = p0.w + t * d0.w;
                    if (r >= Rr) continue;
                    float2 duv = float2(dot(rel, Rt), dot(rel, U)) / u0.w * 0.5 + 0.5;
                    if (any(duv < 0.0) || any(duv > 1.0)) continue;
                    float dr = NozzleDepth(k, duv);
                #if defined(UNITY_REVERSED_Z)
                    float ts = lerp(q0.x, 0.01, dr);
                #else
                    float ts = lerp(0.01, q0.x, dr);
                #endif
                    if (t > ts + 0.012) continue;                 // something nearer the nozzle catches the water
                    float facing  = saturate(dot(N, -D));
                    float density = 2.0 / (3.14159 * Rr * Rr) * (1.0 - (r * r) / (Rr * Rr));
                    float amount  = q0.y * density * facing * texelArea * _Amount;
                    if (q0.z > 0.5) pour += amount; else beads += amount;
                }

                // A drop lands as a small round blob about three texels across, not as a single texel: single texels
                // show up as a grid of hard squares from close by (and as static in a headset). The surface is cut into
                // 3x3 cells; a cell is hit as a whole and the water is laid down around a random centre inside it.
                float2 cell = floor(a * _CustomRenderTextureWidth / 3.0);
                float seed = frac(_Time.y * 7.31) * 113.0;
                float rnd = hash21(cell + seed);
                float2 centre = (cell + 0.5 + (float2(hash21(cell * 1.7 + seed), hash21(cell * 2.3 + seed)) - 0.5) * 0.6) * 3.0;
                float shape = saturate(1.0 - length(a * _CustomRenderTextureWidth - centre) / 1.9);
                shape = shape * shape * (3.0 - 2.0 * shape);
                bool landed = rnd < beads * dt * 4.0;
                if (landed) mNew += _BeadMass * lerp(0.7, 1.5, hash21(cell * 5.17 + seed)) * shape;
                mNew += pour * dt * _BeadMass;

                mNew   = clamp(mNew - _Evaporate * dt, 0.0, 6.0);
                splash = max(landed ? shape : splash * exp(-dt * 7.0), max(saturate(pour * dt * 4.0) * lerp(0.5, 1.0, rnd), saturate(got * 2.0)));
                wet    = max(wet * (1.0 - dt / max(_DryTime, 0.1)), saturate(mNew * 0.7));
                return float4(mNew, wet, splash, drip);     // A = water let go this frame (read by the drip source view)
            }
            ENDCG
        }
    }
}

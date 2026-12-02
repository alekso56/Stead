// Slime Rain Overlay — Built-in RP / VRChat (PC)
// Put this as an EXTRA material slot on the body mesh (same submesh duplicated),
// or as a second material on the SkinnedMeshRenderer.
//
// What it does:
//  - Procedural slime droplets that spawn, cling, and slide down the skin
//    (stick-slip motion = viscosity), leaving tapered trails behind them.
//  - Each droplet is an SDF (teardrop + tapered capsule trail, smooth-unioned).
//  - The SDF is turned into a dome height-field and RAYMARCHED (parallax)
//    so blobs look thick and bulge correctly with the view angle.
//  - Refraction (GrabPass), Beer-law colour absorption, subsurface glow,
//    GGX specular, reflection-probe reflections, fresnel.
//  - Wet-skin film: darkening + gloss everywhere the slime has touched.
//  - Top-facing surfaces (shoulders, head, chest) get resting beads that pool.
//
// Animate _Amount from 0 -> 1 with an avatar toggle to "start the rain".

Shader "AstraAva/Slime Rain Overlay"
{
    Properties
    {
        [Header(Slime Look)]
        _SlimeAmount ("Water <-> Slime", Range(0, 1)) = 0.6
        _SlimeColor ("Slime Tint", Color) = (0.55, 1.0, 0.35, 1)
        _DeepColor ("Absorption Color (thick parts)", Color) = (0.1, 0.55, 0.12, 1)
        _Absorption ("Absorption", Range(0, 8)) = 2.5
        _Milkiness ("Milkiness (opaque slime)", Range(0, 1)) = 0.25
        _SSSColor ("Subsurface Glow", Color) = (0.6, 1.0, 0.25, 1)
        _SSSStrength ("Subsurface Strength", Range(0, 3)) = 0.8

        [Header(Amount and Motion)]
        _Amount ("Rain Wetness (animated)", Range(0, 1)) = 0.6
        _ShooterWet ("Shooter Wetness (animated)", Range(0, 1)) = 0
        _MicroBeads ("Tiny Beads", Range(0, 1)) = 0.7
        _DropDensity ("Drop Density (cells per unit)", Range(1, 200)) = 60
        _DropSize ("Drop Size", Range(0.1, 0.9)) = 0.4
        _Speed ("Slide Speed (cells per sec)", Range(0, 4)) = 0.5
        _Viscosity ("Viscosity (stick-slip)", Range(0, 1)) = 0.7
        _Lifetime ("Droplet Lifetime (sec)", Range(0.5, 20)) = 7
        _TrailLength ("Trail Length", Range(0, 1)) = 0.7
        _TrailWidth ("Trail Width", Range(0, 1)) = 0.3
        _Wobble ("Path Wobble", Range(0, 1)) = 0.35
        _BeadAmount ("Resting Beads (top surfaces)", Range(0, 1)) = 0.5
        [Toggle] _WorldSpace ("World Space Gravity (drips swim when moving)", Float) = 0

        [Header(Optics)]
        _Thickness ("Blob Thickness", Range(0.05, 2)) = 1
        _RaymarchSteps ("Raymarch Steps", Range(1, 24)) = 10
        _Refraction ("Refraction Strength", Range(0, 0.3)) = 0.06
        _Smoothness ("Slime Smoothness", Range(0, 1)) = 0.95
        _SpecIntensity ("Specular Intensity", Range(0, 5)) = 1.5
        _ReflectionStrength ("Reflection Strength", Range(0, 2)) = 1
        _FresnelPower ("Fresnel Power", Range(1, 8)) = 4

        [Header(Wet Skin)]
        _WetAmount ("Wet Film", Range(0, 1)) = 0.5
        _WetDarken ("Wet Darkening", Range(0, 1)) = 0.35
        _WetSmoothness ("Wet Smoothness", Range(0, 1)) = 0.85

        [Header(Misc)]
        _ShellOffset ("Shell Offset (world units)", Range(0, 0.005)) = 0.0003
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent+10"
            "RenderType"="Transparent"
            "IgnoreProjector"="True"
            "VRCFallback"="Hidden"
        }

        // Named grab = one screen copy per frame shared by every slime user (cheap).
        GrabPass { "_SlimeGrab" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "UnityCG.cginc"
            #include "UnityLightingCommon.cginc"

            UNITY_DECLARE_SCREENSPACE_TEXTURE(_SlimeGrab);

            float4 _SlimeColor, _DeepColor, _SSSColor;
            float _Absorption, _Milkiness, _SSSStrength;
            float _SlimeAmount, _ShooterWet, _MicroBeads;
            float _Amount, _DropDensity, _DropSize, _Speed, _Viscosity, _Lifetime;
            float _TrailLength, _TrailWidth, _Wobble, _BeadAmount, _WorldSpace;
            float _Thickness, _RaymarchSteps, _Refraction, _Smoothness;
            float _SpecIntensity, _ReflectionStrength, _FresnelPower;
            float _WetAmount, _WetDarken, _WetSmoothness, _ShellOffset;

            #define DOME_R 0.3      // dome radius in cell units
            #define TILE_H 8.0      // vertical tile length a droplet travels in (cells)

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos     : SV_POSITION;
                float3 posOS   : TEXCOORD0;
                float3 nOS     : TEXCOORD1;
                float3 posWS   : TEXCOORD2;
                float3 nWS     : TEXCOORD3;
                float4 grabPos : TEXCOORD4;
                UNITY_FOG_COORDS(5)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 nWS = UnityObjectToWorldNormal(v.normal);
                float3 pWS = mul(unity_ObjectToWorld, v.vertex).xyz + nWS * _ShellOffset;

                o.pos     = UnityWorldToClipPos(pWS);
                o.posOS   = v.vertex.xyz;
                o.nOS     = v.normal;
                o.posWS   = pWS;
                o.nWS     = nWS;
                o.grabPos = ComputeGrabScreenPos(o.pos);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            // ---------------------------------------------------------------- SDF helpers
            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float smin(float a, float b, float k)
            {
                float h = saturate(0.5 + 0.5 * (b - a) / k);
                return lerp(b, a, h) - k * h * (1.0 - h);
            }

            // capsule with radius ra at a, rb at b
            float sdSegTaper(float2 p, float2 a, float2 b, float ra, float rb)
            {
                float2 pa = p - a, ba = b - a;
                float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5));
                return length(pa - ba * h) - lerp(ra, rb, h);
            }

            float Wob(float s, float seed)
            {
                return sin(s * 1.7 + seed * 6.2831) * 0.12 * _Wobble;
            }

            // One layer of droplets. q is in "cells", y = up. Returns signed distance.
            float DropLayerSDF(float2 q, float t, float seed, float moveMul, float amount)
            {
                float cx = floor(q.x);
                float cy = floor(q.y / TILE_H);
                float2 id = float2(cx, cy) + seed * 17.13;

                float h1 = hash21(id);
                float h2 = hash21(id + 31.7);
                float h3 = hash21(id + 71.3);
                if (h2 > amount) return 10.0;

                float2 lp = float2(frac(q.x) - 0.5, q.y - cy * TILE_H);

                float life = _Lifetime * lerp(0.7, 1.3, h3);
                float ph   = frac(t / life + h1);

                // Viscosity: stick-slip motion (cling, then lurch), and slower overall
                const float N = 3.0;
                float stepped = (floor(ph * N) + smoothstep(0.5, 1.0, frac(ph * N))) / N;
                float travel  = lerp(ph, stepped, _Viscosity);

                float top       = TILE_H - 0.9;
                float maxTravel = TILE_H - 1.8;
                float speed     = _Speed * (1.0 - 0.6 * _Viscosity);
                float dist      = min(maxTravel, speed * life * travel * moveMul);

                float r    = _DropSize * 0.5 * lerp(0.65, 1.0, h3);
                float grow = smoothstep(0.0, 0.06, ph);
                float fade = 1.0 - smoothstep(0.7, 1.0, ph);
                float rr   = r * grow * fade * (1.0 - 0.3 * dist / maxTravel); // loses mass to trail

                // Teardrop head
                float2 c  = float2(Wob(dist, h1), top - dist);
                float2 dd = lp - c;
                dd.y *= (dd.y > 0.0) ? 0.7 : 1.05;  // stretched upward, round bottom
                float sd = length(dd) - rr;

                // Tapered trail along the wobbly path (2 segments)
                float tl = dist * _TrailLength;
                float s1 = dist - tl * 0.5;
                float s2 = dist - tl;
                float2 m = float2(Wob(s1, h1), top - s1);
                float2 a = float2(Wob(s2, h1), top - s2);
                float tw = r * _TrailWidth * fade * grow;
                float st = min(sdSegTaper(lp, c, m, tw, tw * 0.7),
                               sdSegTaper(lp, m, a, tw * 0.7, tw * 0.2));

                return smin(sd, st, 0.12);
            }

            // SDF -> dome height (cell units)
            float SlimeHeight(float2 q, float t, float moveMul, float amount)
            {
                float d1 = DropLayerSDF(q, t, 0.0, moveMul, amount);
                float d2 = DropLayerSDF(q + float2(0.5, 3.7), t, 1.0, moveMul, amount);
                float d  = smin(d1, d2, 0.1);
                float s  = saturate(-d / DOME_R);
                return sqrt(s * (2.0 - s)) * DOME_R * _Thickness;
            }

            // Tiny static beads (the fine "sparkle" of water sitting on skin/cloth)
            float MicroBeads(float2 q, float amount)
            {
                float2 m  = q * 2.5;
                float2 id = floor(m);
                float2 f  = frac(m) - 0.5;
                float h1 = hash21(id + 91.7);
                if (h1 > amount * _MicroBeads) return 0.0;
                float h2 = hash21(id + 13.3);
                float2 o = (float2(h2, hash21(id + 57.1)) - 0.5) * 0.5;
                float r  = lerp(0.08, 0.22, h2);
                float s  = saturate(1.0 - dot(f - o, f - o) / (r * r));
                return sqrt(s) * r * 0.6 * _Thickness / 2.5;
            }

            float FullHeight(float2 q, float t, float moveMul, float amount)
            {
                return SlimeHeight(q, t, moveMul, amount) + MicroBeads(q, amount);
            }

            // Raymarch the height field from the shell top down along the view ray,
            // then return (height, dh/du, dh/dv) at the hit point.
            float3 EvalPlane(float2 uv, float3 U, float3 Vx, float3 N, float3 V,
                             float t, float moveMul, float amount)
            {
                float2 q = uv * _DropDensity;

                float hMax = DOME_R * _Thickness;
                float vn   = max(dot(V, N), 0.25);
                float2 dir = -float2(dot(V, U), dot(V, Vx)) / vn;

                int   steps = max(1, (int)_RaymarchSteps);
                float dz    = hMax / steps;

                float2 pq = q;
                float  z  = hMax;
                float  hg = SlimeHeight(pq, t, moveMul, amount);
                float2 prevQ = pq;
                float  prevZ = z, prevH = hg;

                [loop]
                for (int i = 0; i < steps; i++)
                {
                    if (hg >= z) break;
                    prevQ = pq; prevZ = z; prevH = hg;
                    z  -= dz;
                    pq += dir * dz;
                    hg  = SlimeHeight(pq, t, moveMul, amount);
                }

                // linear refinement between last two samples
                float a = prevH - prevZ;
                float b = hg - z;
                float k = saturate(a / (a - b - 1e-5));
                float2 hq = lerp(prevQ, pq, k);
                float  h  = lerp(prevH, hg, k) + MicroBeads(hq, amount);

                const float e = 0.04;
                float gx = FullHeight(hq + float2(e, 0), t, moveMul, amount)
                         - FullHeight(hq - float2(e, 0), t, moveMul, amount);
                float gy = FullHeight(hq + float2(0, e), t, moveMul, amount)
                         - FullHeight(hq - float2(0, e), t, moveMul, amount);

                return float3(h, gx / (2.0 * e), gy / (2.0 * e));
            }

            // ---------------------------------------------------------------- fragment
            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float A = max(_Amount, _ShooterWet);
                if (A <= 0.001) discard;   // toggled off: skip all raymarching

                float3 nWS = normalize(i.nWS);
                float3 vWS = normalize(_WorldSpaceCameraPos - i.posWS);

                bool   ws = _WorldSpace > 0.5;
                float3 P  = ws ? i.posWS : i.posOS;
                float3 N  = ws ? nWS : normalize(i.nOS);
                float3 V  = ws ? vWS : normalize(mul((float3x3)unity_WorldToObject, vWS));

                // Gravity frame: drops stick to the mesh (object space) but always slide
                // toward WORLD down, whatever the mesh/root-bone orientation is.
                float3 up = ws ? float3(0, 1, 0)
                               : normalize(mul((float3x3)unity_WorldToObject, float3(0, 1, 0)));
                float3 ax = normalize(cross(up, abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0)));
                float3 az = cross(ax, up);
                float3x3 B = float3x3(ax, up, az);   // rows: local -> gravity frame
                P = mul(B, P);
                N = normalize(mul(B, N));
                V = normalize(mul(B, V));

                float t = _Time.y;

                // Triplanar: side planes slide down, top plane gets resting beads
                float3 w = pow(abs(N), 4.0);
                w /= (w.x + w.y + w.z);

                float  hTot = 0;
                float3 gTot = 0;

                [branch] if (w.z > 0.02)
                {
                    float3 r = EvalPlane(P.xy, float3(1,0,0), float3(0,1,0), N, V, t, 1.0, A);
                    hTot += r.x * w.z;
                    gTot += (r.y * float3(1,0,0) + r.z * float3(0,1,0)) * w.z;
                }
                [branch] if (w.x > 0.02)
                {
                    float3 r = EvalPlane(P.zy + 13.1, float3(0,0,1), float3(0,1,0), N, V, t, 1.0, A);
                    hTot += r.x * w.x;
                    gTot += (r.y * float3(0,0,1) + r.z * float3(0,1,0)) * w.x;
                }
                [branch] if (w.y > 0.02)
                {
                    float3 r = EvalPlane(P.xz + 7.3, float3(1,0,0), float3(0,0,1), N, V, t, 0.0, A * _BeadAmount);
                    hTot += r.x * w.y;
                    gTot += (r.y * float3(1,0,0) + r.z * float3(0,0,1)) * w.y;
                }

                // Bumped normal from height gradient
                float gl = length(gTot);
                gTot *= min(1.0, 4.0 / max(gl, 1e-4));
                float3 Nb = mul(transpose(B), normalize(N - gTot));   // back to object/world
                float3 nB = ws ? normalize(Nb) : UnityObjectToWorldNormal(Nb);

                float hN    = saturate(hTot / (DOME_R * _Thickness));
                float cover = smoothstep(0.02, 0.12, hN);
                float wet   = saturate(_WetAmount * A * (0.65 + 0.35 * saturate(nWS.y)) + cover);

                // ---- Screen samples (refraction)
                float2 suv = i.grabPos.xy / i.grabPos.w;
                float3 nVS = mul((float3x3)UNITY_MATRIX_V, nB);
                float2 off = nVS.xy * _Refraction * hN;

                float3 skin   = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_SlimeGrab, suv).rgb;
                float3 behind = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_SlimeGrab, suv + off).rgb;

                // ---- Wet skin: darker + slightly more saturated
                float3 wetSkin = skin * (1.0 - _WetDarken * wet);
                float  lum     = dot(wetSkin, float3(0.299, 0.587, 0.114));
                wetSkin = lerp(lum.xxx, wetSkin, 1.0 + 0.25 * wet);

                // ---- Lighting terms
                float3 L   = normalize(_WorldSpaceLightPos0.xyz);
                float3 Lc  = _LightColor0.rgb;
                float3 amb = ShadeSH9(float4(nB, 1));

                // ---- Slime body: Beer absorption + milky scattering + SSS
                float  k        = _SlimeAmount;                       // 0 = clear water, 1 = thick slime
                float3 tint     = lerp(float3(1, 1, 1), _SlimeColor.rgb, k);
                float3 absorb   = exp(-(1.0 - _DeepColor.rgb) * _Absorption * hN * k);
                float3 transmit = behind * absorb * tint;
                float3 milky    = tint * (amb + Lc * saturate(dot(nB, L) * 0.5 + 0.5));
                float3 slime    = lerp(transmit, milky, _Milkiness * hN * k);

                float  back = pow(saturate(dot(vWS, -normalize(L + nB * 0.6))), 4.0);
                slime += _SSSColor.rgb * _SSSStrength * k * hN * (back * Lc + amb * 0.3);

                float3 baseCol = lerp(wetSkin, slime, cover);

                // ---- GGX specular + probe reflection
                float smoothv = lerp(_WetSmoothness * wet, _Smoothness, cover);
                float rough   = max(1.0 - smoothv, 0.08);
                float a2      = rough * rough; a2 *= a2;

                float3 H  = normalize(L + vWS);
                float  nh = saturate(dot(nB, H));
                float  nl = saturate(dot(nB, L));
                float  nv = saturate(dot(nB, vWS));
                float  dd = nh * nh * (a2 - 1.0) + 1.0;
                float  D  = a2 / (UNITY_PI * dd * dd);
                float  F  = 0.04 + 0.96 * pow(1.0 - nv, _FresnelPower);
                float  spec = min(D * F * nl * 0.25 * _SpecIntensity, 20.0);

                float3 R   = reflect(-vWS, nB);
                half4  env = UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, R, rough * 6.0);
                float3 refl = DecodeHDR(env, unity_SpecCube0_HDR) * F * _ReflectionStrength;

                float  gloss = max(cover, wet);
                float3 col   = baseCol + (spec * Lc + refl) * gloss;

                float alpha = saturate(max(cover, wet) * 3.0);
                UNITY_APPLY_FOG(i.fogCoord, col);
                return fixed4(col, alpha);
            }
            ENDCG
        }
    }
    Fallback Off
}

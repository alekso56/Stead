// Raymarched pizza toppings that change in waves. Each wave sweeps from the slice's tip to the
// crust and swaps every spot to the next "menu": the old topping sinks into the cheese while the
// new one pops up with a small bounce. Toppings are solid and write their real depth.
// Use on a box mesh whose object space is the pizza's local space (all sizes in those units).
Shader "AstraAva/PizzaToppings"
{
    Properties
    {
        [Header(Slice layout (pizza local space))]
        _Tip ("Tip (x, y)", Vector) = (0, 0.995, 0, 0)
        _CrustY ("Inner edge of crust (y)", Float) = 1.255
        _SideSlope ("Half-width per unit of length", Float) = 0.647
        _CheeseZ ("Cheese surface (z)", Float) = 0.087
        _EdgeMargin ("Keep toppings this far from the edges", Float) = 0.022
        _VolumeMin ("Volume min", Vector) = (-0.175, 0.99, 0.07, 0)
        _VolumeMax ("Volume max", Vector) = (0.175, 1.27, 0.125, 0)

        [Header(Toppings)]
        _CellSize ("Spacing", Range(0.02, 0.08)) = 0.042
        _ToppingScale ("Topping size", Range(0.5, 2)) = 1
        _Coverage ("Coverage", Range(0, 1)) = 0.85

        [Header(Waves)]
        _WaveSeconds ("Seconds per menu", Range(2, 30)) = 8
        _WaveTravelSeconds ("Wave travel time tip to crust", Range(0.2, 5)) = 1.6
        _PopSeconds ("Pop-in time", Range(0.1, 2)) = 0.7

        [Header(Only where the pizza shows)]
        [Enum(Only where the pizza shows, 3, Everywhere, 8)] _StencilComp ("Draw toppings", Float) = 3
        _StencilBit ("Stencil bit (must match the mask)", Int) = 64

        [Header(Debug)]
        [Toggle] _ShowVolume ("Show the raymarch volume", Float) = 0
    }

    SubShader
    {
        // After the pizza's visibility mask (Geometry+1).
        Tags { "Queue"="Geometry+2" "RenderType"="Opaque" "DisableBatching"="True" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Back
            ZWrite On
            ZTest LEqual

            // Toppings stand a few millimetres above the cheese. Where the pizza is pushed into a
            // head or hair, that is enough to poke through, so draw only where the pizza is visible.
            // _StencilComp: Equal (3) = only on pixels PizzaVisibleMask marked; Always (8) = everywhere.
            Stencil
            {
                Ref [_StencilBit]
                ReadMask [_StencilBit]
                Comp [_StencilComp]
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            #define PEPPERONI 0
            #define MUSHROOM 1
            #define OLIVE 2
            #define PINEAPPLE 3
            #define HAM 4
            #define PEPPER 5
            #define BASIL 6
            #define MENU_COUNT 5

            float4 _Tip, _VolumeMin, _VolumeMax;
            float _CrustY, _SideSlope, _CheeseZ, _EdgeMargin;
            float _CellSize, _ToppingScale, _Coverage;
            float _WaveSeconds, _WaveTravelSeconds, _PopSeconds, _ShowVolume;

            static float gTime;

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 objPos : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            struct FragOutput
            {
                float4 color : SV_Target;
                float depth : SV_Depth;
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.objPos = v.vertex.xyz;
                return o;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Noise2(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), f.x),
                            lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), f.x), f.y);
            }

            // Each menu mixes up to three topping types.
            int ToppingFor(int menu, float pick)
            {
                int slot = (int)floor(pick * 2.999);
                if (menu == 0) return PEPPERONI;
                if (menu == 1) return slot == 1 ? OLIVE : MUSHROOM;
                if (menu == 2) return slot == 1 ? HAM : PINEAPPLE;
                if (menu == 3) return slot == 0 ? PEPPER : (slot == 1 ? OLIVE : MUSHROOM);
                return BASIL;
            }

            float RoundBox(float3 p, float3 halfSize, float r)
            {
                float3 q = abs(p) - halfSize + r;
                return length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0) - r;
            }

            // A flat 2D shape given its signed distance d2, lying on the cheese with this thickness.
            float Extrude(float d2, float h, float halfThickness)
            {
                float2 w = float2(d2, abs(h) - halfThickness);
                return min(max(w.x, w.y), 0.0) + length(max(w, 0.0));
            }

            // One topping in its own frame: q = position on the cheese plane, h = height above it.
            // Sizes are in metres of the pizza's local space.
            float ToppingDistance(int type, float2 q, float h)
            {
                if (type == PEPPERONI)
                {
                    // Slightly cupped disc.
                    float r = length(q);
                    float cup = r * r * 4.0;
                    return Extrude(r - 0.017, h - 0.0022 - cup, 0.0017) - 0.0008;
                }
                if (type == MUSHROOM)
                {
                    float cap = max(length(q - float2(0, 0.003)) - 0.013, -(q.y + 0.001));
                    float2 sq = abs(q - float2(0, -0.007)) - float2(0.0045, 0.008);
                    float stem = length(max(sq, 0.0)) + min(max(sq.x, sq.y), 0.0);
                    return Extrude(min(cap, stem) - 0.0005, h - 0.0018, 0.0013) - 0.0006;
                }
                if (type == OLIVE)
                {
                    float2 t = float2(length(q) - 0.0068, h - 0.0028);
                    return length(t) - 0.0027;
                }
                if (type == PINEAPPLE)
                {
                    return RoundBox(float3(q, h - 0.0045), float3(0.0095, 0.0075, 0.0045), 0.0022);
                }
                if (type == HAM)
                {
                    return RoundBox(float3(q, h - 0.0016), float3(0.012, 0.0105, 0.0011), 0.001);
                }
                if (type == PEPPER)
                {
                    // A curved strip: part of a ring.
                    float a = atan2(q.y, q.x);
                    float onArc = abs(length(q) - 0.013) - 0.0022;
                    float2 endPoint = float2(cos(clamp(a, -1.1, 1.1)), sin(clamp(a, -1.1, 1.1))) * 0.013;
                    float d2 = abs(a) < 1.1 ? onArc : length(q - endPoint) - 0.0022;
                    return Extrude(d2, h - 0.0032, 0.0022) - 0.0006;
                }
                // Basil: a leaf (two overlapping circles), gently curled.
                float2 lq = q;
                float leaf = max(length(lq - float2(0, -0.012)) - 0.017, length(lq - float2(0, 0.012)) - 0.017);
                float curl = 0.06 * lq.x * lq.x / 0.01;
                return Extrude(leaf, h - 0.0012 - curl, 0.0007);
            }

            // Wave state for a spot at height y: which wave it's in, and seconds since that wave passed.
            void WaveAt(float y, out float waveIndex, out float sincePass)
            {
                float along = saturate((y - _Tip.y) / max(_CrustY - _Tip.y, 1e-3));
                float phase = (gTime - along * _WaveTravelSeconds) / _WaveSeconds;
                waveIndex = floor(phase);
                sincePass = frac(phase) * _WaveSeconds;
            }

            bool InsideSlice(float2 c)
            {
                float halfWidth = _SideSlope * (c.y - _Tip.y) - _EdgeMargin;
                return c.y > _Tip.y + _EdgeMargin * 1.6 && c.y < _CrustY - _EdgeMargin && abs(c.x - _Tip.x) < halfWidth;
            }

            // Distance to the nearest topping, with its type in `type` (-1 when none is near).
            float Map(float3 p, out float type, out float2 local)
            {
                // Toppings outside the 3x3 neighbourhood are at least this far away, so it also caps
                // the step size and the march can't skip over them.
                float best = _CellSize * 0.25;
                type = -1;
                local = 0;
                float h = p.z - _CheeseZ;
                float2 cell = floor(p.xy / _CellSize);

                // Real loops (not unrolled): unrolling these inside the march made the shader
                // too large for Unity's compiler.
                [loop] for (uint k = 0; k < 9; k++)
                {
                    float2 id = cell + float2((float)(k % 3u) - 1.0, (float)(k / 3u) - 1.0);
                    float2 jitter = float2(Hash21(id), Hash21(id + 7.7)) - 0.5;
                    float2 c = (id + 0.5 + jitter * 0.45) * _CellSize;
                    if (!InsideSlice(c)) continue;

                    float waveIndex, sincePass;
                    WaveAt(c.y, waveIndex, sincePass);
                    float pop = saturate(sincePass / _PopSeconds);

                    // The new topping pops up with a small overshoot; the previous one sinks away.
                    [loop] for (int layer = 0; layer < 2; layer++)
                    {
                        float w = waveIndex - layer;
                        float scale;
                        float sink;
                        if (layer == 0)
                        {
                            scale = pop >= 1.0 ? 1.0 : smoothstep(0.0, 0.55, pop) * (1.0 + 0.18 * sin(pop * 3.14159) * (1.0 - pop));
                            sink = (1.0 - smoothstep(0.0, 0.6, pop)) * 0.006;
                        }
                        else
                        {
                            if (pop >= 1.0) continue;
                            scale = 1.0 - smoothstep(0.0, 0.6, pop);
                            sink = smoothstep(0.0, 0.6, pop) * 0.008;
                        }
                        if (scale < 0.02) continue;

                        float seed = Hash21(id + w * 13.17);
                        if (Hash21(id * 1.31 + w * 3.7) > _Coverage) continue;
                        int menu = (int)fmod(fmod(w, MENU_COUNT) + MENU_COUNT, MENU_COUNT);
                        int t = ToppingFor(menu, seed);

                        float angle = Hash21(id + w * 5.1) * 6.2831853;
                        float sa = sin(angle);
                        float ca = cos(angle);
                        float2 rel = p.xy - c;
                        float2 q = float2(ca * rel.x + sa * rel.y, -sa * rel.x + ca * rel.y);
                        float s = scale * _ToppingScale;
                        float d = ToppingDistance(t, q / s, (h + sink) / s) * s;
                        if (d < best)
                        {
                            best = d;
                            type = t;
                            local = q / s;
                        }
                    }
                }
                return best;
            }

            float3 ToppingNormal(float3 p)
            {
                // Tetrahedral gradient in a loop, so Map is compiled once here rather than four times.
                float3 n = 0;
                float t;
                float2 l;
                [loop] for (int k = 0; k < 4; k++)
                {
                    float3 s = float3(((k + 3) >> 1) & 1, (k >> 1) & 1, k & 1) * 2.0 - 1.0;
                    n += s * Map(p + s * 0.0002, t, l);
                }
                return normalize(n);
            }

            void ToppingMaterial(float type, float2 q, out float3 albedo, out float gloss)
            {
                gloss = 0.3;
                if (type == PEPPERONI)
                {
                    float spots = smoothstep(0.55, 0.75, Noise2(q * 600.0));
                    float rim = smoothstep(0.012, 0.017, length(q));
                    albedo = lerp(float3(0.55, 0.08, 0.05), float3(0.85, 0.45, 0.3), spots * 0.6);
                    albedo *= 1.0 - rim * 0.35;
                    gloss = 0.7;
                }
                else if (type == MUSHROOM)
                {
                    albedo = lerp(float3(0.86, 0.78, 0.64), float3(0.55, 0.42, 0.3), smoothstep(0.009, 0.013, length(q - float2(0, 0.003))));
                }
                else if (type == OLIVE)
                {
                    albedo = float3(0.05, 0.05, 0.06);
                    gloss = 0.9;
                }
                else if (type == PINEAPPLE)
                {
                    albedo = float3(0.97, 0.8, 0.28) * (0.85 + 0.15 * Noise2(q * 900.0));
                    gloss = 0.6;
                }
                else if (type == HAM)
                {
                    albedo = float3(0.93, 0.55, 0.55) * (0.9 + 0.1 * Noise2(q * 500.0));
                    gloss = 0.4;
                }
                else if (type == PEPPER)
                {
                    albedo = float3(0.12, 0.5, 0.1);
                    gloss = 0.85;
                }
                else
                {
                    float rib = 1.0 - smoothstep(0.0, 0.0008, abs(q.x));
                    albedo = lerp(float3(0.1, 0.36, 0.08), float3(0.2, 0.5, 0.15), rib);
                    gloss = 0.5;
                }
            }

            float DepthOfObjectPoint(float3 p)
            {
                float4 clipPos = UnityObjectToClipPos(p);
                float z = clipPos.z / clipPos.w;
                #if !defined(UNITY_REVERSED_Z)
                    z = z * 0.5 + 0.5;
                #endif
                return z;
            }

            FragOutput frag(v2f i)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                gTime = _Time.y;

                float3 ro = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz;
                float3 rd = normalize(i.objPos - ro);

                // March from the front face of the box to where the ray leaves it.
                float3 inv = 1.0 / (rd + (rd >= 0.0 ? 1e-6 : -1e-6));
                float3 t0 = (_VolumeMin.xyz - ro) * inv;
                float3 t1 = (_VolumeMax.xyz - ro) * inv;
                float3 tMax3 = max(t0, t1);
                float tExit = min(min(tMax3.x, tMax3.y), tMax3.z);
                float t = length(i.objPos - ro);

                float type = -1;
                float2 local = 0;
                bool hit = false;
                [loop] for (int it = 0; it < 72; it++)
                {
                    float3 p = ro + rd * t;
                    float d = Map(p, type, local);
                    if (d < 0.00015) { hit = true; break; }
                    t += max(d * 0.9, 0.0002);
                    if (t > tExit) break;
                }
                if (!hit)
                {
                    if (_ShowVolume < 0.5) discard;
                    FragOutput dbg;
                    dbg.color = float4(1, 0, 1, 1);
                    dbg.depth = DepthOfObjectPoint(i.objPos);
                    return dbg;
                }

                float3 p = ro + rd * t;
                float3 n = ToppingNormal(p);
                float3 albedo;
                float gloss;
                ToppingMaterial(type, local, albedo, gloss);

                float3 nWorld = normalize(mul(n, (float3x3)unity_WorldToObject));
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float3 v = normalize(_WorldSpaceCameraPos - mul(unity_ObjectToWorld, float4(p, 1)).xyz);
                float diff = saturate(dot(nWorld, l) * 0.75 + 0.25);
                float spec = pow(saturate(dot(nWorld, normalize(l + v))), lerp(16.0, 120.0, gloss)) * gloss;
                float3 ambient = ShadeSH9(float4(nWorld, 1));
                float3 col = albedo * (ambient + _LightColor0.rgb * diff) + _LightColor0.rgb * spec * 0.6;

                FragOutput o;
                o.color = float4(col, 1);
                o.depth = DepthOfObjectPoint(p);
                return o;
            }
            ENDCG
        }
    }
    Fallback Off
}

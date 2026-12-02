// Under-hem glow with a window into another dimension: light spills out from under a garment's
// hem onto the skin, and inside the glow you see a starfield and nebula that sit far behind the
// surface and stay anchored in world space, so they don't move with the wearer.
// Meant for a thin skinned patch copied from the body (UV0.x = across the hem, -1..1 between its
// ends; UV0.y = distance below the hem, 0 at the hem, 1 at the bottom of the patch, negative above
// it; UV1.x = how far the fabric stands off the skin there, 0..1).
// Additive and fully animated in the shader: no scripts (VRChat-safe).
Shader "AstraAva/DimensionalGlow"
{
    Properties
    {
        [Header(Glow)]
        _Intensity ("Intensity", Range(0, 4)) = 1.2
        _ColorA ("Colour A", Color) = (0.2, 0.95, 1, 1)
        _ColorB ("Colour B", Color) = (0.65, 0.3, 1, 1)
        _ColorC ("Colour C", Color) = (1, 0.35, 0.8, 1)
        _ColorDrift ("Colour drift speed", Range(0, 0.5)) = 0.04
        _Falloff ("Fade below hem", Range(0.5, 8)) = 4
        _AboveHem ("Glow above hem (under the fabric)", Range(0, 1)) = 0.6
        _HemShift ("Glow position (- forward toward the hem, + back away from it)", Range(-0.6, 0.6)) = 0
        _SeamStrength ("Rift line at the hem", Range(0, 3)) = 1.2
        _EdgeFade ("Fade toward the hem ends", Range(0.05, 1)) = 0.3
        _GapInfluence ("Brighter where the fabric hangs off the skin", Range(0, 1)) = 0.6
        _FlowSpeed ("Energy flow speed", Range(0, 2)) = 0.35
        _BreathSeconds ("Breathing period (s)", Range(2, 30)) = 9

        [Header(Other dimension)]
        _StarStrength ("Stars", Range(0, 3)) = 1.2
        _StarDensity ("Star density", Range(5, 120)) = 45
        _NebulaStrength ("Nebula", Range(0, 2)) = 0.6
        _Depth ("Depth behind the skin (m)", Range(0.02, 2)) = 0.6
        _DriftSpeed ("Drift speed", Range(0, 0.2)) = 0.015

        [Header(World lighting)]
        _LightTint ("Take on the colour of the world's light", Range(0, 1)) = 0.5
        _DarkBoost ("Stronger in the dark, softer in bright light", Range(0, 1)) = 0.6
        _LightReference ("Light level that counts as normal", Range(0.05, 2)) = 0.6

        [Header(Viewing)]
        _FacingFade ("Fade when seen edge-on", Range(0, 1)) = 0.65
    }

    SubShader
    {
        // After the slime body (2460) so the body doesn't cover it; garments that write depth still do.
        Tags { "Queue"="Transparent-539" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Back
            Offset -1, -1

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            #define STAR_LAYERS 5

            float _Intensity, _ColorDrift, _Falloff, _AboveHem, _HemShift, _SeamStrength, _EdgeFade, _FlowSpeed, _BreathSeconds, _GapInfluence;
            float4 _ColorA, _ColorB, _ColorC;
            float _StarStrength, _StarDensity, _NebulaStrength, _Depth, _DriftSpeed, _FacingFade;
            float _LightTint, _DarkBoost, _LightReference;

            // How the world's lighting at this spot changes the glow: tinted toward the light's colour,
            // and stronger in dark places / softer in bright ones (a glow reads brighter in the dark).
            float3 WorldLightResponse(float3 worldPos, float3 n)
            {
                // A world without a directional light gives a zero direction: don't normalize that (NaN).
                float3 toLight = _WorldSpaceLightPos0.xyz - worldPos * _WorldSpaceLightPos0.w;
                float hasLight = dot(toLight, toLight) > 1e-8 ? 1.0 : 0.0;
                float3 lightDir = hasLight > 0.5 ? normalize(toLight) : float3(0, 1, 0);
                float3 direct = _LightColor0.rgb * hasLight * saturate(dot(n, lightDir) * 0.5 + 0.5);
                float3 world = max(ShadeSH9(float4(n, 1)) + direct, 0.0);
                float level = dot(world, float3(0.2126, 0.7152, 0.0722));

                float3 lightColour = clamp(world / max(level, 1e-3), 0.0, 2.0);
                float3 tint = lerp(float3(1, 1, 1), lightColour, _LightTint);
                float strength = lerp(1.0, clamp(_LightReference / max(level, 0.02), 0.35, 2.5), _DarkBoost);
                return tint * strength;
            }

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 uv : TEXCOORD0;   // xy = hem coordinates, z = fabric gap
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = float3(v.uv, v.uv2.x);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            float Hash31(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float3 Hash33(float3 p)
            {
                return float3(Hash31(p), Hash31(p + 17.13), Hash31(p + 41.71));
            }

            float Noise(float3 x)
            {
                float3 i = floor(x);
                float3 f = frac(x);
                f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                return lerp(
                    lerp(lerp(Hash31(i), Hash31(i + float3(1, 0, 0)), f.x), lerp(Hash31(i + float3(0, 1, 0)), Hash31(i + float3(1, 1, 0)), f.x), f.y),
                    lerp(lerp(Hash31(i + float3(0, 0, 1)), Hash31(i + float3(1, 0, 1)), f.x), lerp(Hash31(i + float3(0, 1, 1)), Hash31(i + float3(1, 1, 1)), f.x), f.y),
                    f.z);
            }

            // Smooth loop through the three colours.
            float3 Palette(float x)
            {
                x = frac(x) * 3.0;
                float3 c = lerp(_ColorA.rgb, _ColorB.rgb, smoothstep(0.0, 1.0, saturate(x)));
                c = lerp(c, _ColorC.rgb, smoothstep(0.0, 1.0, saturate(x - 1.0)));
                return lerp(c, _ColorA.rgb, smoothstep(0.0, 1.0, saturate(x - 2.0)));
            }

            // One layer of stars: one candidate star per cell, most cells empty.
            float StarLayer(float3 q, float t, out float hue)
            {
                float3 cell = floor(q);
                float3 h = Hash33(cell);
                float3 starPos = 0.2 + 0.6 * h;
                float d = length(frac(q) - starPos);
                float present = step(0.72, Hash31(cell + 3.7));
                float twinkle = 0.6 + 0.4 * sin(t * (0.4 + h.x * 0.6) + h.y * 6.28);
                hue = h.z;
                return present * twinkle * smoothstep(0.09, 0.0, d);
            }

            float4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float t = _Time.y;
                float u = i.uv.x;
                // The glow is positioned relative to the hem, shifted by _HemShift; the patch's own edges stay put.
                float patchV = i.uv.y;
                float v = patchV - _HemShift;
                float patchEdges = (1.0 - smoothstep(0.5, 0.95, patchV)) * smoothstep(-0.78, -0.6, patchV);

                float3 n = normalize(i.worldNormal);
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.worldPos);
                float facing = saturate(dot(n, viewDir));

                // Where the light is: strongest at the hem, fading down the stomach and up under the fabric.
                // Both reach exactly zero before the patch's (jagged) top and bottom edges.
                float below = exp(-max(v, 0.0) * _Falloff) * (1.0 - smoothstep(0.5, 0.95, v));
                float above = _AboveHem * smoothstep(-0.7, 0.0, v) * step(v, 0.0);
                float band = (v >= 0.0 ? below : above) * patchEdges;
                float sides = 1.0 - smoothstep(1.0 - _EdgeFade, 1.0, abs(u));
                // Light escapes where the fabric hangs away from the skin.
                sides *= lerp(1.0, 0.35 + 0.65 * i.uv.z, _GapInfluence);
                float breath = 0.85 + 0.15 * sin(t * 6.2831853 / _BreathSeconds);

                // Energy drifting outward from the centre and slowly downward.
                float flow = Noise(float3(abs(u) * 5.0 - t * _FlowSpeed, v * 3.0 - t * _FlowSpeed * 0.4, t * 0.1));
                flow = 0.65 + 0.7 * flow;

                float mask = band * sides * breath;
                float3 glowColor = Palette(u * 0.18 + v * 0.12 + t * _ColorDrift);
                float3 col = glowColor * mask * flow;

                // The rift line right at the hem.
                float seam = exp(-abs(v) * 22.0) * sides * patchEdges;
                col += lerp(glowColor, 1.0, 0.45) * seam * _SeamStrength * breath;

                // The other dimension: stars and nebula far behind the skin, seen through the glow.
                // Sampled along the view ray beyond the surface, in world space, so it stays put in
                // the world and shows real parallax as the wearer or viewer moves.
                float3 drift = float3(t * _DriftSpeed, t * _DriftSpeed * 0.3, 0.0);
                float3 inner = 0;
                [unroll] for (int k = 0; k < STAR_LAYERS; k++)
                {
                    float depth = _Depth * (k + 1.0) / STAR_LAYERS;
                    float3 q = (i.worldPos - viewDir * depth + drift * (k + 1.0)) * _StarDensity / (1.0 + k * 0.35);
                    float hue;
                    float s = StarLayer(q, t, hue);
                    float fade = 1.0 - k / (float)STAR_LAYERS * 0.6;
                    inner += lerp(1.0, Palette(hue + t * _ColorDrift), 0.6) * s * fade * _StarStrength;
                }
                float3 nebulaPos = (i.worldPos - viewDir * _Depth * 0.7) * 6.0 + drift * 4.0;
                float nebula = Noise(nebulaPos) * 0.6 + Noise(nebulaPos * 2.3) * 0.4;
                nebula = smoothstep(0.35, 0.9, nebula);
                inner += Palette(nebula * 0.5 + t * _ColorDrift + 0.33) * nebula * _NebulaStrength;
                col += inner * saturate(mask * 1.4);

                // Edge-on views (e.g. from the side, through an open jacket) fade out.
                col *= lerp(1.0, facing, _FacingFade);
                col *= WorldLightResponse(i.worldPos, n);
                return float4(col * _Intensity, 0);
            }
            ENDCG
        }
    }
    Fallback Off
}

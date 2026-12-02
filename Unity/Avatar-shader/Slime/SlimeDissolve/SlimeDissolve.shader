// A prop that dissolves where it is inside the slime body, and dissolves away completely as it is digested.
//
// Three draws make it work (the Slime Dissolve installer sets them all up):
//   2450  Slime Dissolve Depth (an extra material slot on the prop): the prop's depth, and clears the stencil bit
//   2451  Slime Volume Mask (an extra material slot on the slime body): flips the bit once for every body surface
//         in front of the prop, so the bit ends up set exactly where the prop is inside the body
//   2452  this shader: the part outside the body (bit clear) and the part inside it (bit set), each dissolved by
//         its own amount. Drawn before the slime body (2460), which then covers the inside part with slime.
// _Digest (0..1) is animated by the installer's FX layer while the prop stays inside.
Shader "AstraAva/Slime Dissolve"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.5
        [NoScaleOffset] _EmissionMap ("Emission", 2D) = "white" {}
        [HDR] _EmissionColor ("Emission colour", Color) = (0, 0, 0, 1)
        _ShadowColor ("Shadow colour", Color) = (0.62, 0.6, 0.72, 1)
        _ShadowSoftness ("Shadow softness", Range(0.02, 1)) = 0.25

        [Header(Dissolve)]
        _NoiseScale ("Pattern size (higher is finer)", Range(5, 400)) = 70
        _SurfaceBite ("Eaten away as soon as it is in the slime", Range(0, 1)) = 0.3
        _Digest ("Digested (animated)", Range(0, 1)) = 0
        _OutsideFrom ("The outside starts going at this much digested", Range(0, 1)) = 0.6
        [HDR] _EdgeColor ("Edge glow", Color) = (0.45, 2.2, 0.8, 1)
        _EdgeWidth ("Edge width", Range(0, 0.3)) = 0.07
        _InsideTint ("Tint inside the slime", Color) = (0.72, 1, 0.78, 1)
        [IntRange] _StencilBit ("Inside-the-slime stencil bit (same as the volume mask)", Range(1, 255)) = 128
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    CGINCLUDE
        #include "UnityCG.cginc"
        #include "Lighting.cginc"
        #include "AutoLight.cginc"
        #include "SlimeDissolveNoise.cginc"

        sampler2D _MainTex;
        float4 _MainTex_ST;
        float4 _Color;
        float _Cutoff;
        sampler2D _EmissionMap;
        float4 _EmissionColor;
        float4 _ShadowColor;
        float _ShadowSoftness;
        float4 _EdgeColor;
        float _EdgeWidth;
        float4 _InsideTint;

        // The lit passes only (the shadow caster has its own below).
        #if !defined(UNITY_PASS_SHADOWCASTER)
        struct appdata
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct v2f
        {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 positionWS : TEXCOORD2;
            float3 pattern : TEXCOORD3;
            SHADOW_COORDS(4)
            UNITY_FOG_COORDS(5)
            UNITY_VERTEX_OUTPUT_STEREO
        };

        v2f vert(appdata v)
        {
            v2f o;
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = TRANSFORM_TEX(v.uv, _MainTex);
            o.normalWS = UnityObjectToWorldNormal(v.normal);
            o.positionWS = mul(unity_ObjectToWorld, v.vertex).xyz;
            o.pattern = SlimeDissolvePatternPosition(v.vertex.xyz);
            TRANSFER_SHADOW(o);
            UNITY_TRANSFER_FOG(o, o.pos);
            return o;
        }

        // Cuts away `amount` of the surface; returns how close this pixel is to the cut (1 right at it), for the glow.
        float Dissolve(float pattern, float amount)
        {
            if (amount <= 0.0)
            {
                return 0.0;
            }
            clip(pattern - amount);
            return 1.0 - saturate((pattern - amount) / max(_EdgeWidth, 0.0001));
        }

        float4 Shade(v2f i, bool facing, bool inside)
        {
            float pattern = SlimeDissolvePattern(i.pattern);
            float edge = Dissolve(pattern, inside ? SlimeDissolveInsideAmount() : SlimeDissolveOutsideAmount());

            float4 albedo = tex2D(_MainTex, i.uv) * _Color;
            clip(albedo.a - _Cutoff);

            float3 n = normalize(i.normalWS) * (facing ? 1.0 : -1.0);
            // No directional light in the world gives a zero direction: don't normalize that.
            float3 lightDir = _WorldSpaceLightPos0.xyz;
            float hasLight = dot(lightDir, lightDir) > 0.000001 ? 1.0 : 0.0;
            lightDir = hasLight > 0.5 ? normalize(lightDir) : float3(0.0, 1.0, 0.0);
            UNITY_LIGHT_ATTENUATION(attenuation, i, i.positionWS);
            float wrap = dot(n, lightDir) * 0.5 + 0.5;
            float lit = smoothstep(0.5 - _ShadowSoftness * 0.5, 0.5 + _ShadowSoftness * 0.5, wrap) * attenuation;
            float3 ambient = max(ShadeSH9(float4(n, 1.0)), 0.0);
            float3 direct = _LightColor0.rgb * hasLight;
            // Like lilToon: never brighter than white light, never pitch black.
            float3 light = clamp(ambient + direct * lerp(_ShadowColor.rgb, 1.0, lit), 0.05, 1.0);

            float3 colour = albedo.rgb * light;
            if (inside)
            {
                colour *= _InsideTint.rgb;
            }
            colour += tex2D(_EmissionMap, i.uv).rgb * _EmissionColor.rgb;
            colour += _EdgeColor.rgb * edge;
            float4 result = float4(colour, 1.0);
            UNITY_APPLY_FOG(i.fogCoord, result);
            return result;
        }
        #endif
    ENDCG

    SubShader
    {
        // After the props' depth (2450) and the body's volume mask (2451), before the slime body (2460).
        Tags { "Queue"="AlphaTest+2" "RenderType"="TransparentCutout" "IgnoreProjector"="True" }

        // Outside the slime.
        Pass
        {
            Name "OUTSIDE"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite On
            ZTest LEqual
            Stencil
            {
                Ref [_StencilBit]
                ReadMask [_StencilBit]
                Comp NotEqual
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma target 3.0

            float4 frag(v2f i, bool facing : SV_IsFrontFace) : SV_Target
            {
                return Shade(i, facing, false);
            }
            ENDCG
        }

        // Inside the slime.
        Pass
        {
            Name "INSIDE"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite On
            ZTest LEqual
            Stencil
            {
                Ref [_StencilBit]
                ReadMask [_StencilBit]
                Comp Equal
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma target 3.0

            float4 frag(v2f i, bool facing : SV_IsFrontFace) : SV_Target
            {
                return Shade(i, facing, true);
            }
            ENDCG
        }

        // Shadows: the shadow map can't tell inside from outside, so only what is gone everywhere is left out.
        Pass
        {
            Name "SHADOWCASTER"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull]

            CGPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #pragma target 3.0

            struct v2fShadow
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
                float3 pattern : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2fShadow vertShadow(appdata_base v)
            {
                v2fShadow o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv = TRANSFORM_TEX(v.texcoord.xy, _MainTex);
                o.pattern = SlimeDissolvePatternPosition(v.vertex.xyz);
                return o;
            }

            float4 fragShadow(v2fShadow i) : SV_Target
            {
                float amount = SlimeDissolveOutsideAmount();
                if (amount > 0.0)
                {
                    clip(SlimeDissolvePattern(i.pattern) - amount);
                }
                clip(tex2D(_MainTex, i.uv).a * _Color.a - _Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}

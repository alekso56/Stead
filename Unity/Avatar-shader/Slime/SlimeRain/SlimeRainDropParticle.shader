// Slime Rain Drop — particle shader (Built-in RP / VRChat PC)
// Used for the falling stream (Stretched Billboard) and for the beads that stick to the body.
// Each quad is a sphere impostor: analytic sphere SDF normal,
// refraction through the shared _SlimeGrab, absorption, specular, fresnel.
// Vertex colour (Color over Lifetime) tints and fades each drop.

Shader "AstraAva/Slime Rain Drop Particle"
{
    Properties
    {
        _SlimeAmount ("Water <-> Slime", Range(0, 1)) = 0.6
        _SlimeColor ("Slime Tint", Color) = (0.55, 1.0, 0.35, 1)
        _DeepColor ("Absorption Color", Color) = (0.1, 0.55, 0.12, 1)
        _Absorption ("Absorption", Range(0, 8)) = 2
        _Refraction ("Refraction", Range(0, 0.3)) = 0.08
        _SpecIntensity ("Specular", Range(0, 5)) = 1.5
        _ReflectionStrength ("Reflection", Range(0, 2)) = 1
        _FresnelPower ("Fresnel Power", Range(1, 8)) = 4
        _EdgeSoftness ("Edge Softness", Range(0.001, 0.3)) = 0.05
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent+20"
            "RenderType"="Transparent"
            "IgnoreProjector"="True"
            "PreviewType"="Plane"
            "VRCFallback"="Hidden"
        }

        GrabPass { "_SlimeGrab" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "UnityCG.cginc"
            #include "UnityLightingCommon.cginc"

            UNITY_DECLARE_SCREENSPACE_TEXTURE(_SlimeGrab);

            float4 _SlimeColor, _DeepColor;
            float _SlimeAmount;
            float _Absorption, _Refraction, _SpecIntensity, _ReflectionStrength;
            float _FresnelPower, _EdgeSoftness;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos     : SV_POSITION;
                float4 color   : COLOR;
                float2 uv      : TEXCOORD0;
                float4 grabPos : TEXCOORD1;
                float3 posWS   : TEXCOORD2;
                UNITY_FOG_COORDS(3)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos     = UnityObjectToClipPos(v.vertex);
                o.color   = v.color;
                o.uv      = v.uv;
                o.grabPos = ComputeGrabScreenPos(o.pos);
                o.posWS   = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // Sphere impostor from quad UV
                float2 p  = i.uv * 2.0 - 1.0;
                float  r2 = dot(p, p);
                float  edge = 1.0 - smoothstep(1.0 - _EdgeSoftness, 1.0, sqrt(r2));
                clip(edge - 0.001);

                float3 nV  = normalize(float3(p, sqrt(saturate(1.0 - r2))));
                float3 nWS = normalize(mul((float3x3)UNITY_MATRIX_I_V, nV));
                float3 vWS = normalize(_WorldSpaceCameraPos - i.posWS);
                float  thick = nV.z;

                // Refraction (sphere acts like a little lens)
                float2 suv = i.grabPos.xy / i.grabPos.w;
                float3 behind = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_SlimeGrab, suv - nV.xy * _Refraction * thick).rgb;

                float3 tint   = lerp(float3(1, 1, 1), _SlimeColor.rgb, _SlimeAmount) * i.color.rgb;
                float3 absorb = exp(-(1.0 - _DeepColor.rgb) * _Absorption * thick * _SlimeAmount);
                float3 body   = behind * absorb * tint;

                // Lighting
                float3 L   = normalize(_WorldSpaceLightPos0.xyz);
                float3 Lc  = _LightColor0.rgb;
                float3 H   = normalize(L + vWS);
                float  spec = pow(saturate(dot(nWS, H)), 256.0) * 8.0 * _SpecIntensity;
                float  F   = 0.04 + 0.96 * pow(1.0 - saturate(dot(nWS, vWS)), _FresnelPower);

                float3 R   = reflect(-vWS, nWS);
                half4  env = UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, R, 0.5);
                float3 refl = DecodeHDR(env, unity_SpecCube0_HDR) * F * _ReflectionStrength;

                float3 col = body + spec * Lc + refl + tint * ShadeSH9(float4(nWS, 1)) * 0.15;

                UNITY_APPLY_FOG(i.fogCoord, col);
                return fixed4(col, edge * i.color.a);
            }
            ENDCG
        }
    }
    Fallback Off
}

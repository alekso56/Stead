// Second of the Slime Dissolve draws (see SlimeDissolve.shader): an extra material slot on the slime body. Every
// body surface (front or back face) in front of the depth already drawn flips the inside-the-slime stencil bit.
// Where a prop's depth was drawn, an odd number of body surfaces in front of it means the prop is inside the
// body there. Draws no colour and writes no depth.
//
// The wobble matches lilToonSlime's (lilSlimeWobble), so the volume moves with the slime surface; the installer
// copies the body material's wobble settings here.
Shader "AstraAva/Slime Volume Mask"
{
    Properties
    {
        [Toggle] _SlimeEnabled ("Slime wobble on (copied from the body)", Float) = 1
        _SlimeWobbleAmount ("Wobble distance (metres)", Range(0, 0.05)) = 0
        _SlimeWobbleScale ("Wobble size", Range(0.5, 40)) = 9
        _SlimeWobbleSpeed ("Wobble speed", Range(0, 8)) = 1.4
        [IntRange] _StencilBit ("Inside-the-slime stencil bit (same as the props)", Range(1, 255)) = 128
    }

    SubShader
    {
        Tags { "Queue"="AlphaTest+1" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            ColorMask 0
            Stencil
            {
                Ref [_StencilBit]
                WriteMask [_StencilBit]
                Comp Always
                Pass Invert
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma target 3.0
            #include "UnityCG.cginc"

            float _SlimeEnabled;
            float _SlimeWobbleAmount;
            float _SlimeWobbleScale;
            float _SlimeWobbleSpeed;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 positionWS = mul(unity_ObjectToWorld, v.vertex).xyz;
                if (_SlimeEnabled > 0.5 && _SlimeWobbleAmount > 0.0)
                {
                    float3 normalWS = UnityObjectToWorldNormal(v.normal);
                    float3 phase = positionWS * _SlimeWobbleScale * float3(1.0, 1.3, 0.9) + _Time.y * _SlimeWobbleSpeed * float3(1.0, 0.8, -0.6);
                    positionWS += normalize(normalWS) * sin(phase.x) * sin(phase.y) * sin(phase.z) * _SlimeWobbleAmount;
                }
                o.pos = mul(UNITY_MATRIX_VP, float4(positionWS, 1.0));
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                return 0;
            }
            ENDCG
        }
    }
    Fallback Off
}

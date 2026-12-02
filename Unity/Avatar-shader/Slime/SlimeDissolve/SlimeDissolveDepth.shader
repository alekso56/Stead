// First of the Slime Dissolve draws (see SlimeDissolve.shader): an extra material slot on the prop that lays down
// its depth, so the slime body's volume mask can tell which body surfaces lie in front of it, and clears the
// inside-the-slime stencil bit there for the mask to flip. Draws no colour.
Shader "AstraAva/Slime Dissolve Depth"
{
    Properties
    {
        _MainTex ("Texture (for its alpha)", 2D) = "white" {}
        _Color ("Colour (for its alpha)", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.5
        _NoiseScale ("Pattern size (same as the prop)", Range(5, 400)) = 70
        _Digest ("Digested (animated)", Range(0, 1)) = 0
        _OutsideFrom ("The outside starts going at this much digested", Range(0, 1)) = 0.6
        [IntRange] _StencilBit ("Inside-the-slime stencil bit (same as the volume mask)", Range(1, 255)) = 128
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Stencil
            {
                Ref 0
                WriteMask [_StencilBit]
                Comp Always
                Pass Zero
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma target 3.0
            #include "UnityCG.cginc"
            #include "SlimeDissolveNoise.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _Color;
            float _Cutoff;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 pattern : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.pattern = SlimeDissolvePatternPosition(v.vertex.xyz);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                // Whatever is gone even outside the slime leaves no depth behind, so a fully digested prop
                // doesn't hide what is drawn after it.
                float amount = SlimeDissolveOutsideAmount();
                if (amount > 0.0)
                {
                    clip(SlimeDissolvePattern(i.pattern) - amount);
                }
                clip(tex2D(_MainTex, i.uv).a * _Color.a - _Cutoff);
                return 0;
            }
            ENDCG
        }
    }
    Fallback Off
}

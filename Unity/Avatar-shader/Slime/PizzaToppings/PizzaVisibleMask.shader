// Invisible pass that marks the pixels where the pizza is actually visible (in front of everything
// drawn so far), so the toppings can be limited to them. Add this material as an extra material
// slot on the pizza's renderer; Unity draws the pizza mesh again with it.
Shader "AstraAva/PizzaVisibleMask"
{
    Properties
    {
        _StencilBit ("Stencil bit (must match the toppings)", Int) = 64
    }

    SubShader
    {
        // After every Geometry-queue object (so faces and hair in front have written depth),
        // before the toppings.
        Tags { "Queue"="Geometry+1" "RenderType"="Opaque" }

        Pass
        {
            ColorMask 0
            ZWrite Off
            ZTest LEqual
            Cull Back

            Stencil
            {
                Ref [_StencilBit]
                WriteMask [_StencilBit]
                Comp Always
                Pass Replace
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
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
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return 0;
            }
            ENDCG
        }
    }
    Fallback Off
}

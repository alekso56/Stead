// Clear plastic drinking straw that shows liquid rushing toward the tip while someone drinks.
// Expects UV0.y to run from the end inside the body (0) to the tip (1), UV0.x around the tube.
// _Flow (0..1) is driven by the animator from the straw's contact; _Fill by the fill level.
Shader "AstraAva/SlimeStraw"
{
    Properties
    {
        _TubeColor ("Plastic", Color) = (0.85, 1, 0.95, 0.22)
        _LiquidColor ("Liquid", Color) = (0.42, 1, 0.12, 0.9)
        _Glow ("Liquid glow", Range(0, 3)) = 1.3
        _Flow ("Drinking (animator)", Range(0, 1)) = 0
        _Fill ("Fill (animator)", Range(0, 1)) = 1
        _FlowSpeed ("Flow speed", Range(0, 4)) = 1.6
    }

    SubShader
    {
        // After the slime body, so the part inside the body is hidden by it.
        Tags { "Queue"="AlphaTest+12" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            float4 _TubeColor, _LiquidColor;
            float _Glow, _Flow, _Fill, _FlowSpeed;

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
                o.uv = v.uv;
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            float4 frag(v2f i, fixed facing : VFACE) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n = normalize(i.worldNormal) * (facing > 0 ? 1.0 : -1.0);
                float3 v = normalize(_WorldSpaceCameraPos - i.worldPos);
                float fresnel = pow(1.0 - saturate(abs(dot(n, v))), 3.0);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float spec = pow(saturate(dot(n, normalize(l + v))), 60.0);
                float3 light = max(ShadeSH9(float4(n, 1)), 0.0) + _LightColor0.rgb;

                // Liquid column: fills the whole straw while drinking (if there's anything to drink),
                // with gaps and bubbles racing toward the tip.
                float along = i.uv.y;
                float available = _Flow * step(0.01, _Fill);
                float slugs = smoothstep(0.15, 0.35, frac(along * 4.0 - _Time.y * _FlowSpeed));
                float liquid = available * lerp(0.55, 1.0, slugs);

                float3 tube = _TubeColor.rgb * light * 0.6 + spec * _LightColor0.rgb + fresnel * 0.3;
                float3 juice = _LiquidColor.rgb * (0.4 * light + _Glow);
                float3 col = lerp(tube, juice, liquid * 0.85);
                float alpha = saturate(lerp(_TubeColor.a + fresnel * 0.5 + spec, _LiquidColor.a, liquid));
                return float4(col, alpha);
            }
            ENDCG
        }
    }
    Fallback Off
}

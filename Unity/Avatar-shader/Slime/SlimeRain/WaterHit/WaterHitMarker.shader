// WaterHit Marker — a tiny quad on each nozzle. Only the marker camera (orthographic, far 0.0141) sees it:
// it writes its own world transform into 4 pixels of a 16x1 texture, so the water simulation knows where every
// nozzle is, where it points and how its depth view is oriented, without scripts. Inactive nozzle = empty pixels.
//   pixel 4*id+0: position.xyz, stream radius at nozzle (m)
//   pixel 4*id+1: direction.xyz, spread (tan of half angle)
//   pixel 4*id+2: up.xyz, depth view half size (m)
//   pixel 4*id+3: range (m), drops per second, continuous, 2 + time (a heartbeat: readers only trust a marker whose
//                 time is current, so when the marker camera is not running - VRChat switches avatar cameras off
//                 on other players' copies - stale or uninitialised pixels are never taken for a live nozzle)
Shader "AstraAva/WaterHit/Marker"
{
    Properties
    {
        _MarkerId ("Marker Id (0-3)", Float) = 0
        _Radius ("Stream Radius At Nozzle (m)", Float) = 0.01
        _Spread ("Spread (tan of half angle)", Float) = 0.1
        _Range ("Range (m)", Float) = 1.2
        _Rate ("Drops Per Second", Float) = 200
        _ViewSize ("Depth View Half Size (m)", Float) = 0.3
        _Continuous ("Continuous Pour (spigot)", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" "IgnoreProjector"="True" "VRCFallback"="Hidden" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            float _MarkerId, _Radius, _Spread, _Range, _Rate, _ViewSize, _Continuous;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                bool markerCam = unity_OrthoParams.w > 0.5 && abs(_ProjectionParams.z - 0.0141) < 0.00008;
                if (!markerCam) { o.pos = float4(0, 0, 0, 1); return o; }
                float W = _ScreenParams.x;
                float x0 = (4.0 * _MarkerId) / W, x1 = (4.0 * _MarkerId + 4.0) / W;
                float2 p = float2(lerp(x0, x1, v.uv.x), v.uv.y);
                o.pos = float4(p * 2.0 - 1.0, 0.5, 1.0);
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                int k = (int)floor(i.pos.x) - (int)(4.0 * _MarkerId);
                if (k <= 0) return float4(mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz, _Radius);
                if (k == 1) return float4(normalize(mul((float3x3)unity_ObjectToWorld, float3(0, 0, 1))), _Spread);
                if (k == 2) return float4(normalize(mul((float3x3)unity_ObjectToWorld, float3(0, 1, 0))), _ViewSize);
                return float4(_Range, _Rate, _Continuous, 2.0 + _Time.y);
            }
            ENDCG
        }
    }
    Fallback Off
}

// WaterHit Probe — extra material slot on an ORIGINAL renderer (no duplicate mesh, no new unwrap).
//
// Several meshes share one capture texture: each mesh's material maps its own UV0 rectangle
// (_UVRect) into its own region of the capture (_AtlasRect). All work happens in that shared
// "atlas" space, so drops don't need to know which mesh they are on.
//
// Capture camera (orthographic + magic far plane): the mesh is drawn unwrapped into its atlas
// region. Each texel stores the downhill velocity in ATLAS units per metre of travel for the
// CURRENT pose:  RG = velocity, B = 1 valid, A = 1.   (_CaptureMode 1 = world position instead.)
// Any other camera: draws nothing except the red debug dots of the drops on this mesh.

Shader "AstraAva/WaterHit/Probe"
{
    Properties
    {
        _DropTex ("Debug Drops (CRT)", 2D) = "black" {}
        _DropCount ("Debug Drop Count", Float) = 16
        _AtlasRect ("Atlas Rect (x, y, w, h)", Vector) = (0, 0, 1, 1)
        _UVRect ("Mesh UV Rect (u, v, w, h)", Vector) = (0, 0, 1, 1)
        _CaptureFar ("Capture Camera Far Plane (magic)", Float) = 0.0137
        [Enum(Velocity,0,WorldPosition,1)] _CaptureMode ("Capture Mode", Float) = 0
        [Toggle] _ShowDrop ("Show Debug Drops", Float) = 1
        _DotSize ("Debug Dot Size (atlas units)", Float) = 0.005
    }

    SubShader
    {
        Tags { "Queue"="Geometry+20" "RenderType"="Opaque" "IgnoreProjector"="True" "VRCFallback"="Hidden" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Offset -1, -1

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _DropTex;
            float _DropCount, _CaptureFar, _CaptureMode, _ShowDrop, _DotSize;
            float4 _AtlasRect, _UVRect;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos  : SV_POSITION;
                float2 auv  : TEXCOORD0;   // position in the shared atlas
                float3 wpos : TEXCOORD1;
                float  cap  : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            bool IsCaptureCamera()
            {
                return unity_OrthoParams.w > 0.5 && abs(_ProjectionParams.z - _CaptureFar) < 0.0005;
            }

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.auv  = _AtlasRect.xy + (v.uv - _UVRect.xy) / _UVRect.zw * _AtlasRect.zw;
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.cap  = IsCaptureCamera() ? 1.0 : 0.0;

                if (o.cap > 0.5)
                {
                    float2 c = float2(o.auv.x * 0.5, o.auv.y) * 2.0 - 1.0;   // left half of the capture
                    c.y *= _ProjectionParams.x;            // match the RT's flip convention
                    o.pos = float4(c, 0.5, 1.0);
                }
                else if (_ShowDrop > 0.5)
                    o.pos = UnityObjectToClipPos(v.vertex);
                else
                    o.pos = float4(0, 0, 0, 1);            // collapsed: nothing drawn
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                if (i.cap > 0.5)
                {
                    float3 P = i.wpos;
                    if (_CaptureMode > 0.5) return float4(P, 1);

                    // Surface tangents w.r.t. atlas coords from screen derivatives (screen == atlas here)
                    float2 dx = ddx(i.auv), dy = ddy(i.auv);
                    float3 Px = ddx(P),     Py = ddy(P);
                    float det = dx.x * dy.y - dx.y * dy.x;
                    if (abs(det) < 1e-14) return 0;
                    float3 Pu = (Px * dy.y - Py * dx.y) / det;
                    float3 Pv = (Py * dx.x - Px * dy.x) / det;

                    // Least squares: Pu*du + Pv*dv ~= gravity projected on the surface
                    float a = dot(Pu, Pu), b = dot(Pu, Pv), c = dot(Pv, Pv);
                    float3 g = float3(0, -1, 0);
                    float bu = dot(Pu, g), bv = dot(Pv, g);
                    float D = a * c - b * b;
                    if (abs(D) < 1e-14) return 0;
                    return float4((c * bu - b * bv) / D, (a * bv - b * bu) / D, 1, 1);
                }

                // Debug: red dot where any drop sits on this mesh
                bool hit = false;
                [loop] for (int k = 0; k < (int)_DropCount; k++)
                {
                    float4 s = tex2Dlod(_DropTex, float4((k + 0.5) / _DropCount, 0.5, 0, 0));
                    if (s.a > 0.5 && length(i.auv - s.xy) < _DotSize) { hit = true; break; }
                }
                if (!hit) discard;
                return float4(1, 0.08, 0.08, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}

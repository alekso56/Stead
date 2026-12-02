// WaterHit Stream — the visible falling drops (Stretched Billboard particles).
// Uses the nozzle's depth view + marker (same data as the water simulation) so that:
//   * a drop that reaches the first surface along the stream BOUNCES off it: its remaining travel is replayed
//     along the reflected direction (with scatter, energy loss and gravity), as a small fading splash drop;
//   * drops never continue through the face, hair or body, and never reappear behind them.
// Needs the particle renderer's custom vertex streams: Position, Color, UV, Center, StableRandomXY.
Shader "AstraAva/WaterHit/Stream"
{
    Properties
    {
        _MarkerTex ("Nozzle Markers", 2D) = "black" {}
        _MarkerId ("Marker Id", Float) = 0
        _DepthTex ("Nozzle Depth View", 2D) = "black" {}
        _Bounce ("Bounce (energy kept)", Range(0, 1)) = 0.45
        _Scatter ("Splash Scatter", Range(0, 2)) = 1.1
        _SplashLength ("Splash Length (m)", Range(0.01, 0.3)) = 0.09
        _SlimeAmount ("Water <-> Slime", Range(0, 1)) = 0
        _SlimeColor ("Slime Tint", Color) = (0.55, 1.0, 0.35, 1)
        _Body ("Drop Opacity", Range(0, 1)) = 0.05
        _SpecIntensity ("Specular", Range(0, 5)) = 3
        _ReflectionStrength ("Reflection", Range(0, 2)) = 1
        _EdgeSoftness ("Edge Softness", Range(0.001, 0.3)) = 0.05
    }
    SubShader
    {
        Tags { "Queue"="Transparent+20" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" "VRCFallback"="Hidden" }
        // No GrabPass on purpose: the nozzle depth cameras also see these drops, and a grab into a depth-only target fails every frame.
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
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "UnityLightingCommon.cginc"

            sampler2D _MarkerTex, _DepthTex;
            float _MarkerId, _Bounce, _Scatter, _SplashLength;
            float _SlimeAmount, _Body, _SpecIntensity, _ReflectionStrength, _EdgeSoftness;
            float4 _SlimeColor;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float4 uv     : TEXCOORD0;    // xy = uv, zw = particle centre.xy
                float4 uv1    : TEXCOORD1;    // x = particle centre.z, yz = stable random
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct v2f
            {
                float4 pos : SV_POSITION; float4 color : COLOR; float2 uv : TEXCOORD0;
                float4 grabPos : TEXCOORD1; float3 posWS : TEXCOORD2; float2 fx : TEXCOORD3;   // fx.x = splash (0..1), fx.y = impact flash
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float4 Marker(float i) { return tex2Dlod(_MarkerTex, float4((i + 0.5) / 16.0, 0.5, 0, 0)); }

            float SurfaceT(float2 duv, float range)
            {
                float dr = tex2Dlod(_DepthTex, float4(duv, 0, 0)).r;
            #if defined(UNITY_REVERSED_Z)
                return lerp(range, 0.01, dr);
            #else
                return lerp(0.01, range, dr);
            #endif
            }

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 vertW   = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 centreW = mul(unity_ObjectToWorld, float4(v.uv.zw, v.uv1.x, 1.0)).xyz;
                float2 rnd = v.uv1.yz;
                float alpha = 1.0;
                o.fx = 0;

                float4 p0 = Marker(4 * _MarkerId), d0 = Marker(4 * _MarkerId + 1), u0 = Marker(4 * _MarkerId + 2), q0 = Marker(4 * _MarkerId + 3);
                if (abs(q0.a - 2.0 - _Time.y) < 1.5)      // live marker only (see WaterHitMarker)
                {
                    float3 D = normalize(d0.xyz), U = normalize(u0.xyz), Rt = cross(U, D);
                    float3 rel = centreW - p0.xyz;
                    float t = dot(rel, D);
                    float2 duv = float2(dot(rel, Rt), dot(rel, U)) / u0.w * 0.5 + 0.5;
                    bool inView = all(duv > 0.002) && all(duv < 0.998);
                    if (!inView || t > q0.x)
                    {
                        alpha = 0.0;                                   // left the stream's view: never reappears behind the body
                    }
                    else
                    {
                        float ts = SurfaceT(duv, q0.x);
                        float over = t - ts;                           // how far past the surface this drop has travelled
                        o.fx.y = saturate(1.0 - abs(over) / 0.012);
                        if (over > 0.0 && ts < q0.x - 0.005)
                        {
                            // surface normal from the depth view
                            float e = 1.5 / 256.0;
                            float w = e * 4.0 * u0.w;                  // world distance between the two samples
                            float tx = (SurfaceT(duv + float2(e, 0), q0.x) - SurfaceT(duv - float2(e, 0), q0.x)) / w;
                            float ty = (SurfaceT(duv + float2(0, e), q0.x) - SurfaceT(duv - float2(0, e), q0.x)) / w;
                            float3 n = normalize(-D + clamp(tx, -3, 3) * Rt + clamp(ty, -3, 3) * U);

                            float3 hit  = centreW - D * over;
                            float3 refl = reflect(D, n);
                            refl = normalize(refl + ((rnd.x - 0.5) * Rt + (rnd.y - 0.5) * U) * _Scatter + n * 0.35);
                            float s = over * _Bounce * (0.5 + rnd.y);
                            float3 c2 = hit + refl * s + float3(0, -1, 0) * (s * s * 5.0) + n * 0.003;
                            float k = saturate(s / _SplashLength);
                            vertW = c2 + (vertW - centreW) * lerp(0.55, 0.25, k);
                            alpha = 1.0 - k;
                            o.fx.x = 1.0;
                        }
                    }
                }

                o.pos = alpha <= 0.001 ? float4(0, 0, 0, 0) / 0.0 : mul(UNITY_MATRIX_VP, float4(vertW, 1.0));
                o.color = v.color; o.color.a *= alpha;
                o.uv = v.uv.xy;
                o.grabPos = ComputeGrabScreenPos(o.pos);
                o.posWS = vertW;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // sphere impostor
                float2 p = i.uv * 2.0 - 1.0;
                float r2 = dot(p, p);
                float edge = 1.0 - smoothstep(1.0 - _EdgeSoftness, 1.0, sqrt(r2));
                clip(edge - 0.001);
                float3 nV  = normalize(float3(p, sqrt(saturate(1.0 - r2))));
                float3 nWS = normalize(mul((float3x3)UNITY_MATRIX_I_V, nV));
                float3 vWS = normalize(_WorldSpaceCameraPos - i.posWS);
                float3 tint = lerp(float3(1, 1, 1), _SlimeColor.rgb, _SlimeAmount) * i.color.rgb;
                float3 L = normalize(_WorldSpaceLightPos0.xyz);
                float3 H = normalize(L + vWS);
                float spec = pow(saturate(dot(nWS, H)), 256.0) * 8.0 * _SpecIntensity;
                float F = 0.04 + 0.96 * pow(1.0 - saturate(dot(nWS, vWS)), 4.0);
                float3 R = reflect(-vWS, nWS);
                float3 refl = DecodeHDR(UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, R, 0.5), unity_SpecCube0_HDR) * F * _ReflectionStrength;
                // Like a real drop: see-through in the middle, showing the surroundings bent through it (taken from the
                // reflection probe, not a screen grab), and only solid at the rim and where it catches the light.
                float3 Rr = refract(-vWS, nWS, 0.75);
                float3 inside = DecodeHDR(UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, Rr, 1.0), unity_SpecCube0_HDR) * tint;
                float3 col = inside + spec * _LightColor0.rgb + refl;
                float body = saturate(lerp(_Body, 0.8, _SlimeAmount) + F * 0.8 + spec + i.fx.y + i.fx.x * 0.15);
                col += (i.fx.y * i.fx.y + i.fx.x * 0.25) * (_LightColor0.rgb + 0.4);    // bright at the impact, splash drops a bit whiter
                return fixed4(col, edge * i.color.a * body);
            }
            ENDCG
        }
    }
    Fallback Off
}

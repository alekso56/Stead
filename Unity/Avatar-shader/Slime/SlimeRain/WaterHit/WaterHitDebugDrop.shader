// Debug drops living in the shared atlas space (Custom Render Texture, N x 1, double buffered).
// A dead drop picks random atlas spots until it lands on a captured surface, then slides along
// the downhill velocity of the current pose. It respawns when it leaves the surface or gets old.
//   R,G = atlas position   B = age (s)   A = 1 alive
Shader "AstraAva/WaterHit/DebugDrop"
{
    Properties
    {
        _VelTex ("Downhill Velocity (capture RT)", 2D) = "black" {}
        _Speed ("Slide Speed (m/s at vertical)", Float) = 0.05
        _ResetTime ("Respawn After (s)", Float) = 6
    }
    SubShader
    {
        Lighting Off
        Blend One Zero
        Pass
        {
            Name "Update"
            CGPROGRAM
            #include "UnityCustomRenderTexture.cginc"
            #pragma vertex CustomRenderTextureVertexShader
            #pragma fragment frag
            #pragma target 3.5

            sampler2D _VelTex;
            float _Speed, _ResetTime;

            float hash(float n) { return frac(sin(n * 12.9898 + 4.1414) * 43758.5453); }

            // Capture = two atlases side by side: left = main pass, right = mirrored pre-pass (culled triangles)
            float4 SampleCapture(float2 a)
            {
                float4 l = tex2Dlod(_VelTex, float4(a.x * 0.5, a.y, 0, 0));
                if (l.z > 0.5) return l;
                return tex2Dlod(_VelTex, float4(1.0 - a.x * 0.5, a.y, 0, 0));
            }

            float4 frag (v2f_customrendertexture IN) : COLOR
            {
                float W   = _CustomRenderTextureWidth;
                float idx = floor(IN.localTexcoord.x * W);
                float4 s  = tex2Dlod(_SelfTexture2D, float4((idx + 0.5) / W, 0.5, 0, 0));
                float dt  = clamp(unity_DeltaTime.x, 0.0, 0.05);

                if (s.a > 0.5)
                {
                    float4 vel = SampleCapture(s.xy);
                    if (vel.z < 0.5 || s.z > _ResetTime) return float4(s.xy, 0, 0);   // left the surface / old
                    s.xy += vel.xy * _Speed * dt;
                    s.z  += dt;
                    return s;
                }

                // dead: try a random spot this frame
                float f = floor(_Time.y * 30.0);
                float2 r = float2(hash(idx * 13.1 + f), hash(idx * 7.7 + f * 1.3 + 3.3));
                float4 v2 = SampleCapture(r);
                return (v2.z > 0.5) ? float4(r, 0, 1) : float4(0, 0, 0, 0);
            }
            ENDCG
        }
    }
}

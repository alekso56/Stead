// A slime body as a bottle of liquid: below the level she is her normal slime; above it, the
// drained part is only a thin glassy silhouette; inside, the liquid's flat top surface shows as a
// lit sheet. The level stays flat in world space.
//
// Drawn on a copy of the body ("liquid skin"), just BEFORE the body:
//   1. Surface mask: the part below the level writes depth, and stencil bit _StencilBit is set
//      where a back face is the nearest liquid surface, i.e. where you look onto the surface.
//   2. Surface: on those pixels, the back faces are shaded as the flat surface, at the point where
//      the view ray crosses the level.
//   3. Depth of the nearest front face (so only the surface you actually see is treated below).
//   4. Drained mark: where that nearest front face is above the level, set stencil bit
//      _DrainedStencilBit. The body's material is set (by the installer) to skip those pixels.
//   5. Silhouette: a thin glassy outline on the drained part, where the body no longer draws.
//
// Driven by the avatar's animator, so it needs no scripts (VRChat-safe):
//   _Fill            0..1 fill level (synced avatar parameter)
//   _SloshX/_SloshZ  -1..1 from VRChat's VelocityX / VelocityZ, tilting the surface as she moves
// The level is measured from the renderer's root bone (the hips) along world up.
Shader "AstraAva/SlimeLiquid"
{
    Properties
    {
        [Header(Level)]
        _Fill ("Fill (0 = empty, 1 = full)", Range(0, 1)) = 1
        _EmptyLevel ("Empty level, metres from hips", Float) = -0.78
        _FullLevel ("Full level, metres from hips", Float) = 0.26

        [Header(Motion)]
        _SloshX ("Slosh sideways (animator)", Range(-1, 1)) = 0
        _SloshZ ("Slosh forward (animator)", Range(-1, 1)) = 0
        _SloshTilt ("Slosh tilt (metres per metre)", Range(0, 1)) = 0.2
        _WaveHeight ("Idle wave height (m)", Range(0, 0.02)) = 0.003
        _WaveSpeed ("Idle wave speed", Range(0, 4)) = 1.1

        [Header(Surface)]
        _SurfaceColor ("Surface seen from above (alpha = opacity)", Color) = (0.55, 1, 0.3, 0.55)
        _UndersideColor ("Surface seen from below", Color) = (0.15, 0.6, 0.1, 0.45)
        _Glow ("Glow", Range(0, 2)) = 0.35
        _Sheen ("Light sheen on the surface", Range(0, 2)) = 0.8
        _RippleStrength ("Ripples", Range(0, 1)) = 0.35
        _EdgeColor ("Edge where it meets the body", Color) = (0.8, 1, 0.65, 1)
        _EdgeWidth ("Edge width (m)", Range(0, 0.03)) = 0.006

        [Header(Drained part (thin silhouette))]
        _EmptyColor ("Silhouette colour", Color) = (0.55, 0.95, 0.9, 1)
        _EmptyEdge ("Silhouette edge strength", Range(0, 2)) = 0.9
        _EmptyEdgePower ("Silhouette edge thinness", Range(1, 8)) = 3.5
        _EmptyAlpha ("Drained see-through amount (0 = fully clear)", Range(0, 0.5)) = 0.05
        _EmptySheen ("Drained glass sheen", Range(0, 2)) = 0.6

        [Header(Match the body (copied by the installer))]
        _BodyWobbleAmount ("Body slime wobble distance (m)", Range(0, 0.05)) = 0
        _BodyWobbleScale ("Body slime wobble size", Range(0.5, 40)) = 9
        _BodyWobbleSpeed ("Body slime wobble speed", Range(0, 8)) = 1.4

        [Header(Stencil)]
        _StencilBit ("Surface stencil bit (unused by other effects)", Int) = 32
        _DrainedStencilBit ("Drained stencil bit (the body skips these pixels)", Int) = 16
    }

    SubShader
    {
        // Just before the slime body (AlphaTest+10 = 2460), so the slime is drawn over it.
        Tags { "Queue"="AlphaTest+5" "RenderType"="Transparent" "IgnoreProjector"="True" }

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "Lighting.cginc"

        float _Fill, _EmptyLevel, _FullLevel;
        float _SloshX, _SloshZ, _SloshTilt, _WaveHeight, _WaveSpeed;
        float4 _SurfaceColor, _UndersideColor, _EdgeColor;
        float _Glow, _Sheen, _RippleStrength, _EdgeWidth;
        float _BodyWobbleAmount, _BodyWobbleScale, _BodyWobbleSpeed;
        float4 _EmptyColor;
        float _EmptyEdge, _EmptyEdgePower, _EmptyAlpha, _EmptySheen;

        struct appdata
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct v2f
        {
            float4 pos : SV_POSITION;
            float3 worldPos : TEXCOORD0;
            float3 worldNormal : TEXCOORD1;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        // The same wobble lilToonSlime applies to the body, so the liquid skin stays exactly on the
        // body's drawn surface.
        float3 BodyWobble(float3 positionWS, float3 normalWS)
        {
            if (_BodyWobbleAmount <= 0.0) return positionWS;
            float3 phase = positionWS * _BodyWobbleScale * float3(1.0, 1.3, 0.9)
                + _Time.y * _BodyWobbleSpeed * float3(1.0, 0.8, -0.6);
            return positionWS + normalize(normalWS) * sin(phase.x) * sin(phase.y) * sin(phase.z) * _BodyWobbleAmount;
        }

        v2f vert(appdata v)
        {
            v2f o;
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_INITIALIZE_OUTPUT(v2f, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            float3 normalWS = UnityObjectToWorldNormal(v.normal);
            o.worldNormal = normalWS;
            o.worldPos = BodyWobble(mul(unity_ObjectToWorld, v.vertex).xyz, normalWS);
            o.pos = UnityWorldToClipPos(o.worldPos);
            return o;
        }

        // Height of the liquid surface (world Y) under a world position.
        float SurfaceHeight(float3 worldPos)
        {
            float3 origin = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz;
            float scale = length(unity_ObjectToWorld._m00_m10_m20);
            float level = origin.y + lerp(_EmptyLevel, _FullLevel, saturate(_Fill)) * scale;

            // Tilt against the direction of motion: liquid piles up behind as she moves.
            float3 right = unity_ObjectToWorld._m00_m10_m20;
            float3 forward = unity_ObjectToWorld._m02_m12_m22;
            right = normalize(float3(right.x, 0, right.z) + 1e-5);
            forward = normalize(float3(forward.x, 0, forward.z) + 1e-5);
            float3 rel = worldPos - origin;
            float tilt = -(dot(rel, right) * _SloshX + dot(rel, forward) * _SloshZ) * _SloshTilt;

            float t = _Time.y * _WaveSpeed;
            float waves = (sin(worldPos.x * 23.0 + t * 1.7) + sin(worldPos.z * 19.0 - t * 1.3) * 0.8) * _WaveHeight * 0.5;
            return level + tilt + waves;
        }
        ENDCG

        // 1. Mask. Below-level front faces clear the bit, below-level back faces set it; with depth
        //    writes on, whichever is nearest wins, leaving the bit set only where the surface shows.
        Pass
        {
            Name "SurfaceMask"
            Cull Off
            ZWrite On
            ZTest LEqual
            ColorMask 0
            // A little behind the true surface: the body (drawn next, same surface, but positioned by lilToon's own
            // vertex code) must always win the depth test here, or it flickers black where the two tie.
            Offset 1, 4

            Stencil
            {
                Ref [_StencilBit]
                WriteMask [_StencilBit]
                CompFront Always
                PassFront Zero
                CompBack Always
                PassBack Replace
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMask
            #pragma multi_compile_instancing

            fixed4 fragMask(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                clip(SurfaceHeight(i.worldPos) - i.worldPos.y);
                return 0;
            }
            ENDCG
        }

        // 2. The surface itself, on the marked pixels.
        Pass
        {
            Name "Surface"
            Tags { "LightMode"="ForwardBase" }
            Cull Front
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            Stencil
            {
                Ref [_StencilBit]
                ReadMask [_StencilBit]
                Comp Equal
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSurface
            #pragma multi_compile_instancing

            float4 fragSurface(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float levelHere = SurfaceHeight(i.worldPos);
                clip(levelHere - i.worldPos.y);

                // Where the view ray crosses the level: that's the point of the surface you see.
                float3 rayDir = normalize(i.worldPos - _WorldSpaceCameraPos);
                float t = (levelHere - _WorldSpaceCameraPos.y) / (abs(rayDir.y) > 1e-4 ? rayDir.y : 1e-4);
                float3 p = _WorldSpaceCameraPos + rayDir * t;
                bool fromAbove = _WorldSpaceCameraPos.y > levelHere;

                // Flat surface with gentle moving ripples.
                float time = _Time.y;
                float2 ripple = float2(sin(p.x * 70.0 + time * 1.9) + sin((p.x + p.z) * 45.0 - time * 1.3),
                                       sin(p.z * 64.0 - time * 1.6) + sin((p.x - p.z) * 52.0 + time * 1.1));
                float3 n = normalize(float3(ripple.x * 0.08 * _RippleStrength, 1.0, ripple.y * 0.08 * _RippleStrength));
                if (!fromAbove) n = -n;

                float3 v = -rayDir;
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float fresnel = pow(1.0 - saturate(dot(n, v)), 4.0);
                float spec = pow(saturate(dot(n, normalize(l + v))), 80.0);
                float3 ambient = max(ShadeSH9(float4(n, 1)), 0.0);

                float4 base = fromAbove ? _SurfaceColor : _UndersideColor;
                float3 col = base.rgb * (ambient + _LightColor0.rgb * saturate(dot(n, l) * 0.5 + 0.5)) * 0.6
                           + base.rgb * _Glow
                           + (_LightColor0.rgb * spec + ambient * fresnel) * _Sheen;

                // A thin brighter edge where the surface meets the body wall behind it.
                float edge = 1.0 - smoothstep(0.0, max(_EdgeWidth, 1e-4), levelHere - i.worldPos.y);
                col = lerp(col, _EdgeColor.rgb * (0.6 + _Glow), edge * 0.6);
                float alpha = saturate(base.a + fresnel * 0.3 + edge * 0.25);
                return float4(col, alpha);
            }
            ENDCG
        }

        // 3. Depth of the nearest front face, nudged back (more at grazing angles) so the body (drawn next, same
        //    surface) always passes its own depth test against it.
        Pass
        {
            Name "FrontDepth"
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Offset 1, 4

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepth
            #pragma multi_compile_instancing

            fixed4 fragDepth(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return 0;
            }
            ENDCG
        }

        // 4. Drained mark: the nearest front face is above the level.
        Pass
        {
            Name "DrainedMark"
            Cull Back
            ZWrite Off
            ZTest LEqual
            ColorMask 0
            Offset 1, 4

            Stencil
            {
                Ref [_DrainedStencilBit]
                WriteMask [_DrainedStencilBit]
                Comp Always
                Pass Replace
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDrained
            #pragma multi_compile_instancing

            fixed4 fragDrained(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                clip(i.worldPos.y - SurfaceHeight(i.worldPos));
                return 0;
            }
            ENDCG
        }

        // 5. Silhouette of the drained part: clear in the middle, a thin glassy edge and a little sheen.
        Pass
        {
            Name "DrainedSilhouette"
            Tags { "LightMode"="ForwardBase" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Offset 1, 4
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSilhouette
            #pragma multi_compile_instancing

            float4 fragSilhouette(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                clip(i.worldPos.y - SurfaceHeight(i.worldPos));

                float3 n = normalize(i.worldNormal);
                float3 v = normalize(_WorldSpaceCameraPos - i.worldPos);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float edge = pow(1.0 - saturate(dot(n, v)), _EmptyEdgePower) * _EmptyEdge;
                float spec = pow(saturate(dot(n, normalize(l + v))), 90.0) * _EmptySheen;
                float3 ambient = max(ShadeSH9(float4(n, 1)), 0.0);

                float3 col = _EmptyColor.rgb * (ambient + _LightColor0.rgb * 0.5) + _LightColor0.rgb * spec;
                float alpha = saturate(_EmptyAlpha + edge + spec * 0.5);
                return float4(col, alpha);
            }
            ENDCG
        }
    }
    Fallback Off
}

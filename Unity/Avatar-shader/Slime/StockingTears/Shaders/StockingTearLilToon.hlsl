// Stocking tears inside lilToonSlime (SlimeTransparentSkinTouchTearable.lilcontainer).
// Included into every pass right after SlimeFunctions.lilblock, before lilToon's pass code, so it can chain the
// hooks the slime and Skin Touch already use:
//   vertex   LIL_CUSTOM_V2F_MEMBER  the slime's members (forward passes: Skin Touch, slime rest pose), then the tear's
//            LIL_CUSTOM_VERT_COPY   SLIME_VERT_COPY (Skin Touch data, slime rest pose, WaterHit capture), then the tear's
//   pixel    BEFORE_PARALLAX        sample the tear and cut the openings (forward passes)
//            BEFORE_UNPACK_V2F      the same in the shadow caster, so openings cast no shadow
//            BEFORE_OUTPUT          WaterHit's shading, then stretched-yarn colours and sheerness
// If SlimeFunctions.lilblock or Skin Touch's custom_insert.hlsl change what they put in these hooks, update the
// copies below to match.
//
// Sheerness needs the stocking material blended (One, OneMinusSrcAlpha) and drawn after the body; the installer
// sets that. Untouched fabric still comes out fully opaque (alpha 1), exactly as with the original (One, Zero).
#ifndef ASTRAAVA_STOCKING_TEAR_LILTOON
#define ASTRAAVA_STOCKING_TEAR_LILTOON

// The installer stores each vertex's avatar-space rest position in the vertex colour (float32).
// lilToonSlime has no outline or fur passes, the only lilToon features that read vertex colour.
#define LIL_REQUIRE_APP_COLOR

#include "Assets/StockingTears/StockingTear.cginc"

float4 _TearStretchColor;
float4 _TearStrandColor;
float4 _TearEdgeColor;
float _TearEdgeWidth;

//----------------------------------------------------------------------------------------------------------------------
// Vertex: pass the rest position on to the pixel shader. (The tent toward the hand needs no shader code: the installer
// skins the fabric around each tear spot to that spot's PhysBone grab bone.)

#if defined(LIL_PASS_FORWARD) || defined(LIL_PASS_FORWARDADD) || defined(LIL_PASS_SHADOWCASTER)
    #define STOCKING_TEAR_PIXELS

    // In the forward passes the slime's own members come first (see the end of SlimeFunctions.lilblock): Skin Touch's
    // two when it is on, then the slime rest pose. The tear's rest position goes after them.
    #if defined(LIL_CUSTOM_V2F_MEMBER)
        #undef LIL_CUSTOM_V2F_MEMBER
    #endif
    #if defined(LIL_CUSTOM_VERT_COPY)
        #undef LIL_CUSTOM_VERT_COPY
    #endif
    #if defined(LIL_PASS_FORWARD) || defined(LIL_PASS_FORWARDADD)
        #if defined(SLIME_DST_V2F)
            #define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7) \
                float3 dstOriginalWS : TEXCOORD##id0; \
                float4 dstTangentWS : TEXCOORD##id1; \
                float3 slimeRest : TEXCOORD##id2; \
                float3 tearRest : TEXCOORD##id3;
        #else
            #define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7) \
                float3 slimeRest : TEXCOORD##id0; \
                float3 tearRest : TEXCOORD##id1;
        #endif
        #define LIL_CUSTOM_VERT_COPY \
            SLIME_VERT_COPY \
            LIL_V2F_OUT_BASE.tearRest = input.color.xyz;
    #else
        #define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7) \
            float3 tearRest : TEXCOORD##id0;
        #define LIL_CUSTOM_VERT_COPY \
            LIL_V2F_OUT_BASE.tearRest = input.color.xyz;
    #endif
#endif

//----------------------------------------------------------------------------------------------------------------------
// Pixel

#if defined(STOCKING_TEAR_PIXELS)
    static TearSample lilStockingTear;

    // Samples the tear here and cuts the openings and the open cells of stretched knit.
    void lilStockingTearCut(float3 rest)
    {
        lilStockingTear = SampleTears(rest);
        clip(lilStockingTear.cut);
    }

    // NaN or infinity, tested on the bits: the compiler may assume isfinite() is always true and drop it.
    bool lilStockingTearIsFinite(float4 value)
    {
        uint4 exponent = asuint(value) & 0x7f800000u;
        return all(exponent != 0x7f800000u);
    }

    float3 lilStockingTearPaint(float3 under, float3 colour, float amount)
    {
        return lerp(under, colour, saturate(amount));
    }

    // Base forward pass and its back-face pre-pass: stretched yarn colours, then sheerness through alpha.
    void lilStockingTearShade(inout lilFragData fd)
    {
        TearSample s = lilStockingTear;
        float3 light = max(fd.lightColor, 0.0);
        float facing = 1.0 - saturate(dot(fd.N, fd.V));
        float3 colour = fd.col.rgb;
        if (s.strand > 0.5)
        {
            // A yarn still bridging the opening: pulled thin, it catches the light more the closer it is to going.
            colour = lilStockingTearPaint(colour, _TearStrandColor.rgb * light * (1.0 + facing + s.grip * 0.6),
                _TearStrandColor.a * lerp(0.75, 1.0, s.grip));
        }
        else if (s.thread > 0.0)
        {
            // A yarn of stretched-open knit looks a little lighter than the intact fabric (most of the lightening
            // comes from the slime showing through it).
            colour = lilStockingTearPaint(colour, _TearStretchColor.rgb * light, _TearStretchColor.a * s.thread * s.thread * (0.12 + 0.12 * facing));
        }
        colour = lilStockingTearPaint(colour, _TearStretchColor.rgb * light, s.streaks * 0.3);
        // Rolled edge: a thin, denser line of yarn right along the opening.
        float rolled = s.hole < 1.0 ? 1.0 - smoothstep(0.0, max(_TearEdgeWidth, 1e-4), s.hole) : 0.0;
        rolled *= lerp(0.6, 1.0, TearNoise1(atan2(s.local.y, s.local.x) * 30.0 + s.seed * 9.0));
        colour = lilStockingTearPaint(colour, _TearEdgeColor.rgb * light, _TearEdgeColor.a * rolled);

        // Strands stay mostly solid; the rest of the stretched fabric lets the slime through.
        float sheer = saturate(s.strand > 0.5 ? s.sheer * 0.5 : s.sheer);
        float4 result = float4(colour, 1.0) * (1.0 - sheer);
        #if defined(LIL_TRANSPARENT_PRE)
            // This pre-pass only primes depth for the main pass, which draws over it with alpha 1. Where the fabric
            // is sheer the main pass blends instead, so the pre-pass must leave the slime behind it untouched.
            result = sheer > 0.0 ? 0.0 : result;
        #endif
        // Never pass a NaN on (it would show as a solid colour): keep lilToon's own result instead.
        fd.col = lilStockingTearIsFinite(result) ? result : float4(fd.col.rgb, 1.0);
    }

    // Additional lights: added on top, so the sheer part only adds as much light as the fabric left there catches.
    void lilStockingTearShadeAdd(inout lilFragData fd)
    {
        float4 kept = float4(fd.col.rgb * (1.0 - saturate(lilStockingTear.sheer)), fd.col.a);
        fd.col = lilStockingTearIsFinite(kept) ? kept : fd.col;
    }

    #if defined(LIL_PASS_SHADOWCASTER)
        #if defined(BEFORE_UNPACK_V2F)
            #undef BEFORE_UNPACK_V2F
        #endif
        #define BEFORE_UNPACK_V2F lilStockingTearCut(input.tearRest);
    #else
        #if defined(BEFORE_PARALLAX)
            #undef BEFORE_PARALLAX
        #endif
        #define BEFORE_PARALLAX lilStockingTearCut(input.tearRest);

        #if defined(BEFORE_OUTPUT)
            #undef BEFORE_OUTPUT
        #endif
        #if defined(LIL_PASS_FORWARDADD)
            #define BEFORE_OUTPUT lilStockingTearShadeAdd(fd);
        #else
            // WaterHit's beads and gloss as SlimeFunctions.lilblock has them, then the tear.
            #define BEFORE_OUTPUT lilWaterHitShade(fd); lilStockingTearShade(fd);
        #endif
    #endif
#endif

#endif

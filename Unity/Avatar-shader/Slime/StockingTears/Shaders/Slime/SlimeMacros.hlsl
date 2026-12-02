// WaterHit additions for lilToonSlime: material properties and textures.
// Appended to LIL_CUSTOM_PROPERTIES / LIL_CUSTOM_TEXTURES in SlimeMacros.hlsl.
#define LIL_WATERHIT_PROPERTIES \
    float4 _WaterHitAtlasRect; \
    float4 _WaterHitUVRect; \
    float4 _WaterHitColor; \
    float4 _WaterHitWater_TexelSize; \
    float _WaterHitCaptureFar; \
    float _WaterHitCaptureMode; \
    float _WaterHitSlime; \
    float _WaterHitBeadHeight; \
    float _WaterHitDarken; \
    float _WaterHitGloss; \
    float _WaterHitDropCount; \
    float _WaterHitDotSize; \
    lilBool _WaterHitDebugDots; \
    lilBool _WaterHitPassThrough; \
    lilBool _WaterHitEnabled;

#define LIL_WATERHIT_TEXTURES \
    TEXTURE2D(_WaterHitWater); \
    SAMPLER(sampler_WaterHitWater); \
    TEXTURE2D(_WaterHitDripSrc); \
    TEXTURE2D(_WaterHitDrops); \
    SAMPLER(sampler_WaterHitDrops);

#define LIL_CUSTOM_PROPERTIES \
    float4 _SlimeCoreColor; \
    float4 _SlimeEdgeColor; \
    float _SlimeCoreAlpha; \
    float _SlimeEdgeAlpha; \
    float _SlimeFalloff; \
    float _SlimeMatcapAmount; \
    float _SlimeWobbleAmount; \
    float _SlimeWobbleScale; \
    float _SlimeWobbleSpeed; \
    float4 _SlimeBubbleColor; \
    float _SlimeBubbleAmount; \
    float _SlimeBubbleScale; \
    float _SlimeBubbleDensity; \
    float _SlimeBubbleSpeed; \
    float _SlimeBubbleSway; \
    float _SlimeInsideDepth; \
    float4 _SlimeTranslucencyColor; \
    float4 _SlimeLavaColor; \
    float _SlimeBubbleGlint; \
    float _SlimeBubbleGlintSize; \
    float _SlimeTranslucency; \
    float _SlimeTranslucencySpread; \
    float _SlimeLavaAmount; \
    float _SlimeLavaScale; \
    float _SlimeLavaFill; \
    float _SlimeLavaSpeed; \
    float _SlimeLavaGlow; \
    float _SlimeLavaAudioLink; \
    float _SlimeLavaAudioBand; \
    lilBool _SlimeInside; \
    lilBool _SlimeFollowMesh; \
    lilBool _SlimeEnabled; \
    LIL_WATERHIT_PROPERTIES

#define LIL_CUSTOM_TEXTURES \
    TEXTURE2D(_SlimeMatcap); \
    SAMPLER(sampler_SlimeMatcap); \
    LIL_WATERHIT_TEXTURES

#define LIL_CUSTOM_VERTEX_WS \
    vertexInput.positionWS = lilSlimeWobble(vertexInput.positionWS, vertexNormalInput.normalWS);

#define BEFORE_DEPTH_FADE \
    lilSlimeApply(fd, input.slimeRest);

#define BEFORE_REFRACTION \
    lilSlimeLight(fd);

// The baked rest pose (bubbles and lava follow the body) travels in UV2 (x, y) and UV3 (z). Its v2f member and copy
// are declared at the end of SlimeFunctions.lilblock, together with Skin Touch's and WaterHit's.
#if !defined(LIL_REQUIRE_APP_TEXCOORD2)
    #define LIL_REQUIRE_APP_TEXCOORD2
#endif
#if !defined(LIL_REQUIRE_APP_TEXCOORD3)
    #define LIL_REQUIRE_APP_TEXCOORD3
#endif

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
    lilBool _SlimeInside; \
    lilBool _SlimeFollowMesh; \
    lilBool _SlimeEnabled;

#define LIL_CUSTOM_TEXTURES \
    TEXTURE2D(_SlimeMatcap); \
    SAMPLER(sampler_SlimeMatcap);

#define LIL_CUSTOM_VERTEX_WS \
    vertexInput.positionWS = lilSlimeWobble(vertexInput.positionWS, vertexNormalInput.normalWS);

#define BEFORE_DEPTH_FADE \
    lilSlimeApply(fd, input.slimeRest);

#define BEFORE_REFRACTION \
    lilSlimeLight(fd);

// The baked rest pose travels in UV2 (x, y) and UV3 (z).
#define LIL_REQUIRE_APP_TEXCOORD2
#define LIL_REQUIRE_APP_TEXCOORD3

#define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7) \
    float3 slimeRest : TEXCOORD ## id0;

#define LIL_CUSTOM_VERT_COPY \
    LIL_V2F_OUT_BASE.slimeRest = float3(input.uv2.xy, input.uv3.x);

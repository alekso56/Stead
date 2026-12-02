// Shared by the Slime Dissolve shaders: the dissolve pattern and how far it has eaten in.
#ifndef ASTRAAVA_SLIME_DISSOLVE_NOISE
#define ASTRAAVA_SLIME_DISSOLVE_NOISE

float _NoiseScale;
float _SurfaceBite;
float _Digest;
float _OutsideFrom;

float SlimeDissolveHash(float3 p)
{
    return frac(sin(dot(p, float3(127.1, 311.7, 74.7))) * 43758.5453);
}

// Smooth 3D value noise in 0..1.
float SlimeDissolveValueNoise(float3 p)
{
    float3 cell = floor(p);
    float3 f = p - cell;
    f = f * f * (3.0 - 2.0 * f);
    float2 e = float2(0.0, 1.0);
    float low = lerp(lerp(SlimeDissolveHash(cell + e.xxx), SlimeDissolveHash(cell + e.yxx), f.x),
                     lerp(SlimeDissolveHash(cell + e.xyx), SlimeDissolveHash(cell + e.yyx), f.x), f.y);
    float high = lerp(lerp(SlimeDissolveHash(cell + e.xxy), SlimeDissolveHash(cell + e.yxy), f.x),
                      lerp(SlimeDissolveHash(cell + e.xyy), SlimeDissolveHash(cell + e.yyy), f.x), f.y);
    return lerp(low, high, f.z);
}

// The pattern lives on the object (it turns and scales with it) but is measured in metres, so it looks the same
// size on any prop whatever its import scale.
float3 SlimeDissolvePatternPosition(float3 positionOS)
{
    return mul((float3x3)unity_ObjectToWorld, positionOS);
}

// 0..1, spread fairly evenly so the dissolve amounts below eat away about that fraction of the surface.
float SlimeDissolvePattern(float3 patternPosition)
{
    float3 p = patternPosition * _NoiseScale;
    float n = SlimeDissolveValueNoise(p) * 0.6 + SlimeDissolveValueNoise(p * 2.13 + 17.3) * 0.3 + SlimeDissolveValueNoise(p * 4.7 + 41.1) * 0.1;
    // Value noise bunches up around 0.5; stretch it out towards 0 and 1.
    return saturate((n - 0.5) * 1.9 + 0.5);
}

// How much of the part inside the slime is gone: some of it at once, the rest as it is digested.
float SlimeDissolveInsideAmount()
{
    return lerp(_SurfaceBite, 1.0001, saturate(_Digest));
}

// How much of the part outside the slime is gone: nothing until the prop is well digested, then all of it.
float SlimeDissolveOutsideAmount()
{
    return saturate((_Digest - _OutsideFrom) / max(1.0 - _OutsideFrom, 0.0001)) * 1.0001;
}

#endif

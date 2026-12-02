// Raymarched slime core: an opaque green slime blob with a pulsing red nucleus, and separate
// translucent red tendrils that stretch out of it. Everything animates in the shader, so it needs
// no scripts (VRChat-safe). Put it on Unity's built-in sphere; object space is multiplied by
// "Slime units per mesh unit", and all content is kept inside the sphere.
Shader "AstraAva/SlimeCore"
{
    Properties
    {
        [Header(Core)]
        _SlimeColor ("Slime", Color) = (0.16, 0.85, 0.12, 1)
        _SlimeDeepColor ("Slime depth", Color) = (0.02, 0.2, 0.04, 1)
        _NucleusColor ("Nucleus", Color) = (1, 0.07, 0.03, 1)
        _NucleusIntensity ("Nucleus intensity", Range(0, 8)) = 1.8
        _CoreRadius ("Core radius", Range(0.3, 1)) = 0.6
        _NucleusRadius ("Nucleus radius", Range(0.05, 0.6)) = 0.26
        _Wobble ("Surface wobble", Range(0, 0.2)) = 0.035
        _HeartbeatBpm ("Heartbeat (BPM)", Range(20, 160)) = 62

        [Header(Gem surface (matches a lilToon matcap gem))]
        [NoScaleOffset] _GemMatCap ("Gem matcap", 2D) = "black" {}
        _GemMatCapStrength ("Gem matcap strength", Range(0, 2)) = 1
        [NoScaleOffset] _RimMatCap ("Rim matcap (added)", 2D) = "black" {}
        _RimMatCapStrength ("Rim matcap strength", Range(0, 1)) = 0.25
        [NoScaleOffset][Normal] _GemNormal ("Surface normal map", 2D) = "bump" {}
        _GemNormalStrength ("Normal strength", Range(0, 2)) = 0
        _GemNormalTiling ("Normal tiling", Range(0.1, 4)) = 0.8
        _GemEmission ("Emission", Color) = (0, 0, 0, 1)
        _InteriorAmount ("Inner light amount", Range(0, 1)) = 1
        _SweepStrength ("Moving highlight", Range(0, 1)) = 0.9

        [Header(Inner light and flare)]
        _GlowColor ("Glow", Color) = (0.5, 1, 0.1, 1)
        _CoreHotColor ("Hot centre", Color) = (0.85, 1, 0.55, 1)
        _GlowIntensity ("Glow intensity", Range(0, 4)) = 1.6
        _SwirlSpeed ("Swirl speed", Range(0, 3)) = 0.9
        _FlareInterval ("Flare interval (s)", Range(2, 20)) = 7
        _HaloStrength ("Halo", Range(0, 2)) = 0.7

        [Header(Tendrils)]
        [IntRange] _TendrilCount ("Count", Range(0, 12)) = 7
        _Reach ("Reach", Range(0.3, 2.4)) = 1.7
        _TendrilThickness ("Thickness", Range(0.3, 2)) = 1.3
        _TendrilColor ("Body", Color) = (0.75, 0.03, 0.05, 1)
        _TendrilGlowColor ("Pulse glow", Color) = (1, 0.3, 0.16, 1)
        _TendrilOpacity ("Opacity", Range(0, 4)) = 1.2
        _ReachToward ("Reach toward (local direction)", Vector) = (0, 0, 0, 0)
        _ReachPull ("Reach toward amount", Range(0, 1)) = 0
        _TendrilSpread ("Spread per axis (local XYZ, max 1)", Vector) = (1, 1, 1, 0)

        [Header(Container)]
        _VolumeScale ("Slime units per mesh unit (higher = smaller content)", Range(1, 14)) = 7

        [Header(Scene)]
        [Toggle(_SCENE_DEPTH)] _UseSceneDepth ("Stop at scene geometry (needs depth texture)", Float) = 1
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("ZTest (LessEqual on avatars, Always with scene depth)", Float) = 8
        _SeenThroughTint ("Seen-through tint (alpha = strength)", Color) = (0.35, 0.75, 0.7, 0)
        // Avatar mode: solid surfaces that write their real depth, drawn before the clothes (queue 1999),
        // so clothes and bodies cover it like any other mesh. No halo in this mode.
        [Toggle] _OpaqueMode ("Solid surfaces + depth (avatars)", Float) = 0
        [Enum(Off, 0, On, 1)] _ZWrite ("ZWrite (On with solid surfaces)", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "DisableBatching"="True" }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            // Both faces are rasterised; the fragment shader keeps the front face, and falls back to the
            // back face only when the front face is behind the near plane or the camera is inside the cube.
            Cull Off
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #pragma multi_compile_instancing
            #pragma shader_feature_local _SCENE_DEPTH
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            #define MAX_TENDRILS 12
            #define SEGMENTS 7
            #define POINTS (SEGMENTS + 1)
            // Everything inside the sphere stays within this fraction of its object-space radius (0.5),
            // with a margin for the facets of the built-in sphere mesh.
            #define BOUND_FRACTION 0.485

            float4 _SlimeColor, _SlimeDeepColor, _NucleusColor;
            float _NucleusIntensity, _CoreRadius, _NucleusRadius, _Wobble, _HeartbeatBpm;
            float _TendrilCount, _Reach, _TendrilThickness, _TendrilOpacity, _ReachPull;
            float4 _TendrilColor, _TendrilGlowColor, _ReachToward, _TendrilSpread;
            float4 _GlowColor, _CoreHotColor, _SeenThroughTint, _GemEmission;
            sampler2D _GemMatCap, _RimMatCap, _GemNormal;
            float _GemMatCapStrength, _RimMatCapStrength, _GemNormalStrength, _GemNormalTiling;
            float _InteriorAmount, _SweepStrength, _OpaqueMode, _VolumeScale;
            float _GlowIntensity, _SwirlSpeed, _FlareInterval, _HaloStrength;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

            static float4 gPoints[MAX_TENDRILS * POINTS];
            static float4 gBounds[MAX_TENDRILS];
            static int gCount;
            static float gTime;
            static float gPulse;
            static float gScale;     // slime units per object unit (_VolumeScale)
            static float gBound;     // radius in slime units that all content must stay inside
            // Flare cycle: energy gathers inside the orb, flashes, and a shockwave ring sweeps outward.
            static float gGather;    // 0..1, builds up before the flash
            static float gFlash;     // 0..1, spikes at the flash and decays
            static float gRing;      // 0..1 progress of the shockwave, or -1 when there is none

            void UpdateFlareCycle()
            {
                const float flashAt = 0.82;
                float cycle = frac(gTime / _FlareInterval);
                gGather = smoothstep(0.05, flashAt, cycle) * (cycle < flashAt ? 1.0 : exp(-(cycle - flashAt) * 12.0));
                gFlash = cycle >= flashAt ? exp(-(cycle - flashAt) * 22.0) : 0.0;
                gRing = cycle >= flashAt ? saturate((cycle - flashAt) / (1.0 - flashAt)) : -1.0;
            }

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 objPos : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float4 screenPos : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.objPos = v.vertex.xyz;
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            float Hash(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float Noise(float3 x)
            {
                float3 i = floor(x);
                float3 f = frac(x);
                // Quintic fade keeps the gradient continuous, so lit surfaces don't show the noise lattice.
                f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                return lerp(
                    lerp(lerp(Hash(i), Hash(i + float3(1, 0, 0)), f.x), lerp(Hash(i + float3(0, 1, 0)), Hash(i + float3(1, 1, 0)), f.x), f.y),
                    lerp(lerp(Hash(i + float3(0, 0, 1)), Hash(i + float3(1, 0, 1)), f.x), lerp(Hash(i + float3(0, 1, 1)), Hash(i + float3(1, 1, 1)), f.x), f.y),
                    f.z);
            }

            // Tendril paths depend only on time, so they are built once per pixel before marching.
            void BuildTendrils()
            {
                float t = gTime;
                float3 dirs[MAX_TENDRILS];
                float pull = dot(_ReachToward.xyz, _ReachToward.xyz) > 1e-4 ? _ReachPull : 0.0;
                float3 towardDir = pull > 0.0 ? normalize(_ReachToward.xyz) : float3(0, 1, 0);
                int nearest = -1;
                float nearestDot = -2.0;

                [loop] for (int i = 0; i < MAX_TENDRILS; i++)
                {
                    if (i >= gCount) break;
                    float fi = i;
                    float y = 1.0 - (fi + 0.5) / gCount * 2.0;
                    float r = sqrt(saturate(1.0 - y * y));
                    float th = fi * 2.399963 + t * 0.13 + 0.25 * sin(t * 0.3 + fi);
                    float3 d = normalize(float3(cos(th) * r, y * 0.85 + 0.15 * sin(t * 0.5 + fi * 1.3), sin(th) * r));
                    dirs[i] = d;
                    float k = dot(d, towardDir);
                    if (k > nearestDot) { nearestDot = k; nearest = i; }
                }

                [loop] for (int j = 0; j < MAX_TENDRILS; j++)
                {
                    if (j >= gCount) break;
                    float fj = j;
                    float3 d = dirs[j];
                    float lunge = pow(0.5 + 0.5 * sin(t * 0.8 + fj * 2.4), 1.7);
                    // At the bottom of a lunge the tendril pulls back almost entirely inside the core.
                    float ext = _Reach * (0.12 + 0.88 * lunge) * (1.0 + 0.3 * gFlash);
                    float influence = 0.0;
                    if (pull > 0.0)
                    {
                        influence = (j == nearest) ? pull : pull * 0.55 * pow(saturate((dot(d, towardDir) + 1.0) * 0.5), 4.0);
                        d = normalize(lerp(d, towardDir, influence));
                        ext = lerp(ext, _Reach * 1.25, influence);
                    }

                    float3 up = abs(d.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
                    float3 side = normalize(cross(d, up));
                    float3 side2 = cross(d, side);
                    float3 center = 0;
                    // Short tendrils are thin buds rather than thick stubs.
                    float girth = _TendrilThickness * sqrt(saturate(ext / 1.2));

                    [unroll] for (int k = 0; k < POINTS; k++)
                    {
                        float s = k / (float)SEGMENTS;
                        float wiggle = (1.0 - influence * 0.75) * s * (0.18 + 0.14 * ext);
                        float along = 0.22 + ext * s;
                        float a1 = sin(s * 4.2 - t * 2.4 + fj * 1.7) * wiggle;
                        float a2 = cos(s * 3.1 - t * 1.8 + fj * 2.9) * wiggle * 0.8;
                        float3 pos = d * along + side * a1 + side2 * a2;
                        pos.y -= 0.12 * s * s * ext * (1.0 - influence);
                        pos *= saturate(_TendrilSpread.xyz);
                        float radius = 0.12 * pow(1.0 - s, 1.1) * girth + 0.022 * _TendrilThickness;
                        if (k == SEGMENTS) radius += 0.018 * _TendrilThickness;
                        // Keep every point (including its thickness) inside the container.
                        float room = max(gBound - radius - 0.03, 0.05);
                        pos *= min(1.0, room / max(length(pos), 1e-4));
                        gPoints[j * POINTS + k] = float4(pos, radius);
                        center += pos;
                    }

                    center /= POINTS;
                    float boundR = 0.0;
                    [unroll] for (int m = 0; m < POINTS; m++)
                    {
                        float4 pt = gPoints[j * POINTS + m];
                        boundR = max(boundR, length(pt.xyz - center) + pt.w);
                    }
                    gBounds[j] = float4(center, boundR + 0.06);
                }
            }

            float CoreRadiusNow()
            {
                return _CoreRadius + 0.04 * gPulse + 0.05 * gFlash;
            }

            float CoreDistance(float3 p)
            {
                float d = length(p) - CoreRadiusNow();
                if (d < 0.3)
                {
                    float broad = Noise(p * 2.4 + float3(0, gTime * 0.5, gTime * 0.2)) - 0.5;
                    float fine = Noise(p * 5.1 - float3(gTime * 0.3, 0, 0)) - 0.5;
                    d += (broad + fine * 0.3) * _Wobble * 2.0;
                }
                return d;
            }

            // Distance to the nearest tendril; `along` is 0 at the root and 1 at the tip of that tendril.
            // Also returns the tube's surface normal and radius at the closest point.
            float TendrilDistance(float3 p, out float along, out float3 normal, out float radius)
            {
                float best = 1e5;
                along = 0.0;
                normal = float3(0, 1, 0);
                radius = 0.05;
                [loop] for (int i = 0; i < MAX_TENDRILS; i++)
                {
                    if (i >= gCount) break;
                    float4 b = gBounds[i];
                    float boundDist = length(p - b.xyz) - b.w;
                    if (boundDist > 0.05)
                    {
                        best = min(best, boundDist);
                        continue;
                    }
                    [unroll] for (int k = 0; k < SEGMENTS; k++)
                    {
                        float4 a = gPoints[i * POINTS + k];
                        float4 c = gPoints[i * POINTS + k + 1];
                        float3 pa = p - a.xyz;
                        float3 ba = c.xyz - a.xyz;
                        float h = saturate(dot(pa, ba) / dot(ba, ba));
                        float3 offset = pa - ba * h;
                        float offsetLen = length(offset);
                        float r = lerp(a.w, c.w, h);
                        float d = offsetLen - r;
                        if (d < best)
                        {
                            best = d;
                            along = (k + h) / SEGMENTS;
                            normal = offset / max(offsetLen, 1e-5);
                            radius = r;
                        }
                    }
                }
                return best;
            }

            float3 CoreNormal(float3 p)
            {
                const float2 e = float2(1, -1) * 0.0015;
                return normalize(
                    e.xyy * CoreDistance(p + e.xyy) + e.yyx * CoreDistance(p + e.yyx) +
                    e.yxy * CoreDistance(p + e.yxy) + e.xxx * CoreDistance(p + e.xxx));
            }

            // Glowing goo inside the orb, seen along the refracted ray: swirling lime filaments around a
            // red heart that turns white-hot during the flash.
            float3 InteriorLight(float3 p, float3 dir)
            {
                float coreR = CoreRadiusNow();
                float b = dot(p, dir);
                float h = b * b - (dot(p, p) - coreR * coreR);
                float len = h > 0.0 ? max(-b + sqrt(h), 0.05) : 0.05;
                const int STEPS = 24;
                float stepLen = len / STEPS;
                float nucleusR = _NucleusRadius * (1.0 + 0.3 * gPulse);
                float energy = 0.35 + 0.65 * gGather + 2.5 * gFlash;

                float3 col = 0;
                float transmit = 1.0;
                [loop] for (int i = 0; i < STEPS; i++)
                {
                    float3 q = p + dir * ((i + 0.5) * stepLen);
                    float r = length(q);

                    // Vortex: inner layers turn faster, and the swirl tightens as energy gathers.
                    float angle = gTime * _SwirlSpeed + (coreR - r) * (3.0 + 4.0 * gGather);
                    float sa = sin(angle);
                    float ca = cos(angle);
                    float3 w = float3(ca * q.x - sa * q.z, q.y, sa * q.x + ca * q.z);
                    float n = Noise(w * 3.4 + float3(0, -gTime * 0.6, 0)) * 0.65 + Noise(w * 7.5 + gTime * 0.35) * 0.35;
                    float filaments = smoothstep(0.55, 0.78, n);

                    // White-hot light only fills the centre while the flash fires.
                    float hot = exp(-r * 5.0) * (0.1 + 2.5 * gFlash);
                    float heart = exp(-max(r - nucleusR * 0.6, 0.0) * 20.0);
                    float3 heartColor = lerp(_NucleusColor.rgb * _NucleusIntensity * (0.6 + 0.8 * gPulse),
                                             _CoreHotColor.rgb * 4.0, saturate(gFlash * 1.5));

                    float3 emit = _GlowColor.rgb * _GlowIntensity * (filaments * 2.6 + 0.06) * energy
                                + _CoreHotColor.rgb * hot
                                + heartColor * heart;
                    float density = (0.06 + filaments * 0.7 + heart * 2.5) * stepLen * 6.0;
                    float a = 1.0 - exp(-density);
                    col += transmit * emit * a;
                    transmit *= 1.0 - a;
                }
                return col + transmit * _SlimeDeepColor.rgb * 0.4;
            }

            // Triplanar detail normal (e.g. the crinkled gem texture), drifting slowly so the surface lives.
            float3 ApplyGemNormal(float3 n, float3 p)
            {
                if (_GemNormalStrength <= 0.0) return n;
                float3 w = pow(abs(n), 4.0);
                w /= (w.x + w.y + w.z);
                float2 drift = float2(gTime * 0.01, gTime * 0.004);
                float3 tx = UnpackNormal(tex2Dlod(_GemNormal, float4(p.zy * _GemNormalTiling + drift, 0, 2)));
                float3 ty = UnpackNormal(tex2Dlod(_GemNormal, float4(p.xz * _GemNormalTiling + drift, 0, 2)));
                float3 tz = UnpackNormal(tex2Dlod(_GemNormal, float4(p.xy * _GemNormalTiling + drift, 0, 2)));
                float3 perturb = w.x * float3(0, tx.y, tx.x) + w.y * float3(ty.x, 0, ty.y) + w.z * float3(tz.x, tz.y, 0);
                return normalize(n + perturb * _GemNormalStrength);
            }

            // The orb: matcap gem surface (optional) over the glowing interior, with rim light and a sweep.
            float3 ShadeCore(float3 p, float3 rd)
            {
                float3 n = ApplyGemNormal(CoreNormal(p), p);
                float3 v = -rd;
                float3 nWorld = normalize(mul(n, (float3x3)unity_WorldToObject));
                float3 l = normalize(mul((float3x3)unity_WorldToObject, _WorldSpaceLightPos0.xyz));

                float wrap = saturate(dot(n, l) * 0.5 + 0.5);
                float spec = pow(saturate(dot(n, normalize(l + v))), 160.0) * 2.2;
                float fresnel = pow(1.0 - saturate(dot(n, v)), 3.0);
                float3 ambient = ShadeSH9(float4(nWorld, 1));

                // Matcaps are looked up with the view-space normal and lit the way lilToon does
                // (light colour clamped to 0.05..1), so they match a lilToon matcap material.
                float3 nView = normalize(mul((float3x3)UNITY_MATRIX_V, nWorld));
                float2 matcapUV = nView.xy * 0.5 + 0.5;
                float3 matcapLight = clamp(_LightColor0.rgb + ShadeSH9(float4(0, 1, 0, 1)), 0.05, 1.0);
                float3 gem = tex2Dlod(_GemMatCap, float4(matcapUV, 0, 0)).rgb * _GemMatCapStrength * matcapLight;
                float3 rimMatcap = tex2Dlod(_RimMatCap, float4(matcapUV, 0, 0)).rgb * _RimMatCapStrength * matcapLight;

                // A highlight that orbits the orb, like light sliding across polished glass.
                float3 sweepDir = normalize(float3(cos(gTime * 0.7), 0.45, sin(gTime * 0.7)));
                float sweep = pow(saturate(dot(reflect(rd, n), sweepDir)), 48.0);

                float3 interior = InteriorLight(p, refract(rd, n, 0.75)) * _InteriorAmount;

                float3 reflWorld = normalize(mul(reflect(rd, n), (float3x3)unity_WorldToObject));
                float3 env = DecodeHDR(UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0, reflWorld, 2), unity_SpecCube0_HDR);

                float rimEnergy = (0.7 + 0.6 * gGather) * _InteriorAmount + 2.0 * gFlash * max(_InteriorAmount, 0.3);
                return gem + rimMatcap + _GemEmission.rgb
                    + interior * (1.0 - 0.55 * fresnel)
                    + _SlimeColor.rgb * (ambient * 0.15 + _LightColor0.rgb * wrap * 0.18)
                    + _GlowColor.rgb * fresnel * rimEnergy
                    + _LightColor0.rgb * spec
                    + float3(0.9, 1.0, 0.85) * sweep * _SweepStrength
                    + env * (0.04 + 0.45 * fresnel);
            }

            // Glow around the orb and the flash shockwave, from the ray's closest approach to the centre.
            float3 OrbHalo(float3 ro, float3 rd)
            {
                float b = dot(ro, rd);
                float closest = b < 0.0 ? sqrt(max(dot(ro, ro) - b * b, 0.0)) : length(ro);
                float coreR = CoreRadiusNow();

                float halo = exp(-max(closest - coreR, 0.0) * 5.0) * (closest > coreR ? 1.0 : 0.6);
                float3 col = _GlowColor.rgb * halo * _HaloStrength * (0.3 + 0.5 * gGather + 2.0 * gFlash);

                if (gRing >= 0.0)
                {
                    float ringR = coreR + gRing * max(gBound - coreR - 0.1, 0.0);
                    float fade = (1.0 - gRing) * (1.0 - gRing);
                    float ring = exp(-abs(closest - ringR) * 16.0) + (closest < ringR ? 0.12 : 0.0);
                    col += lerp(_CoreHotColor.rgb, _GlowColor.rgb, gRing) * ring * fade * _HaloStrength * 2.3;
                }
                return col;
            }

            // True when the container's front face is actually rasterised for this pixel: the camera is
            // outside the container and its surface lies beyond the near clip plane. The container is
            // Unity's built-in sphere (radius 0.5 in object space).
            bool FrontFaceVisible(float3 objPos, float3 worldPos)
            {
                float3 roObj = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz;
                float3 rdObj = normalize(objPos - roObj);
                float b = dot(roObj, rdObj);
                float h = b * b - (dot(roObj, roObj) - 0.25);
                if (h <= 0.0) return false;
                float tEnter = -b - sqrt(h);
                if (tEnter <= 0.0) return false;

                float3 entryWorld = mul(unity_ObjectToWorld, float4(roObj + rdObj * tEnter, 1)).xyz;
                float3 rdWorld = normalize(worldPos - _WorldSpaceCameraPos);
                float3 camForward = -UNITY_MATRIX_V[2].xyz;
                float nearDist = _ProjectionParams.y / max(dot(rdWorld, camForward), 1e-4);
                return distance(entryWorld, _WorldSpaceCameraPos) > nearDist * 1.01;
            }

            struct FragOutput
            {
                float4 color : SV_Target;
                // The depth of the actual surface hit, so depth testing uses the orb and tendrils
                // rather than the bounding cube.
                float depth : SV_Depth;
            };

            float DepthOfSlimePoint(float3 p)
            {
                float4 clipPos = UnityObjectToClipPos(p / gScale);
                float z = clipPos.z / clipPos.w;
                #if !defined(UNITY_REVERSED_Z)
                    z = z * 0.5 + 0.5;
                #endif
                return z;
            }

            FragOutput frag(v2f i, fixed facing : VFACE)
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                bool frontVisible = FrontFaceVisible(i.objPos, i.worldPos);
                if (facing > 0 ? !frontVisible : frontVisible) discard;

                gTime = _Time.y;
                gCount = (int)_TendrilCount;
                float beat = frac(gTime * _HeartbeatBpm / 60.0);
                gPulse = saturate(exp(-beat * 9.0) + (beat > 0.2 ? 0.55 * exp(-(beat - 0.2) * 11.0) : 0.0));
                UpdateFlareCycle();

                gScale = _VolumeScale;
                gBound = BOUND_FRACTION * gScale;
                float3 ro = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz * gScale;
                float3 rd = normalize(i.objPos * gScale - ro);

                float b = dot(ro, rd);
                float h = b * b - (dot(ro, ro) - gBound * gBound);
                clip(h);
                h = sqrt(h);
                float tStart = max(0.0, -b - h);
                float tEnd = -b + h;

                #if defined(_SCENE_DEPTH)
                {
                    float sceneEye = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture, UNITY_PROJ_COORD(i.screenPos)));
                    float3 rdWorld = normalize(i.worldPos - _WorldSpaceCameraPos);
                    float3 camForward = -UNITY_MATRIX_V[2].xyz;
                    float worldDist = sceneEye / max(dot(rdWorld, camForward), 1e-4);
                    float slimePerWorld = length(mul((float3x3)unity_WorldToObject, rdWorld)) * gScale;
                    tEnd = min(tEnd, worldDist * slimePerWorld);
                }
                #endif
                clip(tEnd - tStart);

                BuildTendrils();

                float3 acc = 0;
                float transmit = 1.0;
                float3 coreColor = 0;
                bool hitCore = false;
                bool hitAny = false;
                float3 firstHit = 0;
                bool solid = _OpaqueMode > 0.5;
                float t = tStart;
                float3 lightDir = normalize(mul((float3x3)unity_WorldToObject, _WorldSpaceLightPos0.xyz));
                float3 viewDir = -rd;

                [loop] for (int it = 0; it < 200; it++)
                {
                    if (t > tEnd || transmit < 0.02) break;
                    float3 p = ro + rd * t;

                    float dc = CoreDistance(p);
                    if (dc < 0.002)
                    {
                        coreColor = ShadeCore(p, rd);
                        hitCore = true;
                        if (!hitAny) { hitAny = true; firstHit = p; }
                        break;
                    }

                    float along;
                    float3 tn;
                    float tr;
                    float dt = TendrilDistance(p, along, tn, tr);

                    // Inside a tube that was already shaded at its front surface, or at its back wall:
                    // walk on through without shading again.
                    if (dt < 0.0 || (dt < 0.0015 && dot(tn, viewDir) <= 0.0))
                    {
                        t += max(-dt, 0.004) + 0.004;
                        continue;
                    }

                    if (dt < 0.0015)
                    {
                        // Front surface of a tendril: shade it as a translucent jelly tube.
                        float ndv = saturate(dot(tn, viewDir));
                        float fresnel = pow(1.0 - ndv, 3.0);
                        float wrap = saturate(dot(tn, lightDir) * 0.5 + 0.5);
                        float spec = pow(saturate(dot(tn, normalize(lightDir + viewDir))), 120.0) * 1.6;

                        // Light passing through the tube crosses a chord of about 2r·cosθ.
                        float chord = 2.0 * tr * ndv;
                        float absorb = 1.0 - exp(-chord * _TendrilOpacity * 5.0);
                        float tipFade = 1.0 - smoothstep(0.88, 1.0, along) * 0.4;
                        // Melt into the slime where the tendril leaves the core instead of a hard seam.
                        float rootFade = smoothstep(0.0, 0.14, dc);
                        float alpha = saturate((absorb * 0.8 + fresnel * 0.75 + 0.06) * tipFade * rootFade);
                        if (!hitAny) { hitAny = true; firstHit = p; }

                        // Bright pulses travel from the root outward along each tendril.
                        float wave = smoothstep(0.55, 1.0, sin(along * 12.0 - gTime * 5.0));
                        float3 body = _TendrilColor.rgb * (0.35 + 0.65 * wrap)
                            + _TendrilGlowColor.rgb * wave * 0.9
                            + _NucleusColor.rgb * exp(-length(p) * 1.5) * gPulse * 0.6;
                        float3 rim = _TendrilGlowColor.rgb * fresnel * 0.45;

                        acc += transmit * (body * alpha + (rim + _LightColor0.rgb * spec) * rootFade);
                        transmit *= 1.0 - alpha;
                        t += chord + 0.01;
                        continue;
                    }

                    t += max(min(dc * 0.85, dt * 0.95), 0.0015);
                }

                float4 result;
                if (hitCore)
                {
                    result = float4(acc + transmit * coreColor, 1.0);
                }
                else
                {
                    // The halo is added light with no coverage, so it brightens whatever is behind it.
                    float3 halo = OrbHalo(ro, rd) * transmit;
                    result = float4(acc + halo, 1.0 - transmit);
                }

                // Makes the effect read as sitting inside a translucent body drawn before it.
                float tint = _SeenThroughTint.a;
                result.rgb = lerp(result.rgb, result.rgb * _SeenThroughTint.rgb * 1.6, tint);
                result *= 1.0 - 0.2 * tint;

                if (solid)
                {
                    if (!hitAny) discard;
                    // Nothing behind the effect is drawn yet in solid mode, so partial coverage (translucent
                    // tendrils not in front of the core) becomes a fine, stable dither instead of blending.
                    float coverage = result.a;
                    if (coverage < 0.999)
                    {
                        float2 px = i.pos.xy;
                        float dither = frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715))));
                        if (dither >= coverage) discard;
                        result.rgb /= max(coverage, 1e-3);
                    }
                    result.a = 1.0;
                }

                FragOutput o;
                o.color = result;
                o.depth = hitAny ? DepthOfSlimePoint(firstHit) : i.pos.z;
                return o;
            }
            ENDCG
        }
    }
    Fallback Off
}

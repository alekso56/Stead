// Tear shape for the tearable stocking shader (lilToonSlime/Slime Transparent Skin Touch Tearable).
// Plain HLSL math, no pipeline includes: StockingTearLilToon.hlsl includes it into every lilToon pass.
//
// The stocking mesh carries, from the installer, each vertex's position in avatar space (taken in the pose the
// avatar was in at install time) in its vertex colour (float32, xyz). _SpotData (12 x 3, float) holds each tear
// spot in that same space:
//   row 0  centre      row 1  direction down the leg      row 2  direction out of the leg
// Each spot's tear amount 0..1 is _Tear0.._Tear11, driven by the avatar's animator, and plays out in stages:
//   0 .. TEAR_BREACH   hold: the fabric doesn't give (the tent toward the hand comes from the grab bones the
//                      stocking is skinned to, not from here). Its knit opens into a grid of thinning yarns (the slime shows through the cells and the stretched fabric turns
//                      sheer), the yarns are dragged toward the grab point, and right before the breach the middle
//                      yarns start to fray.
//   TEAR_BREACH        breach: the middle yarn snaps and a small slot opens.
//   TEAR_BREACH .. 1   the opening spreads outward through the stretched grid. Inside it most yarns go at once,
//                      but a few strong ones keep bridging it: they thin, sag toward the pull, split into
//                      fibres, lose one fibre, then snap; the tails spring back to the edge and curl.
//                      Ladder runs open the grid up and down the leg from the opening.
// (StockingTearAnimator.Breach must match TEAR_BREACH.)
// Every pixel checks every spot, so neighbouring tears merge cleanly instead of being cut along triangle edges.
#ifndef ASTRAAVA_STOCKING_TEAR
#define ASTRAAVA_STOCKING_TEAR

#define TEAR_SPOTS 12
#define TEAR_BREACH 0.3
// Knit spacing (metres): courses run around the leg (one every TEAR_COURSE down it), wales run down the leg.
#define TEAR_COURSE 0.0024
#define TEAR_WALE 0.0029

float _Tear0, _Tear1, _Tear2, _Tear3, _Tear4, _Tear5, _Tear6, _Tear7, _Tear8, _Tear9, _Tear10, _Tear11;
float _TearHoleSize, _TearRunLength, _TearJaggedness, _TearStrongStrands, _TearKnitSize;
Texture2D<float4> _SpotData;

// What a pixel sees of the tears around it, all in metres unless noted.
struct TearSample
{
    float cut;      // negative where the stocking is open (in the opening off the yarns, or in a stretched knit cell)
    float sheer;    // 0..1 how see-through the fabric left here has become
    float hole;     // distance to the nearest opening's edge, negative inside
    float strand;   // 1 on a yarn still bridging an opening (or a snapped tail), 0 elsewhere
    float grip;     // 0..1 how close that strand is to giving way
    float thread;   // 1 on a yarn of stretched-open knit outside the openings, 0 elsewhere
    float strain;   // 0..1 how stretched the fabric here is
    float streaks;  // 0..1 stretch lines pulled toward a grab point
    float2 local;   // position relative to the spot whose opening is nearest (x across the leg, y along it)
    float seed;     // that spot's index
};

float TearAmount(int i)
{
    float t = 0;
    t = i == 0 ? _Tear0 : t;   t = i == 1 ? _Tear1 : t;   t = i == 2 ? _Tear2 : t;
    t = i == 3 ? _Tear3 : t;   t = i == 4 ? _Tear4 : t;   t = i == 5 ? _Tear5 : t;
    t = i == 6 ? _Tear6 : t;   t = i == 7 ? _Tear7 : t;   t = i == 8 ? _Tear8 : t;
    t = i == 9 ? _Tear9 : t;   t = i == 10 ? _Tear10 : t; t = i == 11 ? _Tear11 : t;
    return saturate(t);
}

bool AnyTear()
{
    return max(max(max(_Tear0, _Tear1), max(_Tear2, _Tear3)), max(max(_Tear4, _Tear5), max(_Tear6, _Tear7)))
         + max(max(_Tear8, _Tear9), max(_Tear10, _Tear11)) > 0.01;
}

// Where a rest-space point sits relative to spot i: x across the leg, y down it (metres). False when the point
// isn't on this side of this leg (the back of the leg, the other leg) or is too far away to be affected.
bool TearSpotLocal(int i, float3 rest, float reachOut, out float2 q)
{
    float3 centre = _SpotData.Load(int3(i, 0, 0)).xyz;
    float3 alongLeg = _SpotData.Load(int3(i, 1, 0)).xyz;
    float3 normal = _SpotData.Load(int3(i, 2, 0)).xyz;
    float3 offset = rest - centre;
    q = float2(dot(offset, cross(alongLeg, normal)), dot(offset, alongLeg));
    return abs(dot(offset, normal)) <= reachOut && all(abs(q) <= float2(0.1, 0.16));
}

float TearHash(float n)
{
    return frac(sin(n * 12.9898) * 43758.5453);
}

float TearNoise1(float x)
{
    float i = floor(x);
    float f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(TearHash(i), TearHash(i + 1.0), f);
}

// Half-sizes (metres) of the opening at the breach and fully torn.
float2 OpeningRadiiAtBreach() { return float2(0.0032, 0.0038) * _TearHoleSize; }
float2 OpeningRadiiTorn() { return float2(0.021, 0.025) * _TearHoleSize; }

// How far the opening has spread (0 at the breach, 1 fully torn): a quick pop right after the breach,
// then a steady creep outward while the strands across it give way one by one.
#define TEAR_POP_END 0.08
#define TEAR_POP_SHARE 0.25
float OpeningSpread(float o)
{
    return saturate(o / TEAR_POP_END) * TEAR_POP_SHARE + (1.0 - TEAR_POP_SHARE) * o;
}

// Half-sizes of the opening (o = 0 at the breach, 1 fully torn).
float2 OpeningRadii(float o)
{
    return lerp(OpeningRadiiAtBreach(), OpeningRadiiTorn(), OpeningSpread(o));
}

// The o at which the opening's edge (radius going from r0 to r1 along one axis) reaches `reach`
// (the inverse of OpeningSpread).
float OpeningReachesAt(float reach, float r0, float r1)
{
    float a = saturate((reach - r0) / max(r1 - r0, 1e-5));
    float popped = TEAR_POP_SHARE + (1.0 - TEAR_POP_SHARE) * TEAR_POP_END;
    return a < popped ? a / (TEAR_POP_SHARE / TEAR_POP_END + 1.0 - TEAR_POP_SHARE)
                      : (a - TEAR_POP_SHARE) / (1.0 - TEAR_POP_SHARE);
}

// Signed distance (metres, roughly) to the opening's edge: negative inside. A smooth, slightly uneven oval.
float HoleDistance(float2 q, float2 r, float seed)
{
    float angle = atan2(q.y / r.y, q.x / r.x);
    float jag = (TearNoise1(angle * 2.0 + seed * 7.13) - 0.5) * 0.2 + (TearNoise1(angle * 6.0 + seed * 3.7) - 0.5) * 0.08;
    float radial = length(q / r);
    return (radial - (1.0 + jag * _TearJaggedness)) * min(r.x, r.y);
}

// Distance to one yarn (negative on it).
//   d          signed offset from the yarn's centre line
//   u          where along the yarn the pixel is, -1..1 between its anchors
//   grip       0..1 how close the yarn is to giving way: it thins, then (past 0.5) splits into two fibres around
//              its weak point; past 0.75 one fibre breaks there and only the other one still holds
//   released   0..1 after it snapped: the tails spring back toward the anchors and curl
//   tailKept   how much of each tail is left once it has sprung back
//   h          per-yarn random 0..1 (where it breaks, which way the tails curl)
float YarnDistance(float d, float u, float halfWidth, float minHalfWidth, float grip, float released, float tailKept, float h, float spacing)
{
    float breakAt = (h * 2.0 - 1.0) * 0.6;
    if (released > 0.0)
    {
        float shrink = lerp(1.0, tailKept, released);
        float tailLeft = (breakAt + 1.0) * shrink;
        float tailRight = (1.0 - breakAt) * shrink;
        float fromLeft = u + 1.0;
        float fromRight = 1.0 - u;
        bool onLeft = fromLeft < tailLeft;
        if (!onLeft && fromRight >= tailRight) return 1.0;
        float along = onLeft ? fromLeft / max(tailLeft, 1e-3) : fromRight / max(tailRight, 1e-3);
        float curlSign = (h > 0.5 ? 1.0 : -1.0) * (onLeft ? 1.0 : -1.0);
        float curl = along * along * spacing * 0.8 * released * curlSign;
        return abs(d - curl) - max(halfWidth * 0.7 * (1.0 - 0.6 * along), minHalfWidth);
    }
    float width = halfWidth * lerp(1.0, 0.5, grip * grip);
    float fray = saturate((grip - 0.5) / 0.5);
    if (fray > 0.0)
    {
        float fromWeak = u - breakAt;
        float near = exp(-fromWeak * fromWeak / 0.15);
        float split = fray * near * max(spacing * 0.28, minHalfWidth * 3.0);
        float fibreWidth = max(width * 0.6, minHalfWidth);
        float holding = abs(d - split) - fibreWidth;
        float goingFirst = abs(d + split) - fibreWidth;
        float gap = saturate((fray - 0.5) / 0.3) * (0.15 + 0.5 * fray);
        if (abs(fromWeak) < gap) goingFirst = 1.0;
        return min(holding, goingFirst);
    }
    return abs(d) - max(width, minHalfWidth);
}

TearSample SampleTears(float3 rest)
{
    TearSample s;
    s.cut = 1.0;
    s.sheer = 0.0;
    s.hole = 1.0;
    s.strand = 0.0;
    s.grip = 0.0;
    s.thread = 0.0;
    s.strain = 0.0;
    s.streaks = 0.0;
    s.local = 0;
    s.seed = 0;
    // Size of this pixel on the stocking (metres); taken out here because derivatives can't be used in the loop.
    float3 footprint = fwidth(rest);
    float pixel = max(max(footprint.x, footprint.y), footprint.z);
    float minHalfWidth = pixel * 0.5;
    float course = TEAR_COURSE * _TearKnitSize;
    float wale = TEAR_WALE * _TearKnitSize;
    float2 radiiAtBreach = OpeningRadiiAtBreach();
    float2 radiiTorn = OpeningRadiiTorn();

    [loop] for (int i = 0; i < TEAR_SPOTS; i++)
    {
        float t = TearAmount(i);
        if (t <= 0.01) continue;
        float2 q;
        if (!TearSpotLocal(i, rest, 0.035, q)) continue;

        float stretch = saturate(t / TEAR_BREACH);
        float o = saturate((t - TEAR_BREACH) / (1.0 - TEAR_BREACH));
        bool breached = t > TEAR_BREACH;
        float fromCentre = length(q * float2(1.0, 0.85));

        // The opening, once breached.
        float2 radii = OpeningRadii(o);
        float hole = breached ? HoleDistance(q, radii, i) : 1.0;
        bool inOpening = hole < 0.0;

        // How stretched the knit is here (0 intact .. 1 yarns pulled thin).
        // Before the breach it builds around the grab point as the pull holds; afterwards a ring around the
        // opening and the ladder runs leaving it stay stretched.
        float holdReach = (0.005 + 0.02 * stretch) * _TearHoleSize;
        float strain;
        if (!breached)
        {
            strain = pow(stretch, 0.75) * (1.0 - smoothstep(0.0, holdReach, fromCentre));
        }
        else if (inOpening)
        {
            strain = 1.0;
        }
        else
        {
            float rim = (0.006 + 0.01 * o) * _TearHoleSize;
            strain = (1.0 - smoothstep(0.0, rim, hole)) * lerp(1.0, 0.9, o);
            // Ladder runs: strips of opened knit running up and down the leg from the opening.
            float runGrowth = saturate((o - 0.1) / 0.45);
            [unroll] for (int k = 0; k < 2; k++)
            {
                float h = TearHash(i * 5.31 + k * 1.77);
                float x = (h - 0.5) * radii.x * 0.9;
                float side = k == 0 ? 1.0 : -1.0;
                float beyond = q.y * side - radii.y * 0.6;
                float runLength = radii.y * runGrowth * (1.0 + 1.5 * h) * _TearRunLength;
                float across = abs(q.x - x) / (radii.x * 0.22);
                float run = (1.0 - smoothstep(0.5, 1.0, across)) * (1.0 - smoothstep(runLength * 0.4, runLength + 1e-4, beyond));
                strain = max(strain, run * step(0.0, beyond + radii.y * 0.6) * 0.9 * runGrowth);
            }
        }
        s.strain = max(s.strain, strain);
        float openness = smoothstep(0.12, 0.9, strain);
        // Stretched fabric thins out and turns sheer well before its knit visibly opens.
        s.sheer = max(s.sheer, saturate(strain * 1.4) * 0.45);

        // Yarn lines dragged toward the grab point, broken up along their length.
        float angle = atan2(q.y, q.x);
        float lines = TearNoise1(angle * 31.0 + i * 13.1) * 0.6 + TearNoise1(angle * 67.0 + i * 5.3) * 0.4;
        float streak = smoothstep(0.7, 0.85, lines) * TearNoise1(fromCentre * 400.0 + angle * 5.0 + i);
        float streakStrain = breached ? (1.0 - o) * (1.0 - o) * strain * 0.6 : stretch * (1.0 - smoothstep(0.0, holdReach * 1.6, fromCentre));
        s.streaks = max(s.streaks, streak * streakStrain * smoothstep(0.002, 0.007, fromCentre));

        float cut = 1.0;
        if (inOpening || openness > 0.02)
        {
            // The yarns are dragged in toward the grab point, so the knit lines bunch up and bow toward it.
            float pinch = (breached ? 0.15 * (1.0 - o) : 0.3 * stretch) * exp(-fromCentre * fromCentre / max(holdReach * holdReach, 1e-6));
            float magnify = 1.0 - pinch;
            float2 knit = q / magnify;
            bool resolvable = pixel < course * magnify * 0.42;
            if (!inOpening && !resolvable)
            {
                // Too fine to draw yarn by yarn: the fabric just turns as see-through as its open cells would make it.
                s.sheer = max(s.sheer, openness * 0.7);
            }
            else
            {
                // Yarns of fabric that is only stretched, not torn: thinner the more it's stretched, and a little
                // uneven in spacing, thickness and give, so the opened knit doesn't look like a regular screen.
                // Right before the breach the middle courses start to fray.
                float aboutToGo = breached ? 0.0 : smoothstep(0.7, 1.0, stretch) * 0.85;

                float yarn = 1.0;
                float strandGrip = 0.0;
                bool onStrand = false;
                float nearestCourse = round(knit.y / course);
                [unroll] for (int c = -1; c <= 1; c++)
                {
                    float k = nearestCourse + c;
                    float h0 = TearHash(i * 2.71 + k * 8.13);
                    float h1 = TearHash(i * 1.93 + k * 5.71);
                    float h2 = TearHash(i * 3.17 + k * 2.31);
                    float h3 = TearHash(i * 7.43 + k * 1.37);
                    float rowY = (k + (h0 - 0.5) * 0.45) * course;
                    float give = saturate(openness * (0.8 + 0.4 * h2));
                    float fabricCourse = lerp(course * magnify * 0.5, 0.00012 + 0.0001 * h3, give);
                    float d = q.y - rowY * magnify;
                    float dist;
                    if (inOpening)
                    {
                        // Bridging the opening between its edges. The middle course always goes first (the breach);
                        // a few strong ones hold on long after their neighbours are gone.
                        float edge = radii.x * sqrt(saturate(1.0 - (rowY * magnify / radii.y) * (rowY * magnify / radii.y)));
                        float u = clamp(q.x / max(edge, 1e-4), -1.0, 1.0);
                        bool strong = k != 0.0 && h1 < _TearStrongStrands * 0.07;
                        float reachedAt = OpeningReachesAt(abs(rowY * magnify), radiiAtBreach.y, radiiTorn.y);
                        float hold = strong ? 0.35 + 0.4 * h2 : 0.02 + 0.08 * h2;
                        float grip = saturate((o - reachedAt) / hold);
                        float released = saturate((o - reachedAt - hold) / 0.05);
                        // Still-holding strands sag toward the pull.
                        float sag = released > 0.0 ? 0.0 : -sign(rowY) * grip * (1.0 - u * u) * course * 0.6;
                        dist = YarnDistance(d - sag, u, strong ? 0.00034 : 0.00022, minHalfWidth, grip, released, strong ? 0.3 : 0.15, h3, course);
                        if (dist < yarn && dist < 0.0)
                        {
                            onStrand = true;
                            strandGrip = grip;
                        }
                    }
                    else
                    {
                        float u = clamp(q.x / max(holdReach * 0.5, 1e-4), -1.0, 1.0);
                        float grip = aboutToGo * (1.0 - smoothstep(0.0, holdReach * 0.3, abs(rowY)));
                        dist = YarnDistance(d, u, fabricCourse, minHalfWidth, grip, 0.0, 1.0, h3, course);
                    }
                    yarn = min(yarn, dist);
                }
                float nearestWale = round(knit.x / wale);
                [unroll] for (int w = -1; w <= 1; w++)
                {
                    float k = nearestWale + w;
                    float h = TearHash(i * 4.11 + k * 3.53);
                    float hw = TearHash(i * 6.29 + k * 1.91);
                    float columnX = (k + (hw - 0.5) * 0.6) * wale;
                    float give = saturate(openness * (0.8 + 0.4 * h));
                    float fabricWale = lerp(wale * magnify * 0.5, 0.00008 + 0.00008 * hw, give);
                    float d = q.x - columnX * magnify;
                    float dist;
                    if (inOpening)
                    {
                        // Wales across the opening give way quickly, leaving the courses as the strands.
                        float edge = radii.y * sqrt(saturate(1.0 - (columnX * magnify / radii.x) * (columnX * magnify / radii.x)));
                        float u = clamp(q.y / max(edge, 1e-4), -1.0, 1.0);
                        float reachedAt = OpeningReachesAt(abs(columnX * magnify), radiiAtBreach.x, radiiTorn.x);
                        float hold = 0.02 + 0.06 * h;
                        float grip = saturate((o - reachedAt) / hold);
                        float released = saturate((o - reachedAt - hold) / 0.04);
                        dist = YarnDistance(d, u, 0.00018, minHalfWidth, grip, released, 0.06, h, wale);
                        if (dist < yarn && dist < 0.0)
                        {
                            onStrand = true;
                            strandGrip = grip;
                        }
                    }
                    else
                    {
                        dist = abs(d) - max(fabricWale, minHalfWidth);
                    }
                    yarn = min(yarn, dist);
                }
                cut = -yarn;
                if (inOpening && onStrand)
                {
                    s.strand = 1.0;
                    s.grip = max(s.grip, strandGrip);
                }
                if (!inOpening && yarn < 0.0 && openness > 0.1)
                {
                    s.thread = max(s.thread, openness);
                }
                // The yarns left are pulled thin, so they let some of what's behind through too.
                if (yarn < 0.0)
                {
                    s.sheer = max(s.sheer, inOpening ? 0.25 : openness * 0.45);
                }
            }
        }
        s.cut = min(s.cut, cut);
        if (hole < s.hole)
        {
            s.hole = hole;
            s.local = q;
            s.seed = i;
        }
    }
    return s;
}

#endif

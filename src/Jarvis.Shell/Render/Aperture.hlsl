// The Aperture: JARVIS's own optical core. Everything is signed-distance geometry, so every state between
// "closed", "open" and "deep" is a real intermediate shape rather than a cross-fade.
cbuffer K : register(b0) { float res, time, aper, deep; float4 segA; float segB, lit, level, fade; float pulse, spin, work, pad; };
static const float TAU = 6.2831853, N = 9;
static const float3 ICE = float3(.945, .965, .975), CYAN = float3(.50, .86, .93), GRAPH = float3(.050, .060, .070);

float4 vs(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }
float2 dir(float a) { return float2(cos(a), sin(a)); }
void over(inout float4 dst, float3 c, float a) { dst = float4(c * a, a) + dst * (1 - a); }

// One ring of overlapping leaves. Each edge is a line tangent to the opening; "gap" parts neighbours along it.
float leaves(float2 p, float open, float rim, float rot, float gap, float px, out float shade, out float edge)
{
    float r = length(p); shade = 0; edge = 1; float cover = 0;
    [loop] for (int k = 0; k < 9; k++)
    {
        float a = TAU * k / N + rot, b = TAU * (k + 1) / N + rot;
        float d = dot(p, dir(a)) - open, e = dot(p, dir(b)) - open;      // own edge, and the neighbour lying on top
        float inside = smoothstep(-px, px, d) * smoothstep(-px, px, -e - gap) * smoothstep(px, -px, r - rim);
        if (inside <= cover) continue;
        cover = inside; float along = dot(p, float2(-sin(a), cos(a)));
        float facing = .5 + .5 * dot(dir(a), normalize(float2(-.55, -.83)));
        float brushed = .5 + .5 * sin(along * 210 + d * 8);              // machined grain, barely there
        shade = .10 + .34 * facing * facing + .022 * brushed + .16 * smoothstep(.30, 0, d);
        shade *= .42 + .58 * smoothstep(0, .16, -e - gap);               // shadow cast by the neighbour above
        edge = min(d, -e - gap);
    }
    return cover;
}

float4 ps(float4 at : SV_Position) : SV_Target
{
    float px = 2.5 / res; float2 p = (at.xy / res - .5) * 2.5; float r = length(p), th = atan2(p.y, p.x); if (th < 0) th += TAU;
    float4 c = 0; float disc = smoothstep(px, -px, r - .845);
    float ready = saturate(segB);

    // Smoked optical glass: the desktop stays visible through it.
    over(c, GRAPH, disc * .62 * saturate((segA.x + segA.y + segA.z + segA.w + segB) / 5));

    // The second optical layer exists only in the deep state and turns against the first.
    float s, e;
    if (deep > .003)
    {
        float rim = lerp(.30, .80, deep), back = leaves(p, lerp(.30, .150, deep), rim, -spin * 1.4 - .35 + deep * .9, .030 * deep, px, s, e);
        over(c, lerp(GRAPH, ICE, s * .55) + CYAN * smoothstep(.016, 0, e) * .75 * lit, back * deep);
        over(c, CYAN, disc * (1 - back) * deep * lit * .34 * smoothstep(.85, .12, r));                // light escaping between leaves
    }

    // The primary aperture.
    float cover = leaves(p, aper, .835, spin + aper * 1.5 + deep * .55, deep * .115, px, s, e);
    over(c, lerp(GRAPH, ICE, s), cover * .97);
    over(c, lerp(ICE, CYAN, deep * .7), cover * smoothstep(px * 1.6, 0, abs(e - px)) * (.30 + .55 * lit));  // the ground edge catches light
    over(c, CYAN, cover * lit * .30 * smoothstep(.10 + .10 * deep, 0, e) * (.5 + .5 * work));

    // Focus: a lens element whose brightness is the voice level and whose bloom is the ignition.
    float eye = lerp(.085, .062, deep); float glow = exp(-r * r / (.010 + .030 * pulse + .012 * level));
    over(c, lerp(CYAN, ICE, .7), saturate(glow * lit * (.34 + .5 * level + .6 * pulse)));
    over(c, ICE, lit * smoothstep(px, -px, r - eye * (1 + .35 * level)));
    over(c, GRAPH, lit * smoothstep(px, -px, abs(r - eye * 1.75) - .004) * .9);

    // Index marks, engraved in the glass: five groups of nine.
    float tick = abs(frac(th / TAU * 45) - .5) * TAU / 45 * r; bool major = fmod(floor(th / TAU * 45), 9) == 0;
    over(c, ICE, ready * smoothstep(px, 0, tick - .0016) * smoothstep(px, -px, abs(r - .868) - (major ? .014 : .007)) * (major ? .75 : .34));

    // The mount: five unequal segments, each flying in on its own path and seating against the others.
    float bound[6] = { 0.12, 1.02, 2.47, 3.40, 5.06, TAU + .12 }; float on[5] = { segA.x, segA.y, segA.z, segA.w, segB };
    [loop] for (int i = 0; i < 5; i++)
    {
        float q = on[i]; if (q < .004) continue;
        float mid = (bound[i] + bound[i + 1]) * .5, half_ = (bound[i + 1] - bound[i]) * .5 - .022, away = 1 - q;
        float2 u = p - dir(mid) * away * .30; float a = atan2(u.y, u.x) - mid - away * .55 * (i % 2 == 0 ? 1 : -1); a = a - TAU * round(a / TAU);
        float ru = length(u), w = .034, dr = abs(ru - .925) - w, da = (abs(a) - half_) * ru, d = max(dr, da);
        float h = saturate((ru - .925) / w * .5 + .5); float2 nrm = normalize(u) * (h * 2 - 1);
        float li = .5 + .5 * dot(nrm, normalize(float2(-.55, -.83)));
        float m = smoothstep(px, -px, d); over(c, lerp(GRAPH, ICE, .10 + .50 * li * li + .30 * smoothstep(.012, 0, -d) * li), m * saturate(q * 1.6));
        float slot = max(abs(ru - .925) - .0035, (abs(a) - half_ * .72) * ru);                          // light channel
        over(c, lerp(ICE, CYAN, .85), smoothstep(px, -px, slot) * saturate(q * 4 - 3) * (.18 + .72 * lit));
    }
    return c * fade;
}

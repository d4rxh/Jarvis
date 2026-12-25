// Everything V2 draws. Colours are display-referred and premultiplied, because that is how the desktop compositor blends.
// Units are pixels: x right, y down, z away from the viewer. z = 0 lands exactly on the pixel grid.
cbuffer F : register(b0) { row_major float4x4 vp; float4 scr; float4 mood; };          // scr: w, h, time, scale   mood: advanced, sweep, original eye, eye distance
cbuffer O : register(b1) { row_major float4x4 world; float4 col, a, b, c; };
cbuffer H : register(b2) { float4 hist[24]; };                                          // the last 96 real sound levels, newest first
Texture2D tex : register(t0); Texture2D tex2 : register(t1); SamplerState lin : register(s0);
static const float PI = 3.14159265, TAU = 6.2831853;
static const float3 ICE = float3(.93, .97, 1), CYAN = float3(.14, .58, 1), CRIM = float3(1, .13, .15), GOLD = float3(1, .64, .15), NAVY = float3(.006, .045, .115);

struct V { float3 p : POSITION; float3 n : NORMAL; float2 t : TEXCOORD; };
struct I { float4 h : SV_Position; float3 w : W; float3 n : N; float2 t : T; };
I vs(V v) { I o; float4 w = mul(float4(v.p, 1), world); o.h = mul(w, vp); o.w = w.xyz; o.n = mul(v.n, (float3x3)world); o.t = v.t; return o; }

float hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float noise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f); return lerp(lerp(hash(i), hash(i + float2(1, 0)), f.x), lerp(hash(i + float2(0, 1)), hash(i + 1), f.x), f.y); }
float ease(float t) { t = saturate(t); return t * t * (3 - 2 * t); }
float3 accent() { return lerp(CYAN, mood.z > .5 ? GOLD : CRIM, mood.x); }

// ---- Machined titanium under two studio softboxes ----------------------------------------------------------------------
float3 env(float3 r)
{
    float up = -r.y * .5 + .5; float3 e = lerp(float3(.015, .020, .026), float3(.11, .135, .155), up * up);
    float key = smoothstep(.78, .93, dot(r, normalize(float3(-.52, -.70, -.49)))); e += key * float3(.95, 1.0, 1.04) * 1.25;
    float rim = smoothstep(.10, 0, abs(r.x - .62)) * smoothstep(-.7, .1, -r.y); e += rim * accent() * .38;
    float run = smoothstep(.16, 0, abs(r.x * .8 + r.y * .6 - mood.y)); e += run * float3(1, 1, 1) * .9;                 // a highlight that travels while parts move
    return e;
}
float4 ps_metal(I i) : SV_Target
{
    float3 n = normalize(i.n), v = normalize(i.w - float3(scr.x * .5, scr.y * .5, -mood.w)); if (dot(n, v) > 0) n = -n;
    float grain = (noise(float2(i.t.x * 3, i.t.y * 240)) - .5) * .06 * a.w; float3 r = reflect(v, normalize(n + float3(grain, grain * .5, 0)));
    float f = .42 + .58 * pow(1 - saturate(-dot(n, v)), 4); float3 k = col.rgb * (.30 + .5 * saturate(dot(n, normalize(float3(-.4, -.75, -.5))))) + env(r) * f * a.y;
    if (b.x > 0)
    {   // the visor frame: near-black, worn, catching a little cold light from above, warm light from below and the glow of its own lamps
        float2 q = i.w.xy; float worn = noise(q * float2(.9, .9)) * .5 + noise(q * .055) * .8 + noise(q * float2(.012, .31)) * .5; float f2 = pow(1 - saturate(-dot(n, v)), 2); float side = sign(q.x - scr.x * .5);
        float cold = pow(saturate(dot(r, normalize(float3(-.15 * side, -.80, -.58)))), 5), warm = pow(saturate(dot(r, normalize(float3(.25 * side, .74, -.62)))), 7), blue = pow(saturate(dot(r, normalize(float3(-.80 * side, .05, -.60)))), 4);
        k = col.rgb * (.35 + .5 * worn) + (float3(.17, .22, .29) * cold + lerp(float3(.21, .150, .105), float3(.24, .09, .07), mood.x) * warm + accent() * .24 * blue) * (.35 + .75 * worn) + accent() * .05 * f2;
        float2 sx = abs(frac(q / float2(157, 211) + .13) - .5); k *= 1 - .55 * smoothstep(.0045, .002, min(sx.x, sx.y * .74));                  // seams between its plates
    }
    k += accent() * a.z; float al = a.x * col.a; return float4(k * al, al);
}

// ---- Holographic glass: a sheet of blue light, denser where the desktop behind is bright or busy ------------------------
// a: reveal, growth direction (0 left, 1 right, 2 down, 3 up), density, chamfer     b: w, h, thinning toward the far edge, front light     c: fill, outline
float4 ps_glass(I i) : SV_Target
{
    float2 s = b.xy, p = i.t * s; float u = a.y < .5 ? i.t.x : a.y < 1.5 ? 1 - i.t.x : a.y < 2.5 ? i.t.y : 1 - i.t.y; float len = a.y < 1.5 ? s.x : s.y;
    float2 q = abs(p - s * .5) - s * .5; float d = max(q.x, q.y); float2 far_ = a.y < .5 ? float2(s.x, s.y) : a.y < 1.5 ? float2(0, s.y) : a.y < 2.5 ? float2(s.x, s.y) : float2(s.x, 0);
    float cut = (a.w - (abs(p.x - far_.x) + abs(p.y - far_.y))) * .7071; d = max(d, cut);                                  // one corner is taken off, always the one farthest from the rail
    if (s.y > 60) { float2 m = s * .5 - abs(p - s * .5); d = max(max(q.x, q.y), (a.w - (m.x + m.y)) * .7071); }           // larger sheets lose all four corners
    float w = max(fwidth(d), .7), in_ = smoothstep(w * .5, -w * .5, d); float front = (a.x * 1.02 - u) * len; in_ *= smoothstep(0, 1.2, front);
    float thin = lerp(1, lerp(b.z, 1, saturate((a.z - .70) / .2) * .8), ease((u - .35) / .65)); float dens = a.z * thin; float2 g = p / s;
    float3 tint = (s.y > 60 ? lerp(float3(.0015, .026, .058), float3(.052, .003, .008), mood.x) : lerp(float3(.004, .058, .135), float3(.120, .008, .018), mood.x)) * lerp(1.30, .80, g.y);             // lit from above
    float4 o = float4(tint * dens, dens); float3 li = lerp(accent(), ICE, .45);
    o.rgb += accent() * (exp(min(d, 0) / 9) * .13 + exp(min(d, 0) / 46) * .075) * saturate(len / 120);                                                  // light gathers in the edge of the sheet
    o = lerp(o, float4(accent() * .62, .94), c.x);
    float2 cn = s * .5 - abs(p - s * .5); float hot = s.y > 60 ? smoothstep(64, 20, cn.x + cn.y) + smoothstep(3, 0, p.y) * smoothstep(6, 0, abs(p.x - s.x * .30) - s.x * .09) * .8 + smoothstep(3, 0, s.y - p.y) * smoothstep(6, 0, abs(p.x - s.x * .74) - s.x * .07) * .8 : 0;
    float edge = smoothstep(w * 1.2, 0, abs(d + .9)) * (c.y > 0 ? c.y : s.y > 60 ? .46 + .54 * saturate(hot) : .72 * lerp(1, .62, g.y)); li *= 1 + .9 * saturate(hot); o.rgb = lerp(o.rgb, li, edge); o.a = saturate(o.a + edge * .8);
    if (b.y > 100) { float2 c2 = abs(frac(p / 9) - .5); o.rgb += li * smoothstep(.40, .50, min(c2.x, c2.y)) * .030 * lerp(1, .25, g.y); o.rgb += accent() * exp(-g.y * 6) * .050; }   // a fine grid of points, strongest where the light enters
    float sheen = smoothstep(.30, 0, abs(g.x * .75 + g.y * .5 - .34 - mood.y * .05)) * .035; o.rgb += li * sheen * thin;
    o.rgb += accent() * (smoothstep(34, 0, front) * .45 + smoothstep(2.5, 0, front) * 1.6) * b.w * step(0, front);         // the advancing edge is hot, then cools
    return o * in_ * col.a;
}

// ---- Words -------------------------------------------------------------------------------------------------------------
// a: reveal, shadow, split, hot front     b: w, h in pixels
float4 ps_text(I i) : SV_Target
{
    float2 t = i.t; float f = a.x * 1.35 - t.x; float on = saturate(f / .22); float lag = (1 - on) * (1 - on);
    if (a.z > 0) { float band = floor(t.y * 14); float k = (hash(float2(band, floor(scr.z * 24))) - .5) * a.z; t.x += k * .10; }   // optical split, our own, on our own letters
    float4 x = tex.SampleBias(lin, t + float2(0, lag * .10), -.6); if (a.z > 0) { x.r = tex.Sample(lin, t + float2(.006 * a.z, 0)).r; x.b = tex.Sample(lin, t - float2(.006 * a.z, 0)).b; }
    float sh = max(tex.SampleLevel(lin, t, 3.2).a, tex.SampleLevel(lin, t, 4.2).a * .9) * a.y;
    float3 hue = lerp(col.rgb, float3(1, .86, .84), mood.x * saturate((col.b - col.g) * 12));                                 // quiet blue words turn warm with the rest of the interface
    float4 o = x * float4(hue, 1); o.rgb += x.a * accent() * smoothstep(.16, 0, abs(f - .06)) * a.w * 1.6;
    sh = saturate(sh * 1.1); o = o + float4(NAVY * sh, sh) * (1 - o.a); return o * on * col.a;
}

// ---- Pictures: slices slide together, then the picture is whole --------------------------------------------------------
// a: reveal, feather bottom, dim, slices    b: w, h, chamfer, -
float4 ps_image(I i) : SV_Target
{
    float2 t = i.t, s = b.xy; float n = a.w, k = floor(t.y * n); float on = ease((a.x * 1.6 - k / n * .6)); float side = fmod(k, 2) * 2 - 1;
    t.x += side * pow(1 - on, 3) * .35; float in_ = step(0, t.x) * step(t.x, 1) * on;
    float2 p = i.t * s; float2 q = abs(p - s * .5) - s * .5; float d = max(q.x, q.y); d = max(d, (b.z - (p.x + p.y)) * .7071); in_ *= smoothstep(.8, -.8, d);
    float3 x = tex.Sample(lin, t).rgb; float g = dot(x, float3(.30, .59, .11)); x = lerp(x, g * float3(.74, .96, 1.22), .42); x = x * a.z;
    float al = in_ * smoothstep(0, a.y, 1 - i.t.y) * col.a; float seam = smoothstep(1.2, 0, abs(frac(t.y * n) - .5 - .5) * s.y / n) * (1 - on);
    return float4(x + accent() * seam, 1) * al;
}

// ---- Precision lines and arcs. Light with substance: they cover what is behind them, so they also read on white --------
// line  a: draw 0..1, glow, dash, taper    b: w, h
float4 ps_line(I i) : SV_Target
{
    float2 s = b.xy, p = i.t * s; float y = abs(p.y - s.y * .5), th = b.z * .5; float w = max(fwidth(p.y), .6);
    float l = smoothstep(th + w * .5, th - w * .5, y) * step(i.t.x, a.x); if (a.z > 0) l *= step(frac(p.x / a.z), .5); l *= lerp(1, 1 - i.t.x, a.w);
    float g = exp(-y * y / (s.y * s.y * .045)) * a.y * step(i.t.x, a.x) * lerp(1, 1 - i.t.x, a.w); float al = l * col.a; return float4(col.rgb * (al + g * col.a), saturate(al + g * .25 * col.a));
}
// arc   a: radius, width, start, sweep (turns)    b: size, glow, tail, round    c.x: ticks
float4 ps_arc(I i) : SV_Target
{
    float2 p = (i.t - .5) * b.x; float r = length(p), th = atan2(p.x, -p.y) / TAU; float k = frac(th - a.z); if (a.w < 0) k = frac(-(th - a.z)); float sw = abs(a.w);
    float w = max(fwidth(r), .6), ring = smoothstep(a.y * .5 + w * .5, a.y * .5 - w * .5, abs(r - a.x)); float edge = w / (TAU * max(r, 1));
    float on = sw >= 1 ? 1 : smoothstep(sw + edge, sw - edge, k) * smoothstep(0, edge, k + edge * .5); if (c.x > 0) { float q = abs(frac(th * c.x) - .5) / c.x * TAU * r; on *= smoothstep(.5 + w, .5 - w * .2, (.5 / c.x * TAU * r) - q); }
    on *= lerp(1, saturate(k / max(sw, .001)), b.z); float past = sw >= 1 ? 0 : max(0, min(k - sw, 1 - k)) * TAU * r; float fall = a.y * 1.1 + 2.5; float g = exp(-(pow(r - a.x, 2) + past * past) / (fall * fall)) * b.y * (sw >= 1 ? on : lerp(1, saturate(k > sw + (1 - sw) * .5 ? 0 : k / max(sw, .001)), b.z)) * ease((abs(r - a.x) < fall * 3) ? 1 : 0); float al = ring * on * col.a; return float4(col.rgb * (al + g * col.a), saturate(al + g * .22 * col.a));
}
float4 ps_glow(I i) : SV_Target { float2 p = i.t * 2 - 1; float r = dot(p, p); float g = exp(-r * 5) * saturate(1 - r); return float4(col.rgb * g * col.a, g * col.a * a.x); }
float4 ps_disc(I i) : SV_Target { float2 p = (i.t - .5) * b.x; float r = length(p); float w = max(fwidth(r), .6); float m = smoothstep(a.x + w * .5, a.x - w * .5, r) * col.a; m *= lerp(1, smoothstep(a.x, a.x * .2, r), a.y); return float4(col.rgb * m, m); }

// ---- The eye -----------------------------------------------------------------------------------------------------------
// Three comma marks on a ring, and the three-bladed wheel they melt into. Both are distance fields, so every stage between them is a real shape.
float wrap(float x) { return x - TAU * round(x / TAU); }
float marks(float r, float th, float3 on)
{
    float d = r - lerp(.02, .225, saturate(on.x * 3));
    [unroll] for (int k = 0; k < 3; k++)
    {
        float q = on[k]; if (q < .01) continue; float a1 = wrap(th - k * TAU / 3 - .2 + (1 - q) * 2.2), R = lerp(.16, .575, q), z = .128 * q;
        float2 h = float2(r * sin(a1), r * cos(a1) - R); d = min(d, length(h) - z);
        float s1 = a1 / .74, rc = R + z * 1.35 * s1 * (1.7 - s1); if (s1 > 0 && s1 < 1) d = min(d, (abs(r - rc) - z * pow(1 - s1, .72)) * .86);
    }
    return d;
}
float wheel(float r, float th)
{
    float u = r - .34, L = -1.047 + 2.27 * u - .593 * u * u, R = .75 * exp(-(r - .31) / .07) - .017 + .21 * pow(saturate((r - .31) / .69), 1.2), d = r - .325;
    float m_ = (L + R) * .5, h = max((R - L) * .5, 0); [unroll] for (int k = 0; k < 3; k++) { float a1 = wrap(th - k * TAU / 3 - m_); d = min(d, (abs(a1) - h) * r * .82); }
    return d;
}
// The blades swell out of the pupil while the marks still turn, reach them, and draw them in. At both ends the shape is exact.
float melt(float x, float y, float m)
{
    if (m <= .001) return x; if (m >= .999) return y; x += .16 * ease((m - .60) / .40); y += .34 * (1 - ease(m / .80)); float k = .11 * sin(m * PI) + .001, h = saturate(.5 + .5 * (y - x) / k); return lerp(y, x, h) - k * h * (1 - h);
}
// The eye is a ball, worked out per pixel: its outline is always a circle, the iris is a bowl sunk into it, the marks stand up out of the bowl,
// and a clear dome covers it. Looking aside turns all of that, so near parts pass over far ones as they would in glass and metal.
struct Eye { float ang, red, m, blur, pupil; float3 on; };
// JARVIS's own pattern, made for this project: twelve points, each joined to the fifth after it, around an open centre. Four lines arrive with each step,
// and at the end a ring closes round them.
float lattice(float r, float th, Eye y)
{
    const float R = .80, IN = R * .258819; float d = r - lerp(.02, .155, saturate(y.on.x * 3)), open = r - R;
    [unroll] for (int j = 0; j < 12; j++) { float g = y.on[j % 3]; float t = th - j * TAU / 12 + (1 - g) * 1.4; float l = max(abs(r * cos(t) - IN) - lerp(-.02, .017, g), open); d = min(d, l); float2 n = float2(r * sin(t), r * cos(t) - R * g); d = min(d, length(n) - lerp(-.02, .040, g) - .012 * y.m); }
    return min(d, abs(r - R) - lerp(-.02, .016, y.m));
}
float inkAt(float2 e, Eye y) { float r = length(e) / .945, th = atan2(e.x, -e.y) - y.ang; if (mood.z > .5) return lattice(r, th, y); return melt(marks(r, th, y.on), wheel(r, th), y.m); }
float relief(float2 e, Eye y)
{
    float r = length(e), z = -.30 * (1 - r * r); float hole = lerp(y.pupil, .212, y.red); z -= .20 * smoothstep(hole + .02, hole - .05, r) * (1 - y.m) ;
    if (y.red > .01) { float d = inkAt(e, y); z += .135 * smoothstep(.022, -.040, d) * y.red * saturate(1 - y.blur * 5) * lerp(smoothstep(.215, .30, r), 1, y.m); float g = .165 * ease((y.m - .72) / .28); z += .05 * sqrt(saturate(1 - r * r / (g * g + 1e-5))) * step(.001, g); }
    return z * .80;
}
// a: ignition, pupil, red flood, voice level    b: fibre turn, focus flash, presence, blur (radians)    c: the three marks, how far they have become the wheel    col: pattern angle, look x, look y
float4 ps_iris(I i) : SV_Target
{
    float2 p = (i.t * 2 - 1) * 1.05; float r0 = length(p), w = max(fwidth(r0), .003); if (r0 > 1 + w) discard;
    float3 N = float3(p, sqrt(saturate(1 - r0 * r0))), ray = normalize(float3(p * .16, -1)); float sy = sin(col.g), cy = cos(col.g), sx = sin(col.b), cx = cos(col.b);
    float3 F = float3(sy * cx, sx, cy * cx), X = float3(cy, 0, -sy), Y = normalize(float3(0, 1, 0) - F * F.y); X = normalize(X - F * dot(X, F)); float3x3 to = float3x3(X, Y, F);
    float3 n = mul(to, N), v = mul(to, ray), Lw = normalize(float3(-.50, -.62, .60)), L = mul(to, Lw); Eye y; y.ang = col.r; y.red = saturate(a.z * 1.4 - .2); y.m = c.w; y.blur = b.w; y.pupil = a.y; y.on = c.xyz; const float Z0 = .60, RI = .80;
    float3 glow = lerp(CYAN, float3(1, .10, .10), a.z), k; float lit = .30 + .70 * a.x;
    if (n.z > Z0)
    {
        float3 d = refract(v, n, 1 / 1.22); float3 q = n; float t0 = (n.z - (Z0 + .12)) / max(-d.z, .2); q += d * max(t0, 0); float dt = (.12 + .46) / 30 / max(-d.z, .2); float3 last = q; bool hit = false;
        [loop] for (int s1 = 0; s1 < 30; s1++) { if (q.z < Z0 + relief(q.xy / RI, y)) { hit = true; break; } last = q; q += d * dt; }
        [loop] for (int s2 = 0; s2 < 5; s2++) { float3 h = (last + q) * .5; if (h.z < Z0 + relief(h.xy / RI, y)) q = h; else last = h; }
        float2 e = q.xy / RI; float r = length(e), w1 = w * 1.5, dd = .006; float h0 = relief(e, y); float3 nn = normalize(float3(-(relief(e + float2(dd, 0), y) - h0) / (dd * RI), -(relief(e + float2(0, dd), y) - h0) / (dd * RI), 1));
        float tq = atan2(e.y, e.x) + b.x, u = saturate((r - a.y) / (1 - a.y)); float2 c1 = float2(cos(tq), sin(tq)); float f1 = noise(c1 * 17 + u * 1.1 + 3), f2 = noise(c1 * 41 + u * 2.3 + 9), f3 = noise(c1 * 88 + u * 3 + 21); float fib = saturate(f1 * .5 + f2 * .36 + f3 * .30 - .22); fib = fib * fib * 1.9;
        float jag = (f2 - .5) * .34, red = ease((a.z * 1.5 - u - .18 + jag) / .20), front = exp(-pow((a.z * 1.5 - u - .18 + jag) / .07, 2)) * step(.001, a.z) * step(a.z, .995);
        float dif = saturate(dot(nn, L)); float3 H = normalize(L - v);
        // at rest: blue fibres on the wall of the bowl, a deep pupil, one point of light far down in it
        k = lerp(float3(.006, .050, .170), float3(.05, .36, .92), fib); k = lerp(k, float3(.62, .92, 1.12), saturate(fib * 1.5 - .62) * (1 - u * .55)); k += float3(.40, .85, 1.1) * exp(-pow((u - .14) / .05, 2)) * .40 * (.5 + fib); k *= (.45 + .75 * dif) * lit * (1 + .55 * a.w);
        k *= lerp(1, .40, ease((r - .62) / .38)); k = lerp(k, float3(.001, .008, .024) + float3(.45, .85, 1.1) * exp(-r * r / (.0016 + .006 * a.w + .02 * b.y)) * a.x * 1.4, smoothstep(a.y + w1, a.y - w1, r)); k += CYAN * exp(-pow((r - a.y) / .016, 2)) * .55 * a.x;
        if (a.z > .001)
        {
            float th = atan2(e.x, -e.y) - col.r, m = c.w; float3 g = lerp(float3(.46, .008, .018), float3(.95, .070, .060), ease((r - .14) / .42)); g *= .80 + .42 * fib; float band = smoothstep(.775 - w1, .775 + w1, r); g = lerp(g, float3(.34, .022, .060) * (.85 + .35 * fib), band * lerp(.62, 1, m));
            float ta = frac(th / TAU * 60), tk = smoothstep(.5 * w1 * 60 / (TAU * max(r, .1)) + .10, .06, abs(ta - .5)), dial = smoothstep(.040, .040 - w1, abs(r - .405)) * tk * saturate(c.z) * (1 - m) * .75;
            float sect = wrap((th - .90) * 3) / 3, ar = smoothstep(.40, .37, abs(sect)), tb = frac(sect / .105 + .5), bow = r - .715 + sect * sect * .10; float scale_ = (smoothstep(.006 + w1, .006, abs(bow)) + smoothstep(.5 * w1 / (.105 * .7) + .07, .05, abs(tb - .5)) * step(0, bow) * smoothstep(.062, .062 - w1, bow)) * ar * ease(m * 2 - 1);
            float ink = 0; int cnt = b.w > .004 ? 12 : 1; [loop] for (int j = 0; j < cnt; j++) { Eye y1 = y; y1.ang += cnt > 1 ? ((j + .5) / cnt - .5) * b.w : 0; ink += smoothstep(w1 * .8, -w1 * .8, inkAt(e, y1)); } ink /= cnt;
            float sh = smoothstep(.05, -.05, inkAt(e + L.xy * .085, y)) * (1 - ink) * saturate(1 - b.w * 5);                                        // the raised marks throw a shadow on the bowl
            g *= (.52 + .72 * dif) * (1 - .62 * sh); g += float3(1, .16, .10) * exp(-pow((r - .50) / .20, 2)) * .16 * (1 - band); g = lerp(g, float3(.05, .003, .008), saturate(max(dial, scale_)) * .9);
            float3 metal = float3(.012, .004, .007) + float3(.07, .026, .030) * dif * dif + float3(1, .80, .78) * pow(saturate(dot(nn, H)), 90) * .30 + float3(1, .10, .08) * pow(1 - saturate(nn.z), 1.6) * .85;     // black, polished, edges catching the red around them
            float hollow = smoothstep(.235, .20, r) * (1 - m); metal = lerp(metal, float3(.006, .001, .002), hollow); g = lerp(g, metal, ink);
            float ge = .165 * ease((m - .72) / .28), gm = smoothstep(ge + w1, ge - w1, r) * step(.001, ge); g = lerp(g, float3(.95, .060, .055) * (.55 + .70 * dif) + pow(saturate(dot(nn, H)), 24) * .5, gm);
            g *= 1 + .18 * a.w; g += float3(1, .25, .18) * front * 1.4; k = lerp(k, g, red);
        }
        k *= lerp(1, .12, smoothstep(.93, 1.0, r)); k += glow * exp(-pow((r - .985) / .020, 2)) * .55 * lit;                                        // the seat the dome is held in
        k += lerp(CYAN, float3(1.3, .35, .28), a.z) * b.y * exp(-r * r * 3.2) * .8;
    }
    else
    {   // the ball around it: dark, glossy, with a few fine lines cut into it
        k = lerp(float3(.008, .030, .068), float3(.050, .006, .012), a.z) * (.5 + 1.6 * saturate(dot(n, L))); float la = atan2(n.x, -n.y) / TAU; float ln = exp(-pow((n.z - .47) / .010, 2)) + .6 * exp(-pow((n.z - .20) / .008, 2)); float tick = smoothstep(.16, .08, abs(frac(la * 48) - .5)) * step(.30, n.z) * step(n.z, .40);
        k += glow * (ln * .55 + tick * .38) * lit; k += glow * .30 * exp(-(Z0 - n.z) / .07) * lit;
    }
    // the dome and the ball share one polished surface, and the room in it stays put while the eye turns under it
    float3 rf = reflect(ray, N); float fr = pow(1 - saturate(N.z), 3); float2 box = float2(dot(rf, normalize(float3(.80, -.60, 0))), dot(rf, normalize(float3(-.42, -.58, .70)))); float2 hl = float2((p.x + .36) * .88 + (p.y + .43) * -.47, (p.y + .43) * .88 + (p.x + .36) * .47);
    k += float3(1, .99, .98) * smoothstep(1.10, .80, length(hl / float2(.200, .070))) * .95 * lit; float2 h2 = float2(p.x - .34, p.y - .47); k += lerp(float3(.5, .8, 1), float3(1, .62, .58), a.z) * smoothstep(1.2, .2, length(h2 / float2(.11, .040))) * .30 * lit;
    float strip = smoothstep(.10, 0, abs(r0 - .90)) * smoothstep(.15, .85, dot(normalize(p + 1e-4), normalize(float2(.45, .89)))); k += glow * strip * .42 * lit; k += lerp(glow, 1, .25) * fr * .75 * lit;
    if (mood.z > .5) k = lerp(k, float3(k.r, max(k.g, k.r * .64), k.b), a.z);
    float al = smoothstep(1 + w, 1 - w, r0) * col.a * saturate(.25 + a.x * 2) * b.z; return float4(k, .985) * al;
}
// The dark rim the cockpit's light sits on. a.x: which edge of the screen (0 top, 1 bottom, 2 left, 3 right)
float4 ps_shade(I i) : SV_Target { float u = a.x < .5 ? i.t.y : a.x < 1.5 ? 1 - i.t.y : a.x < 2.5 ? i.t.x : 1 - i.t.x; float k = 1 - u; k = k * k * (3 - 2 * k) * col.a; return float4(col.rgb * k, k); }

// The world outside the visor: clear enough to work through in the middle, dark toward the rim, so light reads as light. a: centre, rim
float4 ps_visor(I i) : SV_Target { float2 p = (i.t * 2 - 1) * float2(1, .96); float d = length(p); float k = lerp(a.x, a.y, smoothstep(.22, 1.12, d)) * col.a; float3 t = col.rgb * (1 - .6 * smoothstep(.3, 1.1, d)); return float4(t * k, k); }

// A reading in cells of light. a: value, cells, presence     b: w, h
float4 ps_meter(I i) : SV_Target
{
    float x = i.t.x * a.y, f = abs(frac(x) - .5), w = max(fwidth(x), .001); float cell = smoothstep(.39 + w * .5, .39 - w * .5, f) * smoothstep(.5, .5 - 2 / b.y, abs(i.t.y - .5)); float lit = step(floor(x) + .5, a.x * a.y); float tip = exp(-abs(i.t.x - a.x) * 16) * lit;
    float3 k = lerp(col.rgb * .55, lerp(col.rgb, ICE, .35 + .5 * tip) * (1 + tip * .5), lit); float al = cell * lerp(.30, 1, lit) * a.z * col.a; return float4(k * al, al);
}

// Holograms: faces of thin light with bright edges, so the far side shows through.  a: 0 box / 1 floor grid, fill or columns, rows
float4 ps_holo(I i) : SV_Target
{
    float2 fw = max(fwidth(i.t), 1e-4);
    if (a.x > .5) { float2 g = i.t * a.yz, gw = max(fwidth(g), 1e-4); float2 d = abs(frac(g - .5) - .5) / gw; float l = saturate(1.2 - min(d.x, d.y)); float2 c = abs(i.t - .5) * 2; float fade = 1 - .6 * ease(max(c.x, c.y)); float al = (l * .60 + .07) * fade * col.a; return float4(lerp(col.rgb, ICE, .15) * al, al); }
    float2 d = min(i.t, 1 - i.t) / fw; float e = saturate(1.5 - min(d.x, d.y)); float3 n = normalize(i.n); float up = saturate(-n.y), lit = .55 + .45 * abs(n.z) + .5 * up; float rise = lerp(.35, 1, i.t.y); if (up > .5) rise = 1.15;
    float scan = .86 + .14 * step(.5, frac(i.h.y * .25)); float f = a.y * rise * scan; float al = saturate(f + e * .85) * col.a; float3 k = col.rgb * f * lit + lerp(col.rgb, ICE, .50) * e * .95; return float4(k * col.a, al);
}

// A streak of light across the eye. a: core thickness 0..1, skew
float4 ps_flare(I i) : SV_Target { float2 p = i.t * 2 - 1; p.y += p.x * p.x * a.y; float x = abs(p.x), th = a.x * pow(saturate(1 - x), 1.6) + .001; float g = exp(-p.y * p.y / (th * th)) * saturate(1 - x), h = exp(-p.y * p.y / (th * th * .05)) * saturate(1 - x * 1.15); float3 k = col.rgb * g * .55 + lerp(col.rgb, 1, .7) * h; return float4(k * col.a, saturate(g * .5 + h) * col.a); }

// The voice: every bar is a moment of real sound, newest at the bottom, rising up both sides as it ages.
// a: inner radius, reach, owner(1)/JARVIS(0), presence    b.x: size
float4 ps_voice(I i) : SV_Target
{
    float2 p = (i.t - .5) * b.x; float r = length(p), th = atan2(p.x, p.y); float N = 96; float s = (th / TAU + .5) * N * 2 / 2; float id = floor(s), fr = abs(frac(s) - .5); float age = abs(id + .5 - N * .5);
    int n = (int)min(95, age * 1.9); float lv = hist[n / 4][n % 4]; float len = 1.5 + lv * a.y; float w = max(fwidth(r), .6);
    float arc = TAU * r / N; float bar = smoothstep(1.25 + w * .5, 1.25 - w * .5, fr * arc) * smoothstep(a.x - w, a.x, r) * smoothstep(a.x + len + w, a.x + len, r); float fade = 1 - age / (N * .5);
    float3 k = lerp(ICE, accent(), .25 + .6 * a.z); float al = bar * (.20 + .80 * fade) * a.w; return float4(k * al * (1 + lv * .7), al);
}

// ---- Lens: bloom and the final write -----------------------------------------------------------------------------------
struct P { float4 h : SV_Position; float2 t : T; };
P vs_full(uint i : SV_VertexID) { P o; o.t = float2(i == 1 ? 2 : 0, i == 2 ? 2 : 0); o.h = float4(o.t.x * 2 - 1, 1 - o.t.y * 2, 0, 1); return o; }
float4 ps_bright(P i) : SV_Target { float4 x = tex.Sample(lin, i.t); float m = max(x.r, max(x.g, x.b)); return float4(x.rgb * saturate((m - .72) / .5), 0); }
float4 ps_down(P i) : SV_Target { float2 d = b.xy; float4 s = tex.Sample(lin, i.t) * 4; s += tex.Sample(lin, i.t + d * float2(-1, -1)) + tex.Sample(lin, i.t + d * float2(1, -1)) + tex.Sample(lin, i.t + d * float2(-1, 1)) + tex.Sample(lin, i.t + d); return s / 8; }
float4 ps_up(P i) : SV_Target { float2 d = b.xy; float4 s = 0; [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++) s += tex.Sample(lin, i.t + d * float2(x, y)) * (2 - abs(x)) * (2 - abs(y)); return s / 16 * a.x; }
float4 ps_final(P i) : SV_Target
{
    float4 x = tex.Load(int3(i.h.xy, 0)); float3 g = tex2.Sample(lin, i.t).rgb; x.rgb += g * a.x; float3 over_ = max(x.rgb - .82, 0); x.rgb = min(x.rgb, .82) + .18 * (1 - exp(-over_ / .18));
    float dither = (hash(i.h.xy + frac(scr.z)) - .5) / 255; x.rgb += dither * step(.004, x.a); x.a = saturate(x.a); return x;
}

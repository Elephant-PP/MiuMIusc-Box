// The stage as a place: still water under a night sky. Nothing in it shines on its own account.
// Every light belongs to someone who is playing, and the water repeats all of it.
//
// World units: a note block is one unit wide, y is up, z points away from the audience, and the water lies at y = 0.
// The lens never tilts, so everything upright stays upright on screen and the horizon keeps its height.

cbuffer Scene : register(b0)
{
    float4 Eye;        // x, height above the water, z, height of the horizon on screen
    float4 Lens;       // focal length across, focal length up, width / height, number of performers
    float4 Clock;      // seconds, loudness, last strong beat fading from 1, number of hits
    float4 Look;       // 0 blocks 1 dolls 2 orchestra 3 piano, daylight, size of a pixel in screen units, arrival
    float4 Air[32];    // colour and strength of the music across the sky, from left to right
    float4 Panels[8];  // glass bars in pixels: left, top, width, height
    float4 Sheen[2];   // opacity of each bar
    float4 Glass;      // number of bars, strength of the lens, size of a dip in pixels, exposure
    float4 Words;      // what is written on the open scene, in dips: left, top, width, height
    float4 Quiet;      // how far the scene steps back behind it, and how many dips that takes to fade
};

cbuffer Step : register(b1)
{
    float4 Target;     // width and height of what is being drawn into, and their inverses
    float4 Option;     // x: -1 while drawing the reflection, y: share of the particles
};

struct Performer
{
    float3 Place; float Size;
    float Stretch, Turn, Lean, Layer;
    float3 Ink; float Light;
    float Shown, Age, Seed, Foot;
};

struct Note { float3 Place; float Width; float3 Ink; float Length; float Heat, Seed, Turn, Kind; };
struct Hit { float3 Place; float Age; float3 Ink; float Power; float Seed, Layer, Pitch, Size; };

StructuredBuffer<Performer> Cast : register(t0);
StructuredBuffer<Note> Notes : register(t1);
StructuredBuffer<Hit> Hits : register(t2);
Texture2DArray Pictures : register(t3);
Texture2D Sky : register(t4);
Texture2D Mirror : register(t5);
Texture2D Source : register(t6);
Texture2D Bloom : register(t7);
Texture2DArray Marks : register(t8);
Texture2D Haze : register(t9);
Texture2D Past : register(t10);

SamplerState Smooth : register(s0);
SamplerState Tiled : register(s1);
SamplerState Fine : register(s2);

static const float Pi = 3.14159265;
static const float Near = .5, Far = 200;
static const float SkyWide = 1.25, SkyTall = 1.35, Nod = .30;

// ---------------------------------------------------------------- helpers

float Hash(float2 p)
{
    float3 q = frac(float3(p.xyx) * float3(.1031, .1030, .0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float2 Hash2(float2 p)
{
    float3 q = frac(float3(p.xyx) * float3(.1031, .1030, .0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.xx + q.yz) * q.zy);
}

float3 Hash3(float p)
{
    float3 q = frac(p * float3(.1031, .1030, .0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.xxy + q.yzz) * q.zyx);
}

float Noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3 - 2 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + 1), f.x), f.y);
}

float Clouds(float2 p)
{
    float sum = 0, size = .5;
    for (int i = 0; i < 4; i++)
    {
        sum += Noise(p) * size;
        p = mul(p, float2x2(1.6, 1.2, -1.2, 1.6)) + 9.7;
        size *= .5;
    }
    return sum / .9375;
}

float4 Project(float3 p)
{
    float depth = p.z - Eye.z;
    return float4((p.x - Eye.x) * Lens.x, (p.y - Eye.y) * Lens.y + Eye.w * depth,
        (depth - Near) * Far / (Far - Near), depth);
}

float2 Rotate(float2 p, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return float2(p.x * c - p.y * s, p.x * s + p.y * c);
}

static const float2 Corners[6] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(0, 1), float2(1, 0), float2(1, 1) };

// Square pixels stay square and sharp at any size, with one soft pixel along their seams.
float4 Block(Texture2DArray pictures, float2 uv, float layer, float size)
{
    float2 p = uv * size, seam = floor(p + .5), width = max(fwidth(p), 1e-4);
    p = seam + clamp((p - seam) / width, -.5, .5);
    return pictures.SampleLevel(Smooth, float3(p / size, layer), 0);
}

float3 Linear(float3 c) { return c * c * (c * .305306011 + .682171111) + c * .012522878; }

// Light adds up at night. By day it cannot outshine the sky, so it tints it.
float4 Gleam(float3 light)
{
    if (Look.y < .5) return float4(light, 0);
    float peak = max(light.r, max(light.g, light.b)), cover = 1 - exp(-peak * 1.5);
    return float4(light / max(peak, 1e-4) * cover * 1.05, cover * .92);
}

float3 Shine(float3 color, float3 light)
{
    float4 gleam = Gleam(light);
    return color * (1 - gleam.a) + gleam.rgb;
}

float3 Hour(float3 night, float3 day) { return lerp(night, day, Look.y); }

float4 AirAt(float x)
{
    float at = saturate(x / SkyWide * .5 + .5) * 31;
    int left = min((int)at, 30);
    return lerp(Air[left], Air[left + 1], smoothstep(0, 1, at - left));
}

struct Screen { float4 Place : SV_Position; float2 At : TEXCOORD0; };

Screen FillVS(uint id : SV_VertexID)
{
    Screen o;
    o.At = float2((id << 1) & 2, id & 2);
    o.Place = float4(o.At * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

// ---------------------------------------------------------------- sky

// Curtains hang along the ridges of a slowly folding field. Seen from below, height smears them into rays.
float Curtain(float2 p, float time)
{
    float2 fold = float2(Noise(p * .8 + float2(time * .06, 3.1)), Noise(p * .8 + float2(8.3, -time * .05)));
    float2 q = p + (fold - .5) * 1.9;
    float ridge = 1 - abs(Noise(q * 1.15 + float2(time * .035, 0)) * 2 - 1);
    float fine = Noise(q * 7.5 + float2(time * .22, 5));
    return pow(saturate(ridge), 11) * (.45 + .85 * fine);
}

float3 SkyPS_(float2 s)
{
    float time = Clock.x;
    float4 air = AirAt(s.x);
    float high = saturate(s.y / 1.16);
    float3 color = lerp(float3(.0105, .0190, .0400), float3(.0018, .0028, .0088), pow(high, .55));
    color += float3(.012, .024, .042) * exp(-s.y * 8);
    if (Look.y > .5)
    {
        // The first minutes of the morning: gold on the water, rose above it, then blue that is still deep.
        color = lerp(float3(1.10, .62, .34), float3(.92, .46, .50), smoothstep(0, .20, s.y));
        color = lerp(color, float3(.36, .36, .74), smoothstep(.12, .56, s.y));
        color = lerp(color, float3(.055, .15, .50), smoothstep(.40, 1.25, s.y));
        float2 far = float2(s.x * Lens.z, 1) / (s.y + .16);
        float cloud = smoothstep(.46, .86, Clouds(far * float2(.55, 1.5) + float2(time * .008, 3))) * (Look.x < .5 ? 0 : .8);
        // The sun is low, so it lights them from below.
        color = lerp(color, lerp(float3(1.25, .62, .42), float3(.80, .56, .74), smoothstep(.05, .75, s.y)), cloud * smoothstep(.0, .22, s.y));
    }
    // The Milky Way crosses behind everything.
    float2 band = Rotate(float2(s.x * Lens.z - .35, s.y - .62), .52);
    float dust = Clouds(band * float2(2.1, 5) + 3.7), river = exp(-band.y * band.y * 13);
    color += river * (dust * dust * float3(.020, .022, .040) + pow(saturate(dust), 5) * float3(.05, .038, .042)) * (1 - Look.y);

    float3 dir = normalize(float3(s.x * Lens.z * .62, s.y * .72 + .1, 1));
    float grain = Hash(s * 917.3 + frac(time) * 7);
    float3 light = 0;
    const int steps = 30;
    for (int i = 0; i < steps; i++)
    {
        float f = (i + grain) / steps, height = 1 + f * f * 1.35;
        float sheet = Curtain(dir.xz / dir.y * height * .62 + float2(4.2, 1.7), time);
        // Low light has the colour of the music. High up it turns violet and thins out.
        float3 calm = lerp(float3(.03, .26, .19), float3(.12, .05, .30), saturate(f * 1.4));
        float3 tint = lerp(air.rgb, air.rgb * .35 + float3(.16, .06, .42) * dot(air.rgb, .5), saturate(f * 1.25));
        light += sheet * exp(-f * 2.4) * (calm * .30 * (1 - Look.y) + tint * tint * air.w * (Look.x == 1 ? .75 : 1.7));
    }
    color = Shine(color, light / steps * 3.0 * smoothstep(.02, .42, s.y) * (1 - .35 * high) * (1 + .35 * Clock.z));
    // What sounds now also warms the air above the water.
    return Shine(color, air.rgb * air.rgb * air.w * (exp(-s.y * 4.2) * .06 + exp(-s.y * 17) * .09));
}

float4 SkyPS(Screen i) : SV_Target
{
    return float4(SkyPS_(float2((i.At.x * 2 - 1) * SkyWide, (1 - i.At.y) * SkyTall)), 1);
}

float3 Stars(float2 s, float blur)
{
    float3 sum = 0;
    float2 p = float2(s.x * Lens.z, s.y);
    float pixel = Look.z * blur;
    for (int layer = 0; layer < 3; layer++)
    {
        float scale = layer == 0 ? 11 : layer == 1 ? 26 : 52;
        float2 grid = p * scale, cell = floor(grid);
        float2 pick = Hash2(cell + layer * 71.3);
        if (pick.x > (layer == 0 ? .30 : .34)) continue;
        float2 spot = frac(grid) - .5 - (Hash2(cell + 19.1 + layer) - .5) * .7;
        float bright = pow(pick.y, 7) * (layer == 0 ? 2.4 : layer == 1 ? .8 : .34);
        float size = max((layer == 0 ? .00135 : .0010) * (1 + pick.y), pixel * .75) * scale;
        float shape = Look.x < .5
            ? saturate((size * 1.5 - max(abs(spot.x), abs(spot.y))) / (pixel * scale) + .5)
            : exp(-dot(spot, spot) / (size * size));
        float twinkle = .72 + .28 * sin(Clock.x * (1.2 + pick.x * 9) + pick.y * 60);
        sum += shape * bright * twinkle * lerp(float3(.62, .78, 1.25), float3(1.2, .95, .72), pick.x * 2.4);
    }
    return sum * smoothstep(0, .16, s.y) * (1 - Look.y);
}

// The far shore. Blocks have a land of blocks, the dolls have mountains in the mist.
float2 Land(float2 s, out float3 tone)
{
    float x = s.x * Lens.z;
    tone = 0;
    if (Look.x < .5)
    {
        const float cell = .0105;
        float2 at = float2(x, s.y) / cell, id = floor(at);
        float back = floor(3 + 9 * Noise(float2(id.x * .045 + 40, 2)) * Noise(float2(id.x * .021, 9)) + 3 * Noise(float2(id.x * .16, 1)));
        float front = floor(1 + 7 * pow(Noise(float2(id.x * .035 + 11, 7)), 2) + 1.6 * Noise(float2(id.x * .22, 5)));
        // A few trees, each a crown on a trunk.
        float plot = floor(id.x / 9), stem = plot * 9 + 3 + floor(Hash(float2(plot, 8)) * 4), ground = floor(1 + 7 * pow(Noise(float2(stem * .035 + 11, 7)), 2) + 1.6 * Noise(float2(stem * .22, 5)));
        bool tree = Hash(float2(plot, 3)) > .5 && ground > 1;
        float2 crown = id - float2(stem, ground + 4);
        bool leaves = tree && ((abs(crown.x) <= 2 && crown.y >= -1 && crown.y <= 0) || (abs(crown.x) <= 1 && crown.y >= 1 && crown.y <= 2));
        bool trunk = tree && abs(crown.x) < .5 && id.y >= ground && crown.y < 0;
        float near = id.y < front || leaves || trunk ? 1 : 0, far = id.y < back ? 1 : 0;
        return float2(near, far);
    }
    float far = .055 + .20 * pow(Clouds(float2(x * .85 + 5, 1)), 2) * (1 - .55 * exp(-x * x * 3));
    float near = .008 + .15 * pow(Clouds(float2(x * 1.6 + 21, 4)), 2.2) * smoothstep(.12, .95, abs(x));
    float edge = Look.z * 1.2;
    return float2(smoothstep(edge, -edge, s.y - near), smoothstep(edge, -edge, s.y - far));
}

float3 Heaven(float2 s, float blur)
{
    float3 color = Sky.SampleLevel(Smooth, float2(s.x / SkyWide * .5 + .5, 1 - s.y / SkyTall), 0).rgb;
    float x = s.x * Lens.z;
    float4 air = AirAt(s.x);
    float3 stars = Stars(s, blur);
    float covered = 0;
    if (Look.x < .5)
    {
        // The picture of the game keeps a faint glow around the eight pixels that are the moon itself.
        float2 p = Rotate(float2(x, s.y - .56), -.10) / .40;
        float2 side = abs(p);
        float across = max(side.x, side.y), edge = fwidth(across);
        covered = saturate((.5 - across) / edge + .5);
        float3 face = pow(Linear(Block(Marks, clamp(p, -.499, .499) * float2(.25, -.25) + .5, 0, 32).rgb), .62);
        float ring = length(max(side - .5, 0));
        if (Look.y > .5)
        {
            // The sun of the game is square too. Its clouds are slabs that drift across.
            color += float3(1.0, .56, .24) * (exp(-ring * 1.9) * .34 + exp(-ring * 6) * .40) * (1 - covered);
            color = lerp(color, float3(3.4, 2.5, 1.5), covered);
            float2 roof = float2(x, 1) / (s.y + .12) * 13 + float2(Clock.x * .18, 0), slab = floor(roof);
            float cloud = step(.63, Noise(slab * float2(.24, .55) + 11)) * smoothstep(.16, .42, s.y);
            color = lerp(color, lerp(float3(1.30, .70, .50), float3(.86, .66, .86), smoothstep(.2, .9, s.y)), cloud * .62);
        }
        else
        {
            color = lerp(color, face * float3(.78, .90, 1.12) * .80, covered);
            color += float3(.12, .19, .34) * (exp(-ring * 2.2) * .20 + exp(-ring * 7) * .16) * (1 - covered);
        }
    }
    else if (Look.x < 1.5)
    {
        float2 p = float2(x, s.y - .54) / .37;
        float r = length(p), edge = fwidth(r) + .004;
        float disc = smoothstep(edge, -edge, r - 1);
        float seas = Clouds(p * 1.5 + 5.2) * .7 + Clouds(p * 4.1) * .3;
        float limb = sqrt(saturate(1 - r * r));
        float3 face = lerp(float3(1.0, .62, .40), float3(1.0, .88, .70), smoothstep(.32, .62, seas)) * (.62 + .38 * limb);
        color = lerp(color, Hour(face * face * .78, float3(3.2, 2.1, 1.2)), disc);
        color += Hour(float3(.62, .30, .20) * .26, float3(1.0, .44, .20) * .46) * exp(-max(r - 1, 0) * 2.6) * (1 - disc);
        covered = disc;
    }
    color += stars * (1 - covered) * (blur > 1.5 ? .22 : 1);

    float3 tone;
    float2 land = Land(s, tone);
    float3 mist = Hour(float3(.016, .030, .050), float3(1.05, .62, .42)) + air.rgb * air.w * .05;
    color = lerp(color, Hour(float3(.0075, .0125, .0220) + mist * .55, float3(.52, .32, .46)), land.y);
    color = lerp(color, Hour(float3(.0012, .0020, .0036) + mist * .10, float3(.115, .105, .21)), land.x);
    // Mist lies on the water.
    float bank = exp(-s.y * 30) * (.55 + .45 * Noise(float2(x * 2.2 + Clock.x * .02, 4)));
    return Look.y > .5 ? lerp(color, mist, saturate(bank * .9)) : color + mist * bank * 1.25;
}

// ---------------------------------------------------------------- water

float4 HallPS(Screen i) : SV_Target
{
    float2 at = float2(i.At.x * 2 - 1, 1 - i.At.y * 2);
    float rise = at.y - Eye.w;
    if (rise >= 0) return float4(Heaven(float2(at.x, rise), 1), 1);

    float time = Clock.x;
    float depth = Eye.y * Lens.y / max(-rise, 1e-4);
    float2 p = float2(Eye.x + at.x * depth / Lens.x, Eye.z + depth);
    float close = saturate(9 / depth), pixel = Look.z * depth / Lens.y;

    // A breath of wind. Small waves fade out before they get finer than the pixels.
    float2 wave = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float scale = k == 0 ? .55 : k == 1 ? 1.4 : k == 2 ? 3.4 : 8;
        float2 q = p * float2(scale, scale * 1.7) + float2(time * (.16 + k * .10), -time * (.11 + k * .07)) + k * 17.3;
        float here = Noise(q), size = (k == 0 ? .0085 : k == 1 ? .0060 : k == 2 ? .0036 : .0016) * saturate(1.2 - pixel * scale * 5);
        wave += float2(Noise(q + float2(.35, 0)) - here, Noise(q + float2(0, .35)) - here) * size * 4;
    }

    float3 rings = 0;
    int struck = min((int)Clock.w, 20);
    [loop] for (int h = 0; h < struck; h++)
    {
        // Newest first, so a crowded stage lets go of its oldest rings.
        Hit hit = Hits[h];
        float2 to = p - hit.Place.xz;
        float r = length(to) + 1e-4, front = .22 + hit.Age * 2.7, fade = exp(-hit.Age * 1.15) * hit.Power * saturate((20 - h) * .16);
        float x = r - front;
        if (abs(x) > 1.7) continue;
        float packet = exp(-x * x * 4.6), ripple = sin(x * 15) * packet;
        wave += to / r * ripple * fade * .085 / (1 + front * .35);
        float crest = max(0, cos(x * 15)) * packet;
        rings += hit.Ink * hit.Ink * (crest * crest * crest * .9 + packet * .03) * fade * fade / (1 + front * .75);
    }

    float2 bend = wave * float2(.9, 2.4);
    float tilt = saturate(Eye.y / sqrt(depth * depth + Eye.y * Eye.y) + wave.y * 1.2);
    float shine = lerp(Look.y > .5 ? .74 : .46, 1, pow(1 - tilt, 5));

    float3 above = Heaven(float2(at.x + bend.x * .8, max(.0005, -rise + bend.y * 1.1)), 2.4);
    // Reflections get longer rather than wider, as on wet stone.
    float2 spot = i.At + bend * float2(.36, .62), reach = float2(0, .0030 + .0075 * close);
    float4 cast = 0;
    cast += Mirror.SampleLevel(Smooth, spot, 0) * .30;
    cast += (Mirror.SampleLevel(Smooth, spot + reach * .6, 0) + Mirror.SampleLevel(Smooth, spot - reach * .6, 0)) * .20;
    cast += (Mirror.SampleLevel(Smooth, spot + reach * 1.5, 0) + Mirror.SampleLevel(Smooth, spot - reach * 1.5, 0)) * .11;
    cast += (Mirror.SampleLevel(Smooth, spot + reach * 3, 0) + Mirror.SampleLevel(Smooth, spot - reach * 3, 0)) * .04;
    float3 color = (above * (1 - saturate(cast.a)) + cast.rgb) * shine;

    // Where a beam enters the water, the water glows.
    float3 pool = 0;
    [loop] for (int c = 0; c < (int)Lens.w; c++)
    {
        Performer who = Cast[c];
        float2 to = (p - who.Place.xz) / who.Size;
        float d = dot(to, to);
        pool += who.Ink * who.Ink * who.Light * who.Shown * (exp(-d * 7) * .70 + .035 / (.35 + d));
    }
    float sparkle = .7 + .6 * Noise(p * 5 + time * .3);
    color = Shine(color, pool * sparkle * .55 + rings * 1.5) + Hour(float3(.0008, .0022, .0040), float3(.004, .016, .040));
    // The far edge dissolves in the mist.
    float far = 1 - exp(-depth * .012);
    float4 air = AirAt(at.x);
    if (Look.y > .5) color = lerp(color, float3(1.05, .62, .42), far * far * .7);
    else color += (float3(.016, .030, .050) + air.rgb * air.w * .06) * far * far * .8;
    return float4(color, 1);
}

// ---------------------------------------------------------------- note blocks

struct Solid
{
    float4 Place : SV_Position;
    float3 World : TEXCOORD0;
    float3 Normal : TEXCOORD1;
    float3 Uv : TEXCOORD2;
    nointerpolation uint Who : TEXCOORD3;
};

void Face(uint id, out float3 at, out float3 normal, out float2 uv, out float side)
{
    uint face = id / 6;
    uv = Corners[id % 6];
    float2 c = uv - .5;
    side = face == 0 ? 0 : face == 5 ? 3 : face == 1 || face == 2 ? 1 : 2;
    if (face == 0) { normal = float3(0, 1, 0); at = float3(c.x, .5, -c.y); }
    else if (face == 1) { normal = float3(0, 0, -1); at = float3(c.x, -c.y, -.5); }
    else if (face == 2) { normal = float3(0, 0, 1); at = float3(-c.x, -c.y, .5); }
    else if (face == 3) { normal = float3(-1, 0, 0); at = float3(-.5, -c.y, -c.x); }
    else if (face == 4) { normal = float3(1, 0, 0); at = float3(.5, -c.y, c.x); }
    else { normal = float3(0, -1, 0); at = float3(c.x, -.5, c.y); }
}

Solid CubeVS(uint id : SV_VertexID, uint who : SV_InstanceID)
{
    Performer p = Cast[who];
    float3 at, normal;
    float2 uv;
    float side;
    Face(id, at, normal, uv, side);
    float wide = 1 / sqrt(max(p.Stretch, .2));
    at *= float3(wide, p.Stretch, wide);
    at.xz = Rotate(at.xz, p.Turn);
    normal.xz = Rotate(normal.xz, p.Turn);
    // Tipped towards the audience, so everyone sees where the notes land.
    at.yz = Rotate(at.yz, -Nod);
    normal.yz = Rotate(normal.yz, -Nod);
    at.xy = Rotate(at.xy, p.Lean);
    normal.xy = Rotate(normal.xy, p.Lean);
    Solid o;
    o.World = p.Place + at * p.Size;
    o.Normal = normal;
    o.Uv = float3(uv, p.Layer * 4 + side);
    o.Who = who;
    float3 seen = o.World;
    seen.y *= Option.x;
    // Whoever has yet to arrive must not cover what lies behind.
    o.Place = p.Shown > 0 ? Project(seen) : float4(0, 0, 0, 1);
    return o;
}

// Light that reaches a surface from everyone who plays.
float3 Shared(float3 at, float3 normal, uint self)
{
    float3 sum = 0;
    [loop] for (uint i = 0; i < (uint)Lens.w; i++)
    {
        if (i == self) continue;
        Performer other = Cast[i];
        float3 to = other.Place - at;
        float d = dot(to, to);
        sum += other.Ink * other.Light * other.Shown * saturate(dot(normal, to / sqrt(d)) * .7 + .3) / (.6 + d * .42);
    }
    return sum;
}

float4 CubePS(Solid i, bool front : SV_IsFrontFace) : SV_Target
{
    clip(i.World.y);
    Performer p = Cast[i.Who];
    float4 texel = Block(Pictures, i.Uv.xy, i.Uv.z, 16);
    clip(texel.a - .5);
    float3 albedo = Linear(texel.rgb / texel.a), n = normalize(i.Normal);
    float3 view = normalize(float3(Eye.x, Eye.y * Option.x, Eye.z) - float3(i.World.x, i.World.y, i.World.z));

    // Moonlight from behind the left shoulder, sky from above, and the water's answer from below.
    float key = saturate(dot(n, normalize(float3(-.72, .62, -.32))));
    float3 light = float3(.30, .38, .56) * key * key * 1.15 + float3(.030, .045, .085) * (n.y * .5 + .5) + float3(.018, .026, .042);
    if (Look.y > .5)
    {
        float sun = saturate(dot(n, normalize(float3(-.50, .68, -.54))));
        light = float3(1.25, .86, .58) * sun * 1.05 + float3(.34, .40, .70) * (n.y * .5 + .5) * .85 + float3(.30, .19, .16);
    }
    light += Shared(i.World, n, i.Who) * .9;
    // Its own beam falls on the top and spills down the sides.
    float own = p.Light * (n.y > .5 ? 1.7 : (.20 + .55 * saturate((i.World.y - p.Place.y) / p.Size + .5)) * (.72 + .5 * key));
    light += lerp(p.Ink, 1, .30) * own;
    float3 color = albedo * light;
    // Struck, the material itself glows, brightest along its edges.
    float2 rim = abs(i.Uv.xy - .5) * 2;
    float edge = smoothstep(.86, 1, max(rim.x, rim.y));
    float flash = p.Light * p.Light;
    color += albedo * p.Ink * flash * .55 + p.Ink * p.Ink * edge * flash * 1.1;
    float graze = pow(1 - saturate(abs(dot(n, view))), 4);
    color += (float3(.05, .075, .12) + p.Ink * p.Light * .5) * graze * .6;
    return float4(color * p.Shown, p.Shown);
}

// ---------------------------------------------------------------- beams

struct Ray { float4 Place : SV_Position; float2 At : TEXCOORD0; nointerpolation uint Who : TEXCOORD1; float Height : TEXCOORD2; };

Ray BeamVS(uint id : SV_VertexID, uint who : SV_InstanceID)
{
    Performer p = Cast[who];
    float2 c = Corners[id];
    float depth = p.Place.z - Eye.z, top = Eye.y + (1.15 - Eye.w) * depth / Lens.y;
    float3 at = float3(p.Place.x + (c.x * 2 - 1) * p.Size * 1.7, lerp(0, top, c.y), p.Place.z + p.Size * .55);
    Ray o;
    o.At = float2(c.x * 2 - 1, c.y);
    o.Who = who;
    o.Height = at.y;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 BeamPS(Ray i) : SV_Target
{
    Performer p = Cast[i.Who];
    // The moon is the light behind the dolls, so their own beams stay slender.
    float x = i.At.x * (Look.x == 1 ? 3.3 : 1.7);
    float core = exp(-x * x * 60), body = exp(-x * x * 13), air = exp(-abs(x) * 3.6) * (1 - abs(i.At.x));
    // Dust drifts upward through the light.
    float dust = .62 + .76 * Noise(float2(x * 3.2 + p.Seed * 31, i.Height * .55 - Clock.x * 1.1));
    float fine = .8 + .4 * Noise(float2(x * 9 + p.Seed * 17, i.Height * 1.7 - Clock.x * 2.3));
    // Each attack sends a pulse up to the sky.
    float up = i.Height - p.Place.y - p.Age * 13;
    float pulse = exp(-up * up * .16) * exp(-p.Age * 2.2);
    float power = p.Light * (.30 * body + .07 * air) * dust * fine + p.Light * core * .22 + pulse * (.8 * core + .30 * body);
    float top = smoothstep(1, .45, i.At.y);
    float3 deep = p.Ink * lerp(p.Ink, 1, .25 * core * p.Light);
    return Gleam(deep * power * p.Shown * (.25 + .75 * top) * (Look.x == 1 ? .66 : 1.15));
}

// ---------------------------------------------------------------- falling notes

struct Falling { float4 Place : SV_Position; float3 Normal : TEXCOORD0; float2 At : TEXCOORD1; nointerpolation uint Which : TEXCOORD2; float Height : TEXCOORD3; };

// Notes come out of the sky instead of being cut off by the edge of the screen.
float Descent(float height, float depth)
{
    float top = Eye.y + (1 - Eye.w) * depth / Lens.y;
    return smoothstep(1, .60, height / top);
}

Falling NoteVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Note n = Notes[which];
    float3 at, normal;
    float2 uv;
    float side;
    Face(id, at, normal, uv, side);
    at *= float3(n.Width, n.Length, n.Width);
    at.xz = Rotate(at.xz, n.Turn);
    normal.xz = Rotate(normal.xz, n.Turn);
    at += n.Place;
    Falling o;
    o.Normal = normal;
    o.At = uv;
    o.Which = which;
    o.Height = at.y;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 NotePS(Falling i) : SV_Target
{
    clip(i.Height);
    Note n = Notes[i.Which];
    float3 normal = normalize(i.Normal);
    float shade = normal.y > .5 ? 1.25 : normal.z < 0 ? .95 : .7;
    float2 rim = abs(i.At - .5) * 2;
    float edge = max(rim.x, rim.y);
    float3 color = n.Ink * lerp(n.Ink, 1, .12) * shade * n.Heat * (1.5 + 1.7 * smoothstep(.5, 1, edge));
    color += n.Heat * n.Heat * .10 * shade;
    return float4(color, 1) * Descent(i.Height, n.Place.z);
}

// ---------------------------------------------------------------- shards of a struck block

// Only so many of the particles take part. A splash on the water, with a negative pitch, has none.
float Among(uint instance, uint each, Hit hit) { return hit.Pitch >= 0 && instance % each < each * Option.y ? 1 : 0; }

struct Chip { float4 Place : SV_Position; float3 Normal : TEXCOORD0; nointerpolation float3 Uv : TEXCOORD1; nointerpolation float4 Glow : TEXCOORD2; float Height : TEXCOORD3; };

static const uint ShardsPerHit = 27;

Chip ShardVS(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    Hit hit = Hits[instance / ShardsPerHit];
    float seed = hit.Seed * 97 + instance % ShardsPerHit;
    float3 a = Hash3(seed * 3.17 + 1.3), b = Hash3(seed * 5.71 + 8.9);
    float life = .55 + b.x * .75, t = hit.Age, left = saturate(1 - t / life);
    float turn = a.x * 2 * Pi, push = (.5 + 1.5 * a.y) * (.45 + .75 * hit.Power);
    float3 speed = float3(cos(turn) * push, (1.7 + 3.0 * a.z) * (.5 + .6 * hit.Power), sin(turn) * push * .8);
    float3 at = hit.Place + float3(cos(turn), 0, sin(turn)) * .42 * hit.Size + float3(0, hit.Size * .5, 0);
    at += speed * t + float3(0, -4.4, 0) * t * t;
    // A shard that reaches the water skips once.
    if (at.y < 0) at.y = -at.y * .28;
    float3 corner, normal;
    float2 uv;
    float side;
    Face(id, corner, normal, uv, side);
    float size = (.026 + .040 * b.y * b.y) * hit.Size * smoothstep(0, .35, left) * (t < life ? 1 : 0) * Among(instance, ShardsPerHit, hit);
    corner.xy = Rotate(corner.xy, t * (b.z - .5) * 11 + b.x * 6);
    normal.xy = Rotate(normal.xy, t * (b.z - .5) * 11 + b.x * 6);
    corner.xz = Rotate(corner.xz, t * (b.y - .5) * 13);
    normal.xz = Rotate(normal.xz, t * (b.y - .5) * 13);
    at += corner * size;
    Chip o;
    o.Normal = normal;
    o.Uv = float3(floor(a.xy * 16) / 16 + 1 / 32., hit.Layer * 4 + (a.z > .5 ? 1 : 0));
    o.Glow = float4(hit.Ink, hit.Power * exp(-t * 3.2));
    o.Height = at.y;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 ShardPS(Chip i) : SV_Target
{
    clip(i.Height);
    float4 texel = Pictures.SampleLevel(Smooth, i.Uv, 0);
    float3 albedo = texel.a > .3 ? Linear(texel.rgb / texel.a) : i.Glow.rgb;
    float shade = .55 + .45 * saturate(dot(normalize(i.Normal), normalize(float3(-.4, .8, -.5))));
    return float4(albedo * shade * (.35 + i.Glow.w * 1.5) + i.Glow.rgb * i.Glow.w * 2.6, 1);
}

// ---------------------------------------------------------------- the game's own note, rising from the block

struct Card { float4 Place : SV_Position; float2 At : TEXCOORD0; nointerpolation float4 Ink : TEXCOORD1; float Height : TEXCOORD2; nointerpolation float2 Kind : TEXCOORD3; };

Card SignVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Hit hit = Hits[which];
    float2 c = Corners[id];
    float t = hit.Age, rise = 1.15 * (1 - exp(-t * 2.4)), size = .30 * hit.Size * smoothstep(0, .06, t) * smoothstep(1.25, .85, t) * (hit.Pitch >= 0 && Option.y > 0 ? 1 : 0);
    float3 at = hit.Place + float3((Hash(float2(hit.Seed, 4)) - .5) * .5, .62 + rise, -.2) * hit.Size;
    at.x += (c.x - .5) * size;
    at.y += (.5 - c.y) * size;
    // The game colours this note by its pitch, all the way round the wheel.
    float3 wheel = saturate(sin((hit.Pitch + float3(0, 1, 2) / 3) * 2 * Pi) * .65 + .35);
    float3 hue = lerp(Linear(wheel), 1, .10);
    Card o;
    o.At = c;
    o.Ink = float4(hue, hit.Power);
    o.Height = at.y;
    o.Kind = 0;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 SignPS(Card i) : SV_Target
{
    float cover = Block(Marks, i.At * .25, 1, 32).a;
    clip(cover - .02);
    return float4(i.Ink.rgb * cover * (1.1 + i.Ink.w), cover);
}

// ---------------------------------------------------------------- motes over the water

Card MoteVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    float3 a = Hash3(which * 7.31 + 2.7), b = Hash3(which * 3.13 + 41);
    float2 c = Corners[id] * 2 - 1;
    float time = Clock.x;
    float3 at = float3((a.x - .5) * 22 + sin(time * (.10 + b.x * .12) + a.y * 40) * 1.1,
        .12 + a.y * a.y * 3.6 + sin(time * (.22 + b.y * .2) + a.z * 30) * .22, 4 + a.z * 17);
    float blink = pow(.5 + .5 * sin(time * (.5 + b.z * .9) + b.x * 50), 3) * (which < 96 * Option.y ? 1 : 0);
    float size = .035 + .03 * b.y;
    float4 air = AirAt((at.x - Eye.x) * Lens.x / (at.z - Eye.z));
    Card o;
    o.At = c;
    o.Ink = float4(lerp(float3(.75, .95, .42), air.rgb, saturate(air.w * 1.5)), blink * (.5 + .9 * saturate(air.w)));
    o.Kind = 0;
    at.xy += c * size;
    o.Height = at.y;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 MotePS(Card i) : SV_Target
{
    clip(i.Height);
    float r = dot(i.At, i.At);
    return Gleam(i.Ink.rgb * i.Ink.w * (exp(-r * 9) * 1.6 + exp(-r * 2.4) * .16 * saturate(1 - r)));
}

// ---------------------------------------------------------------- dolls

Card DollVS(uint id : SV_VertexID, uint who : SV_InstanceID)
{
    Performer p = Cast[who];
    float2 c = Corners[id];
    // Pictures stand on their feet, so they stretch and sway from there.
    float2 at = float2((c.x - .5) / sqrt(max(p.Stretch, .2)), (1 - c.y) * p.Stretch) * p.Size;
    at = Rotate(at, p.Lean);
    float3 world = float3(p.Place.x + at.x, p.Place.y + at.y, p.Place.z);
    Card o;
    o.At = c;
    o.Ink = float4(p.Ink, p.Light);
    o.Height = world.y;
    o.Kind = float2(p.Layer, who);
    world.y *= Option.x;
    o.Place = p.Shown > 0 ? Project(world) : float4(0, 0, 0, 1);
    return o;
}

float4 DollPS(Card i) : SV_Target
{
    clip(i.Height);
    float4 texel = Pictures.Sample(Fine, float3(i.At, i.Kind.x));
    // The outermost pixels still hold some of the paper they were cut from.
    float cover = smoothstep(.45, .98, texel.a);
    clip(cover - .02);
    Performer p = Cast[(uint)(i.Kind.y + .5)];
    float3 albedo = Linear(saturate(texel.rgb / texel.a));
    // The moon stands behind them. It draws a line of light around the plush.
    float above = Pictures.SampleLevel(Fine, float3(i.At + float2(sign(p.Place.x) * .010, -.016), i.Kind.x), 1.5).a;
    float rim = saturate(1 - above) * saturate(1.15 - i.At.y);
    float low = saturate(i.At.y * 1.25 - .25);
    float3 light = Hour(float3(.17, .185, .29) * (1.1 - .45 * i.At.y), float3(.86, .74, .76) * (1.05 - .25 * i.At.y));
    light += Shared(float3(i.Place.xy * 0, 0) + p.Place + float3(0, p.Size * .5, 0), float3(0, 0, -1), (uint)i.Kind.y) * .35;
    light += lerp(p.Ink, 1, .60) * p.Light * (.52 + .34 * low);
    float3 color = albedo * light + (float3(.52, .36, .26) * .42 + p.Ink * p.Light * .9) * rim * (.25 + albedo);
    return float4(color, 1) * cover * p.Shown;
}

// A circle of light under each of them, wider and brighter while they play.
Card SealVS(uint id : SV_VertexID, uint who : SV_InstanceID)
{
    Performer p = Cast[who];
    float2 c = Corners[id] * 2 - 1;
    float tilt = .30 * saturate(p.Foot * .7), wide = p.Size * (.60 + .05 * p.Light);
    float3 world = float3(p.Place.x + c.x * wide, p.Foot - c.y * wide * tilt, p.Place.z + .02 - c.y * wide * .92);
    Card o;
    o.At = c;
    o.Ink = float4(p.Ink, p.Light);
    o.Height = 1;
    o.Kind = float2(p.Seed, p.Age);
    world.y *= Option.x;
    o.Place = Project(world);
    return o;
}

float Line(float distance, float width, float pixel) { return saturate((width - abs(distance)) / pixel + .5); }

float4 SealPS(Card i) : SV_Target
{
    float r = length(i.At), pixel = max(length(float2(ddx(r), ddy(r))), 1e-4), time = Clock.x;
    clip(1.0 - r);
    float angle = atan2(i.At.y, i.At.x) + time * .22 + i.Kind.x * 6;
    float ink = Line(r - .955, .012, pixel) + Line(r - .80, .008, pixel) * .8 + Line(r - .40, .008, pixel) * .7;
    // Letters nobody can read, between the two outer rings.
    const float letters = 28;
    float2 cell = float2(angle / (2 * Pi) * letters, (r - .805) / .145);
    float2 id = float2(floor(cell.x), 3), spot = frac(cell) ;
    if (cell.y > 0 && cell.y < 1)
    {
        float kind = Hash(id + 7);
        float2 q = abs(spot - .5);
        float mark = kind > .66 ? step(abs(q.x + q.y - .26), .07) : kind > .33 ? step(q.x, .06) * step(q.y, .3) + step(q.x, .22) * step(abs(q.y - .2), .06)
            : step(q.y, .06) * step(q.x, .26) + step(abs(q.x - .2), .05) * step(q.y, .28);
        ink += saturate(mark) * .75 * saturate(1.2 - pixel * 14);
    }
    // Two triangles turning against each other.
    [unroll] for (int k = 0; k < 2; k++)
    {
        float2 q = Rotate(i.At, (k == 0 ? -1 : 1) * time * .16 + i.Kind.x * 9 + k * Pi / 3);
        float side = max(dot(q, float2(0, -1)), max(dot(q, float2(.866, .5)), dot(q, float2(-.866, .5))));
        ink += Line(side - .40, .009, pixel) * .75;
    }
    float glow = exp(-abs(r - .9) * 9) * .22 + exp(-r * r * 4) * .30;
    float strike = exp(-abs(r - i.Kind.y * 2.4) * 9) * exp(-i.Kind.y * 2);
    float power = .22 + i.Ink.w * 1.7;
    return Gleam(i.Ink.rgb * (ink * power + glow * i.Ink.w * .8 + strike * .7));
}

// ---------------------------------------------------------------- bullets, as in the games these dolls come from

static const uint BulletsPerHit = 39;

Card BulletVS(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    Hit hit = Hits[instance / BulletsPerHit];
    // A loud note opens a large flower and a soft one a small one.
    float loud = saturate(hit.Power * 1.25 - .35);
    uint k = instance % BulletsPerHit, many = max(2, (uint)(BulletsPerHit * Option.y * lerp(.34, 1, loud)) & ~1u);
    float t = hit.Age, way = k % 2 == 0 ? 1 : -1, life = lerp(1.25, 1.9, loud);
    float angle = (k / (float)many + hit.Seed) * 2 * Pi + way * (.35 + .55 * (1 - exp(-t * 1.3)));
    float reach = (.42 + (way > 0 ? 2.1 : 1.4) * lerp(.55, 1.05, loud) * (1 - exp(-t * 1.35))) * hit.Size;
    float2 way2 = float2(cos(angle), sin(angle));
    float3 at = float3(hit.Place.xy + way2 * reach, hit.Place.z + .4 + .12 * way);
    float size = hit.Size * (way > 0 ? .080 : .058) * smoothstep(0, .10, t) * smoothstep(life, life - .7, t) * (.75 + .35 * hit.Power)
        * (k < many && hit.Pitch >= 0 && Option.y > 0 ? 1 : 0);
    float2 c = Corners[id] * 2 - 1;
    // They fly with their points ahead.
    float2 turned = Rotate(c * size * 1.6, angle - Pi / 2);
    at.xy += turned;
    Card o;
    o.At = c * 1.6;
    o.Ink = float4(hit.Ink, (.55 + .6 * hit.Power) * lerp(1, .45, t / life));
    o.Height = at.y;
    o.Kind = float2(hit.Layer, way);
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float Star(float2 p, float points, float inner)
{
    float slice = Pi / points, angle = abs(fmod(abs(atan2(p.x, p.y)) + slice, 2 * slice) - slice);
    float2 q = length(p) * float2(cos(angle), sin(angle)), a = float2(1, 0), b = inner * float2(cos(slice), sin(slice));
    float2 e = b - a, w = q - a;
    return (e.x * w.y - e.y * w.x) / length(e) * -1;
}

float4 BulletPS(Card i) : SV_Target
{
    clip(i.Height);
    float2 p = i.At;
    int kind = (int)(i.Kind.x + .5);
    // Below zero is inside. One unit is the radius of the bullet.
    float d = kind == 1 ? Star(p, 5, .48) : kind == 2 ? max(abs(p.x) - .52, abs(p.y) - .95)
        : kind == 3 ? length(float2(p.x * 1.9, p.y)) - 1 : kind == 4 ? abs(p.x) * 1.7 + abs(p.y) - 1.1
        : kind == 5 ? length(float2(p.x, p.y + .18 - sqrt(abs(p.x) + .001) * .78)) - .78
        : kind == 6 ? min(length(float2(abs(p.x) - .55, (p.y - .25) * 1.15)) - .55, length(float2(abs(p.x) - .38, (p.y + .45) * 1.2)) - .40)
        : length(p) - .92;
    float pixel = max(fwidth(d), 1e-3);
    float body = saturate(-d / pixel + .5), core = saturate((-d - .30) / (pixel + .12)), halo = exp(-max(d, 0) * 4.5) * saturate(1.6 - length(p));
    float3 color = i.Ink.rgb * i.Ink.rgb * (body * 1.5 + halo * .42) + core * lerp(i.Ink.rgb, 1, .72) * 1.05;
    return Gleam(color * i.Ink.w);
}

// Falling notes in the same hand: a white heart in a coloured shell.
Card RiceVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Note n = Notes[which];
    float2 c = Corners[id] * 2 - 1, half = float2(n.Width, n.Length + n.Width) * .5 + n.Width * 1.1;
    float3 at = n.Place + float3(c * half, 0);
    Card o;
    o.At = c * half / (n.Width * .5);
    o.Ink = float4(n.Ink, n.Heat * Descent(n.Place.y - n.Length * .5, n.Place.z));
    o.Height = at.y;
    o.Kind = float2(max(0, n.Length / n.Width), 0);
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 RicePS(Card i) : SV_Target
{
    clip(i.Height);
    float d = length(float2(i.At.x, max(abs(i.At.y) - i.Kind.x, 0))) - 1, pixel = max(fwidth(d), 1e-3);
    float body = saturate(-d / pixel + .5), core = smoothstep(.25, .62, -d), halo = exp(-max(d, 0) * 2.6) * saturate(1 - max(d, 0) / 2.2);
    float3 color = i.Ink.rgb * i.Ink.rgb * (body * 1.35 + halo * .5) + core * lerp(i.Ink.rgb, 1, .8) * .95;
    return Gleam(color * i.Ink.w * 1.25);
}

// ---------------------------------------------------------------- the gate in the lake

Card GateVS(uint id : SV_VertexID)
{
    float2 c = Corners[id];
    float3 at = float3((c.x - .5) * 11, (1 - c.y) * 6.6, 25);
    Card o;
    o.At = float2((c.x * 2 - 1) * 5.5, at.y);
    o.Ink = AirAt(-Eye.x * Lens.x / (25 - Eye.z));
    o.Height = at.y;
    o.Kind = 0;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 GatePS(Card i) : SV_Target
{
    float2 p = i.At;
    float x = abs(p.x), pixel = max(fwidth(p.y), fwidth(p.x)) * .8;
    float lift = .055 * x * x * .42;
    float centre = 2.30 - p.y * .045, thick = .235 - p.y * .012;
    float post = max(abs(x - centre) - thick, p.y - 5.0);
    float tie = max(abs(p.y - 3.95) - .155, x - 3.05);
    float strut = max(x - .17, abs(p.y - 4.55) - .5);
    float under = max(abs(p.y - 5.06 - lift) - .17, x - 3.55 - (p.y - 5) * .35);
    float roof = max(abs(p.y - 5.42 - lift * 1.15) - .20, x - 4.05 - (p.y - 5.2) * .55);
    float small = max(abs(x - 3.30) - .11, p.y - 1.55), rail = max(abs(p.y - 1.15) - .075, max(x - 3.62, 1.9 - x));
    float red = min(min(min(post, tie), min(strut, under)), min(small, rail)), d = min(red, roof);
    float cover = saturate(-d / pixel + .5);
    clip(cover - .004);
    // Round posts and flat boards, lit by the moon behind them and by the music in front.
    float turn = red == post ? (x - centre) / thick * (p.x < 0 ? -1 : 1) : red == small ? (x - 3.3) / .11 : 0;
    float rim = pow(abs(turn), 3) * .8 + smoothstep(.10, 0, -d) * .35;
    float3 paint = roof < red ? float3(.030, .026, .034) : float3(.62, .055, .022);
    float3 light = Hour(float3(.20, .20, .27), float3(.80, .56, .56)) * (.55 + .45 * saturate(1 - p.y / 6)) + i.Ink.rgb * i.Ink.w * Hour(.22, .10).x;
    float3 color = paint * light * (1 - .45 * turn * turn) + float3(.75, .42, .26) * rim * .20;
    // It stands far out, where the mist has begun.
    color = lerp(color, Hour(float3(.030, .034, .055) + i.Ink.rgb * i.Ink.w * .03, float3(1.05, .60, .42)), .30 + .38 * exp(-p.y * 1.4));
    return float4(color * cover, cover);
}

// ---------------------------------------------------------------- petals

Card PetalVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    float3 a = Hash3(which * 5.77 + 3.1), b = Hash3(which * 9.13 + 17);
    float2 c = Corners[id] * 2 - 1;
    float time = Clock.x, speed = .22 + .24 * b.x, fall = frac(a.y + time * speed / 7.5);
    float z = 6.2 + a.z * a.z * 15;
    float3 at = float3((frac(a.x + time * (.012 + .010 * b.y)) - .5) * (z * 1.25 + 3) + sin(time * (.5 + b.z) + a.x * 30) * .35, 6.4 - fall * 6.4, z);
    float tumble = time * (.7 + b.y * 1.3) + a.z * 40, size = .040 + .034 * b.z;
    float2 q = Rotate(c * float2(size * (.35 + .65 * abs(cos(tumble))), size), sin(tumble * .7) * 1.4 + a.y * 6);
    Card o;
    o.At = c;
    o.Height = at.y + q.y;
    float seen = smoothstep(0, .08, fall) * smoothstep(1, .97, fall) * (which < 108 * Option.y ? 1 : 0);
    float4 air = AirAt((at.x - Eye.x) * Lens.x / (at.z - Eye.z));
    o.Ink = float4(Hour(float3(.50, .27, .34), float3(1.10, .66, .74)) * (.55 + .45 * abs(sin(tumble))) + air.rgb * air.w * .35, seen);
    o.Kind = 0;
    at.xy += q;
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 PetalPS(Card i) : SV_Target
{
    clip(i.Height);
    float2 p = i.At;
    float notch = length(float2(p.x, p.y + 1.02)) - .30;
    float d = max(length(float2(p.x * (1.25 + .45 * p.y), p.y * .98)) - .95, -notch), pixel = max(fwidth(d), 1e-3);
    float cover = saturate(-d / pixel + .5) * i.Ink.w;
    clip(cover - .004);
    return float4(i.Ink.rgb * (.75 + .35 * p.y) * cover, cover);
}

// ---------------------------------------------------------------- the piano

// Its keys use the rows of the cast: Size is the width, Stretch the height, Layer 1 a black one, Turn how far it is down.
Card KeyVS(uint id : SV_VertexID, uint who : SV_InstanceID)
{
    Performer p = Cast[who];
    float2 c = Corners[id];
    float3 at = p.Place + float3((c.x - .5) * p.Size, (.5 - c.y) * p.Stretch, 0);
    Card o;
    o.At = c;
    o.Ink = float4(p.Ink, p.Light);
    o.Height = at.y;
    o.Kind = float2(p.Layer, who);
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float Slab(float2 p, float2 half, float radius)
{
    float2 e = abs(p) - half + radius;
    return length(max(e, 0)) + min(max(e.x, e.y), 0) - radius;
}

// 1 behind the title, 0 away from it. The place is given in dips.
float Behind(float2 place)
{
    float2 half = Words.zw * .5;
    return Quiet.x * (1 - smoothstep(0, max(Quiet.y, 1), Slab(place - Words.xy - half, half, 0)));
}

float4 KeyPS(Card i) : SV_Target
{
    clip(i.Height + .002);
    Performer p = Cast[(uint)(i.Kind.y + .5)];
    float2 size = float2(p.Size, p.Stretch), q = (i.At - .5) * size;
    float pixel = max(fwidth(q.x), 1e-5), y = i.At.y, x = i.At.x, down = p.Turn;
    bool black = p.Layer > .5;
    float gap = black ? 0 : .010, radius = black ? .020 : .026;
    // Only the corners towards the player are round.
    float d = Slab(float2(q.x, max(q.y, -size.y * .5 + radius + gap)), size * .5 - gap, radius);
    float cover = saturate(-d / pixel + .5);
    clip(cover - .01);
    float screen = (p.Place.x + q.x - Eye.x) * Lens.x / (p.Place.z - Eye.z);
    float4 air = AirAt(screen);
    float3 spill = air.rgb * air.w, own = p.Ink * p.Light, color;
    float edge = smoothstep(-.012, 0, d);
    if (black)
    {
        // Polished: nearly no colour of its own, only what it mirrors.
        float bevel = smoothstep(.36, .5, abs(x - .5)), lip = smoothstep(.90, .915, y) * (1 - down);
        float sheen = smoothstep(.30, .08, abs(x - .36)) * (1 - lip) * (.35 + .65 * (1 - y));
        color = float3(.0055, .0065, .0095) + float3(.030, .038, .060) * sheen * .55 + float3(.075, .090, .130) * lip * (.55 - .4 * bevel) + float3(.040, .050, .075) * bevel * .5;
        color += spill * (sheen * .16 + .012) * (1.2 - y);
        color += own * (.25 + 1.5 * exp(-y * 2.6) + edge * 1.3);
    }
    else
    {
        // Ivory under the moon, darker where the lid throws its shadow.
        float shade = lerp(.30, 1, smoothstep(0, .50, y)), front = smoothstep(.945 + .02 * down, .950 + .02 * down, y);
        color = float3(.235, .262, .330) * shade * (1 - .10 * down);
        color = lerp(color, float3(.120, .138, .185), front);
        color *= Hour(1, float3(3.0, 2.45, 1.95));
        color += float3(.24, .27, .34) * smoothstep(.006, 0, abs(y - .947 - .02 * down)) * .45;
        color *= lerp(Hour(.90, .62).x, 1, smoothstep(0, Hour(.10, .16).x, min(x, 1 - x)));
        color += spill * .055 * (1.25 - y) + spill * color * .8;
        color = lerp(color, color * .35, saturate(p.Light) * .8) + own * (.34 + 1.5 * exp(-y * 2.3) + edge * .8);
    }
    return float4(color * cover, cover) * p.Shown;
}

// Bars of light. Kind 1 is a line that marks a beat or a bar.
Card BarVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Note n = Notes[which];
    float2 c = Corners[id] * 2 - 1, body = float2(n.Width, n.Length) * .5, half = body + (n.Kind > .5 ? .01 : .30);
    float3 at = n.Place + float3(c * half, 0);
    Card o;
    o.At = c * half;
    o.Ink = float4(n.Ink, n.Heat);
    o.Height = at.y;
    o.Kind = float2(which, 0);
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 BarPS(Card i) : SV_Target
{
    clip(i.Height);
    Note n = Notes[(uint)(i.Kind.x + .5)];
    float2 p = i.At, half = float2(n.Width, n.Length) * .5;
    float pixel = max(fwidth(p.x), 1e-5);
    if (n.Kind > .5)
        return Gleam(i.Ink.rgb * i.Ink.w * saturate((half.y - abs(p.y)) / pixel + .5) * smoothstep(half.x, half.x * .55, abs(p.x)));
    float radius = min(half.x, half.y) * .62, d = Slab(p, half, radius);
    float body = saturate(-d / pixel + .5), rim = body * smoothstep(-.034, -.004, d);
    float along = saturate((p.y + half.y) / max(n.Length, 1e-3)), heat = i.Ink.w * smoothstep(1, .74, i.Height / (Eye.y + (1 - Eye.w) * n.Place.z / Lens.y));
    float halo = exp(-max(d, 0) * 13) * saturate(1 - max(d, 0) / .28) * (1 - body);
    float3 deep = i.Ink.rgb * i.Ink.rgb;
    if (Look.y > .5)
    {
        // Against a bright sky they are coloured glass: clear in the middle, full along the rim.
        float3 glass = lerp(deep, i.Ink.rgb, .55) * (.80 + .45 * pow(1 - along, 2)) + i.Ink.rgb * rim * .55 + smoothstep(.55, 0, abs(p.x / half.x)) * .06;
        float seen = body * saturate(heat * 1.5) * lerp(.86, 1, rim);
        float4 around = Gleam(deep * halo * heat * .5);
        return float4(glass * seen, seen) + around * (1 - seen);
    }
    // Glass lit from inside, hottest at the end that will strike.
    float3 color = lerp(deep, i.Ink.rgb, .45) * body * (.42 + .75 * pow(1 - along, 2)) + i.Ink.rgb * rim * .95 + deep * halo * .55;
    color += body * smoothstep(.55, 0, abs(p.x / half.x)) * .10;
    // Far notes come out of the dark.
    float cover = body * .80;
    return float4(color * heat * 1.25, cover * saturate(heat * 1.6));
}

// The moment a hammer meets its string: a star, a streak and a column of light.
Card FlareVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Hit hit = Hits[which];
    float2 c = Corners[id] * 2 - 1, half = float2(9, 7) * hit.Size * (hit.Pitch >= 0 ? 1 : 0);
    float3 at = hit.Place + float3(c * half, 0);
    Card o;
    o.At = c * half / hit.Size;
    o.Ink = float4(hit.Ink, hit.Power);
    o.Height = at.y;
    o.Kind = float2(hit.Age, hit.Seed);
    at.y *= Option.x;
    o.Place = Project(at);
    return o;
}

float4 FlarePS(Card i) : SV_Target
{
    clip(i.Height);
    float2 p = i.At;
    float t = i.Kind.x, burst = exp(-t * 7), rest = exp(-t * 2.2), r = length(p);
    float star = exp(-r * r * 4.5) * 1.1 + exp(-r * 1.7) * .22;
    float streak = exp(-abs(p.y) * 14) * exp(-abs(p.x) * .70);
    float column = exp(-p.x * p.x * 3.2) * smoothstep(-.2, .4, p.y) * exp(-max(p.y, 0) * .42);
    float ring = exp(-pow((r - t * 15) * 1.5, 2)) * exp(-t * 6);
    float fade = saturate(1.1 - length(p / float2(9, 7)));
    float3 deep = i.Ink.rgb * lerp(i.Ink.rgb, 1, .15);
    float3 color = deep * (star * (burst + rest * .25) + streak * burst * 1.1 + column * (burst * .7 + rest * .16) + ring * .35);
    color += exp(-r * r * 13) * burst * Hour(float3(1, .97, .92) * 1.3, i.Ink.rgb).rgb;
    return Gleam(color * i.Ink.w * fade * 1.25);
}

static const uint SparksPerHit = 39;

Card SparkVS(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    Hit hit = Hits[instance / SparksPerHit];
    float seed = hit.Seed * 91 + instance % SparksPerHit;
    float3 a = Hash3(seed * 3.31 + 2.1), b = Hash3(seed * 6.17 + 5.5);
    float life = .45 + b.x * .85, t = hit.Age, left = saturate(1 - t / life);
    float2 speed = float2((a.x - .5) * 1.9, .7 + 2.6 * a.y * a.y) * (.6 + .6 * hit.Power);
    float2 at = speed * t + float2(sin(t * 5 + b.y * 20) * .03, -1.55 * t * t), way = speed + float2(0, -3.1 * t);
    float pace = length(way), size = (.0055 + .0085 * b.z) * (.35 + .65 * left) * (t < life ? 1 : 0) * Among(instance, SparksPerHit, hit);
    float2 c = Corners[id] * 2 - 1, ahead = way / max(pace, 1e-3), side = float2(-ahead.y, ahead.x);
    float stretch = 1 + pace * 1.6;
    float3 world = hit.Place + float3(at + ahead * c.y * size * 2.5 * stretch + side * c.x * size * 2.5, 0);
    Card o;
    o.At = c * float2(1, 1);
    o.Ink = float4(hit.Ink, left * left * hit.Power);
    o.Height = world.y;
    o.Kind = 0;
    world.y *= Option.x;
    o.Place = Project(world);
    return o;
}

float4 SparkPS(Card i) : SV_Target
{
    clip(i.Height);
    float r = dot(i.At, i.At);
    return Gleam((i.Ink.rgb * exp(-r * 3.2) * 2.4 + exp(-r * 11) * Hour(1.8, 0)) * i.Ink.w * saturate(1 - r));
}

// ---------------------------------------------------------------- the orchestra: a poster that moves

// Nothing in it has light or depth. Every shape is one even colour, and positions are dips from the upper left corner.
// Air holds its inks instead: 0 paper, 1 the body of an instrument, 2 middle, radius and strength of the disc.
struct Print { float4 Place : SV_Position; float2 At : TEXCOORD0; nointerpolation uint Which : TEXCOORD1; nointerpolation float2 Kind : TEXCOORD2; };

float4 Sheet(float2 p) { return float4(p.x * Lens.x - 1, 1 - p.y * Lens.y, 0, 1); }
float Dip() { return 2 / (Lens.y * Target.y); }

// A box with one soft pixel along its edge, so that it glides instead of stepping.
float Box(float2 p, float2 low, float2 high)
{
    float2 inside = saturate((p - low) / Dip() + .5) * saturate((high - p) / Dip() + .5);
    return inside.x * inside.y;
}

float4 PaperPS(Screen i) : SV_Target { return float4(Air[0].rgb, 1); }

// The space above a column has a trace of its colour, and more of it while the track plays.
Print StripVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Performer p = Cast[which];
    float2 c = Corners[id];
    Print o;
    o.At = float2(p.Place.x + (c.x - .5) * p.Size, lerp(p.Stretch, p.Place.z, c.y));
    o.Place = Sheet(o.At);
    o.Which = which;
    o.Kind = 0;
    return o;
}

float4 StripPS(Print i) : SV_Target
{
    Performer p = Cast[i.Which];
    float share = Air[0].w + Air[1].w * p.Light;
    return float4(p.Ink, 1) * share * p.Turn;
}

Print DiscVS(uint id : SV_VertexID)
{
    float2 c = Corners[id] * 2 - 1;
    Print o;
    o.At = c * (Air[2].z + 2);
    o.Place = Sheet(Air[2].xy + o.At);
    o.Which = 0;
    o.Kind = 0;
    return o;
}

float4 DiscPS(Print i) : SV_Target
{
    return float4(Air[3].rgb, 1) * saturate((Air[2].z - length(i.At)) / Dip() + .5) * Air[2].w;
}

Print DashVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Note n = Notes[which];
    float2 c = Corners[id];
    Print o;
    o.At = n.Place.xy + float2((c.x - .5) * (n.Width + 2), (c.y - 1) * n.Length + (c.y * 2 - 1));
    o.Place = Sheet(o.At);
    o.Which = which;
    o.Kind = 0;
    return o;
}

float4 DashPS(Print i) : SV_Target
{
    Note n = Notes[i.Which];
    return float4(n.Ink, 1) * Box(i.At, n.Place.xy - float2(n.Width * .5, n.Length), n.Place.xy + float2(n.Width * .5, 0)) * n.Heat
        * (1 - Behind(i.At));
}

// The column. Its name is cut out of it, so the paper shows through.
Print PillarVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    Performer p = Cast[which];
    float2 c = Corners[id];
    Print o;
    o.At = float2(p.Place.x + (c.x - .5) * p.Size, lerp(p.Place.y - 1, p.Place.z, c.y));
    o.Place = Sheet(o.At);
    o.Which = which;
    o.Kind = 0;
    return o;
}

float4 PillarPS(Print i) : SV_Target
{
    Performer p = Cast[i.Which];
    float cover = saturate((i.At.y - p.Place.y) / Dip() + .5) * p.Shown;
    // The name stays below the instrument, which is not always in the middle.
    float2 at = (i.At - float2(Cast[i.Which + (uint)Lens.w].Place.x, p.Foot)) / Eye.xy + float2(.5, 0);
    float name = all(at > 0) && all(at < 1) && p.Layer >= 0 ? Marks.SampleLevel(Smooth, float3(at, p.Layer), 0).a : 0;
    // An attack lightens the ink for the blink of an eye.
    float3 ink = lerp(p.Ink, Air[4].rgb, p.Seed * exp(-p.Age * 9) * Air[4].w);
    return float4(lerp(ink, Air[0].rgb, name * p.Lean), 1) * cover;
}

// Paper scraps that fly up when an instrument is struck.
static const uint ScrapsPerHit = 21;

Print ScrapVS(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    Hit hit = Hits[instance / ScrapsPerHit];
    uint k = instance % ScrapsPerHit;
    float seed = hit.Seed * 97 + k;
    float3 a = Hash3(seed * 3.17 + 1.3), b = Hash3(seed * 5.71 + 8.9);
    float many = max(1, floor(ScrapsPerHit * Option.y * (.35 + .65 * saturate(hit.Power))));
    float life = .55 + .60 * b.x, t = hit.Age, left = saturate(1 - t / life);
    float fan = ((k + .5 + (a.x - .5) * .9) / many * 2 - 1), lean = fan * .72;
    float speed = (250 + 330 * a.y * a.y + 120 * (1 - abs(fan))) * (.55 + .55 * hit.Power);
    float2 at = float2(fan * 34, 0) + float2(sin(lean), -cos(lean)) * speed * (1 - exp(-t * 2.2)) / 2.2 + float2(0, 330 * t * t);
    float size = (3.2 + 4.6 * b.y * b.y + 1.6 * hit.Power) * smoothstep(0, .34, left) * (k < many && t < life && hit.Pitch >= 0 ? 1 : 0);
    float2 c = Corners[id] * 2 - 1;
    // Each turns over as it falls, like paper does.
    float flip = max(.16, abs(cos(t * (3 + 5 * b.z) + a.z * 6)));
    float2 turned = Rotate(c * float2(size * flip, size), a.z * 6 + t * (a.x - .5) * 9);
    Print o;
    o.At = c;
    o.Place = Sheet(hit.Place.xy + (at + turned * 1.25) * hit.Size);
    o.Which = instance / ScrapsPerHit;
    o.Kind = float2(k % 4, k % 3);
    return o;
}

float4 ScrapPS(Print i) : SV_Target
{
    float2 p = i.At * 1.25;
    float d = i.Kind.x < .5 ? max(abs(p.x), abs(p.y)) - .86 : i.Kind.x < 1.5 ? length(p) - 1
        : i.Kind.x < 2.5 ? max(length(p + float2(.8, -.8)) - 1.7, max(-p.x, p.y) - .8) : max(abs(p.x) * .866 + p.y * .5, -p.y) - .6;
    float cover = saturate(-d / max(fwidth(d), 1e-3) + .5);
    return float4(i.Kind.y > 1.5 ? Air[1].rgb : Hits[i.Which].Ink, 1) * cover;
}

// The artwork, printed in two inks. Its rows follow those of the columns.
Print ArtVS(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    uint row = which + (uint)Lens.w;
    Performer p = Cast[row];
    float2 c = Corners[id];
    float2 at = Rotate(float2((c.x - .5) * 112, (c.y - 1) * 106 + 48), p.Lean) - float2(0, 48);
    Print o;
    o.At = c;
    o.Place = Sheet(p.Place.xy + at * p.Size);
    o.Which = row;
    o.Kind = 0;
    return o;
}

float4 ArtPS(Print i) : SV_Target
{
    Performer p = Cast[i.Which];
    float4 texel = Pictures.Sample(Fine, float3(i.At, p.Layer));
    // Red is the body and green the part that sounds. Pictures of blocks bring their own colours.
    float4 print = p.Turn > .5 ? float4(Linear(texel.rgb / max(texel.a, 1e-3)) * texel.a, texel.a)
        : float4(Air[1].rgb * texel.r + p.Ink * texel.g, saturate(texel.r + texel.g));
    return print * p.Shown;
}

// ---------------------------------------------------------------- finishing

float4 ShrinkPS(Screen i) : SV_Target
{
    // Thirteen reads in five overlapping boxes keep small bright spots from flickering.
    float2 d = Option.zw, p = i.At;
    float3 a = Source.SampleLevel(Smooth, p + d * float2(-2, -2), 0).rgb, b = Source.SampleLevel(Smooth, p + d * float2(0, -2), 0).rgb,
        c = Source.SampleLevel(Smooth, p + d * float2(2, -2), 0).rgb, e = Source.SampleLevel(Smooth, p + d * float2(-2, 0), 0).rgb,
        f = Source.SampleLevel(Smooth, p, 0).rgb, g = Source.SampleLevel(Smooth, p + d * float2(2, 0), 0).rgb,
        h = Source.SampleLevel(Smooth, p + d * float2(-2, 2), 0).rgb, j = Source.SampleLevel(Smooth, p + d * float2(0, 2), 0).rgb,
        k = Source.SampleLevel(Smooth, p + d * float2(2, 2), 0).rgb;
    float3 middle = Source.SampleLevel(Smooth, p + d * float2(-1, -1), 0).rgb + Source.SampleLevel(Smooth, p + d * float2(1, -1), 0).rgb
        + Source.SampleLevel(Smooth, p + d * float2(-1, 1), 0).rgb + Source.SampleLevel(Smooth, p + d * float2(1, 1), 0).rgb;
    float3 sum = middle * .125 + f * .125 + (b + e + g + j) * .0625 + (a + c + h + k) * .03125;
    return float4(min(sum, 24), 1);
}

float4 SpreadPS(Screen i) : SV_Target
{
    float2 d = Option.zw, p = i.At;
    float3 sum = Bloom.SampleLevel(Smooth, p, 0).rgb * 4;
    sum += (Bloom.SampleLevel(Smooth, p + float2(d.x, 0), 0).rgb + Bloom.SampleLevel(Smooth, p - float2(d.x, 0), 0).rgb
        + Bloom.SampleLevel(Smooth, p + float2(0, d.y), 0).rgb + Bloom.SampleLevel(Smooth, p - float2(0, d.y), 0).rgb) * 2;
    sum += Bloom.SampleLevel(Smooth, p + d, 0).rgb + Bloom.SampleLevel(Smooth, p - d, 0).rgb
        + Bloom.SampleLevel(Smooth, p + d * float2(1, -1), 0).rgb + Bloom.SampleLevel(Smooth, p + d * float2(-1, 1), 0).rgb;
    return float4(Source.SampleLevel(Smooth, p, 0).rgb + sum / 16 * Option.y, 1);
}

float3 Film(float3 x)
{
    x *= .92;
    return saturate(x * (2.51 * x + .03) / (x * (2.43 * x + .59) + .14));
}

float3 Encode(float3 c)
{
    return c <= .0031308 ? c * 12.92 : 1.055 * pow(max(c, 1e-6), 1 / 2.4) - .055;
}

// A poster keeps its inks. Everything else goes through the lens and the film.
float3 Develop(float3 color, float2 at, bool poster)
{
    if (poster) return Encode(saturate(color));
    float2 c = (at - .5) * float2(1.05, .95);
    return Encode(Film(color * (1 - dot(c, c) * Hour(.55, .16).x) * Glass.w));
}

float4 FinalPS(Screen i) : SV_Target
{
    float2 at = i.At, pixel = at * Target.xy;
    bool poster = Look.x == 2;
    float3 color = Source.SampleLevel(Smooth, at, 0).rgb;
    if (!poster) color = color * .94 + Bloom.SampleLevel(Smooth, at, 0).rgb * Hour(.060, .022).x;
    // The title stands on no glass. The scene goes soft and quiet behind it, so no light can wash it out.
    float calm = poster ? 0 : Behind(pixel / Glass.z);
    if (calm > 0)
    {
        float2 near = 15 * Glass.z * Target.zw;
        float3 soft = Haze.SampleLevel(Smooth, at, 0).rgb * .2;
        [unroll] for (uint n = 0; n < 8; n++)
        {
            float2 way = float2(cos(n * .7854), sin(n * .7854)) * (n % 2 ? .62 : 1);
            soft += Haze.SampleLevel(Smooth, at + way * near, 0).rgb * .1;
        }
        // Bounded, so that words reach 4.5:1 however bright the night or dark the day passing behind them.
        float3 eye = float3(.21, .72, .07);
        if (Look.y > .5) { soft = lerp(soft, float3(1.55, 1.36, 1.44), .05); soft += max(0, .32 - dot(soft, eye)); }
        else soft *= .46 / (1 + dot(soft, eye) * 5);
        color = lerp(color, soft, calm);
    }
    float pane = 0;
    [loop] for (uint g = 0; g < (uint)Glass.x; g++)
    {
        float2 half = Panels[g].zw * .5, p = pixel - Panels[g].xy - half;
        float radius = min(half.x, half.y), d = Slab(p, half, radius);
        float cover = saturate(.5 - d) * Sheen[g / 4][g % 4];
        if (cover <= 0) continue;
        // Flat glass with a narrow ground edge. Only the edge bends what lies behind.
        float2 q = max(abs(p) - half + radius, 0);
        float2 way = dot(q, q) > 0 ? normalize(q) * sign(p) : float2(0, 0);
        float inside = saturate(1 + d / (15 * Glass.z)), bend = inside * inside * inside * 26 * Glass.z * Glass.y;
        float2 seen = (pixel - way * bend) * Target.zw, near = 9 * Glass.z * Target.zw;
        float3 frost = Haze.SampleLevel(Smooth, seen, 0).rgb * .25;
        frost += (Haze.SampleLevel(Smooth, seen + near * float2(1, 0), 0).rgb + Haze.SampleLevel(Smooth, seen - near * float2(1, 0), 0).rgb
            + Haze.SampleLevel(Smooth, seen + near * float2(0, 1), 0).rgb + Haze.SampleLevel(Smooth, seen - near * float2(0, 1), 0).rgb) * .125;
        frost += (Haze.SampleLevel(Smooth, seen + near * .72, 0).rgb + Haze.SampleLevel(Smooth, seen - near * .72, 0).rgb
            + Haze.SampleLevel(Smooth, seen + near * float2(.72, -.72), 0).rgb + Haze.SampleLevel(Smooth, seen - near * float2(.72, -.72), 0).rgb) * .0625;
        color = lerp(color, max(0, lerp(dot(frost, float3(.21, .72, .07)), frost, 1.25)), cover);
        pane = max(pane, cover);
    }
    color = Develop(color, at, poster);
    // The world before this one is still leaving. Behind glass there is only the new one.
    if (Option.x < 1) color = lerp(Develop(Past.SampleLevel(Smooth, at, 0).rgb, at, Option.y > .5), color, max(Option.x, pane));
    if (!poster) color += (Hash(pixel + frac(Clock.x) * 61) + Hash(pixel + 37 + frac(Clock.x) * 43) - 1) / 255;
    return float4(color, 1);
}

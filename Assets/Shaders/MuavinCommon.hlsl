#ifndef MUAVIN_COMMON_INCLUDED
#define MUAVIN_COMMON_INCLUDED

// Shared by the project's own lit shaders (MuavinSim/Ground, MuavinSim/Foliage): the weather
// globals WorldEnvironment sets, a periodic value noise, and the URP PBR lighting call.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// WorldEnvironment: how wet the ground is (0 dry .. 1 soaked), how hard the wind blows
// (0 calm .. ~1.5 stormy) and where to (xz).
float _MuavinWetness;
float _MuavinRain; // how hard it's raining now, 0..1
float _MuavinSnow; // snow lying on the ground, 0..1
float _MuavinWind;
float4 _MuavinWindDir;

// Value noise on a lattice that repeats every 'period' cells, so it doesn't jump when the
// texture origin is moved by a whole number of periods (see MuavinGroundUV).
float MuavinHash(float2 cell, float period)
{
    cell = fmod(fmod(cell, period) + period, period);
    return frac(sin(dot(cell, float2(127.1, 311.7))) * 43758.5453);
}

// Raindrops on standing water: in each cell a ring spreading out from a random spot and
// fading, two offset layers. Returns the slope (xz) to tilt the normal by; p in cells.
float2 MuavinRipples(float2 p, float period, float time)
{
    float2 slope = 0;
    [unroll] for (int layer = 0; layer < 2; layer++)
    {
        float2 q = p + layer * float2(0.47, 0.31);
        float2 cell = floor(q);
        float2 f = frac(q) - 0.5;
        float h = MuavinHash(cell + layer * 31.0, period);
        float2 center = (float2(h, MuavinHash(cell + 17.0 + layer * 31.0, period)) - 0.5) * 0.4;
        float age = frac(time * 0.8 + h);
        float2 d = f - center;
        float r = length(d);
        float front = age * 0.45;
        float ring = sin((r - front) * 45.0) * (1.0 - age) * saturate(1.0 - abs(r - front) * 10.0);
        slope += d / max(r, 1e-3) * ring;
    }
    return slope;
}

float MuavinNoise(float2 p, float period)
{
    float2 cell = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = MuavinHash(cell, period);
    float b = MuavinHash(cell + float2(1, 0), period);
    float c = MuavinHash(cell + float2(0, 1), period);
    float d = MuavinHash(cell + float2(1, 1), period);
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// Two octaves, 0..1.
float MuavinFbm(float2 p, float period)
{
    return MuavinNoise(p, period) * 0.65 + MuavinNoise(p * 2.0 + 17.3, period * 2.0) * 0.35;
}

// The world's origin moves along a long route (WorldOrigin): world positions jump by whole
// kilometers. Patterns tied to the ground stay put by working from route space instead - the
// world position plus the origin's offset taken modulo MUAVIN_PATTERN_PERIOD (a whole number
// of every ground texture's and noise's repeats), set by WorldOrigin. Zero on a route that
// never moves its origin.
#define MUAVIN_PATTERN_PERIOD 15360.0
float4 _MuavinRouteShift;

// A spot in route space, wrapped to the pattern period: the same before and after a shift.
float2 MuavinRouteKey(float2 xz)
{
    float2 p = xz + _MuavinRouteShift.xz;
    return p - MUAVIN_PATTERN_PERIOD * floor(p / MUAVIN_PATTERN_PERIOD);
}

// Far from the origin a float holds only a few mm: texture coordinates worked out per pixel
// from the world position would step visibly. So they're worked out per vertex, from the
// (route-space) position less an origin snapped near the camera (a whole number of
// 'snapTiles' tiles - the textures and the noise repeat across it), and interpolated small.
float3 MuavinGroundUV(float3 positionWS, float tileSize, float snapTiles)
{
    float span = tileSize * snapTiles;
    float3 shift = float3(_MuavinRouteShift.x, 0.0, _MuavinRouteShift.z);
    float3 origin = floor((_WorldSpaceCameraPos + shift) / span) * span;
    return (positionWS + shift - origin) / tileSize;
}

half4 MuavinShade(float3 positionWS, half3 normalWS, float4 positionCS, half fogFactor, SurfaceData surface)
{
    InputData inputData = (InputData)0;
    inputData.positionWS = positionWS;
    inputData.positionCS = positionCS;
    inputData.normalWS = NormalizeNormalPerPixel(normalWS);
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(positionWS);
    inputData.shadowCoord = TransformWorldToShadowCoord(positionWS);
    inputData.fogCoord = InitializeInputDataFog(float4(positionWS, 1.0), fogFactor);
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    inputData.bakedGI = EvaluateAmbientProbeSRGB(inputData.normalWS);
    inputData.shadowMask = half4(1, 1, 1, 1);

    half4 color = UniversalFragmentPBR(inputData, surface);
    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    color.a = 1.0;
    return color;
}

#endif

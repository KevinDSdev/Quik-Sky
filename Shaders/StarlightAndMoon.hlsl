#ifndef PHYSICAL_ATMOSPHERE_STARLIGHT_AND_MOON_HLSL
#define PHYSICAL_ATMOSPHERE_STARLIGHT_AND_MOON_HLSL

// ============================================================================
// Physical Atmosphere - Starlight, Milky Way & Physical Phased Moon
// - 3-tier 3D spherical-grid procedural starfield (zero pole pinching,
//   physical O/B/A/F/G/K/M blackbody star colors & horizon scintillation)
// - Procedural Milky Way galactic plane with Great Rift dust lane & bulge
// - Physical 3D-shaded Moon with real Sun-driven phase, maria/crater shading,
//   Earthshine, TransmittanceLUT reddening near horizon, and Mie lunar corona
// ============================================================================

float4 _PA_StarParams;        // x: enableStars, y: starIntensity, z: starDensity, w: starTwinkleStrength
float4 _PA_MilkyWayParams;    // x: milkyWayIntensity, y: milkyWayTiltRad, z: celestialRotationRad, w: timeSec

#if !defined(PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL)
float4 _PA_MoonDirection;     // xyz: normalized world dir TO moon, w: moonAngularRadiusRad
float4 _PA_MoonParams;        // x: enableMoon, y: moonDiscIntensity, z: moonScatterIntensity, w: moonEarthshine
float4 _PA_MoonColor;         // xyz: linear moon tint, w: phaseIllumination (0..1, computed on CPU for mist/clouds)
#endif

// [3.7] One-time baked 2048x2048 pole-free Octahedral Starfield & Milky Way map
Texture2D<float4> _PAStarMapTex;

float2 PA_OctSignNotZero(float2 v)
{
    return float2((v.x >= 0.0) ? 1.0 : -1.0, (v.y >= 0.0) ? 1.0 : -1.0);
}

float2 PA_DirToOctUV(float3 n)
{
    float2 p = n.xz / max(1e-6, abs(n.x) + abs(n.y) + abs(n.z));
    if (n.y < 0.0)
        p = (1.0 - abs(p.yx)) * PA_OctSignNotZero(p);
    return p * 0.5 + 0.5;
}

float3 PA_RotateAroundAxis(float3 v, float3 axis, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
}

// ============================================================================
// [3.7] Fast Baked Octahedral Starfield + Milky Way (1 Texture Tap at Night!)
// ============================================================================
float3 EvaluateStarfieldAndMilkyWay(
    float3 viewDir,
    PAAtmosphereParams p,
    float3 skyTransmittance,
    float3 existingSkyLuminance)
{
    if (_PA_StarParams.x < 0.5 || viewDir.y <= -0.02)
        return float3(0.0, 0.0, 0.0);

    // Smoothly suppress starlight during bright daylight so exposure/bloom never shows midday stars
    float skyLuma = dot(existingSkyLuminance, float3(0.2126, 0.7152, 0.0722));
    float daylightSuppression = exp(-skyLuma * 14.0);
    if (daylightSuppression < 0.002)
        return float3(0.0, 0.0, 0.0);

    float twinkleStr   = saturate(_PA_StarParams.w);
    float celestialRot = _PA_MilkyWayParams.z;
    float timeSec      = _PA_MilkyWayParams.w;

    // Rotate celestial sphere around tilted polar axis & fetch baked 2048x2048 Octahedral StarMap!
    float3 starDir = PA_RotateAroundAxis(viewDir, normalize(float3(0.0, 0.88, 0.47)), celestialRot);
    float2 octUV = PA_DirToOctUV(starDir);
    float3 celestial = _PAStarMapTex.SampleLevel(sampler_LinearClamp, octUV, 0).rgb;

    // Lightweight scintillation twinkling near the horizon (applies selectively to bright pinpoint stars)
    if (twinkleStr > 0.001)
    {
        float starPeak = max(celestial.r, max(celestial.g, celestial.b));
        float starMask = smoothstep(0.04, 0.25, starPeak);
        float horizonBoost = lerp(0.55, 1.85, pow(1.0 - saturate(viewDir.y), 2.5));
        float phase = dot(floor(starDir * 180.0), float3(12.9898, 78.233, 37.719));
        float twinkle = 1.0 + sin(timeSec * 3.8 + phase) * (0.24 * twinkleStr * horizonBoost * starMask);
        celestial *= max(0.2, twinkle);
    }

    // Horizon fade & exact atmospheric extinction (stars redden & dim naturally near horizon!)
    float horizonMask = smoothstep(-0.01, 0.06, viewDir.y);
    return celestial * skyTransmittance * daylightSuppression * horizonMask;
}

// ============================================================================
// Physical 3D-Shaded Moon Disc + Lunar Atmospheric Corona & Night Sky Scattering
// ============================================================================
struct PAMoonResult
{
    float3 discRadiance;
    float3 skyScatterRadiance;
    float  discMask; // 1.0 inside moon disc (occludes stars & Milky Way behind the Moon!)
};

PAMoonResult EvaluateMoonAndCorona(
    float3 worldPosKm,
    float3 viewDir,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    SamplerState linearClampSamp)
{
    PAMoonResult res;
    res.discRadiance = float3(0.0, 0.0, 0.0);
    res.skyScatterRadiance = float3(0.0, 0.0, 0.0);
    res.discMask = 0.0;

    if (_PA_MoonParams.x < 0.5)
        return res;

    float3 moonDir = normalize(_PA_MoonDirection.xyz + float3(0.0, 1e-6, 0.0));
    float rMoon = max(0.001, _PA_MoonDirection.w);
    float discIntensity = max(0.0, _PA_MoonParams.y);
    float scatterIntensity = max(0.0, _PA_MoonParams.z);
    float earthshine = saturate(_PA_MoonParams.w);
    float3 moonTint = saturate(_PA_MoonColor.xyz);
    float phaseFactor = saturate(_PA_MoonColor.w);

    float viewHeight = length(worldPosKm);
    float3 upVector = worldPosKm / max(1e-5, viewHeight);
    float moonZenithCos = dot(moonDir, upVector);
    float viewZenithCos = dot(viewDir, upVector);

    bool hitPlanet = (RaySphereIntersectNearest(worldPosKm, viewDir, p.bottomRadius) >= 0.0);

    // 1. Lunar Atmospheric Corona & Subtle Moonlight Night-Sky Rayleigh/Mie Scattering
    if (!hitPlanet && scatterIntensity > 0.001 && moonZenithCos > -0.08)
    {
        float moonHorizonFade = smoothstep(-0.06, 0.04, moonZenithCos);
        float3 transMoon = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, max(moonZenithCos, 0.002));

        float cosMoon = dot(viewDir, moonDir);
        // Tight Mie lunar aureole/corona + soft Rayleigh night sky lift
        float coronaTight = CornetteShanksPhase(cosMoon, 0.90) * 0.032;
        float coronaWide  = CornetteShanksPhase(cosMoon, 0.55) * 0.018;
        float rayleighLift = RayleighPhase(cosMoon) * 0.015;

        float3 rayleighNorm = p.rayleighScattering / max(1e-5, p.rayleighScattering.x + p.rayleighScattering.y + p.rayleighScattering.z);
        float horizonBoost = lerp(1.0, 2.2, pow(1.0 - saturate(viewDir.y), 3.0));

        float3 coronaColor = (coronaTight + coronaWide) * transMoon + rayleighLift * rayleighNorm * horizonBoost * 1.4;
        // Scale by actual lunar phase illumination (full moon scatters bright glow; new moon scatters almost none)
        res.skyScatterRadiance = coronaColor * moonTint * (0.04 + 0.96 * phaseFactor) * moonHorizonFade * scatterIntensity;
    }

    // 2. Physical 3D-Shaded Moon Disc (only runs for the tiny fraction of pixels inside rMoon!)
    if (!hitPlanet)
    {
        float cosAngle = dot(viewDir, moonDir);
        float angle = acos(clamp(cosAngle, -1.0, 1.0));
        float edgeWidth = max(rMoon * 0.035, 0.00025);
        float discMask = 1.0 - smoothstep(rMoon - edgeWidth, rMoon + edgeWidth, angle);

        if (discMask > 0.0005)
        {
            res.discMask = discMask;

            // Construct orthonormal tangent frame on the Moon disc facing the observer
            float3 refUp = (abs(moonDir.y) < 0.98) ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            float3 moonRight = normalize(cross(refUp, moonDir));
            float3 moonUp = cross(moonDir, moonRight);

            // Project viewDir onto the Moon's tangent plane in normalized disc coordinates [-1, 1]
            float2 discPos = float2(dot(viewDir, moonRight), dot(viewDir, moonUp)) / max(1e-5, sin(rMoon));
            float rSq = dot(discPos, discPos);
            float z = PA_SafeSqrt(1.0 - saturate(rSq));

            // Exact 3D unit normal on the lunar sphere pointing back toward camera + tangent offsets
            float3 moonNormal = normalize(moonRight * discPos.x + moonUp * discPos.y - moonDir * z);

            // Procedural Lunar Maria (dark basalt plains) & Highlands/Craters mapped onto the 3D sphere!
            float2 lunarUV = discPos * 0.5 + 0.5;
            float albedo = 0.72;
            float microBump = 0.0;
            #if defined(PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL)
                float4 m0 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, lunarUV * 1.35 + float2(0.18, 0.42), 0);
                float4 m1 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, lunarUV * 3.8 + float2(0.61, 0.14), 0);
                // Dark lunar maria seas vs bright cratered highlands
                float maria = smoothstep(0.38, 0.68, m0.r * 0.65 + m0.g * 0.35);
                float craters = lerp(m1.b, m1.a, 0.5);
                albedo = lerp(0.32, 0.88, maria) * lerp(0.84, 1.12, craters);
                microBump = (m1.b - 0.5) * 0.22;
            #endif

            // Exact physical lunar phase lighting from SunDirection (Lommel-Seeliger-like flat lunar opposition!)
            // Real regolith reflects more uniformly across the disc than Lambertian (opposition surge!)
            float NdotL = dot(moonNormal, p.sunDirection) + microBump;
            float litPhase = smoothstep(-0.04, 0.12, NdotL) * lerp(0.72, 1.0, saturate(NdotL));

            // Subtle Earthshine faintly illuminates the dark side of a crescent moon
            float totalLit = litPhase + earthshine * 0.035 * (1.0 - litPhase);

            // Atmospheric transmittance reddens the rising/setting moon naturally (Harvest/Blood Moon!)
            float3 transToMoon = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, max(viewZenithCos, 0.002));

            // Soft limb softening at the very outer 5% edge
            float limb = smoothstep(0.0, 0.18, z);

            res.discRadiance = transToMoon * moonTint * (albedo * totalLit * limb * discMask * discIntensity);
        }
    }

    return res;
}

#endif // PHYSICAL_ATMOSPHERE_STARLIGHT_AND_MOON_HLSL

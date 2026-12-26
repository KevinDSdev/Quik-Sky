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

// ============================================================================
// 3D Hash Helpers for Uniform Pole-Free Spherical Starfield
// ============================================================================
float3 PA_StarHash33(float3 p3)
{
    p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return frac((p3.xxy + p3.yxx) * p3.zyx);
}

// Physically-inspired blackbody star color from spectral parameter t in [0, 1]
// 0.0 = cool red-orange K/M giant, 0.5 = solar white G/F, 1.0 = hot blue-white O/B
float3 PA_StarBlackbodyColor(float t)
{
    float3 warm = float3(1.00, 0.62, 0.36);
    float3 neut = float3(1.00, 0.96, 0.90);
    float3 cool = float3(0.68, 0.82, 1.00);
    return (t < 0.5) ? lerp(warm, neut, t * 2.0) : lerp(neut, cool, (t - 0.5) * 2.0);
}

float3 PA_RotateAroundAxis(float3 v, float3 axis, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
}

// Evaluates one tier of sharp pinpoint stars on a 3D unit-sphere grid
float3 EvaluateStarLayer(float3 starDir, float gridScale, float densityThreshold, float sizeSharpness, float twinklePhase, float twinkleAmt)
{
    float3 p = starDir * gridScale;
    float3 cell = floor(p);
    float3 f = frac(p) - 0.5;

    float3 rnd = PA_StarHash33(cell);
    // Only populate a sparse fraction of cells
    if (rnd.x < densityThreshold)
        return float3(0.0, 0.0, 0.0);

    // Random sub-cell offset keeps stars organic and prevents grid alignment
    float3 starOffset = (rnd - 0.5) * 0.68;
    float3 diff = f - starOffset;
    float distSq = dot(diff, diff);

    // Sharp Gaussian stellar PSF core
    float core = exp(-distSq * sizeSharpness);
    if (core < 0.002)
        return float3(0.0, 0.0, 0.0);

    // Power-law stellar magnitude distribution (few blazing bright stars, many delicate faint ones)
    float magRand = saturate((rnd.x - densityThreshold) / max(1e-4, 1.0 - densityThreshold));
    float brightness = pow(magRand, 3.2);

    // Subtle atmospheric scintillation (stronger near horizon)
    float twinkle = 1.0 + sin(twinklePhase * (2.5 + rnd.y * 5.0) + rnd.z * 62.8318) * (0.28 * twinkleAmt);

    float3 starColor = PA_StarBlackbodyColor(rnd.y);
    return starColor * (core * brightness * twinkle);
}

// ============================================================================
// Procedural Starfield + Milky Way Galactic Band
// ============================================================================
float3 EvaluateStarfieldAndMilkyWay(
    float3 viewDir,
    PAAtmosphereParams p,
    float3 skyTransmittance,
    float3 existingSkyLuminance)
{
    if (_PA_StarParams.x < 0.5 || viewDir.y <= -0.02)
        return float3(0.0, 0.0, 0.0);

    float starIntensity = max(0.0, _PA_StarParams.y);
    float starDensity   = clamp(_PA_StarParams.z, 0.1, 2.0);
    float twinkleStr    = saturate(_PA_StarParams.w);
    float mwIntensity   = max(0.0, _PA_MilkyWayParams.x);
    float mwTilt        = _PA_MilkyWayParams.y;
    float celestialRot  = _PA_MilkyWayParams.z;
    float timeSec       = _PA_MilkyWayParams.w;

    // Smoothly suppress starlight during bright daylight so exposure/bloom never shows midday stars
    float skyLuma = dot(existingSkyLuminance, float3(0.2126, 0.7152, 0.0722));
    float daylightSuppression = exp(-skyLuma * 14.0);
    if (daylightSuppression < 0.002)
        return float3(0.0, 0.0, 0.0);

    // Rotate celestial sphere around tilted polar axis
    float3 starDir = PA_RotateAroundAxis(viewDir, normalize(float3(0.0, 0.88, 0.47)), celestialRot);

    // Stronger atmospheric twinkling near the horizon (real scintillation!)
    float horizonTwinkle = twinkleStr * lerp(1.0, 2.4, pow(1.0 - saturate(viewDir.y), 2.5));

    float3 stars = float3(0.0, 0.0, 0.0);
    if (starIntensity > 0.001)
    {
        // Tier 1: Bright 1st-2nd magnitude hero stars (sparse, vivid spectral colors)
        float t1 = lerp(0.992, 0.960, saturate(starDensity * 0.5));
        stars += EvaluateStarLayer(starDir, 115.0, t1, 52.0, timeSec, horizonTwinkle) * 3.8;

        // Tier 2: Medium 3rd-4th magnitude constellation stars
        float t2 = lerp(0.975, 0.900, saturate(starDensity * 0.5));
        stars += EvaluateStarLayer(starDir, 235.0, t2, 64.0, timeSec * 1.15, horizonTwinkle * 0.8) * 1.5;

        // Tier 3: Dense faint background starfield (5th-6th magnitude)
        float t3 = lerp(0.945, 0.800, saturate(starDensity * 0.5));
        stars += EvaluateStarLayer(starDir, 420.0, t3, 72.0, timeSec * 0.9, horizonTwinkle * 0.5) * 0.55;

        stars *= starIntensity;
    }

    // Procedural Milky Way Galactic Plane + Great Rift dark dust lane
    float3 milkyWay = float3(0.0, 0.0, 0.0);
    if (mwIntensity > 0.001)
    {
        // Transform into tilted galactic coordinates (galDir.y = sin(galactic latitude))
        float3 galDir = PA_RotateAroundAxis(starDir, normalize(float3(0.35, 0.0, 0.94)), mwTilt);
        float galLat = galDir.y;
        float galLon = atan2(galDir.z, galDir.x) / (2.0 * PI) + 0.5;

        // Broad galactic glow + tighter bright core plane
        float bandBroad = exp(-abs(galLat) * 4.2);
        float bandCore  = exp(-galLat * galLat * 42.0);

        // Galactic bulge centered near galLon = 0.5
        float bulgeDist = abs(galLon - 0.5);
        float bulge = exp(-bulgeDist * bulgeDist * 14.0) * exp(-galLat * galLat * 18.0);

        float2 mwUV0 = float2(galLon * 3.0, galLat * 1.8 + 0.5);
        float2 mwUV1 = float2(galLon * 7.5 + 0.23, galLat * 4.5 + 0.37);

        #if defined(PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL)
            float4 n0 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, mwUV0, 0);
            float4 n1 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, mwUV1 + (n0.ra - 0.5) * 0.14, 0);
            float starCloud = saturate(n0.r * 0.55 + n1.a * 0.45);
            // Dark Great Rift dust lane bisecting the bright galactic plane!
            float riftNoise = saturate(n0.g * 0.55 + n1.b * 0.45);
            float dustRift = exp(-galLat * galLat * 160.0) * smoothstep(0.34, 0.72, riftNoise);
        #else
            float starCloud = 0.65;
            float dustRift = 0.0;
        #endif

        float mwMask = (bandBroad * 0.38 + bandCore * 0.95 + bulge * 0.85) * (0.35 + 0.95 * starCloud);
        mwMask *= (1.0 - dustRift * 0.82);

        // Warm creamy-gold galactic core transitioning to cool sapphire-indigo outer spiral arms
        float3 outerArmColor = float3(0.32, 0.46, 0.82);
        float3 coreBulgeColor = float3(0.95, 0.78, 0.56);
        float3 mwColor = lerp(outerArmColor, coreBulgeColor, saturate(bulge * 1.35 + bandCore * 0.30));

        // Add subtle pinpoint star shimmer concentrated inside the Milky Way clouds
        float mwDustStars = 0.0;
        if (bandBroad > 0.08 && starIntensity > 0.001)
        {
            float3 fineStar = EvaluateStarLayer(starDir * 1.37, 360.0, 0.86, 68.0, timeSec * 0.7, horizonTwinkle * 0.4);
            mwDustStars = dot(fineStar, float3(0.33, 0.33, 0.34)) * (1.0 - dustRift * 0.75) * bandBroad;
        }

        milkyWay = (mwColor * mwMask * 0.028 + mwColor * mwDustStars * 0.85) * mwIntensity;
    }

    // Horizon fade & exact atmospheric extinction (stars redden & dim naturally near horizon!)
    float horizonMask = smoothstep(-0.01, 0.06, viewDir.y);
    return (stars + milkyWay) * skyTransmittance * daylightSuppression * horizonMask;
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

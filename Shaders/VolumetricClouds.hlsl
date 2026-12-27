#ifndef PHYSICAL_ATMOSPHERE_VOLUMETRIC_CLOUDS_HLSL
#define PHYSICAL_ATMOSPHERE_VOLUMETRIC_CLOUDS_HLSL

// ============================================================================
// Physical Atmosphere - Stackable Full 3D Volumetric Clouds
// Built on true isotropic 3D Perlin-Worley + 3D Worley erosion architecture
// (Schneider / Hillaire volumetric cloud model):
// - Dual precomputed seamless 3D volumes:
//     _PACloudNoise3D   (128^3: R=Perlin-Worley, GBA=3-octave 3D Worley)
//     _PACloudErosion3D ( 32^3: RGB=3-octave high-freq 3D Worley, A=3D curl)
// - Stackable up to 6 altitude-sorted cloud layers across all 5 morphologies
//   (Cumulus, Stratocumulus, Stratus, Altocumulus, Cirrus)
// - True isotropic world-space 3D lobes (towering domes, vertical walls,
//   crisp cauliflower tufts, massive 3D parallax & true 3D fly-through!)
// - Short-step geometric sun-marching WITH 3D detail erosion on near taps so
//   every cauliflower lobe casts crisp 3D shadows onto neighboring bumps
// - 4-octave Oz/Hillaire multi-scattering + dual-lobe HG + Beer-Powder effect
// - Upward sky ambient occlusion + subtle ground bounce + night moonlight
// - Distance-adaptive raymarching (crisp overhead detail + 110 km horizon reach)
// - Exact scene-depth intersection (mountains/structures poke inside clouds)
// ============================================================================

Texture3D<float> _PACloudNoise3D;

#ifndef PA_CLOUD_EROSION_3D_DECLARED
#define PA_CLOUD_EROSION_3D_DECLARED
Texture3D<float4> _PACloudErosion3D;
#endif

// x: raymarchSteps (16..96), y: sunSteps (2..8), z: detailErosionEnabled (0/1), w: scaledResFlag (1 = bilateral upsample)
float4 _PA_VolCloudQuality;
// x: maxHorizonKm (40..160), y: msOctaves (2..4), z: temporalEnabled (0/1), w: fastWeatherFlag (0/1)
float4 _PA_VolCloudParams;

float PA_CloudRemap(float v, float lo, float hi)
{
    return saturate((v - lo) / max(1e-4, hi - lo));
}

// ============================================================================
// Exact Cancellation-Free Ray Intersection with Curved Spherical Slab
// Supports camera below, INSIDE, or above any cloud layer cleanly!
// ============================================================================
bool PA_RaySphereSlabInterval(
    float bottomRadius,
    float camAltKm,
    float slabBottomKm,
    float slabTopKm,
    float viewDirY,
    out float tEnter,
    out float tExit)
{
    tEnter = -1.0;
    tExit = -1.0;

    float r0 = bottomRadius + camAltKm;
    float b = r0 * viewDirY;

    float dhBot = slabBottomKm - camAltKm;
    float negCBot = dhBot * (2.0 * r0 + dhBot);
    float discBot = b * b + negCBot;

    float dhTop = slabTopKm - camAltKm;
    float negCTop = dhTop * (2.0 * r0 + dhTop);
    float discTop = b * b + negCTop;

    if (discTop < 0.0)
        return false;

    float sqrtTop = sqrt(discTop);

    if (camAltKm < slabBottomKm)
    {
        if (viewDirY <= -0.025 || discBot < 0.0)
            return false;

        float sqrtBot = sqrt(discBot);
        tEnter = (b >= 0.0) ? (negCBot / max(1e-5, sqrtBot + b)) : (sqrtBot - b);
        tExit  = (b >= 0.0) ? (negCTop / max(1e-5, sqrtTop + b)) : (sqrtTop - b);
        return (tExit > tEnter && tEnter >= 0.0);
    }
    else if (camAltKm <= slabTopKm)
    {
        tEnter = 0.0;
        if (viewDirY < 0.0 && discBot >= 0.0)
        {
            float sqrtBot = sqrt(discBot);
            tExit = (-negCBot) / max(1e-5, -b + sqrtBot);
        }
        else
        {
            tExit = (b >= 0.0) ? (negCTop / max(1e-5, sqrtTop + b)) : (sqrtTop - b);
        }
        return (tExit > 0.001);
    }
    else
    {
        if (b >= 0.0)
            return false;

        tEnter = (-negCTop) / max(1e-5, -b + sqrtTop);
        if (discBot >= 0.0)
        {
            float sqrtBot = sqrt(discBot);
            tExit = (-negCBot) / max(1e-5, -b + sqrtBot);
        }
        else
        {
            tExit = -b + sqrtTop;
        }
        return (tExit > tEnter && tEnter >= 0.0);
    }
}

// ============================================================================
// [2.3] Cached Regional Weather Envelope (Sampled ONCE per primary cloud step
// and reused across detail test, near sun-march taps, and upward ambient probe!
// Eliminates 10-14 redundant 2D weather texture fetches per dense step!)
// ============================================================================
struct PACloudWeatherCache
{
    float  regionalCov;
    float  topHeight;
    float  verticalFreqScale;
    float  ySliceJitter;
    float2 shapeWarpKm;
};

float2 PA_CloudStretchedXZ(float2 posXZ, float h, float thicknessKm, float2 windOffsetKm, float stretch, float windAngleRad)
{
    float2 localXZ = PA_Rotate2D(posXZ - windOffsetKm, -windAngleRad);
    float safeStretch = clamp(stretch, 0.2, 5.0);
    float2 stretchedXZ = float2(localXZ.x / safeStretch, localXZ.y * safeStretch);
    return stretchedXZ + float2(0.28, 0.06) * (h * thicknessKm);
}

float PA_CloudHeightGradient(int shapeType, float h, float topHeight)
{
    if (shapeType == PA_CLOUD_SHAPE_CUMULUS)
        return smoothstep(0.0, 0.09, h) * smoothstep(topHeight, max(0.12, topHeight * 0.34), h);
    else if (shapeType == PA_CLOUD_SHAPE_STRATOCUMULUS)
        return smoothstep(0.0, 0.14, h) * smoothstep(topHeight, max(0.18, topHeight * 0.45), h);
    else if (shapeType == PA_CLOUD_SHAPE_STRATUS)
        return smoothstep(0.0, 0.12, h) * smoothstep(1.0, 0.62, h);
    else // PA_CLOUD_SHAPE_ALTOCUMULUS
        return smoothstep(0.0, 0.18, h) * smoothstep(1.0, 0.48, h);
}

PACloudWeatherCache SampleCloudWeatherEnvelope(
    float2 stretchedXZ,
    int shapeType,
    float coverage,
    float macroScale)
{
    PACloudWeatherCache wc;
    wc.regionalCov = 0.0;
    wc.topHeight = 1.0;
    wc.verticalFreqScale = 1.0;
    wc.ySliceJitter = 0.0;
    wc.shapeWarpKm = float2(0.0, 0.0);

    if (coverage <= 0.001)
        return wc;

    // 2 rotated octaves at irrational ratio (1 : 2.137) + domain warp -> zero grid rows across 150+ km
    // [4.2] Performance tier (fastWeatherFlag >= 0.5) skips the 2nd weather fetch for 2x faster weather sampling
    float2 wUV0 = stretchedXZ * (0.0115 * macroScale);
    float4 w0 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, wUV0, 0);
    float4 w1;
    if (_PA_VolCloudParams.w >= 0.5)
    {
        w1 = w0.gbar;
    }
    else
    {
        float2 wWarp = (w0.ga - 0.5) * 0.26;
        float2 wUV1 = mul(PA_LAYER_ROT, wUV0 + wWarp) * 2.137 + float2(0.37, 0.61);
        w1 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, wUV1, 0);
    }

    float weatherCov = saturate(w0.r * 0.58 + w1.r * 0.42);
    float towerPotential = saturate(w0.g * 0.55 + w1.b * 0.45);

    if (shapeType == PA_CLOUD_SHAPE_CUMULUS)
    {
        wc.topHeight = lerp(0.38, 1.0, smoothstep(0.20, 0.86, towerPotential * 0.78 + coverage * 0.28));
        wc.verticalFreqScale = 0.85;

        float covLo = lerp(0.76, 0.0, saturate(coverage));
        float covHi = lerp(0.98, 0.26, saturate(coverage));
        float primaryCluster = smoothstep(covLo, covHi, weatherCov);
        float secondaryPuffs = smoothstep(covLo - 0.05, covHi + 0.10, saturate(weatherCov * 0.65 + w1.g * 0.42));
        wc.regionalCov = saturate(max(primaryCluster, secondaryPuffs * 0.82));
    }
    else if (shapeType == PA_CLOUD_SHAPE_STRATOCUMULUS)
    {
        float2 bankUV = float2(wUV0.x * 0.65, wUV0.y * 1.45) + (w1.ra - 0.5) * 0.16;
        float wb = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, bankUV, 0).r;
        float bankSig = saturate(wb * 0.62 + w1.r * 0.38);
        wc.topHeight = lerp(0.52, 0.96, bankSig);
        wc.verticalFreqScale = 1.12;

        float covLo = lerp(0.74, 0.0, saturate(coverage));
        float covHi = lerp(0.96, 0.28, saturate(coverage));
        wc.regionalCov = smoothstep(covLo, covHi, bankSig);
    }
    else if (shapeType == PA_CLOUD_SHAPE_STRATUS)
    {
        wc.topHeight = 1.0;
        wc.verticalFreqScale = 1.25;

        float covLo = lerp(0.68, 0.0, saturate(coverage));
        float covHi = lerp(0.94, 0.22, saturate(coverage));
        wc.regionalCov = smoothstep(covLo, covHi, saturate(weatherCov * 0.72 + 0.18));
    }
    else // PA_CLOUD_SHAPE_ALTOCUMULUS
    {
        float patchMask = smoothstep(0.28, 0.76, weatherCov);
        wc.topHeight = 1.0;
        wc.verticalFreqScale = 1.30;

        float covLo = lerp(0.72, 0.0, saturate(coverage));
        float covHi = lerp(0.95, 0.30, saturate(coverage));
        wc.regionalCov = saturate(patchMask * smoothstep(covLo, covHi, saturate(w1.g * 0.65 + weatherCov * 0.35)));
    }

    wc.shapeWarpKm = ((w0.gb - 0.5) * 6.8 + (w1.ra - 0.5) * 3.4) / max(0.25, macroScale);
    wc.ySliceJitter = (w1.b - 0.5) * 0.38;
    return wc;
}

// ============================================================================
// True Isotropic 3D Volumetric Cloud Density Field (Using Pre-Cached Weather!)
// [2.2] Reads pre-combined single-channel R8_UNorm 128^3 shape volume
// ============================================================================
float SampleVolumetricCloudDensity3D_Cached(
    float3 samplePosKm,
    float2 stretchedXZ,
    float altitudeKm,
    float h,
    int shapeType,
    float softness,
    float macroScale,
    float detailStrength,
    PACloudWeatherCache wc,
    bool doDetailErosion)
{
    if (wc.regionalCov <= 0.001 || h <= 0.0 || h >= 1.0)
        return 0.0;

    float heightGrad = PA_CloudHeightGradient(shapeType, h, wc.topHeight);
    if (heightGrad <= 0.001)
        return 0.0;

    // 1. TRUE ISOTROPIC WORLD-SPACE 3D SHAPE VOLUME (_PACloudNoise3D, 128^3 R8_UNorm pre-baked baseShape!)
    float shapeFreq = 0.085 * macroScale;
    float2 warpedXZ = stretchedXZ + wc.shapeWarpKm;
    float localYKm = samplePosKm.y - altitudeKm;

    float3 shapeUVW = float3(
        warpedXZ.x * shapeFreq,
        localYKm * shapeFreq * wc.verticalFreqScale + wc.ySliceJitter,
        warpedXZ.y * shapeFreq
    );

    float prebakedShape = _PACloudNoise3D.SampleLevel(sampler_LinearRepeat, shapeUVW, 0);
    float baseShape = saturate(prebakedShape * heightGrad);

    // Apply regional coverage mask (crisp solid cores with clean sky breaks!)
    float covThreshold = 1.0 - wc.regionalCov;
    float baseCloud = PA_CloudRemap(baseShape, covThreshold * 0.88, min(1.0, covThreshold * 0.88 + lerp(0.20, 0.52, softness)));
    baseCloud *= saturate(wc.regionalCov * 1.20);

    if (baseCloud <= 0.001)
        return 0.0;

    // 2. TRUE 3D HIGH-FREQUENCY WORLEY EROSION (_PACloudErosion3D, 32^3)
    //    [3.3] Single 3D fetch (removes 2nd dependent curl texture stall!) using cached weather warp for organic flow
    if (doDetailErosion && detailStrength > 0.001)
    {
        float2 rotErosionXZ = mul(PA_LAYER_ROT, warpedXZ);
        float3 erosionUVW = float3(
            rotErosionXZ.x * (shapeFreq * 4.25),
            localYKm * (shapeFreq * 4.25 * wc.verticalFreqScale) - h * 0.18,
            rotErosionXZ.y * (shapeFreq * 4.25)
        );
        float4 erosionTex = _PACloudErosion3D.SampleLevel(sampler_LinearRepeat, erosionUVW, 0);

        float highFreqFBM = erosionTex.r * 0.625 + erosionTex.g * 0.250 + erosionTex.b * 0.125;
        float highFreqMod = lerp(highFreqFBM, 1.0 - highFreqFBM, saturate(h * 2.4));

        float erosionWeight = lerp(0.18, 0.58, detailStrength) * lerp(1.0, 0.52, softness);
        baseCloud = PA_CloudRemap(baseCloud, highFreqMod * erosionWeight, 1.0);
    }

    return saturate(pow(baseCloud, lerp(0.75, 1.35, softness)));
}

float SampleVolumetricCloudDensity3D(
    float3 samplePosKm,
    float altitudeKm,
    float thicknessKm,
    float h,
    int shapeType,
    float coverage,
    float softness,
    float macroScale,
    float detailStrength,
    float2 windOffsetKm,
    float stretch,
    float windAngleRad,
    bool doDetailErosion)
{
    if (coverage <= 0.001 || h <= 0.0 || h >= 1.0)
        return 0.0;

    float2 stretchedXZ = PA_CloudStretchedXZ(samplePosKm.xz, h, thicknessKm, windOffsetKm, stretch, windAngleRad);
    PACloudWeatherCache wc = SampleCloudWeatherEnvelope(stretchedXZ, shapeType, coverage, macroScale);
    return SampleVolumetricCloudDensity3D_Cached(
        samplePosKm, stretchedXZ, altitudeKm, h, shapeType, softness, macroScale, detailStrength, wc, doDetailErosion
    );
}

// Short geometric sun-march distances (fraction of thicknessKm):
// First 2-3 taps are 30-150m to capture crisp 3D cauliflower lobe self-shadowing;
// outer taps reach 0.6-2.4x thickness to capture deep whole-cloud storm shadows!
static const float PA_SUN_MARCH_OFFSETS[8] = { 0.025, 0.068, 0.145, 0.280, 0.520, 0.900, 1.480, 2.350 };

// ============================================================================
// Main Stackable Full 3D Volumetric Cloud Raymarcher
// ============================================================================
PACloudResult EvaluateVolumetricClouds3D(
    float3 camPosWS,
    float3 viewDir,
    float sceneDistMeters,
    bool isSky,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    Texture2D<float4> msLUT,
    SamplerState linearClampSamp,
    float2 screenPixelPos)
{
    PACloudResult outRes;
    outRes.luminance = float3(0.0, 0.0, 0.0);
    outRes.transmittance = 1.0;

    int layerCount = clamp((int)round(_PA_CloudGlobal.y), 0, PA_MAX_CLOUD_LAYERS);
    if (_PA_CloudGlobal.x < 1.5 || layerCount <= 0)
        return outRes;

    float camAltKm = max(0.001, p.cameraAltitude + max(0.0, camPosWS.y) * p.worldMetersToKm * 0.001);
    float maxSceneDistKm = isSky ? 220.0 : (sceneDistMeters * p.worldMetersToKm * 0.001);

    // [2.1] Early foreground depth rejection: when camera is below all cloud layers and the pixel
    // hits terrain/buildings closer than the gap to the lowest cloud (or looks downward), skip 100% of cloud work!
    float minCloudAltKm = _PA_CloudGlobal.w;
    if (camAltKm < minCloudAltKm)
    {
        if (viewDir.y <= -0.025)
            return outRes;
        if (!isSky && maxSceneDistKm <= (minCloudAltKm - camAltKm))
            return outRes;
    }

    float3 localOriginKm = float3(0.0, p.bottomRadius + camAltKm, 0.0);
    float2 camHorizKm = camPosWS.xz * (p.worldMetersToKm * 0.001);

    int baseSteps = clamp((int)round(_PA_VolCloudQuality.x), 16, 96);
    int sunSteps  = clamp((int)round(_PA_VolCloudQuality.y), 2, 8);
    bool useDetail = (_PA_VolCloudQuality.z >= 0.5);
    float maxHorizonKm = (_PA_VolCloudParams.x > 1.0) ? clamp(_PA_VolCloudParams.x, 40.0, 160.0) : 110.0;
    int msOctaves = (_PA_VolCloudParams.y > 0.5) ? clamp((int)round(_PA_VolCloudParams.y), 2, 4) : 4;

    float cosTheta = dot(viewDir, p.sunDirection);
    float phaseSoft = lerp(1.0 / (4.0 * PI), CornetteShanksPhase(cosTheta, 0.32), 0.5);
    float3 rayleighNorm = p.rayleighScattering / max(1e-5, p.rayleighScattering.x + p.rayleighScattering.y + p.rayleighScattering.z);
    float sunSinSafe = max(0.15, abs(p.sunDirection.y));
    float2 sunDirH = (length(p.sunDirection.xz) > 1e-4) ? normalize(p.sunDirection.xz) : float2(1.0, 0.0);
    float jitter = PA_InterleavedGradientNoise(screenPixelPos);

    // Gracefully budget per-layer steps ONLY across layers actually using 3D raymarching
    // (Layered Shell layers inside Hybrid mode are super cheap and don't reduce volumetric step count!)
    int volLayerCount = 0;
    [loop]
    for (int c = 0; c < layerCount; ++c)
    {
        int cFlags = (int)round(_PA_CloudLayerGeom[c].w);
        if (cFlags >= 16 && (cFlags & 15) != PA_CLOUD_SHAPE_CIRRUS)
            volLayerCount++;
    }
    int stepsPerLayer = (volLayerCount > 1)
        ? max(24, (int)round((float)baseSteps / lerp(1.0, (float)volLayerCount, 0.42)))
        : baseSteps;

    float3 totalLuminance = float3(0.0, 0.0, 0.0);
    float totalTransmittance = 1.0;

    // Reverse iteration when flying above stacked clouds and looking downward (exact front-to-back!)
    bool reverseOrder = (viewDir.y < 0.0 && camAltKm > _PA_CloudLayerGeom[0].x);

    [loop]
    for (int iter = 0; iter < layerCount; ++iter)
    {
        if (totalTransmittance < 0.01)
            break;

        int idx = reverseOrder ? (layerCount - 1 - iter) : iter;

        float4 geom  = _PA_CloudLayerGeom[idx];
        float4 shape = _PA_CloudLayerShape[idx];
        float4 wind  = _PA_CloudLayerWind[idx];
        float4 light = _PA_CloudLayerLight[idx];
        float4 tint  = _PA_CloudLayerTint[idx];

        float altitudeKm     = max(0.25, geom.x);
        float thicknessKm    = max(0.25, geom.y);
        float macroScale     = max(0.05, geom.z);
        int   geomFlags      = (int)round(geom.w);
        int   shapeType      = geomFlags & 15;
        bool  isVolumetric   = (geomFlags >= 16) && (shapeType != PA_CLOUD_SHAPE_CIRRUS);

        float coverage       = saturate(shape.x);
        float densityScale   = max(0.0, shape.y);
        float softness       = clamp(shape.z, 0.05, 1.0);
        float detailStrength = saturate(shape.w);

        if (coverage <= 0.001 || densityScale <= 0.001)
            continue;

        // --------------------------------------------------------------------
        // Fast Layered Shell Layer (Hybrid Mode or Cirrus Ice Veil)
        // Composites seamlessly at its exact physical altitude between 3D layers!
        // --------------------------------------------------------------------
        if (!isVolumetric)
        {
            float3 shellLum;
            float shellAlphaVis;
            if (EvaluateSingleLayeredCloudShell(
                idx, localOriginKm, camHorizKm, camAltKm, viewDir, maxSceneDistKm,
                cosTheta, phaseSoft, rayleighNorm, sunSinSafe, sunDirH,
                p, transLUT, msLUT, linearClampSamp, shellLum, shellAlphaVis))
            {
                totalLuminance += totalTransmittance * shellLum;
                totalTransmittance *= (1.0 - shellAlphaVis);
            }
            continue;
        }

        float sunIntensity = max(0.0, light.x);
        float ambIntensity = max(0.0, light.y);
        float silverLining = max(0.0, light.z);
        float translucency = max(0.0, light.w);
        float3 cloudTint   = saturate(tint.xyz);

        // --------------------------------------------------------------------
        // True 3D Volumetric Raymarching across Curved Slab [altitude .. altitude + thickness]
        // --------------------------------------------------------------------
        float slabTopKm = altitudeKm + thicknessKm;
        float tEnter, tExit;
        if (!PA_RaySphereSlabInterval(p.bottomRadius, camAltKm, altitudeKm, slabTopKm, viewDir.y, tEnter, tExit))
            continue;

        if (tEnter >= maxSceneDistKm)
            continue;
        tExit = min(tExit, maxSceneDistKm);

        // [4.4] Configurable horizon distance cap (55 km on Performance, 85 km Medium, 110 km High, 140 km Ultra)
        float maxRayDist = min(tExit, tEnter + maxHorizonKm);
        float marchSpan = maxRayDist - tEnter;
        if (marchSpan <= 0.005)
            continue;

        float horizonFade = (camAltKm < altitudeKm) ? smoothstep(0.002, 0.06, viewDir.y) : 1.0;
        if (horizonFade <= 0.001)
            continue;

        // Precompute atmospheric lighting at the curved slab midpoint
        float tMid = tEnter + min(marchSpan, 35.0) * 0.5;
        float3 midLocalKm = localOriginKm + viewDir * tMid;
        float midHeight = length(midLocalKm);
        float3 midUp = midLocalKm / max(1e-5, midHeight);
        float sunZenith = dot(p.sunDirection, midUp);

        float altActual = max(0.01, midHeight - p.bottomRadius);
        float horizonCos = -sqrt(altActual * (2.0 * p.bottomRadius + altActual)) / max(1.0, midHeight);
        float termFade = smoothstep(horizonCos - 0.025, horizonCos + 0.025, sunZenith);

        float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, midHeight, max(sunZenith, -0.04));
        float3 multiScatter = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, midHeight, sunZenith);
        float daySkyFactor = smoothstep(-0.12, 0.18, sunZenith);

        // Rich physical sunlight + crisp sky-blue ambient + subtle warm ground bounce!
        float3 sunBaseColor = transToSun * p.sunIrradiance * termFade * sunIntensity;
        float3 skyTopColor  = (multiScatter * p.multiScatteringStrength * 0.85 + rayleighNorm * 0.075 * daySkyFactor) * p.sunIrradiance * ambIntensity;
        float3 groundBounce = p.groundAlbedo * transToSun * p.sunIrradiance * saturate(sunZenith) * termFade * 0.14 * ambIntensity;

        // Precompute 4-octave dual-lobe Henyey-Greenstein phase weights (depends only on view-sun angle!)
        float msAtten = 0.45;
        float msContrib = lerp(0.46, 0.66, saturate(translucency * 0.55));
        float msEcc = 0.52;
        float silverMix = lerp(0.55, 0.80, saturate(silverLining * 0.5));

        float phaseOct[4];
        float cPow = 1.0;
        [unroll]
        for (int po = 0; po < 4; ++po)
        {
            float pFwd = CornetteShanksPhase(cosTheta, clamp(0.78 * cPow, -0.95, 0.95));
            float pBck = CornetteShanksPhase(cosTheta, clamp(-0.28 * cPow, -0.95, 0.95));
            phaseOct[po] = lerp(pBck, pFwd, silverMix);
            cPow *= msEcc;
        }

        // Precompute night moonlight base for this volumetric layer
        float3 moonBaseColor = float3(0.0, 0.0, 0.0);
        if (_PA_MoonParams.x >= 0.5 && _PA_MoonParams.z > 0.001)
        {
            float3 moonDir = normalize(_PA_MoonDirection.xyz + float3(0.0, 1e-6, 0.0));
            float moonZenith = dot(moonDir, midUp);
            float moonFade = smoothstep(-0.04, 0.04, moonZenith);
            if (moonFade > 0.001)
            {
                float3 transMoon = SampleTransmittanceLUT(transLUT, linearClampSamp, p, midHeight, max(moonZenith, 0.002));
                float cosMoon = dot(viewDir, moonDir);
                float moonPhase = CornetteShanksPhase(cosMoon, 0.78) * (0.30 * silverLining) + 0.09;
                moonBaseColor = transMoon * saturate(_PA_MoonColor.xyz) * (0.05 + 0.95 * saturate(_PA_MoonColor.w))
                    * _PA_MoonParams.z * moonFade * moonPhase * 0.42;
            }
        }

        bool hasUpperLayer = (idx + 1 < layerCount);

        // Distance-adaptive step sizing: tight steps overhead/midground, gently expanding toward distant horizon!
        float linearDt = marchSpan / (float)stepsPerLayer;
        float baseDt = clamp(linearDt * 0.72, 0.035, 1.85);
        float t = tEnter + jitter * baseDt;

        float3 layerAccum = float3(0.0, 0.0, 0.0);
        float layerTrans = 1.0;
        float firstHitT = -1.0;
        bool inCloud = false;

        // Extinction coefficient tuned for crisp, solid, cotton-like volumetric clouds (24 km^-1 at density = 1.0)
        float extinctionScale = densityScale * 24.0;
        float sunExtinctionScale = densityScale * 18.0;

        // Primary 3D Volumetric Raymarch Loop with 2x empty-space skipping + back-up refinement
        [loop]
        for (int s = 0; s < stepsPerLayer; ++s)
        {
            if (t >= maxRayDist || layerTrans < 0.01)
                break;

            // Gentle geometric step growth with distance keeps overhead puffs crisp while reaching 110 km!
            float distGrow = 1.0 + max(0.0, t - tEnter) * 0.022;
            float dt = min(baseDt * distGrow, max(0.03, maxRayDist - t));

            float3 localPosKm = localOriginKm + viewDir * t;
            float sampleAlt = length(localPosKm) - p.bottomRadius;
            float h = saturate((sampleAlt - altitudeKm) / thicknessKm);
            float3 worldSampleKm = float3(camHorizKm.x + localPosKm.x, sampleAlt, camHorizKm.y + localPosKm.z);

            // [2.3] Sample regional weather envelope ONCE and reuse across coarse, detail, near sun taps & ambient probe!
            float2 primaryStretchedXZ = PA_CloudStretchedXZ(worldSampleKm.xz, h, thicknessKm, wind.xy, wind.z, wind.w);
            PACloudWeatherCache wCache = SampleCloudWeatherEnvelope(primaryStretchedXZ, shapeType, coverage, macroScale);

            // Fast coarse macro density check (zero 3D detail or sun-marching in empty sky!)
            float coarseDens = SampleVolumetricCloudDensity3D_Cached(
                worldSampleKm, primaryStretchedXZ, altitudeKm, h, shapeType,
                softness, macroScale, detailStrength, wCache, false
            ) * horizonFade;

            if (coarseDens <= 0.001)
            {
                inCloud = false;
                t += dt * 1.85;
                continue;
            }

            // On entering a cloud from an empty stride, back up to capture razor-sharp cauliflower surface!
            if (!inCloud && s > 0)
            {
                t = max(tEnter, t - dt * 0.85);
                localPosKm = localOriginKm + viewDir * t;
                sampleAlt = length(localPosKm) - p.bottomRadius;
                h = saturate((sampleAlt - altitudeKm) / thicknessKm);
                worldSampleKm = float3(camHorizKm.x + localPosKm.x, sampleAlt, camHorizKm.y + localPosKm.z);
                primaryStretchedXZ = PA_CloudStretchedXZ(worldSampleKm.xz, h, thicknessKm, wind.xy, wind.z, wind.w);
            }
            inCloud = true;

            // Full 3D detail erosion evaluation reusing cached weather envelope (skips detail beyond 70 km)
            bool doStepDetail = useDetail && (t < 70.0);
            float dens = doStepDetail
                ? SampleVolumetricCloudDensity3D_Cached(
                    worldSampleKm, primaryStretchedXZ, altitudeKm, h, shapeType,
                    softness, macroScale, detailStrength, wCache, true) * horizonFade
                : coarseDens;

            if (dens > 0.001)
            {
                if (firstHitT < 0.0)
                    firstHitT = t;

                // ------------------------------------------------------------
                // HDRP-Style Short-Step Geometric Sun-Marching!
                // [2.3] Near taps (ls < 4) reuse cached 87 km weather envelope (saves 8+ 2D fetches/step!)
                // ------------------------------------------------------------
                float sunOD = 0.0;
                float prevOff = 0.0;
                [loop]
                for (int ls = 0; ls < sunSteps; ++ls)
                {
                    float curOff = PA_SUN_MARCH_OFFSETS[ls] * thicknessKm;
                    float segLen = max(0.015, curOff - prevOff);
                    float sampleOff = prevOff + segLen * 0.65;
                    prevOff = curOff;

                    float3 sunPosKm = worldSampleKm + p.sunDirection * sampleOff;
                    float sunH = (sunPosKm.y - altitudeKm) / thicknessKm;
                    if (sunH >= 1.0 || sunH <= 0.0)
                        break;

                    // [3.4] Detail erosion on tap #0 only for High/Ultra (sunSteps >= 6); skipped on Low/Medium!
                    bool sunDetail = doStepDetail && (ls == 0) && (sunSteps >= 6);
                    float sd;
                    if (ls < 4)
                    {
                        float2 sunStretchedXZ = PA_CloudStretchedXZ(sunPosKm.xz, sunH, thicknessKm, wind.xy, wind.z, wind.w);
                        sd = SampleVolumetricCloudDensity3D_Cached(
                            sunPosKm, sunStretchedXZ, altitudeKm, sunH, shapeType,
                            softness, macroScale, detailStrength, wCache, sunDetail
                        );
                    }
                    else
                    {
                        sd = SampleVolumetricCloudDensity3D(
                            sunPosKm, altitudeKm, thicknessKm, sunH, shapeType,
                            coverage, softness, macroScale, detailStrength,
                            wind.xy, wind.z, wind.w, false
                        );
                    }
                    sunOD += sd * segLen;
                }

                // Inter-layer cloud-on-cloud shadowing from upper stacked decks!
                if (hasUpperLayer && p.sunDirection.y > 0.05)
                {
                    float4 uGeom  = _PA_CloudLayerGeom[idx + 1];
                    float4 uShape = _PA_CloudLayerShape[idx + 1];
                    float4 uWind  = _PA_CloudLayerWind[idx + 1];
                    float dhUpper = max(0.0, uGeom.x - sampleAlt);
                    float2 projXZ = worldSampleKm.xz + p.sunDirection.xz * (dhUpper / max(0.15, p.sunDirection.y));
                    float uDens = SampleCloudLayerDensity(
                        projXZ, ((int)round(uGeom.w)) & 15, saturate(uShape.x), clamp(uShape.z, 0.05, 1.0),
                        max(0.05, uGeom.z), saturate(uShape.w), uWind.xy, uWind.z, uWind.w, false
                    );
                    sunOD += uDens * max(0.0, uShape.y) * 0.35;
                }

                float tauSun = sunOD * sunExtinctionScale;

                // ------------------------------------------------------------
                // [4.3] Configurable Multi-Scattering Octaves (2..4) + Beer-Powder
                // ------------------------------------------------------------
                float directScatter = 0.0;
                float aPow = 1.0;
                float bPow = 1.0;
                [unroll]
                for (int oct = 0; oct < 4; ++oct)
                {
                    if (oct < msOctaves)
                        directScatter += bPow * phaseOct[oct] * exp(-tauSun * aPow);
                    aPow *= msAtten;
                    bPow *= msContrib;
                }

                // Beer-Powder dark-edge sculpting (enhances crisp cauliflower crevice depth!)
                float powder = 1.0 - exp(-tauSun * 2.0);
                float powderMix = lerp(lerp(0.65, 1.0, powder), 1.0, saturate(cosTheta * 0.5 + 0.5));
                directScatter *= powderMix * 1.45;

                // ------------------------------------------------------------
                // Local Upward Sky Ambient Occlusion + Subtle Ground Bounce!
                // [3.5] High/Ultra (sunSteps >= 6): upward 3D AO probe reusing wCache;
                //       Low/Medium: fast zero-tap height-density AO approximation!
                // ------------------------------------------------------------
                float ambVis;
                if (sunSteps >= 6)
                {
                    float ambProbeH = saturate(h + 0.16);
                    float ambProbeDens = 0.0;
                    if (ambProbeH < 0.99)
                    {
                        float2 ambStretchedXZ = primaryStretchedXZ + float2(0.28, 0.06) * (0.16 * thicknessKm);
                        ambProbeDens = SampleVolumetricCloudDensity3D_Cached(
                            worldSampleKm + float3(0.0, thicknessKm * 0.16, 0.0),
                            ambStretchedXZ, altitudeKm, ambProbeH, shapeType,
                            softness, macroScale, detailStrength, wCache, false
                        );
                    }
                    ambVis = exp(-ambProbeDens * densityScale * 2.4);
                }
                else
                {
                    ambVis = exp(-dens * densityScale * 1.35 * (1.0 - h));
                }
                float heightAO = lerp(0.24, 1.05, pow(h, 0.55));
                float3 ambientLit = skyTopColor * (heightAO * lerp(0.45, 1.0, ambVis))
                                  + groundBounce * lerp(1.0, 0.15, h);

                float3 moonLit = moonBaseColor * lerp(1.0, 0.32, saturate(tauSun * 0.35));
                float3 stepLighting = (sunBaseColor * directScatter + ambientLit + moonLit) * cloudTint;

                // Exact energy-conserving analytical integration across step [t, t + dt]
                float sigmaT = dens * extinctionScale;
                float stepTrans = exp(-sigmaT * dt);
                float3 stepInt = stepLighting * (1.0 - stepTrans);

                layerAccum += layerTrans * stepInt;
                layerTrans *= stepTrans;
            }

            t += dt;
        }

        float layerAlpha = 1.0 - layerTrans;
        if (layerAlpha > 0.0005)
        {
            // Physical atmospheric aerial-perspective haze dissolving distant horizon clouds into sky
            float hitDistKm = (firstHitT > 0.0) ? firstHitT : tEnter;
            float avgAltKm = (camAltKm + altitudeKm + thicknessKm * 0.35) * 0.5;
            PAMediumSample fgMedium = SampleMedium(avgAltKm, p);
            float3 fgTrans = exp(-fgMedium.extinction * min(hitDistKm, 160.0) * 0.52);
            float fgVis = saturate(dot(fgTrans, float3(0.3333, 0.3333, 0.3334)));

            totalLuminance += totalTransmittance * layerAccum * fgTrans;
            totalTransmittance *= (1.0 - layerAlpha * fgVis);
        }
    }

    outRes.luminance = totalLuminance;
    outRes.transmittance = saturate(totalTransmittance);
    return outRes;
}

#endif // PHYSICAL_ATMOSPHERE_VOLUMETRIC_CLOUDS_HLSL

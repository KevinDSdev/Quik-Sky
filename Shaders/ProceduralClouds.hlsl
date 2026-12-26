#ifndef PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL
#define PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL

// ============================================================================
// Physical Atmosphere - Multi-Layer Procedural Sky Clouds
// Supports up to 6 artist-configured curved atmospheric cloud layers with
// 5 distinct cloud morphologies:
//   0: Cumulus       - Puffy cauliflower clusters with crisp backlit rims
//   1: Stratocumulus - Sweeping horizontal bands & layered rolling decks
//   2: Stratus       - Soft brooding overcast blankets & horizon breaks
//   3: Altocumulus   - Dappled cellular "mackerel sky" catching twilight pink
//   4: Cirrus        - High-altitude wind-swept feathery ice-crystal streaks
//
// Backed by a precomputed seamless 256x256 RGBA cloud noise atlas (_PACloudNoiseTex)
// so stacking 3-6 simultaneous layers runs at high framerates.
// ============================================================================

#define PA_MAX_CLOUD_LAYERS 6

#define PA_CLOUD_SHAPE_CUMULUS       0
#define PA_CLOUD_SHAPE_STRATOCUMULUS 1
#define PA_CLOUD_SHAPE_STRATUS       2
#define PA_CLOUD_SHAPE_ALTOCUMULUS   3
#define PA_CLOUD_SHAPE_CIRRUS        4

// Global multi-layer uniforms (sorted lowest altitude -> highest altitude by CPU)
float4 _PA_CloudGlobal;                           // x: enabled (1 = ProceduralLayered), y: layerCount (0..6), z: cloudShadowInMist, w: unused
float4 _PA_CloudLayerGeom[PA_MAX_CLOUD_LAYERS];   // x: altitudeKm, y: thicknessKm, z: scale, w: shapeType (0..4)
float4 _PA_CloudLayerShape[PA_MAX_CLOUD_LAYERS];  // x: coverage, y: density, z: softness, w: detailStrength
float4 _PA_CloudLayerWind[PA_MAX_CLOUD_LAYERS];   // xy: windOffsetKm + seedOffset, z: stretch, w: windAngleRad
float4 _PA_CloudLayerLight[PA_MAX_CLOUD_LAYERS];  // x: sunLightScale, y: ambientScale, z: silverLining, w: translucency
float4 _PA_CloudLayerTint[PA_MAX_CLOUD_LAYERS];   // xyz: linear tint, w: castMistShadows (0/1)

// Optional moonlight uniforms (declared here too so clouds catch silver lunar glow at night!)
float4 _PA_MoonDirection;
float4 _PA_MoonParams;
float4 _PA_MoonColor;

// _PACloudNoiseTex is generated once on startup; sampler_LinearRepeat comes from URP Core GlobalSamplers.hlsl
Texture2D<float4> _PACloudNoiseTex;

// ============================================================================
// Exact Cancellation-Free Ray-Sphere Shell Distance (km)
// Avoids catastrophic float32 precision loss from (R^2 - (R+h)^2) at R = 6360 km
// ============================================================================
float PA_RaySphereShellDist(float bottomRadius, float camAltKm, float shellAltKm, float viewDirY)
{
    float r0 = bottomRadius + camAltKm;
    float dh = shellAltKm - camAltKm;
    float b = r0 * viewDirY;
    float negC = dh * (2.0 * r0 + dh);
    float disc = b * b + negC;
    if (disc < 0.0)
        return -1.0;

    float sqrtDisc = sqrt(disc);
    if (dh >= 0.0)
        return (b >= 0.0) ? (negC / max(1e-5, sqrtDisc + b)) : (sqrtDisc - b);

    if (b >= 0.0)
        return -1.0;
    return (-negC) / max(1e-5, -b + sqrtDisc);
}

static const float2x2 PA_LAYER_ROT = float2x2(0.80, -0.60, 0.60, 0.80);

float2 PA_Rotate2D(float2 v, float angleRad)
{
    float s, c;
    sincos(angleRad, s, c);
    return float2(v.x * c - v.y * s, v.x * s + v.y * c);
}

// ============================================================================
// Multi-Shape Texture-Backed Cloud Density Field (Ultra-Fast: 3 Texture Taps!)
// _PACloudNoiseTex channels: R=PerlinFBM, G=BillowFBM, B=WorleyPuffs, A=Wisps
// ============================================================================
float SampleCloudLayerDensity(
    float2 posKm,
    int shapeType,
    float coverage,
    float softness,
    float macroScale,
    float detailStrength,
    float2 windOffsetKm,
    float stretch,
    float windAngleRad,
    bool highDetail)
{
    if (coverage <= 0.001)
        return 0.0;

    // Align coordinates to the layer's wind direction & apply artistic stretch
    float2 localKm = PA_Rotate2D(posKm - windOffsetKm, -windAngleRad);
    float safeStretch = clamp(stretch, 0.2, 5.0);
    float2 stretched = float2(localKm.x / safeStretch, localKm.y * safeStretch);

    // Base UV frequency (1 tile ≈ 28 km at macroScale = 1.0; combined with rotated octave -> zero tiling!)
    float2 uv0 = stretched * (0.036 * macroScale);
    float4 n0 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, uv0, 0);

    // Subtle domain warp breaks repetition and adds organic wind-swept structure
    float2 warp = (n0.ra - 0.5) * 0.16;

    // Secondary rotated octave (non-integer frequency ratio eliminates any visible repeat across 360° sky!)
    float2 uv1 = mul(PA_LAYER_ROT, uv0 + warp) * 2.17 + float2(0.37, 0.61);
    float4 n1 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, uv1, 0);

    float shapeVal = 0.0;
    float edgeErosion = 0.0;

    if (shapeType == PA_CLOUD_SHAPE_CUMULUS)
    {
        // Puffy cauliflower clusters: Perlin macro weather + Billow & Worley cellular tops!
        float macro = lerp(n0.r, n0.g, 0.45);
        float puffs = lerp(n0.b, n1.b, 0.45);
        shapeVal = saturate(macro * 0.65 + puffs * 0.45 - 0.08);
        if (highDetail)
        {
            float2 uv2 = mul(PA_LAYER_ROT, uv1) * 2.35 + float2(0.19, 0.83);
            float4 n2 = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, uv2, 0);
            edgeErosion = (1.0 - lerp(n1.b, n2.g, 0.5)) * detailStrength * 0.42;
        }
    }
    else if (shapeType == PA_CLOUD_SHAPE_STRATOCUMULUS)
    {
        // Sweeping layered horizontal banks with billowy edges
        float2 bandUV = float2(uv0.x * 0.65, uv0.y * 1.45) + warp * 0.7;
        float4 nb = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, bandUV, 0);
        shapeVal = saturate(nb.r * 0.55 + n1.g * 0.30 + nb.b * 0.22 - 0.05);
        if (highDetail)
        {
            edgeErosion = (1.0 - lerp(n1.a, n1.b, 0.45)) * detailStrength * 0.38;
        }
    }
    else if (shapeType == PA_CLOUD_SHAPE_STRATUS)
    {
        // Broad, soft, brooding overcast blankets with smooth backlit openings
        shapeVal = saturate(n0.r * 0.68 + n1.r * 0.24 + n1.a * 0.14 - 0.04);
        if (highDetail)
        {
            edgeErosion = (1.0 - n1.a) * detailStrength * 0.22;
        }
    }
    else if (shapeType == PA_CLOUD_SHAPE_ALTOCUMULUS)
    {
        // High-mid dappled "mackerel sky" rippled patches (iconic pastel twilight clouds!)
        float2 rippleUV = float2(uv0.x * 1.5, uv0.y * 2.6) + warp * 0.9;
        float4 nr = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, rippleUV, 0);
        float patchMask = smoothstep(0.28, 0.78, n0.r);
        float cells = lerp(nr.b, n1.b, 0.45);
        shapeVal = saturate(patchMask * (0.45 + 0.75 * cells));
        if (highDetail)
        {
            edgeErosion = (1.0 - n1.g) * detailStrength * 0.35;
        }
    }
    else // PA_CLOUD_SHAPE_CIRRUS
    {
        // Feathery wind-swept high-altitude ice-crystal streaks!
        float2 streakUV = float2(uv0.x * 0.45, uv0.y * 2.4) + float2(n0.r * 0.22, -n0.a * 0.14);
        float4 ns = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, streakUV, 0);
        float2 fineUV = float2(uv0.x * 0.95 + ns.a * 0.28, uv0.y * 4.8 + ns.r * 0.16);
        float4 nf = _PACloudNoiseTex.SampleLevel(sampler_LinearRepeat, fineUV, 0);
        shapeVal = saturate(lerp(ns.a, nf.a, 0.55) * (0.45 + 0.75 * n0.r));
        edgeErosion = (1.0 - nf.a) * detailStrength * 0.20;
    }

    float threshold = lerp(0.84, 0.16, saturate(coverage));
    float softWidth = max(0.04, softness * 0.34);

    float rawMask = smoothstep(threshold - softWidth * 0.3, threshold + softWidth + 0.12, shapeVal);
    if (rawMask <= 0.001)
        return 0.0;

    // Erode edges more than dense cloud cores so thin wisps stay delicate & cores stay sculptural
    float dens = saturate((rawMask - edgeErosion * lerp(1.0, 0.28, rawMask)) / max(0.2, 1.0 - edgeErosion * 0.4));
    return pow(dens, lerp(1.30, 0.75, softness));
}

// ============================================================================
// Cloud Phase Function (Silver Lining + Backlit Translucency)
// ============================================================================
float CloudPhaseFunction(float cosTheta, float silverLining)
{
    float forwardSharp = CornetteShanksPhase(cosTheta, 0.82);
    float forwardBroad = CornetteShanksPhase(cosTheta, 0.42);
    float backscatter  = CornetteShanksPhase(cosTheta, -0.22);

    float basePhase = lerp(backscatter, forwardBroad, 0.65);
    return basePhase + forwardSharp * silverLining * 0.38;
}

// ============================================================================
// Multi-Layer Cloud Evaluator (Loops over up to 6 altitude-sorted layers)
// ============================================================================
struct PACloudResult
{
    float3 luminance;
    float  transmittance;
};

// ============================================================================
// Evaluates ONE Fast Layered Cloud Shell (All 5 Shapes) with Scene-Depth Clip!
// Shared by BOTH ProceduralLayered Skybox AND Hybrid Volumetric+Shell Mode!
// ============================================================================
bool EvaluateSingleLayeredCloudShell(
    int idx,
    float3 localOriginKm,
    float2 camHorizKm,
    float camAltKm,
    float3 viewDir,
    float maxSceneDistKm,
    float cosTheta,
    float phaseSoft,
    float3 rayleighNorm,
    float sunSinSafe,
    float2 sunDirH,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    Texture2D<float4> msLUT,
    SamplerState linearClampSamp,
    out float3 outLayerLum,
    out float outLayerAlphaVis)
{
    outLayerLum = float3(0.0, 0.0, 0.0);
    outLayerAlphaVis = 0.0;

    float4 geom  = _PA_CloudLayerGeom[idx];
    float4 shape = _PA_CloudLayerShape[idx];
    float4 wind  = _PA_CloudLayerWind[idx];
    float4 light = _PA_CloudLayerLight[idx];
    float4 tint  = _PA_CloudLayerTint[idx];

    float altitudeKm     = max(0.3, geom.x);
    float thicknessKm    = max(0.15, geom.y);
    float macroScale     = max(0.05, geom.z);
    int   shapeType      = ((int)round(geom.w)) & 15;

    float coverage       = saturate(shape.x);
    float densityScale   = max(0.0, shape.y);
    float softness       = clamp(shape.z, 0.05, 1.0);
    float detailStrength = saturate(shape.w);

    if (coverage <= 0.001 || densityScale <= 0.001)
        return false;

    float tCloud = PA_RaySphereShellDist(p.bottomRadius, camAltKm, altitudeKm, viewDir.y);
    if (tCloud <= 0.0 || tCloud > maxSceneDistKm)
        return false;

    float horizonFade = (camAltKm < altitudeKm) ? smoothstep(0.004, 0.08, viewDir.y) : smoothstep(0.004, 0.08, -viewDir.y);
    if (horizonFade <= 0.001)
        return false;

    float3 hitLocalKm = localOriginKm + viewDir * tCloud;
    float2 cloudXZ = camHorizKm + hitLocalKm.xz;

    float baseDensity = SampleCloudLayerDensity(
        cloudXZ, shapeType, coverage, softness, macroScale, detailStrength,
        wind.xy, wind.z, wind.w, true
    ) * horizonFade;

    if (baseDensity <= 0.001)
        return false;

    float sunIntensity = max(0.0, light.x);
    float ambIntensity = max(0.0, light.y);
    float silverLining = max(0.0, light.z);
    float translucency = max(0.0, light.w);
    float3 cloudTint   = saturate(tint.xyz);

    float viewObliquity = rcp(max(0.20, abs(viewDir.y)));
    float isCirrus = (shapeType == PA_CLOUD_SHAPE_CIRRUS) ? 1.0 : 0.0;
    float effThick = min(thicknessKm, 2.5);
    float viewOD = baseDensity * densityScale * effThick * lerp(1.0, min(viewObliquity, 3.0), lerp(0.42, 0.20, isCirrus));
    float cloudTrans = exp(-viewOD * lerp(1.45, 0.85, isCirrus));
    float cloudAlpha = 1.0 - cloudTrans;

    float hitHeight = length(hitLocalKm);
    float3 hitUp = hitLocalKm / max(1e-5, hitHeight);
    float sunZenithAtCloud = dot(p.sunDirection, hitUp);

    float cloudAltActual = max(0.01, hitHeight - p.bottomRadius);
    float horizonCos = -sqrt(cloudAltActual * (2.0 * p.bottomRadius + cloudAltActual)) / max(1.0, hitHeight);
    float terminatorFade = smoothstep(horizonCos - 0.025, horizonCos + 0.025, sunZenithAtCloud);

    float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, hitHeight, max(sunZenithAtCloud, -0.04));
    float3 multiScatter = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, hitHeight, sunZenithAtCloud);
    float daySkyFactor = smoothstep(-0.12, 0.18, sunZenithAtCloud);

    float3 cloudLit;
    if (shapeType == PA_CLOUD_SHAPE_CIRRUS)
    {
        float cirrusPhase = lerp(0.15, CornetteShanksPhase(cosTheta, 0.68), 0.45);
        float3 cDirect = transToSun * p.sunIrradiance * terminatorFade * cirrusPhase * sunIntensity * 1.25;
        float3 cAmbient = multiScatter * p.multiScatteringStrength * p.sunIrradiance * 0.55 * ambIntensity;
        cloudLit = (cDirect + cAmbient) * cloudTint;
    }
    else
    {
        float marchScale = clamp(rcp(sunSinSafe) * 0.45, 0.4, 3.5) * effThick;

        float d1 = SampleCloudLayerDensity(cloudXZ + sunDirH * (marchScale * 0.25), shapeType, coverage, softness, macroScale, detailStrength, wind.xy, wind.z, wind.w, false);
        float d2 = SampleCloudLayerDensity(cloudXZ + sunDirH * (marchScale * 0.85), shapeType, coverage, softness, macroScale, detailStrength, wind.xy, wind.z, wind.w, false);
        float d3 = SampleCloudLayerDensity(cloudXZ + sunDirH * (marchScale * 2.10), shapeType, coverage, softness, macroScale, detailStrength, wind.xy, wind.z, wind.w, false);

        float ridgeHighlight = saturate((baseDensity - d1) * 1.9 + 0.55);
        float tauSun = (baseDensity * 0.45 + d1 * 0.70 + d2 * 0.85 + d3 * 0.65) * effThick * densityScale * 1.45;

        float beer0 = exp(-tauSun);
        float beer1 = exp(-tauSun * 0.30);
        float beer2 = exp(-tauSun * 0.09);

        float powder = 1.0 - exp(-tauSun * 2.2);
        float powderMix = lerp(lerp(0.65, 1.0, powder), 1.0, saturate(cosTheta * 0.5 + 0.5));

        float phasePrimary = CloudPhaseFunction(cosTheta, silverLining);
        float directScatter =
            beer0 * phasePrimary * powderMix * ridgeHighlight * 1.35 +
            beer1 * phaseSoft * (0.55 * translucency) +
            beer2 * (1.0 / (4.0 * PI)) * (0.28 * translucency);

        float3 sunDirectColor = transToSun * p.sunIrradiance * terminatorFade * directScatter * sunIntensity;
        float undersideAO = lerp(1.0, 0.40, saturate(baseDensity * 0.95));
        float3 skyAmbColor = (multiScatter * p.multiScatteringStrength * 0.70 + rayleighNorm * 0.042 * daySkyFactor)
            * p.sunIrradiance * undersideAO * ambIntensity;

        cloudLit = (sunDirectColor + skyAmbColor) * cloudTint;
    }

    // Cool silver-blue moonlight & lunar silver-lining on clouds at night
    if (_PA_MoonParams.x >= 0.5 && _PA_MoonParams.z > 0.001)
    {
        float3 moonDir = normalize(_PA_MoonDirection.xyz + float3(0.0, 1e-6, 0.0));
        float moonZenith = dot(moonDir, hitUp);
        float moonFade = smoothstep(-0.04, 0.04, moonZenith);
        if (moonFade > 0.001)
        {
            float3 transMoon = SampleTransmittanceLUT(transLUT, linearClampSamp, p, hitHeight, max(moonZenith, 0.002));
            float cosMoon = dot(viewDir, moonDir);
            float lunarSilver = CornetteShanksPhase(cosMoon, 0.78) * (0.28 * silverLining) + 0.08;
            float edgeGlow = lerp(1.0, 0.30, saturate(baseDensity * densityScale * 0.85));
            float3 moonRadiance = transMoon * saturate(_PA_MoonColor.xyz) * (0.05 + 0.95 * saturate(_PA_MoonColor.w))
                * _PA_MoonParams.z * moonFade * lunarSilver * edgeGlow * 0.35;
            cloudLit += moonRadiance * cloudTint;
        }
    }

    float avgAltKm = (camAltKm + altitudeKm) * 0.5;
    PAMediumSample fgMedium = SampleMedium(avgAltKm, p);
    float3 fgTrans = exp(-fgMedium.extinction * min(tCloud, 185.0) * lerp(0.62, 0.50, isCirrus));
    float fgVis = saturate(dot(fgTrans, float3(0.3333, 0.3333, 0.3334)));

    outLayerLum = cloudLit * (cloudAlpha * fgTrans);
    outLayerAlphaVis = cloudAlpha * fgVis;
    return true;
}

PACloudResult EvaluateProceduralClouds(
    float3 worldPosKm,
    float3 viewDir,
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
    if (_PA_CloudGlobal.x < 0.5 || layerCount <= 0 || viewDir.y <= 0.002)
        return outRes;

    float camAltKm = max(0.001, length(worldPosKm) - p.bottomRadius);
    float cosTheta = dot(viewDir, p.sunDirection);
    float phaseSoft = lerp(1.0 / (4.0 * PI), CornetteShanksPhase(cosTheta, 0.32), 0.5);

    float3 rayleighNorm = p.rayleighScattering / max(1e-5, p.rayleighScattering.x + p.rayleighScattering.y + p.rayleighScattering.z);
    float sunSinSafe = max(0.15, abs(p.sunDirection.y));
    float2 sunDirH = (length(p.sunDirection.xz) > 1e-4) ? normalize(p.sunDirection.xz) : float2(1.0, 0.0);

    float3 totalLuminance = float3(0.0, 0.0, 0.0);
    float totalTransmittance = 1.0;

    [loop]
    for (int idx = 0; idx < layerCount; ++idx)
    {
        if (totalTransmittance < 0.015)
            break;

        float3 layerLum;
        float layerAlphaVis;
        if (EvaluateSingleLayeredCloudShell(
            idx, worldPosKm, float2(0.0, 0.0), camAltKm, viewDir, 1e6,
            cosTheta, phaseSoft, rayleighNorm, sunSinSafe, sunDirH,
            p, transLUT, msLUT, linearClampSamp, layerLum, layerAlphaVis))
        {
            totalLuminance += totalTransmittance * layerLum;
            totalTransmittance *= (1.0 - layerAlphaVis);
        }
    }

    outRes.luminance = totalLuminance;
    outRes.transmittance = saturate(totalTransmittance);
    return outRes;
}

// ============================================================================
// Fast Multi-Layer Cloud Shadow Projection (for Volumetric Mist God Rays!)
// ============================================================================
float SampleProceduralCloudShadow(float3 posWS, PAAtmosphereParams p)
{
    int layerCount = clamp((int)round(_PA_CloudGlobal.y), 0, PA_MAX_CLOUD_LAYERS);
    float shadowStrength = saturate(_PA_CloudGlobal.z);

    if (_PA_CloudGlobal.x < 0.5 || layerCount <= 0 || shadowStrength <= 0.001 || p.sunDirection.y <= 0.01)
        return 1.0;

    float3 posKm = posWS * (p.worldMetersToKm * 0.001);
    float invSinSun = rcp(max(0.12, p.sunDirection.y));
    float accumOD = 0.0;

    // [3.6] Limit cloud-in-mist shadows to the primary (lowest) shadow-casting cloud deck!
    // Layers are sorted ascending by altitude, so breaking after the first shadow caster avoids
    // multiplying texture fetches by 6x at every mist step while preserving hero sunbeams!
    [loop]
    for (int idx = 0; idx < layerCount; ++idx)
    {
        if (_PA_CloudLayerTint[idx].w < 0.5)
            continue;

        float4 geom  = _PA_CloudLayerGeom[idx];
        float4 shape = _PA_CloudLayerShape[idx];
        float4 wind  = _PA_CloudLayerWind[idx];

        float coverage = saturate(shape.x);
        float density  = max(0.0, shape.y);
        if (coverage <= 0.001 || density <= 0.001)
            continue;

        float dh = max(0.0, geom.x - posKm.y);
        float2 projXZ = posKm.xz + p.sunDirection.xz * (dh * invSinSun);

        float d = SampleCloudLayerDensity(
            projXZ, ((int)round(geom.w)) & 15, coverage, clamp(shape.z, 0.05, 1.0),
            max(0.05, geom.z), saturate(shape.w), wind.xy, wind.z, wind.w, false
        );
        accumOD += d * density * 1.45;
        break;
    }

    float shadowTrans = exp(-accumOD);
    return lerp(1.0, shadowTrans, shadowStrength);
}

#endif // PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL

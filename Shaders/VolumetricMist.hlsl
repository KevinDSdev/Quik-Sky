#ifndef PHYSICAL_ATMOSPHERE_VOLUMETRIC_MIST_HLSL
#define PHYSICAL_ATMOSPHERE_VOLUMETRIC_MIST_HLSL

// ============================================================================
// Physical Atmosphere - Volumetric Ground Mist & Crepuscular Light Shafts
// Optimized for 16-step half-res raymarching with bilateral upsampling:
// - Shadow fade early-out skips shadow map lookups beyond cascade range
// - Fast 2-octave quintic 3D FBM noise
// - Adaptive step count on short rays (e.g. looking steeply upward)
// - Analytical slab clipping to mist ceiling
// ============================================================================

float4 _PA_MistParams;       // x: mode (0=Off, 1=AnalyticScattering, 2=Volumetric), y: density, z: baseHeightMeters, w: heightFalloffMeters
float4 _PA_MistParams2;      // x: maxDistanceMeters, y: startDistanceMeters, z: anisotropyG, w: sunScatterIntensity
float4 _PA_MistParams3;      // x: ambientIntensity, y: shadowStrength, z: noiseStrength, w: noiseScale
float4 _PA_MistAlbedo;       // xyz: linear mist albedo tint, w: raymarchSteps
float4 _PA_MistWind;         // xyz: world-space wind offset (windSpeed * time), w: halfResolutionFlag (1 = half-res)

// ============================================================================
// Fast Smooth 3D Value Noise & 2-Octave FBM (Zero Texture Lookups)
// ============================================================================
float PA_Hash31(float3 p)
{
    p = frac(p * float3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return frac((p.x + p.y) * p.z);
}

float PA_Noise3D(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    // Cubic Hermite smoothstep (faster than quintic, visually identical for soft mist)
    float3 u = f * f * (3.0 - 2.0 * f);

    float n000 = PA_Hash31(i + float3(0.0, 0.0, 0.0));
    float n100 = PA_Hash31(i + float3(1.0, 0.0, 0.0));
    float n010 = PA_Hash31(i + float3(0.0, 1.0, 0.0));
    float n110 = PA_Hash31(i + float3(1.0, 1.0, 0.0));
    float n001 = PA_Hash31(i + float3(0.0, 0.0, 1.0));
    float n101 = PA_Hash31(i + float3(1.0, 0.0, 1.0));
    float n011 = PA_Hash31(i + float3(0.0, 1.0, 1.0));
    float n111 = PA_Hash31(i + float3(1.0, 1.0, 1.0));

    float nx00 = lerp(n000, n100, u.x);
    float nx10 = lerp(n010, n110, u.x);
    float nx01 = lerp(n001, n101, u.x);
    float nx11 = lerp(n011, n111, u.x);

    float nxy0 = lerp(nx00, nx10, u.y);
    float nxy1 = lerp(nx01, nx11, u.y);
    return lerp(nxy0, nxy1, u.z);
}

float PA_MistFBM(float3 worldPos)
{
    float scale = max(1e-4, _PA_MistParams3.w);
    // Stretch noise slightly horizontally for realistic stratified mist banks
    float3 p = (worldPos - _PA_MistWind.xyz) * float3(scale, scale * 2.1, scale);

    // 2-octave FBM (33% fewer hashes than 3-octave, ideal for smooth volumetric fog)
    float val = PA_Noise3D(p) * 0.667;
    p = p * 2.11 + float3(13.1, 7.4, 19.7);
    val += PA_Noise3D(p) * 0.333;

    return saturate(val);
}

float SampleMistDensity(float3 posWS)
{
    float baseDensity = _PA_MistParams.y;
    float baseHeight  = _PA_MistParams.z;
    float invFalloff  = rcp(max(0.5, _PA_MistParams.w));

    float heightAboveBase = max(0.0, posWS.y - baseHeight);
    float heightFactor = exp(-heightAboveBase * invFalloff);
    if (heightFactor < 0.005)
        return 0.0;

    float noiseStrength = saturate(_PA_MistParams3.z);
    float noiseMod = 1.0;
    if (noiseStrength > 0.001)
    {
        float fbm = PA_MistFBM(posWS);
        float sculpted = smoothstep(0.20, 0.85, fbm);
        noiseMod = lerp(1.0, sculpted * 1.65, noiseStrength);
    }

    return baseDensity * heightFactor * noiseMod;
}

struct PAVolumetricMistResult
{
    float3 inScatter;
    float  transmittance;
};

// ============================================================================
// Overflow-Safe Closed-Form Exponential Height Optical Depth Integral
// Exact for any altitude from underground to space, zero raymarching!
// ============================================================================
float PA_IntegrateExpHeightSegment(float yA, float yB, float dt, float baseHeight, float falloff)
{
    float hA = max(0.0, yA - baseHeight);
    float hB = max(0.0, yB - baseHeight);
    float invH = rcp(max(0.5, falloff));
    float dH = (hB - hA) * invH;

    if (abs(dH) < 1e-4)
        return dt * exp(-0.5 * (hA + hB) * invH);

    // Both exp(-hA/H) and exp(-hB/H) are strictly in [0, 1] -> impossible to overflow!
    return dt * (exp(-hA * invH) - exp(-hB * invH)) / dH;
}

float PA_ComputeAnalyticHeightOpticalDepth(float yStart, float yEnd, float dist, float baseHeight, float falloff)
{
    if (dist <= 1e-4)
        return 0.0;

    bool startBelow = (yStart <= baseHeight);
    bool endBelow   = (yEnd   <= baseHeight);

    if (startBelow && endBelow)
        return dist;

    if (!startBelow && !endBelow)
        return PA_IntegrateExpHeightSegment(yStart, yEnd, dist, baseHeight, falloff);

    // Ray crosses baseHeight: split cleanly into constant-density lower segment + exponential upper segment
    float dy = yEnd - yStart;
    float fracCross = saturate((baseHeight - yStart) / (abs(dy) > 1e-5 ? dy : 1e-5));
    float dFirst = dist * fracCross;
    float dSecond = dist - dFirst;

    if (startBelow)
        return dFirst + PA_IntegrateExpHeightSegment(baseHeight, yEnd, dSecond, baseHeight, falloff);
    else
        return PA_IntegrateExpHeightSegment(yStart, baseHeight, dFirst, baseHeight, falloff) + dSecond;
}

// ============================================================================
// Mode 1: Non-Volumetric Analytic Atmospheric Scattering Fog (Zero Raymarch!)
// Instant closed-form height fog with exact Transmittance LUT, Dual-Lobe Mie
// forward sun scattering, and Multi-Scattering sky ambient fill.
// ============================================================================
PAVolumetricMistResult EvaluateAnalyticScatteringFog(
    float3 camPosWS,
    float3 viewDirWS,
    float sceneDistMeters,
    bool isSky,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    Texture2D<float4> msLUT,
    SamplerState linearClampSamp)
{
    PAVolumetricMistResult res;
    res.inScatter = float3(0.0, 0.0, 0.0);
    res.transmittance = 1.0;

    float baseDensity = _PA_MistParams.y;
    if (_PA_MistParams.x < 0.5 || baseDensity <= 1e-6)
        return res;

    float baseHeight = _PA_MistParams.z;
    float falloff    = max(0.5, _PA_MistParams.w);
    float maxDist    = max(1.0, _PA_MistParams2.x);
    float startDist  = max(0.0, _PA_MistParams2.y);

    float rayEnd = isSky ? maxDist : min(sceneDistMeters, maxDist);
    float marchDist = rayEnd - startDist;
    if (marchDist <= 0.05)
        return res;

    float yStart = camPosWS.y + viewDirWS.y * startDist;
    float yEnd   = camPosWS.y + viewDirWS.y * rayEnd;

    float integratedPath = PA_ComputeAnalyticHeightOpticalDepth(yStart, yEnd, marchDist, baseHeight, falloff);
    float opticalDepth = baseDensity * integratedPath;

    // Gentle sky-horizon attenuation so high-angle sky rays stay crisp
    if (isSky)
    {
        float skyMask = 1.0 - smoothstep(0.08, 0.45, max(0.0, viewDirWS.y));
        opticalDepth *= lerp(0.35, 1.0, skyMask);
    }

    float transmittance = exp(-opticalDepth);
    float scatterAmount = 1.0 - transmittance;
    if (scatterAmount <= 1e-5)
        return res;

    // Exact atmospheric transmittance & sky ambient at fog altitude
    float fogAltKm = max(0.001, p.cameraAltitude + max(0.0, baseHeight) * p.worldMetersToKm * 0.001);
    float viewHeight = p.bottomRadius + fogAltKm;
    float sunZenithCos = clamp(p.sunDirection.y, -1.0, 1.0);

    float sunHorizonFade = smoothstep(-0.04, 0.03, sunZenithCos);
    float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, max(sunZenithCos, 0.002));
    float3 multiScatter = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, viewHeight, sunZenithCos);

    // Dual-lobe Mie phase gives glowing golden forward-scattered sun haze + soft opposite-horizon fill
    float cosTheta = dot(viewDirWS, p.sunDirection);
    float g = clamp(_PA_MistParams2.z, 0.0, 0.95);
    float forwardPhase = CornetteShanksPhase(cosTheta, g);
    float softPhase = CornetteShanksPhase(cosTheta, -0.2);
    float phase = lerp(forwardPhase, softPhase, 0.24);

    float3 fogAlbedo = saturate(_PA_MistAlbedo.xyz);
    float sunScatterScale = max(0.0, _PA_MistParams2.w);
    float ambientScale = max(0.0, _PA_MistParams3.x);

    float3 directSunLight = transToSun * p.sunIrradiance * sunHorizonFade * phase * sunScatterScale * fogAlbedo;

    float3 rayleighNorm = p.rayleighScattering / max(1e-5, p.rayleighScattering.x + p.rayleighScattering.y + p.rayleighScattering.z);
    float daySkyFactor = smoothstep(-0.10, 0.20, sunZenithCos);
    float3 skyAmbient = (multiScatter * p.multiScatteringStrength * 0.65 + rayleighNorm * 0.035 * daySkyFactor) * p.sunIrradiance * ambientScale * fogAlbedo;

    // Subtle cool moonlight in-scattering in night fog
    float3 moonLight = float3(0.0, 0.0, 0.0);
    #if defined(PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL)
    if (_PA_MoonParams.x >= 0.5 && _PA_MoonParams.z > 0.001)
    {
        float3 moonDir = normalize(_PA_MoonDirection.xyz + float3(0.0, 1e-6, 0.0));
        float moonFade = smoothstep(-0.04, 0.04, moonDir.y);
        if (moonFade > 0.001)
        {
            float3 transMoon = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, max(moonDir.y, 0.002));
            float moonPhase = lerp(CornetteShanksPhase(dot(viewDirWS, moonDir), g), 0.08, 0.35);
            moonLight = transMoon * saturate(_PA_MoonColor.xyz) * (0.05 + 0.95 * saturate(_PA_MoonColor.w))
                * _PA_MoonParams.z * moonFade * moonPhase * fogAlbedo * 0.45;
        }
    }
    #endif

    res.inScatter = (directSunLight + skyAmbient + moonLight) * scatterAmount * p.skyExposure;
    res.transmittance = transmittance;
    return res;
}

// ============================================================================
// Mode 2: Full Volumetric Raymarched Mist & Crepuscular Light Shafts
// ============================================================================
PAVolumetricMistResult IntegrateVolumetricMist(
    float3 camPosWS,
    float3 viewDirWS,
    float sceneDistMeters,
    bool isSky,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    Texture2D<float4> msLUT,
    SamplerState linearClampSamp,
    float2 screenPixelPos)
{
    PAVolumetricMistResult res;
    res.inScatter = float3(0.0, 0.0, 0.0);
    res.transmittance = 1.0;

    if (_PA_MistParams.x < 1.5 || _PA_MistParams.y <= 1e-6)
        return res;

    float baseHeight = _PA_MistParams.z;
    float falloff    = max(0.5, _PA_MistParams.w);
    float maxDist    = max(1.0, _PA_MistParams2.x);
    float startDist  = max(0.0, _PA_MistParams2.y);

    float rayEnd = isSky ? maxDist : min(sceneDistMeters, maxDist);
    if (rayEnd <= startDist + 0.05)
        return res;

    // Analytically clip ray to the effective top of the mist slab (baseHeight + 5.5 * falloff)
    // so all raymarch steps concentrate tightly inside the actual mist volume.
    float mistCeilingY = baseHeight + falloff * 5.5;
    float tStart = startDist;
    float tEnd = rayEnd;

    if (camPosWS.y > mistCeilingY)
    {
        if (viewDirWS.y >= -1e-4)
            return res;
        float tEnter = (mistCeilingY - camPosWS.y) / viewDirWS.y;
        tStart = max(tStart, tEnter);
    }
    else if (viewDirWS.y > 1e-4)
    {
        float tExit = (mistCeilingY - camPosWS.y) / viewDirWS.y;
        tEnd = min(tEnd, tExit);
    }

    float marchRange = tEnd - tStart;
    if (marchRange <= 0.05)
        return res;

    // Adaptive step reduction on very short rays (e.g., looking steeply upward through a thin mist layer)
    int maxSteps = clamp((int)round(_PA_MistAlbedo.w), 8, 64);
    int stepCount = min(maxSteps, max(6, (int)ceil(marchRange * 0.45)));

    // Precompute sun transmittance & ambient sky bounce at mist layer altitude
    float mistAltKm = max(0.001, p.cameraAltitude + max(0.0, baseHeight) * p.worldMetersToKm * 0.001);
    float viewHeight = p.bottomRadius + mistAltKm;
    float sunZenithCos = clamp(p.sunDirection.y, -1.0, 1.0);

    float sunHorizonFade = smoothstep(-0.04, 0.03, sunZenithCos);
    float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, max(sunZenithCos, 0.002));
    float3 multiScatter = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, viewHeight, sunZenithCos);

    // Dual-lobe Mie phase: strong forward silver/golden lining + soft isotropic fill
    float cosTheta = dot(viewDirWS, p.sunDirection);
    float g = clamp(_PA_MistParams2.z, 0.0, 0.95);
    float forwardPhase = CornetteShanksPhase(cosTheta, g);
    float softPhase = CornetteShanksPhase(cosTheta, -0.2);
    float phase = lerp(forwardPhase, softPhase, 0.22);

    float3 mistAlbedo = saturate(_PA_MistAlbedo.xyz);
    float sunScatterScale = max(0.0, _PA_MistParams2.w);
    float ambientScale = max(0.0, _PA_MistParams3.x);
    float shadowStrength = saturate(_PA_MistParams3.y);

    float3 directSunLight = transToSun * p.sunIrradiance * sunHorizonFade * phase * sunScatterScale * mistAlbedo;

    float3 rayleighNorm = p.rayleighScattering / max(1e-5, p.rayleighScattering.x + p.rayleighScattering.y + p.rayleighScattering.z);
    float daySkyFactor = smoothstep(-0.10, 0.20, sunZenithCos);
    float3 skyAmbient = (multiScatter * p.multiScatteringStrength * 0.65 + rayleighNorm * 0.035 * daySkyFactor) * p.sunIrradiance * ambientScale * mistAlbedo;

    // Subtle cool moonlight ambient glow inside night volumetric mist
    #if defined(PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL)
    if (_PA_MoonParams.x >= 0.5 && _PA_MoonParams.z > 0.001)
    {
        float3 moonDir = normalize(_PA_MoonDirection.xyz + float3(0.0, 1e-6, 0.0));
        float moonFade = smoothstep(-0.04, 0.04, moonDir.y);
        if (moonFade > 0.001)
        {
            float3 transMoon = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, max(moonDir.y, 0.002));
            float moonPhase = lerp(CornetteShanksPhase(dot(viewDirWS, moonDir), g), 0.08, 0.35);
            skyAmbient += transMoon * saturate(_PA_MoonColor.xyz) * (0.05 + 0.95 * saturate(_PA_MoonColor.w))
                * _PA_MoonParams.z * moonFade * moonPhase * mistAlbedo * 0.45;
        }
    }
    #endif

    float jitter = PA_InterleavedGradientNoise(screenPixelPos);
    float invSteps = rcp((float)stepCount);
    float invFalloff15 = rcp(falloff * 1.5);
    float edgeFadeStart = maxDist * 0.85;
    float invEdgeFadeSpan = rcp(max(1e-3, maxDist - edgeFadeStart));

    float3 accumScatter = float3(0.0, 0.0, 0.0);
    float transmittance = 1.0;

    [loop]
    for (int i = 0; i < stepCount; ++i)
    {
        float u0 = (float)i * invSteps;
        float u1 = (float)(i + 1) * invSteps;

        // Quadratic distribution packs fine steps inside the near/mid shadow cascade range
        float f0 = lerp(u0, u0 * u0, 0.55);
        float f1 = lerp(u1, u1 * u1, 0.55);
        float dt = (f1 - f0) * marchRange;
        float tSample = tStart + lerp(f0, f1, jitter) * marchRange;

        float3 posWS = camPosWS + viewDirWS * tSample;
        float density = SampleMistDensity(posWS);

        if (density > 1e-6)
        {
            float shadowAtten = 1.0;
            #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
            if (shadowStrength > 0.001 && sunHorizonFade > 0.001)
            {
                // Fast distance check: skip shadow map fetch entirely beyond cascade shadow fade range!
                float shadowFade = GetMainLightShadowFade(posWS);
                if (shadowFade < 0.999)
                {
                    float4 shadowCoord = TransformWorldToShadowCoord(posWS, true);
                    float rawShadow = SampleMainLightRealtimeShadow(shadowCoord, true);
                    float fadedShadow = lerp(rawShadow, 1.0, shadowFade);
                    shadowAtten = lerp(1.0, fadedShadow, shadowStrength);
                }
            }
            #endif

            // Project overhead procedural cloud shadows into the volumetric mist for dramatic sunbeam breaks!
            #if defined(PHYSICAL_ATMOSPHERE_PROCEDURAL_CLOUDS_HLSL)
            if (sunHorizonFade > 0.001)
            {
                shadowAtten *= SampleProceduralCloudShadow(posWS, p);
            }
            #endif

            float edgeFade = 1.0 - saturate((tSample - edgeFadeStart) * invEdgeFadeSpan);
            float effectiveDensity = density * edgeFade;
            float stepTrans = exp(-effectiveDensity * dt);

            float depthAtten = lerp(1.0, 0.72, exp(-max(0.0, posWS.y - baseHeight) * invFalloff15));
            float3 lighting = directSunLight * shadowAtten + skyAmbient * depthAtten;

            // Since extinction == scattering (albedo folded into lighting), S / extinction simplifies cleanly to lighting * (1 - stepTrans)
            accumScatter += transmittance * lighting * (1.0 - stepTrans);
            transmittance *= stepTrans;

            if (transmittance < 0.015)
                break;
        }
    }

    res.inScatter = accumScatter * p.skyExposure;
    res.transmittance = transmittance;
    return res;
}

#endif // PHYSICAL_ATMOSPHERE_VOLUMETRIC_MIST_HLSL

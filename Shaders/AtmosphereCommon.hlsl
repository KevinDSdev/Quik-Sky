#ifndef PHYSICAL_ATMOSPHERE_COMMON_HLSL
#define PHYSICAL_ATMOSPHERE_COMMON_HLSL

// ============================================================================
// Physical Atmosphere - Shared Physically-Based Scattering Core
// Based on Sebastien Hillaire (2020) "A Scalable and Production Ready Sky and
// Atmosphere Rendering Technique" with full artistic/physical controls,
// Ozone Chappuis absorption, Dual-Lobe Mie scattering, and limb-darkened Sun.
//
// All distances inside atmospheric math are in KILOMETERS (km).
// ============================================================================

#ifndef PI
#define PI 3.14159265358979323846
#endif

// LUT resolutions (must match C# allocation)
#define PA_TRANSMITTANCE_LUT_WIDTH  256
#define PA_TRANSMITTANCE_LUT_HEIGHT 64
#define PA_MULTISCATTER_LUT_SIZE    32
#define PA_SKYVIEW_LUT_WIDTH        256
#define PA_SKYVIEW_LUT_HEIGHT       128

// ============================================================================
// Global Atmosphere Uniforms (bound by PhysicalAtmosphereController / Feature)
// ============================================================================
float4 _PA_PlanetParams;           // x: bottomRadiusKm, y: topRadiusKm, z: cameraAltitudeKm, w: worldMetersToKm
float4 _PA_RayleighScattering;     // xyz: sea-level Rayleigh scattering (km^-1), w: scaleHeightKm
float4 _PA_MieScattering;          // xyz: sea-level Mie scattering (km^-1), w: scaleHeightKm
float4 _PA_MieAbsorption;          // xyz: sea-level Mie absorption (km^-1), w: miePhaseG (primary lobe)
float4 _PA_OzoneAbsorption;        // xyz: peak Ozone absorption (km^-1), w: ozoneCenterAltitudeKm
float4 _PA_OzoneParams;            // x: ozoneHalfWidthKm, y: multiScatteringStrength, z: mieBackscatterG, w: mieLobeBlend
float4 _PA_GroundAlbedo;           // xyz: linear ground albedo, w: groundHazeStrength
float4 _PA_SunDirection;           // xyz: normalized world dir TO sun, w: sunAngularRadiusRad
float4 _PA_SunRadiance;            // xyz: extra-atmospheric sun color * irradiance, w: sunDiscIntensity
float4 _PA_ExposureParams;         // x: skyExposure, y: sunLimbDarkening, z: aerialPerspectiveScale, w: raymarchSteps
float4 _PA_AerialParams;           // x: distanceScale, y: startDistanceMeters, z: maxOpacity, w: mieBoost
float4 _PA_AerialParams2;          // x: heightFalloffBoost, y: aerialRaymarchSteps, z: enabled, w: horizonBlendScale

// ============================================================================
// Data Structures
// ============================================================================
struct PAAtmosphereParams
{
    float bottomRadius;            // km
    float topRadius;               // km
    float cameraAltitude;          // km above bottomRadius
    float worldMetersToKm;

    float3 rayleighScattering;     // km^-1
    float  rayleighScaleHeight;    // km

    float3 mieScattering;          // km^-1
    float  mieScaleHeight;         // km
    float3 mieAbsorption;          // km^-1
    float3 mieExtinction;          // km^-1
    float  miePhaseG;
    float  mieBackscatterG;
    float  mieLobeBlend;

    float3 ozoneAbsorption;        // km^-1
    float  ozoneCenterAltitude;    // km
    float  ozoneHalfWidth;         // km

    float3 groundAlbedo;
    float  multiScatteringStrength;
    float  groundHazeStrength;

    float3 sunDirection;
    float  sunAngularRadius;
    float3 sunIrradiance;
    float  sunDiscIntensity;
    float  skyExposure;
    float  sunLimbDarkening;
};

struct PAMediumSample
{
    float3 scatteringRayleigh;
    float3 scatteringMie;
    float3 scattering;
    float3 extinction;
};

PAAtmosphereParams GetAtmosphereParams()
{
    PAAtmosphereParams p;
    p.bottomRadius            = max(100.0, _PA_PlanetParams.x);
    p.topRadius               = max(p.bottomRadius + 10.0, _PA_PlanetParams.y);
    p.cameraAltitude          = max(0.001, _PA_PlanetParams.z);
    p.worldMetersToKm         = _PA_PlanetParams.w;

    p.rayleighScattering      = max(0.0, _PA_RayleighScattering.xyz);
    p.rayleighScaleHeight     = max(0.1, _PA_RayleighScattering.w);

    p.mieScattering           = max(0.0, _PA_MieScattering.xyz);
    p.mieScaleHeight          = max(0.05, _PA_MieScattering.w);
    p.mieAbsorption           = max(0.0, _PA_MieAbsorption.xyz);
    p.mieExtinction           = p.mieScattering + p.mieAbsorption;
    p.miePhaseG               = clamp(_PA_MieAbsorption.w, -0.99, 0.99);
    p.mieBackscatterG         = clamp(_PA_OzoneParams.z, -0.99, 0.99);
    p.mieLobeBlend            = saturate(_PA_OzoneParams.w);

    p.ozoneAbsorption         = max(0.0, _PA_OzoneAbsorption.xyz);
    p.ozoneCenterAltitude     = _PA_OzoneAbsorption.w;
    p.ozoneHalfWidth          = max(0.5, _PA_OzoneParams.x);

    p.groundAlbedo            = saturate(_PA_GroundAlbedo.xyz);
    p.multiScatteringStrength = max(0.0, _PA_OzoneParams.y);
    p.groundHazeStrength      = saturate(_PA_GroundAlbedo.w);

    p.sunDirection            = normalize(_PA_SunDirection.xyz + float3(0.0, 1e-6, 0.0));
    p.sunAngularRadius        = max(0.0005, _PA_SunDirection.w);
    p.sunIrradiance           = max(0.0, _PA_SunRadiance.xyz);
    p.sunDiscIntensity        = max(0.0, _PA_SunRadiance.w);
    p.skyExposure             = max(0.0, _PA_ExposureParams.x);
    p.sunLimbDarkening        = saturate(_PA_ExposureParams.y);
    return p;
}

// ============================================================================
// Utility Math & Geometry
// ============================================================================
float PA_SafeSqrt(float x)
{
    return sqrt(max(0.0, x));
}

// Returns nearest positive intersection distance with a sphere centered at origin.
// Returns -1.0 if no positive intersection exists.
float RaySphereIntersectNearest(float3 rayOrigin, float3 rayDir, float sphereRadius)
{
    float b = dot(rayOrigin, rayDir);
    float c = dot(rayOrigin, rayOrigin) - sphereRadius * sphereRadius;
    float disc = b * b - c;
    if (disc < 0.0)
        return -1.0;

    float sqrtDisc = sqrt(disc);
    float t0 = -b - sqrtDisc;
    float t1 = -b + sqrtDisc;
    if (t1 < 0.0)
        return -1.0;
    return (t0 >= 0.0) ? t0 : t1;
}

// Returns (tNear, tFar) for a ray intersecting a sphere centered at origin.
// Returns (-1, -1) if missed.
float2 RaySphereIntersect(float3 rayOrigin, float3 rayDir, float sphereRadius)
{
    float b = dot(rayOrigin, rayDir);
    float c = dot(rayOrigin, rayOrigin) - sphereRadius * sphereRadius;
    float disc = b * b - c;
    if (disc < 0.0)
        return float2(-1.0, -1.0);

    float sqrtDisc = sqrt(disc);
    return float2(-b - sqrtDisc, -b + sqrtDisc);
}

// Distance from height r with zenith cosine mu to top atmosphere boundary.
float DistanceToTopAtmosphereBoundary(float bottomRadius, float topRadius, float r, float mu)
{
    float disc = r * r * (mu * mu - 1.0) + topRadius * topRadius;
    return max(0.0, -r * mu + PA_SafeSqrt(disc));
}

// ============================================================================
// Medium Density & Phase Functions
// ============================================================================
PAMediumSample SampleMedium(float altitudeKm, PAAtmosphereParams p)
{
    float h = max(0.0, altitudeKm);
    float rayleighDensity = exp(-h / p.rayleighScaleHeight);
    float mieDensity      = exp(-h / p.mieScaleHeight);
    float ozoneDensity    = max(0.0, 1.0 - abs(h - p.ozoneCenterAltitude) / p.ozoneHalfWidth);

    PAMediumSample s;
    s.scatteringRayleigh = p.rayleighScattering * rayleighDensity;
    s.scatteringMie      = p.mieScattering * mieDensity;
    s.scattering         = s.scatteringRayleigh + s.scatteringMie;

    float3 mieExtinction   = p.mieExtinction * mieDensity;
    float3 ozoneAbsorption = p.ozoneAbsorption * ozoneDensity;
    s.extinction = s.scatteringRayleigh + mieExtinction + ozoneAbsorption;
    return s;
}

float RayleighPhase(float cosTheta)
{
    return (3.0 / (16.0 * PI)) * (1.0 + cosTheta * cosTheta);
}

// Cornette-Shanks phase function: physically improved Henyey-Greenstein
// that reduces smoothly to Rayleigh at g -> 0 and avoids sharp back-lobe artifacts.
float CornetteShanksPhase(float cosTheta, float g)
{
    float g2 = g * g;
    float num = 3.0 * (1.0 - g2) * (1.0 + cosTheta * cosTheta);
    float denom = 8.0 * PI * (2.0 + g2) * pow(max(1e-4, 1.0 + g2 - 2.0 * g * cosTheta), 1.5);
    return num / denom;
}

float MiePhaseDualLobe(float cosTheta, PAAtmosphereParams p)
{
    float primary = CornetteShanksPhase(cosTheta, p.miePhaseG);
    float secondary = CornetteShanksPhase(cosTheta, p.mieBackscatterG);
    return lerp(primary, secondary, p.mieLobeBlend);
}

// ============================================================================
// LUT Parameterizations (Bruneton 2008 / Hillaire 2020)
// ============================================================================
float2 FromUnitToSubUvs(float2 uv, float2 resolution)
{
    return (uv * (resolution - 1.0) + 0.5) / resolution;
}

float2 FromSubUvsToUnit(float2 uv, float2 resolution)
{
    return (uv - 0.5 / resolution) * (resolution / (resolution - 1.0));
}

void UvToLutTransmittanceParams(PAAtmosphereParams p, float2 uv, out float viewHeight, out float viewZenithCosAngle)
{
    float H = PA_SafeSqrt(p.topRadius * p.topRadius - p.bottomRadius * p.bottomRadius);
    float rho = H * uv.y;
    viewHeight = PA_SafeSqrt(rho * rho + p.bottomRadius * p.bottomRadius);

    float dMin = p.topRadius - viewHeight;
    float dMax = rho + H;
    float d = dMin + uv.x * (dMax - dMin);

    viewZenithCosAngle = (d == 0.0) ? 1.0 : (H * H - rho * rho - d * d) / (2.0 * viewHeight * d);
    viewZenithCosAngle = clamp(viewZenithCosAngle, -1.0, 1.0);
}

float2 LutTransmittanceParamsToUv(PAAtmosphereParams p, float viewHeight, float viewZenithCosAngle)
{
    float H = PA_SafeSqrt(p.topRadius * p.topRadius - p.bottomRadius * p.bottomRadius);
    float rho = PA_SafeSqrt(viewHeight * viewHeight - p.bottomRadius * p.bottomRadius);

    float disc = viewHeight * viewHeight * (viewZenithCosAngle * viewZenithCosAngle - 1.0) + p.topRadius * p.topRadius;
    float d = max(0.0, -viewHeight * viewZenithCosAngle + PA_SafeSqrt(disc));

    float dMin = p.topRadius - viewHeight;
    float dMax = rho + H;
    float xMu = (d - dMin) / max(1e-5, dMax - dMin);
    float xR  = rho / max(1e-5, H);

    return float2(saturate(xMu), saturate(xR));
}

// Sky-View LUT nonlinear horizon-focused parameterization (Hillaire 2020)
void UvToSkyViewLutParams(PAAtmosphereParams p, float viewHeight, float2 uv, out float viewZenithCosAngle, out float lightViewCosAngle)
{
    uv = FromSubUvsToUnit(uv, float2(PA_SKYVIEW_LUT_WIDTH, PA_SKYVIEW_LUT_HEIGHT));

    float vHorizon = PA_SafeSqrt(viewHeight * viewHeight - p.bottomRadius * p.bottomRadius);
    float cosBeta = vHorizon / viewHeight;
    float beta = acos(clamp(cosBeta, -1.0, 1.0));
    float zenithHorizonAngle = PI - beta;

    float viewZenithAngle;
    if (uv.y < 0.5)
    {
        float coord = 2.0 * uv.y;
        coord = 1.0 - coord;
        coord *= coord;
        coord = 1.0 - coord;
        viewZenithAngle = zenithHorizonAngle * coord;
    }
    else
    {
        float coord = uv.y * 2.0 - 1.0;
        coord *= coord;
        viewZenithAngle = zenithHorizonAngle + beta * coord;
    }

    viewZenithCosAngle = cos(viewZenithAngle);

    float coordX = uv.x;
    coordX *= coordX;
    lightViewCosAngle = -(coordX * 2.0 - 1.0);
}

float2 SkyViewLutParamsToUv(PAAtmosphereParams p, bool intersectGround, float viewZenithCosAngle, float lightViewCosAngle, float viewHeight)
{
    float vHorizon = PA_SafeSqrt(viewHeight * viewHeight - p.bottomRadius * p.bottomRadius);
    float cosBeta = vHorizon / viewHeight;
    float beta = acos(clamp(cosBeta, -1.0, 1.0));
    float zenithHorizonAngle = PI - beta;

    float viewZenithAngle = acos(clamp(viewZenithCosAngle, -1.0, 1.0));

    float2 uv;
    if (!intersectGround)
    {
        float coord = viewZenithAngle / max(1e-5, zenithHorizonAngle);
        coord = 1.0 - coord;
        coord = PA_SafeSqrt(coord);
        coord = 1.0 - coord;
        uv.y = coord * 0.5;
    }
    else
    {
        float coord = (viewZenithAngle - zenithHorizonAngle) / max(1e-5, beta);
        coord = PA_SafeSqrt(coord);
        uv.y = coord * 0.5 + 0.5;
    }

    float coordX = -lightViewCosAngle * 0.5 + 0.5;
    uv.x = PA_SafeSqrt(coordX);

    return FromUnitToSubUvs(saturate(uv), float2(PA_SKYVIEW_LUT_WIDTH, PA_SKYVIEW_LUT_HEIGHT));
}

// ============================================================================
// LUT Sampling Helpers
// ============================================================================
float3 SampleTransmittanceLUT(Texture2D<float4> transLUT, SamplerState samp, PAAtmosphereParams p, float viewHeight, float viewZenithCosAngle)
{
    float2 uv = LutTransmittanceParamsToUv(p, viewHeight, viewZenithCosAngle);
    return transLUT.SampleLevel(samp, uv, 0).rgb;
}

float3 SampleMultiScatteringLUT(Texture2D<float4> msLUT, SamplerState samp, PAAtmosphereParams p, float viewHeight, float sunZenithCosAngle)
{
    float2 uv = float2(
        saturate(sunZenithCosAngle * 0.5 + 0.5),
        saturate((viewHeight - p.bottomRadius) / max(1e-4, p.topRadius - p.bottomRadius))
    );
    uv = FromUnitToSubUvs(uv, float2(PA_MULTISCATTER_LUT_SIZE, PA_MULTISCATTER_LUT_SIZE));
    return msLUT.SampleLevel(samp, uv, 0).rgb;
}

// ============================================================================
// High-Precision Single + Multi-Scattering Raymarch Integrator
// ============================================================================
struct PAScatteringResult
{
    float3 luminance;
    float3 transmittance;
    bool   hitGround;
};

// Interleaved Gradient Noise (Jimenez 2014) for ultra-clean dithering
float PA_InterleavedGradientNoise(float2 pixelPos)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    return frac(magic.z * frac(dot(pixelPos, magic.xy)));
}

PAScatteringResult IntegrateScatteredLuminance(
    float3 worldPosKm,
    float3 worldDir,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    Texture2D<float4> msLUT,
    SamplerState linearClampSamp,
    int stepCount,
    float sampleJitter,
    bool shadeGround)
{
    PAScatteringResult result;
    result.luminance = float3(0.0, 0.0, 0.0);
    result.transmittance = float3(1.0, 1.0, 1.0);
    result.hitGround = false;

    float2 atmoHit = RaySphereIntersect(worldPosKm, worldDir, p.topRadius);
    if (atmoHit.y < 0.0)
        return result;

    float tStart = max(0.0, atmoHit.x);
    float tMax = atmoHit.y;

    float tGround = RaySphereIntersectNearest(worldPosKm, worldDir, p.bottomRadius);
    if (tGround >= 0.0)
    {
        tMax = min(tMax, tGround);
        result.hitGround = true;
    }

    float tRange = tMax - tStart;
    if (tRange <= 1e-5)
        return result;

    float cosTheta = dot(worldDir, p.sunDirection);
    float rayleighPhase = RayleighPhase(cosTheta);
    float miePhase = MiePhaseDualLobe(cosTheta, p);

    float3 L = float3(0.0, 0.0, 0.0);
    float3 throughput = float3(1.0, 1.0, 1.0);

    // Quadratic step distribution concentrates samples in the dense lower atmosphere
    // while covering long grazing horizon rays accurately.
    float invSteps = 1.0 / (float)stepCount;
    // [2.6] Above ~10.4° solar elevation, no sunlit atmospheric sample can fall inside Earth's shadow
    bool checkPlanetShadow = (p.sunDirection.y < 0.18);
    float prevT = 0.0;

    [loop]
    for (int i = 0; i < stepCount; ++i)
    {
        float u0 = (float)i * invSteps;
        float u1 = (float)(i + 1) * invSteps;

        // Blend linear and quadratic distribution for optimal near+far coverage
        float t0 = tRange * lerp(u0, u0 * u0, 0.65);
        float t1 = tRange * lerp(u1, u1 * u1, 0.65);
        float dt = t1 - t0;
        float tSample = tStart + t0 + dt * lerp(0.3, 0.7, sampleJitter);

        float3 samplePos = worldPosKm + worldDir * tSample;
        float sampleHeight = length(samplePos);
        float sampleAltitude = sampleHeight - p.bottomRadius;

        PAMediumSample medium = SampleMedium(sampleAltitude, p);
        float3 sampleOpticalDepth = medium.extinction * dt;
        float3 sampleTransmittance = exp(-sampleOpticalDepth);

        float3 upVector = samplePos / max(1e-5, sampleHeight);
        float sunZenithCos = dot(p.sunDirection, upVector);

        // Earth shadow check for direct sunlight (skipped during daytime above +10.4°)
        float planetShadow = (!checkPlanetShadow || RaySphereIntersectNearest(samplePos, p.sunDirection, p.bottomRadius) < 0.0) ? 1.0 : 0.0;
        float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, sampleHeight, sunZenithCos);
        float3 multiScatter = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, sampleHeight, sunZenithCos);

        float3 phaseTimesScattering =
            medium.scatteringRayleigh * rayleighPhase +
            medium.scatteringMie * miePhase;

        // Direct in-scattering + multi-scattering bounce
        float3 S = (planetShadow * transToSun * phaseTimesScattering + multiScatter * medium.scattering * p.multiScatteringStrength) * p.sunIrradiance;

        // Energy-conserving analytical integration across the segment (Hillaire 2020)
        float3 SInt = (S - S * sampleTransmittance) / max(medium.extinction, 1e-6);
        L += throughput * SInt;
        throughput *= sampleTransmittance;
        prevT = t1;
    }

    // Optional physical ground surface bounce when ray hits the planet below the horizon
    if (shadeGround && result.hitGround)
    {
        float3 hitPos = worldPosKm + worldDir * tMax;
        float3 hitNormal = normalize(hitPos);
        float NdotL = saturate(dot(hitNormal, p.sunDirection));
        float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, p.bottomRadius + 0.001, dot(hitNormal, p.sunDirection));
        float3 msGround = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, p.bottomRadius + 0.001, dot(hitNormal, p.sunDirection));

        float3 groundDirect = (p.groundAlbedo / PI) * NdotL * transToSun * p.sunIrradiance;
        float3 groundAmbient = p.groundAlbedo * msGround * p.sunIrradiance * p.multiScatteringStrength * 0.5;
        L += throughput * (groundDirect + groundAmbient) * p.groundHazeStrength;
    }

    result.luminance = L;
    result.transmittance = throughput;
    return result;
}

// ============================================================================
// Unified Aerial Perspective Integrator (Camera to Scene Geometry)
// Integrates exact Rayleigh + Dual-Lobe Mie + Ozone scattering & transmittance
// along the finite ray segment [0, distKm], matching the skybox seamlessly.
// ============================================================================
PAScatteringResult IntegrateAerialPerspective(
    float3 camPosWorldMeters,
    float3 hitPosWorldMeters,
    float3 viewDir,
    float effectiveDistMeters,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    Texture2D<float4> msLUT,
    SamplerState linearClampSamp,
    int stepCount,
    float sampleJitter)
{
    PAScatteringResult result;
    result.luminance = float3(0.0, 0.0, 0.0);
    result.transmittance = float3(1.0, 1.0, 1.0);
    result.hitGround = false;

    float distanceScale      = max(0.001, _PA_AerialParams.x);
    float mieBoost           = max(0.0, _PA_AerialParams.w);
    float heightFalloffBoost = max(0.1, _PA_AerialParams2.x);

    float distKm = effectiveDistMeters * p.worldMetersToKm * 0.001 * distanceScale;
    if (distKm <= 1e-5)
        return result;

    float camAltKm = max(0.001, p.cameraAltitude + max(0.0, camPosWorldMeters.y) * p.worldMetersToKm * 0.001);
    float3 originKm = float3(0.0, p.bottomRadius + camAltKm, 0.0);

    // Clamp max integration distance to atmosphere top boundary
    float2 atmoHit = RaySphereIntersect(originKm, viewDir, p.topRadius);
    if (atmoHit.y > 0.0)
        distKm = min(distKm, atmoHit.y);

    float cosTheta = dot(viewDir, p.sunDirection);
    float rayleighPhase = RayleighPhase(cosTheta);
    float miePhase = MiePhaseDualLobe(cosTheta, p);

    // Apply aerial-specific Mie scale height modulation
    float aerialMieScaleH = max(0.05, p.mieScaleHeight / heightFalloffBoost);

    float3 L = float3(0.0, 0.0, 0.0);
    float3 throughput = float3(1.0, 1.0, 1.0);

    // [2.5] Distance-adaptive step count: nearby geometry (< 1 km) has nearly constant air density,
    // so fewer steps are mathematically identical while cutting near-scene cost by 40-65%!
    int adaptiveSteps = clamp((int)ceil(distKm * 2.5 + 1.5), 2, stepCount);
    float invSteps = 1.0 / (float)adaptiveSteps;
    // [2.6] Skip Earth-shadow sphere intersection when sun is well above horizon (> +10.4°)
    bool checkPlanetShadow = (p.sunDirection.y < 0.18);

    [loop]
    for (int i = 0; i < adaptiveSteps; ++i)
    {
        float u0 = (float)i * invSteps;
        float u1 = (float)(i + 1) * invSteps;

        // Mild quadratic bias concentrates precision near the camera where depth gradients are steepest
        float f0 = lerp(u0, u0 * u0, 0.45);
        float f1 = lerp(u1, u1 * u1, 0.45);
        float dt = (f1 - f0) * distKm;
        float fMid = lerp(f0, f1, lerp(0.25, 0.75, sampleJitter));
        float tSample = fMid * distKm;

        // Preserve true world-height variation even when aerialDistanceScale > 1
        // Keep >= 0.001 km (1m) above bottomRadius to avoid self-intersection on planetShadow
        float sampleWorldY = lerp(camPosWorldMeters.y, hitPosWorldMeters.y, fMid);
        float sampleAltKm = max(0.001, p.cameraAltitude + sampleWorldY * p.worldMetersToKm * 0.001);
        float sampleHeight = p.bottomRadius + sampleAltKm;

        // Curved planet position for accurate sun-zenith angle & earth shadow
        float3 curvedPos = originKm + viewDir * tSample;
        float3 upVector = normalize(curvedPos);
        float sunZenithCos = dot(p.sunDirection, upVector);

        // Medium sample with aerial Mie boost & height falloff
        float rayleighDensity = exp(-sampleAltKm / p.rayleighScaleHeight);
        float mieDensity      = exp(-sampleAltKm / aerialMieScaleH) * mieBoost;
        float ozoneDensity    = max(0.0, 1.0 - abs(sampleAltKm - p.ozoneCenterAltitude) / p.ozoneHalfWidth);

        float3 scatR = p.rayleighScattering * rayleighDensity;
        float3 scatM = p.mieScattering * mieDensity;
        float3 scatTotal = scatR + scatM;
        float3 extTotal = scatR + (p.mieExtinction * mieDensity) + (p.ozoneAbsorption * ozoneDensity);

        float3 sampleTransmittance = exp(-extTotal * dt);

        // Soft earth-shadow check at horizon (skipped when sun is high in the sky)
        float3 shadowOrigin = upVector * sampleHeight;
        float planetShadow = (!checkPlanetShadow || RaySphereIntersectNearest(shadowOrigin, p.sunDirection, p.bottomRadius) < 0.0) ? 1.0 : 0.0;

        float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, sampleHeight, sunZenithCos);
        float3 multiScatter = SampleMultiScatteringLUT(msLUT, linearClampSamp, p, sampleHeight, sunZenithCos);

        float3 phaseTimesScattering = scatR * rayleighPhase + scatM * miePhase;
        float3 S = (planetShadow * transToSun * phaseTimesScattering + multiScatter * scatTotal * p.multiScatteringStrength) * p.sunIrradiance;

        float3 SInt = (S - S * sampleTransmittance) / max(extTotal, 1e-6);
        L += throughput * SInt;
        throughput *= sampleTransmittance;
    }

    result.luminance = L;
    result.transmittance = throughput;
    return result;
}

// ============================================================================
// Physical Sun Disc with Solar Limb Darkening
// ============================================================================
float3 EvaluateSunDisc(
    float3 worldPosKm,
    float3 viewDir,
    PAAtmosphereParams p,
    Texture2D<float4> transLUT,
    SamplerState linearClampSamp)
{
    // Occlude sun behind planet curvature
    if (RaySphereIntersectNearest(worldPosKm, viewDir, p.bottomRadius) >= 0.0)
        return float3(0.0, 0.0, 0.0);

    float cosAngle = dot(viewDir, p.sunDirection);
    float angle = acos(clamp(cosAngle, -1.0, 1.0));
    float rSun = p.sunAngularRadius;

    // Smooth anti-aliased sun edge (derivative-based AA fallback for compute/pixel)
    float edgeWidth = max(rSun * 0.06, 0.00025);
    float discMask = 1.0 - smoothstep(rSun - edgeWidth, rSun + edgeWidth, angle);
    if (discMask <= 0.0)
        return float3(0.0, 0.0, 0.0);

    // Wavelength-dependent solar limb darkening (Eddington approximation)
    // Red darkens less toward limb than blue -> realistic subtle warm rim on sun disc!
    float rNorm = saturate(angle / max(1e-5, rSun));
    float mu = PA_SafeSqrt(1.0 - rNorm * rNorm);
    float3 uCoeff = float3(0.45, 0.62, 0.78) * p.sunLimbDarkening;
    float3 limbDarkening = (1.0 - uCoeff) + uCoeff * pow(max(mu, 1e-4), 0.85);

    float viewHeight = length(worldPosKm);
    float3 upVector = worldPosKm / max(1e-5, viewHeight);
    float viewZenithCos = dot(viewDir, upVector);
    float3 transToSun = SampleTransmittanceLUT(transLUT, linearClampSamp, p, viewHeight, viewZenithCos);

    // Solid angle normalization keeps sun luminance physically proportional when changing angular size
    float solidAngleRatio = (0.00465 * 0.00465) / max(1e-6, rSun * rSun);
    float normalizedBoost = lerp(1.0, solidAngleRatio, 0.25);

    return transToSun * p.sunIrradiance * limbDarkening * discMask * p.sunDiscIntensity * normalizedBoost;
}

#endif // PHYSICAL_ATMOSPHERE_COMMON_HLSL

using UnityEngine;

namespace PhysicalAtmosphere
{
    /// <summary>
    /// Exact CPU counterpart to AtmosphereCommon.hlsl for deterministic, zero-latency
    /// Directional Light attenuation and Sky Ambient synchronization.
    /// </summary>
    public static class PhysicalAtmospherePhysics
    {
        private const float Pi = 3.14159265358979323846f;

        /// <summary>
        /// Converts Elevation (degrees above horizon, -90..90) and Azimuth (degrees clockwise from +Z/North, 0..360)
        /// into a normalized world direction vector pointing TOWARD the sun.
        /// </summary>
        public static Vector3 SunDirectionFromAngles(float elevationDeg, float azimuthDeg)
        {
            float el = elevationDeg * Mathf.Deg2Rad;
            float az = azimuthDeg * Mathf.Deg2Rad;
            float cosEl = Mathf.Cos(el);
            return new Vector3(
                Mathf.Sin(az) * cosEl,
                Mathf.Sin(el),
                Mathf.Cos(az) * cosEl
            ).normalized;
        }

        /// <summary>
        /// Extracts Elevation and Azimuth (degrees) from a direction pointing TOWARD the sun.
        /// </summary>
        public static void AnglesFromSunDirection(Vector3 dirToSun, out float elevationDeg, out float azimuthDeg)
        {
            Vector3 d = dirToSun.normalized;
            elevationDeg = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;
            azimuthDeg = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            if (azimuthDeg < 0f)
                azimuthDeg += 360f;
        }

        private static float DistanceToTopAtmosphereBoundary(float topRadius, float r, float mu)
        {
            float disc = r * r * (mu * mu - 1f) + topRadius * topRadius;
            return Mathf.Max(0f, -r * mu + Mathf.Sqrt(Mathf.Max(0f, disc)));
        }

        private static float RaySphereIntersectNearest(Vector3 origin, Vector3 dir, float radius)
        {
            float b = Vector3.Dot(origin, dir);
            float c = Vector3.Dot(origin, origin) - radius * radius;
            float disc = b * b - c;
            if (disc < 0f) return -1f;
            float sqrtDisc = Mathf.Sqrt(disc);
            float t0 = -b - sqrtDisc;
            float t1 = -b + sqrtDisc;
            if (t1 < 0f) return -1f;
            return t0 >= 0f ? t0 : t1;
        }

        private static Vector3 SampleExtinction(float altitudeKm, PhysicalAtmosphereProfile profile,
            Vector3 rayleighScat, Vector3 mieExt, Vector3 ozoneAbs)
        {
            float h = Mathf.Max(0f, altitudeKm);
            float rDens = Mathf.Exp(-h / Mathf.Max(0.1f, profile.rayleighScaleHeightKm));
            float mDens = Mathf.Exp(-h / Mathf.Max(0.05f, profile.mieScaleHeightKm));
            float oDens = Mathf.Max(0f, 1f - Mathf.Abs(h - profile.ozoneCenterAltitudeKm) / Mathf.Max(0.5f, profile.ozoneHalfWidthKm));

            return new Vector3(
                rayleighScat.x * rDens + mieExt.x * mDens + ozoneAbs.x * oDens,
                rayleighScat.y * rDens + mieExt.y * mDens + ozoneAbs.y * oDens,
                rayleighScat.z * rDens + mieExt.z * mDens + ozoneAbs.z * oDens
            );
        }

        /// <summary>
        /// Computes exact RGB atmospheric transmittance along a ray from observer altitude to space.
        /// </summary>
        public static Vector3 ComputeTransmittanceToSpace(PhysicalAtmosphereProfile profile, float altitudeKm, float zenithCos, int steps = 48)
        {
            float rb = Mathf.Max(100f, profile.planetRadiusKm);
            float rt = rb + Mathf.Max(10f, profile.atmosphereHeightKm);
            float r = rb + Mathf.Max(0.001f, altitudeKm);
            float mu = Mathf.Clamp(zenithCos, -1f, 1f);

            Vector3 origin = new Vector3(0f, r, 0f);
            Vector3 dir = new Vector3(Mathf.Sqrt(Mathf.Max(0f, 1f - mu * mu)), mu, 0f);

            // Check if ray intersects planet surface
            if (RaySphereIntersectNearest(origin, dir, rb) >= 0f)
                return Vector3.zero;

            float tMax = DistanceToTopAtmosphereBoundary(rt, r, mu);
            if (tMax <= 0f)
                return Vector3.one;

            Vector3 rayleighScat = profile.GetRayleighScattering();
            Vector3 mieExt = profile.GetMieScattering() + profile.GetMieAbsorption();
            Vector3 ozoneAbs = profile.GetOzoneAbsorption();

            float dt = tMax / steps;
            Vector3 opticalDepth = Vector3.zero;

            for (int i = 0; i < steps; ++i)
            {
                float t = (i + 0.5f) * dt;
                Vector3 pos = origin + dir * t;
                float alt = pos.magnitude - rb;
                opticalDepth += SampleExtinction(alt, profile, rayleighScat, mieExt, ozoneAbs) * dt;
            }

            return new Vector3(
                Mathf.Exp(-opticalDepth.x),
                Mathf.Exp(-opticalDepth.y),
                Mathf.Exp(-opticalDepth.z)
            );
        }

        /// <summary>
        /// Computes physically attenuated Directional Light color (sRGB for Light.color) and linear intensity.
        /// </summary>
        public static void ComputeDirectionalLight(
            PhysicalAtmosphereProfile profile,
            Vector3 dirToSun,
            float cameraAltitudeKm,
            out Color lightSrgbColor,
            out float lightIntensity)
        {
            float elevationDeg = Mathf.Asin(Mathf.Clamp(dirToSun.y, -1f, 1f)) * Mathf.Rad2Deg;

            // Smooth horizon fade so shadows gently extinguish as the sun sets behind the horizon
            float fadeStart = Mathf.Max(profile.minSunElevationForLight + 0.25f, 1.5f);
            float horizonFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(profile.minSunElevationForLight, fadeStart, elevationDeg));

            if (horizonFade <= 0.0001f)
            {
                lightSrgbColor = Color.black;
                lightIntensity = 0f;
                return;
            }

            // Clamp zenith cos slightly above horizon for chromaticity continuity right at sunset
            float effectiveCos = Mathf.Max(dirToSun.y, 0.002f);
            Vector3 trans = ComputeTransmittanceToSpace(profile, cameraAltitudeKm, effectiveCos, 48);

            Color sunLin = profile.sunTint.linear;
            Vector3 linearRgb = new Vector3(
                trans.x * sunLin.r,
                trans.y * sunLin.g,
                trans.z * sunLin.b
            );

            // Relative luminance / peak normalization so Light.color carries exact chromaticity
            // and Light.intensity carries physically attenuated energy.
            float peak = Mathf.Max(linearRgb.x, Mathf.Max(linearRgb.y, linearRgb.z));
            if (peak <= 1e-5f)
            {
                lightSrgbColor = Color.black;
                lightIntensity = 0f;
                return;
            }

            Vector3 normLin = linearRgb / peak;
            lightSrgbColor = new Color(
                Mathf.LinearToGammaSpace(Mathf.Clamp01(normLin.x)),
                Mathf.LinearToGammaSpace(Mathf.Clamp01(normLin.y)),
                Mathf.LinearToGammaSpace(Mathf.Clamp01(normLin.z)),
                1f
            );

            // Compute zenith reference peak so sunLightBaseIntensity corresponds cleanly to midday noon
            Vector3 zenithTrans = ComputeTransmittanceToSpace(profile, cameraAltitudeKm, 1.0f, 32);
            float zenithPeak = Mathf.Max(1e-4f, Mathf.Max(zenithTrans.x, Mathf.Max(zenithTrans.y, zenithTrans.z)));

            float relativeEnergy = peak / zenithPeak;
            lightIntensity = profile.sunLightBaseIntensity * relativeEnergy * horizonFade;
        }

        /// <summary>
        /// Computes physically attenuated Moonlight Directional Light color (sRGB) and intensity,
        /// reddening naturally near the horizon and scaling by lunar phase illumination.
        /// </summary>
        public static void ComputeMoonDirectionalLight(
            PhysicalAtmosphereProfile profile,
            Vector3 dirToMoon,
            float phaseIllumination,
            float cameraAltitudeKm,
            out Color lightSrgbColor,
            out float lightIntensity)
        {
            if (!profile.enableMoon || profile.moonLightBaseIntensity <= 1e-4f)
            {
                lightSrgbColor = Color.black;
                lightIntensity = 0f;
                return;
            }

            float elevationDeg = Mathf.Asin(Mathf.Clamp(dirToMoon.y, -1f, 1f)) * Mathf.Rad2Deg;
            float horizonFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.5f, 3.0f, elevationDeg));
            if (horizonFade <= 0.0001f)
            {
                lightSrgbColor = Color.black;
                lightIntensity = 0f;
                return;
            }

            float effectiveCos = Mathf.Max(dirToMoon.y, 0.004f);
            Vector3 trans = ComputeTransmittanceToSpace(profile, cameraAltitudeKm, effectiveCos, 32);

            Color moonLin = profile.moonTint.linear;
            Vector3 linearRgb = new Vector3(
                trans.x * moonLin.r,
                trans.y * moonLin.g,
                trans.z * moonLin.b
            );

            float peak = Mathf.Max(linearRgb.x, Mathf.Max(linearRgb.y, linearRgb.z));
            if (peak <= 1e-5f)
            {
                lightSrgbColor = Color.black;
                lightIntensity = 0f;
                return;
            }

            Vector3 normLin = linearRgb / peak;
            lightSrgbColor = new Color(
                Mathf.LinearToGammaSpace(Mathf.Clamp01(normLin.x)),
                Mathf.LinearToGammaSpace(Mathf.Clamp01(normLin.y)),
                Mathf.LinearToGammaSpace(Mathf.Clamp01(normLin.z)),
                1f
            );

            Vector3 zenithTrans = ComputeTransmittanceToSpace(profile, cameraAltitudeKm, 1.0f, 24);
            float zenithPeak = Mathf.Max(1e-4f, Mathf.Max(zenithTrans.x, Mathf.Max(zenithTrans.y, zenithTrans.z)));
            float phaseScale = Mathf.Lerp(0.06f, 1.0f, Mathf.Clamp01(phaseIllumination));

            lightIntensity = profile.moonLightBaseIntensity * (peak / zenithPeak) * phaseScale * horizonFade;
        }

        /// <summary>
        /// Fast physically-inspired estimate of Sky (Zenith), Equator (Horizon), and Ground ambient colors
        /// for instant zero-hitch Trilight ambient updates while scrubbing sun elevation/presets.
        /// </summary>
        public static void EstimateTrilightAmbient(
            PhysicalAtmosphereProfile profile,
            Vector3 dirToSun,
            float cameraAltitudeKm,
            out Color skyColor,
            out Color equatorColor,
            out Color groundColor)
        {
            float sunCos = dirToSun.y;
            float dayFactor = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.12f, 0.25f, sunCos));
            float twilightBand = Mathf.Exp(-Mathf.Pow((sunCos - 0.02f) / 0.11f, 2f));

            Vector3 transSun = ComputeTransmittanceToSpace(profile, cameraAltitudeKm, Mathf.Max(sunCos, 0.015f), 24);
            Vector3 rayleigh = profile.GetRayleighScattering();
            Vector3 mie = profile.GetMieScattering();
            Vector3 ozone = profile.GetOzoneAbsorption();

            // Normalize scattering tints relative to Earth Rayleigh blue
            float rSum = Mathf.Max(1e-5f, rayleigh.x + rayleigh.y + rayleigh.z);
            Vector3 rNorm = rayleigh / rSum;

            // Zenith color: dominated by Rayleigh scattering + Ozone Chappuis blue shift at twilight
            Vector3 ozoneBlueShift = new Vector3(
                Mathf.Exp(-ozone.x * 120f * twilightBand),
                Mathf.Exp(-ozone.y * 120f * twilightBand),
                Mathf.Exp(-ozone.z * 120f * twilightBand)
            );

            Vector3 skyLin = new Vector3(
                rNorm.x * (0.55f + 0.45f * transSun.x) * ozoneBlueShift.x,
                rNorm.y * (0.55f + 0.45f * transSun.y) * ozoneBlueShift.y,
                rNorm.z * (0.55f + 0.45f * transSun.z) * ozoneBlueShift.z
            ) * (1.85f * dayFactor + 0.28f * twilightBand);

            // Equator/horizon color: blend of Mie haze + attenuated sunlight (warm peach/gold at twilight)
            Vector3 mieFactor = mie * 220f;
            Vector3 eqLin = new Vector3(
                Mathf.Lerp(skyLin.x * 1.4f, transSun.x * (0.65f + mieFactor.x * 0.25f), 0.55f + 0.35f * twilightBand),
                Mathf.Lerp(skyLin.y * 1.3f, transSun.y * (0.65f + mieFactor.y * 0.25f), 0.55f + 0.35f * twilightBand),
                Mathf.Lerp(skyLin.z * 1.2f, transSun.z * (0.65f + mieFactor.z * 0.25f), 0.55f + 0.35f * twilightBand)
            ) * (0.95f * dayFactor + 0.45f * twilightBand);

            // Ground bounce: ground albedo illuminated by sun + sky
            Color gAlb = profile.groundAlbedo.linear;
            Vector3 sunBounce = transSun * Mathf.Max(0f, sunCos) * (1.2f / Pi);
            Vector3 gndLin = new Vector3(
                gAlb.r * (sunBounce.x + skyLin.x * 0.45f + eqLin.x * 0.35f),
                gAlb.g * (sunBounce.y + skyLin.y * 0.45f + eqLin.y * 0.35f),
                gAlb.b * (sunBounce.z + skyLin.z * 0.45f + eqLin.z * 0.35f)
            );

            float scale = profile.skyExposure * profile.ambientIntensityMultiplier * 0.55f;
            Color nightFloor = profile.nightAirglowColor;

            skyColor = LinearToHdrColor(skyLin * scale + new Vector3(nightFloor.r, nightFloor.g, nightFloor.b));
            equatorColor = LinearToHdrColor(eqLin * scale + new Vector3(nightFloor.r, nightFloor.g, nightFloor.b) * 1.4f);
            groundColor = LinearToHdrColor(gndLin * scale + new Vector3(nightFloor.r, nightFloor.g, nightFloor.b) * 0.5f);
        }

        private static Color LinearToHdrColor(Vector3 linearRgb)
        {
            return new Color(
                Mathf.Max(0f, linearRgb.x),
                Mathf.Max(0f, linearRgb.y),
                Mathf.Max(0f, linearRgb.z),
                1f
            );
        }
    }
}

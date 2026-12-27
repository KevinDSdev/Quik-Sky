using System;
using System.Collections.Generic;
using UnityEngine;

namespace PhysicalAtmosphere
{
    [System.AttributeUsage(System.AttributeTargets.Field)]
    public sealed class InspectorLabelAttribute : PropertyAttribute
    {
        public string Label { get; }
        public InspectorLabelAttribute(string label) => Label = label;
    }

    public enum AtmosphereQualityTier
    {
        [InspectorName("Performance (Fastest - Layered Clouds, Analytic Fog, SkyView LUT)")]
        Performance = 0,
        [InspectorName("Medium (Balanced - Half Res + 2x2 Temporal, 4 Sun, 3 MS, 85km)")]
        Medium = 1,
        [InspectorName("High (Default - 75% Res, 6 Sun, 4 MS, 110km)")]
        High = 2,
        [InspectorName("Ultra (Cinematic - Full Res, 7 Sun, 4 MS, 140km, Direct Sky)")]
        Ultra = 3,
        [InspectorName("Custom")]
        Custom = 4
    }

    public enum CloudMode
    {
        Off = 0,
        [InspectorName("Layered Shells (All Fast Shells)")]
        ProceduralLayered = 1,
        [InspectorName("Volumetric 3D (All Volumetric)")]
        Volumetric3D = 2,
        [InspectorName("Hybrid (Mix Layered Shells + Volumetric 3D)")]
        Hybrid = 3
    }

    public enum CloudLayerRenderMode
    {
        [InspectorName("Layered Shell (Fast)")]
        LayeredShell = 0,
        [InspectorName("Volumetric 3D (Raymarched)")]
        Volumetric3D = 1
    }

    public enum VolumetricCloudQuality
    {
        [InspectorName("Performance (Quarter Res + 2x2 Temporal, 24 Steps, 2 Sun, 2 MS, 55km)")]
        Low = 0,
        [InspectorName("Medium (Half Res + 2x2 Temporal, 40 Steps, 4 Sun, 3 MS, 85km)")]
        Medium = 1,
        [InspectorName("High (Default - 75% Res, 56 Steps, 6 Sun, 4 MS, 110km)")]
        High = 2,
        [InspectorName("Ultra (Cinematic - Full Res, 72 Steps, 7 Sun, 4 MS, 140km)")]
        Ultra = 3,
        [InspectorName("Custom")]
        Custom = 4
    }

    public enum VolumetricCloudResolution
    {
        [InspectorName("Half Resolution (50%)")]
        Half = 0,
        [InspectorName("Three-Quarter Resolution (75%)")]
        ThreeQuarter = 1,
        [InspectorName("Full Resolution (100% - Sharpest)")]
        Full = 2,
        [InspectorName("Quarter Resolution (25% - Fastest)")]
        Quarter = 3
    }

    public enum MistFogMode
    {
        Off = 0,
        [InspectorName("Analytic Scattering (Non-Volumetric)")]
        AnalyticScattering = 1,
        [InspectorName("Volumetric (3D Mist & God Rays)")]
        Volumetric = 2
    }

    public enum MoonControlMode
    {
        [InspectorName("Opposite Sun (Auto Day-Night Cycle)")]
        OppositeSun = 0,
        [InspectorName("Custom Elevation & Azimuth")]
        CustomAngles = 1
    }

    public enum CloudShapeType
    {
        Cumulus = 0,
        Stratocumulus = 1,
        Stratus = 2,
        Altocumulus = 3,
        Cirrus = 4
    }

    [Serializable]
    public class CloudLayerSettings
    {
        public string name = "Cloud Layer";
        public bool enabled = true;
        [Tooltip("Used when Cloud Mode is set to Hybrid: choose whether this layer renders as a fast Layered Shell or full Volumetric 3D.")]
        public CloudLayerRenderMode renderMode = CloudLayerRenderMode.Volumetric3D;
        public CloudShapeType shapeType = CloudShapeType.Stratocumulus;

        [Tooltip("Curved atmospheric shell altitude in km (layers automatically sort lowest -> highest on GPU).")]
        [Range(0.8f, 16f)] public float altitudeKm = 4.2f;

        [Tooltip("Sky coverage for this layer (0 = clear, 1 = overcast).")]
        [Range(0f, 1f)] public float coverage = 0.45f;

        [Tooltip("Optical thickness / opacity (lower = wispy translucent clouds letting sunlight glow through).")]
        [Range(0f, 3f)] public float density = 1.15f;

        [Tooltip("Edge softness / feathering.")]
        [Range(0.05f, 1f)] public float softness = 0.48f;

        [Tooltip("Cloud layer vertical thickness in km (in Volumetric 3D mode, 2.0-5.0 km creates dramatic towering cumulus domes).")]
        [Range(0.15f, 10f)] public float thicknessKm = 2.4f;

        [Tooltip("Pattern scale (smaller = massive sweeping cloud decks, larger = smaller scattered clouds).")]
        [Range(0.1f, 4f)] public float scale = 1.0f;

        [Tooltip("Fine edge erosion & billowing detail strength.")]
        [Range(0f, 1f)] public float detailStrength = 0.65f;

        [Tooltip("Elongates clouds along the wind direction (> 1 = sweeping streaks/bands).")]
        [Range(0.2f, 5f)] public float stretch = 1.0f;

        [Tooltip("Horizontal wind heading in degrees.")]
        [Range(0f, 360f)] public float windDirectionDeg = 25f;

        [Tooltip("Horizontal drift speed in km/sec.")]
        [Range(0f, 0.3f)] public float windSpeedKmPerSec = 0.025f;

        [Tooltip("Seed offset in km so multiple stacked layers never overlap identically.")]
        public Vector2 seedOffset = Vector2.zero;

        [Tooltip("Direct sunlight brightness on sunlit ridges & tops.")]
        [Range(0f, 3f)] public float sunLightIntensity = 1.35f;

        [Tooltip("Sky multi-scattering ambient light illuminating shadowed cloud bellies.")]
        [Range(0f, 3f)] public float ambientIntensity = 1.0f;

        [Tooltip("Forward-scattered silver/golden lining when looking toward the sun.")]
        [Range(0f, 3f)] public float silverLining = 1.25f;

        [Tooltip("Multi-scattering backlit translucency letting light pass through thin & medium clouds.")]
        [Range(0f, 2f)] public float translucency = 1.1f;

        [Tooltip("Optional albedo tint for this cloud layer.")]
        public Color tint = Color.white;

        [Tooltip("Allow this layer to cast overhead cloud shadows into Volumetric Mist.")]
        public bool castMistShadows = true;

        public static CloudLayerSettings CreateDefault(CloudShapeType type, int seedIndex = 0)
        {
            Vector2 seed = new Vector2(seedIndex * 11.7f + (int)type * 5.3f, seedIndex * 7.9f - (int)type * 3.1f);

            switch (type)
            {
                case CloudShapeType.Cumulus:
                    return new CloudLayerSettings
                    {
                        name = "Cumulus (Towering 3D)",
                        renderMode = CloudLayerRenderMode.Volumetric3D,
                        shapeType = CloudShapeType.Cumulus,
                        altitudeKm = 1.8f,
                        coverage = 0.48f,
                        density = 1.25f,
                        softness = 0.30f,
                        thicknessKm = 2.8f,
                        scale = 1.0f,
                        detailStrength = 0.82f,
                        stretch = 1.0f,
                        windDirectionDeg = 20f,
                        windSpeedKmPerSec = 0.020f,
                        seedOffset = seed,
                        sunLightIntensity = 1.45f,
                        ambientIntensity = 1.0f,
                        silverLining = 1.35f,
                        translucency = 0.95f,
                        castMistShadows = true
                    };

                case CloudShapeType.Stratocumulus:
                    return new CloudLayerSettings
                    {
                        name = "Stratocumulus (Layered Banks)",
                        renderMode = CloudLayerRenderMode.Volumetric3D,
                        shapeType = CloudShapeType.Stratocumulus,
                        altitudeKm = 4.2f,
                        coverage = 0.48f,
                        density = 1.15f,
                        softness = 0.48f,
                        thicknessKm = 1.3f,
                        scale = 0.95f,
                        detailStrength = 0.68f,
                        stretch = 1.45f,
                        windDirectionDeg = 32f,
                        windSpeedKmPerSec = 0.026f,
                        seedOffset = seed,
                        sunLightIntensity = 1.35f,
                        ambientIntensity = 1.0f,
                        silverLining = 1.25f,
                        translucency = 1.1f,
                        castMistShadows = true
                    };

                case CloudShapeType.Stratus:
                    return new CloudLayerSettings
                    {
                        name = "Stratus (Overcast Deck)",
                        renderMode = CloudLayerRenderMode.Volumetric3D,
                        shapeType = CloudShapeType.Stratus,
                        altitudeKm = 3.0f,
                        coverage = 0.72f,
                        density = 1.65f,
                        softness = 0.58f,
                        thicknessKm = 1.8f,
                        scale = 0.70f,
                        detailStrength = 0.45f,
                        stretch = 1.25f,
                        windDirectionDeg = 15f,
                        windSpeedKmPerSec = 0.018f,
                        seedOffset = seed,
                        sunLightIntensity = 1.25f,
                        ambientIntensity = 0.95f,
                        silverLining = 1.65f,
                        translucency = 1.15f,
                        castMistShadows = true
                    };

                case CloudShapeType.Altocumulus:
                    return new CloudLayerSettings
                    {
                        name = "Altocumulus (Dappled Twilight)",
                        renderMode = CloudLayerRenderMode.LayeredShell,
                        shapeType = CloudShapeType.Altocumulus,
                        altitudeKm = 6.4f,
                        coverage = 0.48f,
                        density = 0.90f,
                        softness = 0.42f,
                        thicknessKm = 0.85f,
                        scale = 1.30f,
                        detailStrength = 0.70f,
                        stretch = 1.35f,
                        windDirectionDeg = 48f,
                        windSpeedKmPerSec = 0.032f,
                        seedOffset = seed,
                        sunLightIntensity = 1.55f,
                        ambientIntensity = 1.05f,
                        silverLining = 1.35f,
                        translucency = 1.30f,
                        castMistShadows = false
                    };

                case CloudShapeType.Cirrus:
                default:
                    return new CloudLayerSettings
                    {
                        name = "Cirrus (High Feathery Wisps)",
                        renderMode = CloudLayerRenderMode.LayeredShell,
                        shapeType = CloudShapeType.Cirrus,
                        altitudeKm = 10.5f,
                        coverage = 0.42f,
                        density = 0.55f,
                        softness = 0.65f,
                        thicknessKm = 0.45f,
                        scale = 0.85f,
                        detailStrength = 0.60f,
                        stretch = 1.85f,
                        windDirectionDeg = 60f,
                        windSpeedKmPerSec = 0.045f,
                        seedOffset = seed,
                        sunLightIntensity = 1.35f,
                        ambientIntensity = 0.95f,
                        silverLining = 1.1f,
                        translucency = 1.35f,
                        castMistShadows = false
                    };
            }
        }
    }

    public enum AtmospherePreset
    {
        EarthClearMidday,
        PastelTwilight,
        AlpineGoldenBreakthrough,
        DustyAmberHaze,
        GoldenHour,
        ArcticDawn,
        OvercastStorm,
        AstronomicalTwilight,
        StarlitMoonlight,
        MartianDust
    }

    [CreateAssetMenu(fileName = "PhysicalAtmosphereProfile", menuName = "Physical Atmosphere/Atmosphere Profile", order = 1)]
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    public partial class PhysicalAtmosphereProfile : ScriptableObject
    {
        public static event System.Action<PhysicalAtmosphereProfile> ProfileChanged;

        [HideInInspector] [SerializeField] private MistFogMode m_PreferredFogMode = MistFogMode.AnalyticScattering;
        [HideInInspector] [SerializeField] private CloudMode m_PreferredCloudMode = CloudMode.Hybrid;

        private void OnValidate()
        {
            if (qualityTier != AtmosphereQualityTier.Performance)
            {
                m_PreferredFogMode = fogMode;
                if (cloudMode != CloudMode.Off)
                    m_PreferredCloudMode = cloudMode;
            }
            ProfileChanged?.Invoke(this);
        }
        // Standard Earth sea-level physical scattering/absorption coefficients (km^-1)
        // Reference: Hillaire (2020) / Bruneton (2008) spectral sRGB integration
        public static readonly Vector3 EarthRayleighCoeff = new Vector3(5.802e-3f, 13.558e-3f, 33.100e-3f);
        public static readonly Vector3 EarthMieScatterCoeff = new Vector3(3.996e-3f, 3.996e-3f, 3.996e-3f);
        public static readonly Vector3 EarthMieAbsorbCoeff = new Vector3(0.440e-3f, 0.440e-3f, 0.440e-3f);
        public static readonly Vector3 EarthOzoneAbsorbCoeff = new Vector3(0.650e-3f, 1.881e-3f, 0.085e-3f);

        [Header("Overall Quality Preset")]
        [Tooltip("Master quality tier applied across Skybox, Aerial Perspective, Mist, and Volumetric Clouds (preserved across all Sky Presets).")]
        public AtmosphereQualityTier qualityTier = AtmosphereQualityTier.High;

        [Header("Sun")]
        [Tooltip("Extra-atmospheric solar irradiance driving sky luminance.")]
        [Range(1f, 80f)] public float solarIrradiance = 28f;

        [Tooltip("Base extra-atmospheric solar tint before atmospheric attenuation.")]
        public Color sunTint = new Color(1.0f, 0.985f, 0.96f, 1.0f);

        [Tooltip("Apparent angular diameter of the sun in degrees (Earth real = 0.533).")]
        [Range(0.2f, 15f)] public float sunAngularDiameter = 0.533f;

        [Tooltip("Brightness multiplier for the visible sun disc (for HDR bloom).")]
        [Range(0f, 100f)] public float sunDiscIntensity = 18f;

        [Tooltip("Physical solar limb darkening strength (0 = flat disc, 1 = full Eddington darkening).")]
        [Range(0f, 1f)] public float sunLimbDarkening = 0.78f;

        [Header("Air (Rayleigh Scattering)")]
        [Tooltip("Multiplier for molecular air scattering density (1.0 = Earth).")]
        [Range(0f, 5f)] public float rayleighDensity = 1.0f;

        [Tooltip("Artistic tint applied to Rayleigh scattering coefficients.")]
        public Color rayleighTint = Color.white;

        [Tooltip("Rayleigh exponential scale height in km (Earth = 8.0 km).")]
        [Range(0.5f, 25f)] public float rayleighScaleHeightKm = 8.0f;

        [Header("Aerosols & Dust (Mie Scattering)")]
        [Tooltip("Multiplier for atmospheric dust/haze/aerosols (1.0 = clear Earth, 3-6 = heavy haze).")]
        [Range(0f, 12f)] public float mieDensity = 1.15f;

        [Tooltip("Artistic tint for Mie aerosol scattering (warm ochre for dusty atmospheres).")]
        public Color mieTint = new Color(1.0f, 0.98f, 0.95f, 1.0f);

        [Tooltip("Multiplier for Mie aerosol light absorption (higher = darker, smokier/dustier haze).")]
        [Range(0f, 8f)] public float mieAbsorptionScale = 1.0f;

        [Tooltip("Mie exponential scale height in km (Earth = 1.2 km).")]
        [Range(0.1f, 10f)] public float mieScaleHeightKm = 1.2f;

        [Tooltip("Primary forward-scattering anisotropy g (0.75-0.88 gives realistic solar aureole).")]
        [Range(0f, 0.97f)] public float mieAnisotropy = 0.80f;

        [Tooltip("Secondary lobe anisotropy for soft horizon/backscatter haze.")]
        [Range(-0.8f, 0.6f)] public float mieBackscatterAnisotropy = -0.15f;

        [Tooltip("Blend weight of secondary Mie lobe (0.1-0.25 softens distant horizon haze).")]
        [Range(0f, 0.6f)] public float mieBackscatterBlend = 0.16f;

        [Header("Ozone (Twilight & Deep Zenith Blue)")]
        [Tooltip("Ozone Chappuis band absorption (1.0 = Earth; higher intensifies twilight blue & Belt of Venus pink).")]
        [Range(0f, 4f)] public float ozoneDensity = 1.15f;

        [Tooltip("Artistic tint for Ozone absorption spectrum.")]
        public Color ozoneTint = Color.white;

        [Tooltip("Peak altitude of ozone layer in km (Earth = 25 km).")]
        [Range(5f, 60f)] public float ozoneCenterAltitudeKm = 25.0f;

        [Tooltip("Half-width of ozone tent profile in km (Earth = 15 km).")]
        [Range(2f, 35f)] public float ozoneHalfWidthKm = 15.0f;

        [Header("Planet & Multi-Scattering")]
        [Tooltip("Planet radius in km (Earth = 6360 km).")]
        [Range(200f, 20000f)] public float planetRadiusKm = 6360.0f;

        [Tooltip("Atmosphere thickness above planet surface in km (Earth = 100 km).")]
        [Range(20f, 250f)] public float atmosphereHeightKm = 100.0f;

        [Tooltip("Base observer altitude above sea level in km (0.2 = 200m, 2.5 = alpine mountains).")]
        [Range(0.005f, 80f)] public float baseAltitudeKm = 0.2f;

        [Tooltip("Conversion factor from Unity world units to meters (1.0 = 1 unit is 1 meter).")]
        [Range(0.01f, 100f)] public float worldMetersToKm = 1.0f;

        [Tooltip("Multi-scattering bounce intensity (1.0 = physically accurate).")]
        [Range(0f, 3f)] public float multiScatteringStrength = 1.0f;

        [Tooltip("Average planet ground reflectance contributing to sky bounce light.")]
        public Color groundAlbedo = new Color(0.24f, 0.26f, 0.29f, 1.0f);

        [Tooltip("Visibility of atmospheric ground hemisphere below horizon.")]
        [Range(0f, 1.5f)] public float groundHazeStrength = 1.0f;

        [Header("Aerial Perspective (Distance Haze)")]
        [Tooltip("Enable physically unified atmospheric perspective on scene geometry (replaces legacy Unity fog).")]
        public bool enableAerialPerspective = true;

        [Tooltip("Compresses real-world km atmospheric depth for game-sized scenes (1 = true Earth scale, 4-15 = dramatic mountain/city haze).")]
        [Range(0.1f, 50f)] public float aerialDistanceScale = 4.0f;

        [Tooltip("Optional clear zone near the camera in meters before atmospheric haze begins.")]
        [Range(0f, 500f)] public float aerialStartDistanceMeters = 0.0f;

        [Tooltip("Maximum atmospheric veil opacity (1.0 = full physical merge into horizon sky).")]
        [Range(0f, 1f)] public float aerialMaxOpacity = 1.0f;

        [Tooltip("Boosts low-altitude Mie aerosol scattering in aerial perspective (great for golden sunset haze).")]
        [Range(0f, 5f)] public float aerialMieBoost = 1.1f;

        [Tooltip("Scales aerosol height falloff in aerial perspective (higher concentrates haze in lower valleys/sea level).")]
        [Range(0.2f, 4f)] public float aerialHeightFalloffBoost = 1.0f;

        [Tooltip("Per-pixel integration steps for aerial perspective (higher = smoother height/horizon gradients).")]
        [Range(6, 32)] public int aerialRaymarchSteps = 16;

        [Header("Height Fog & Volumetric Mist")]
        [Tooltip("Off = disabled. Analytic Scattering = fast non-volumetric physical light-scattering height fog (zero raymarching). Volumetric = 3D noise mist & shadow-map god rays.")]
        public MistFogMode fogMode = MistFogMode.AnalyticScattering;

        [Tooltip("Fog / mist extinction density (0.002 = light coastal haze, 0.02-0.05 = thick valley/ocean mist).")]
        [Range(0f, 0.15f)] public float mistDensity = 0.008f;

        [Tooltip("Linear albedo tint of the fog/mist particles (cool white for alpine fog, warm ochre for dusty sea mist).")]
        public Color mistAlbedo = new Color(0.95f, 0.97f, 1.0f, 1.0f);

        [Tooltip("World-space Y elevation where fog/mist density peaks (e.g. water level or valley floor).")]
        public float mistBaseHeight = 0.0f;

        [Tooltip("Exponential height falloff in meters (small = tight surface mist, large = towering valley fog).")]
        [Range(1f, 300f)] public float mistHeightFalloff = 18.0f;

        [Tooltip("Maximum distance in meters for height fog / volumetric mist.")]
        [Range(20f, 5000f)] public float mistMaxDistance = 600.0f;

        [Tooltip("Near clear distance in meters before height fog / mist starts.")]
        [Range(0f, 100f)] public float mistStartDistance = 0.0f;

        [Tooltip("Forward-scattering Mie anisotropy g for sunlit glow / god rays (0.72-0.88 gives dramatic silver/golden sun scattering).")]
        [Range(0f, 0.95f)] public float mistAnisotropy = 0.78f;

        [Tooltip("Direct sunlight scattering multiplier inside the fog/mist.")]
        [Range(0f, 8f)] public float mistSunScatterIntensity = 2.2f;

        [Tooltip("Sky ambient light multiplier illuminating shadowed / unlit fog.")]
        [Range(0f, 4f)] public float mistAmbientIntensity = 1.0f;

        [Header("Volumetric Mist Options (Only used when Fog Mode = Volumetric)")]
        [Tooltip("How strongly Directional Light shadows carve volumetric light shafts / god rays (1 = full shafts).")]
        [Range(0f, 1f)] public float mistShadowStrength = 0.95f;

        [Tooltip("3D FBM billowing wisp modulation strength (0 = smooth height mist, 1 = dramatic swirling banks).")]
        [Range(0f, 1f)] public float mistNoiseStrength = 0.55f;

        [Tooltip("World-space frequency of 3D mist noise (smaller = larger cloud-like fog banks).")]
        [Range(0.001f, 0.1f)] public float mistNoiseScale = 0.015f;

        [Tooltip("World-space drift velocity (meters/sec) for animated mist wisps.")]
        public Vector3 mistWindSpeed = new Vector3(1.5f, 0.15f, 0.6f);

        [Tooltip("Raymarch step count for volumetric mist & shadow shafts (16 with half-res bilateral upsample is fast and smooth).")]
        [Range(8, 64)] public int mistRaymarchSteps = 16;

        [InspectorLabel("Mist Half Resolution (Enable for Better Performance)")]
        [Tooltip("Render volumetric mist at half resolution (~4x faster) with depth-aware bilateral upsampling.")]
        public bool mistHalfResolution = false;

        [Header("Clouds (Multi-Layer Procedural & Volumetric Stack)")]
        [Tooltip("Off = disabled. Layered Shells = all fast curved shells. Volumetric 3D = all full 3D raymarched. Hybrid = mix Layered Shells and Volumetric 3D per layer in the same stack!")]
        public CloudMode cloudMode = CloudMode.Hybrid;

        [Tooltip("Performance vs. visual fidelity preset for Volumetric 3D clouds.")]
        public VolumetricCloudQuality volumetricCloudQuality = VolumetricCloudQuality.High;

        [Tooltip("Raymarch steps per volumetric cloud layer (used when Quality = Custom).")]
        [Range(12, 96)] public int volumetricCloudSteps = 56;

        [Tooltip("3D sun-marching self-shadow steps inside volumetric clouds (used when Quality = Custom).")]
        [Range(2, 8)] public int volumetricCloudSunSteps = 6;

        [Tooltip("Multi-scattering octaves inside volumetric clouds (2 = fastest, 4 = richest translucency; used when Quality = Custom).")]
        [Range(2, 4)] public int volumetricCloudMsOctaves = 4;

        [Tooltip("Max volumetric cloud raymarch horizon distance in km (55 km = fastest, 110-140 km = full horizon; used when Quality = Custom).")]
        [Range(40f, 160f)] public float volumetricCloudMaxHorizonKm = 110f;

        [Tooltip("Enable high-frequency 3D Worley detail erosion on volumetric clouds (used when Quality = Custom).")]
        public bool volumetricCloudDetailErosion = true;

        [Tooltip("Enable 2x2 temporal checkerboard reprojection (4x fewer raymarched cloud pixels per frame; used when Quality = Custom).")]
        public bool volumetricCloudTemporalReprojection = false;

        [Tooltip("Render resolution for Volumetric 3D clouds (used when Quality = Custom; Quarter, Half & ThreeQuarter use depth-aware bilateral upsampling).")]
        public VolumetricCloudResolution volumetricCloudResolution = VolumetricCloudResolution.ThreeQuarter;

        [Tooltip("Strength of overhead cloud shadows projected into Volumetric Mist (from layers with Cast Mist Shadows enabled).")]
        [Range(0f, 1f)] public float cloudShadowInMist = 0.7f;

        public void GetResolvedVolumetricCloudQuality(
            out int steps,
            out int sunSteps,
            out bool detailErosion,
            out VolumetricCloudResolution resolution)
        {
            GetResolvedVolumetricCloudQuality(out steps, out sunSteps, out _, out _, out detailErosion, out _, out _, out resolution);
        }

        public void GetResolvedVolumetricCloudQuality(
            out int steps,
            out int sunSteps,
            out int msOctaves,
            out float maxHorizonKm,
            out bool detailErosion,
            out bool temporalReprojection,
            out bool fastWeather,
            out VolumetricCloudResolution resolution)
        {
            switch (volumetricCloudQuality)
            {
                case VolumetricCloudQuality.Low:
                    // Performance Tier: Quarter-Res + 2x2 Temporal Reprojection + 2 Sun Steps + 2 MS Octaves + 55 km Cap + Fast Weather (No 3D Erosion)
                    steps = 24;
                    sunSteps = 2;
                    msOctaves = 2;
                    maxHorizonKm = 55f;
                    detailErosion = false;
                    temporalReprojection = true;
                    fastWeather = true;
                    resolution = VolumetricCloudResolution.Quarter;
                    break;

                case VolumetricCloudQuality.Medium:
                    // Medium Tier: Half-Res + 2x2 Temporal Reprojection + 40 Steps + 4 Sun Steps + 3 MS Octaves + 85 km Cap + 3D Erosion
                    steps = 40;
                    sunSteps = 4;
                    msOctaves = 3;
                    maxHorizonKm = 85f;
                    detailErosion = true;
                    temporalReprojection = true;
                    fastWeather = false;
                    resolution = VolumetricCloudResolution.Half;
                    break;

                case VolumetricCloudQuality.High:
                    // High Tier (Exact Current Baseline): 75% Res, No Temporal Ghosting, 56 Steps, 6 Sun Steps, 4 MS Octaves, 110 km Horizon, Full 3D Erosion
                    steps = 56;
                    sunSteps = 6;
                    msOctaves = 4;
                    maxHorizonKm = 110f;
                    detailErosion = true;
                    temporalReprojection = false;
                    fastWeather = false;
                    resolution = VolumetricCloudResolution.ThreeQuarter;
                    break;

                case VolumetricCloudQuality.Ultra:
                    // Ultra Tier: Full 100% Native Res, 72 Steps, 7 Sun Steps, 4 MS Octaves, 140 km Horizon, Full 3D Erosion
                    steps = 72;
                    sunSteps = 7;
                    msOctaves = 4;
                    maxHorizonKm = 140f;
                    detailErosion = true;
                    temporalReprojection = false;
                    fastWeather = false;
                    resolution = VolumetricCloudResolution.Full;
                    break;

                case VolumetricCloudQuality.Custom:
                default:
                    steps = Mathf.Clamp(volumetricCloudSteps, 12, 96);
                    sunSteps = Mathf.Clamp(volumetricCloudSunSteps, 2, 8);
                    msOctaves = Mathf.Clamp(volumetricCloudMsOctaves, 2, 4);
                    maxHorizonKm = Mathf.Clamp(volumetricCloudMaxHorizonKm, 40f, 160f);
                    detailErosion = volumetricCloudDetailErosion;
                    temporalReprojection = volumetricCloudTemporalReprojection;
                    fastWeather = !volumetricCloudDetailErosion;
                    resolution = volumetricCloudResolution;
                    break;
            }
        }

        /// <summary>
        /// Applies a unified Performance / Medium / High / Ultra quality tier across Skybox,
        /// Aerial Perspective, Fog/Mist, and Volumetric Clouds without losing your Sky Preset's
        /// preferred volumetric fog or cloud modes when switching between Performance and higher tiers.
        /// </summary>
        public void ApplyQualityTier(AtmosphereQualityTier tier)
        {
            // Snapshot current volumetric modes before entering Performance so switching back
            // to Medium / High / Ultra cleanly restores them!
            if (tier == AtmosphereQualityTier.Performance && qualityTier != AtmosphereQualityTier.Performance)
            {
                m_PreferredFogMode = fogMode;
                if (cloudMode != CloudMode.Off)
                    m_PreferredCloudMode = cloudMode;
            }

            qualityTier = tier;

            switch (tier)
            {
                case AtmosphereQualityTier.Performance:
                    useSkyViewLUT = true;
                    raymarchSteps = 16;
                    aerialRaymarchSteps = 8;
                    // Performance uses strictly non-volumetric fog & non-volumetric layered clouds!
                    if (fogMode == MistFogMode.Volumetric)
                        fogMode = MistFogMode.AnalyticScattering;
                    if (cloudMode == CloudMode.Volumetric3D || cloudMode == CloudMode.Hybrid)
                        cloudMode = CloudMode.ProceduralLayered;
                    mistRaymarchSteps = 10;
                    mistHalfResolution = true;
                    volumetricCloudQuality = VolumetricCloudQuality.Low;
                    volumetricCloudSteps = 24;
                    volumetricCloudSunSteps = 2;
                    volumetricCloudMsOctaves = 2;
                    volumetricCloudMaxHorizonKm = 55f;
                    volumetricCloudDetailErosion = false;
                    volumetricCloudTemporalReprojection = true;
                    volumetricCloudResolution = VolumetricCloudResolution.Quarter;
                    break;

                case AtmosphereQualityTier.Medium:
                    RestorePreferredVolumetricModes();
                    useSkyViewLUT = true;
                    raymarchSteps = 24;
                    aerialRaymarchSteps = 12;
                    mistRaymarchSteps = 12;
                    mistHalfResolution = true;
                    volumetricCloudQuality = VolumetricCloudQuality.Medium;
                    volumetricCloudSteps = 40;
                    volumetricCloudSunSteps = 4;
                    volumetricCloudMsOctaves = 3;
                    volumetricCloudMaxHorizonKm = 85f;
                    volumetricCloudDetailErosion = true;
                    volumetricCloudTemporalReprojection = true;
                    volumetricCloudResolution = VolumetricCloudResolution.Half;
                    break;

                case AtmosphereQualityTier.High:
                    // Preserves the current baseline High settings
                    RestorePreferredVolumetricModes();
                    useSkyViewLUT = true;
                    raymarchSteps = 32;
                    aerialRaymarchSteps = 18;
                    mistRaymarchSteps = 16;
                    mistHalfResolution = false;
                    volumetricCloudQuality = VolumetricCloudQuality.High;
                    volumetricCloudSteps = 56;
                    volumetricCloudSunSteps = 6;
                    volumetricCloudMsOctaves = 4;
                    volumetricCloudMaxHorizonKm = 110f;
                    volumetricCloudDetailErosion = true;
                    volumetricCloudTemporalReprojection = false;
                    volumetricCloudResolution = VolumetricCloudResolution.ThreeQuarter;
                    break;

                case AtmosphereQualityTier.Ultra:
                    RestorePreferredVolumetricModes();
                    useSkyViewLUT = false;
                    raymarchSteps = 64;
                    aerialRaymarchSteps = 24;
                    mistRaymarchSteps = 24;
                    mistHalfResolution = false;
                    volumetricCloudQuality = VolumetricCloudQuality.Ultra;
                    volumetricCloudSteps = 72;
                    volumetricCloudSunSteps = 7;
                    volumetricCloudMsOctaves = 4;
                    volumetricCloudMaxHorizonKm = 140f;
                    volumetricCloudDetailErosion = true;
                    volumetricCloudTemporalReprojection = false;
                    volumetricCloudResolution = VolumetricCloudResolution.Full;
                    break;

                case AtmosphereQualityTier.Custom:
                default:
                    volumetricCloudQuality = VolumetricCloudQuality.Custom;
                    break;
            }
        }

        private void RestorePreferredVolumetricModes()
        {
            if (fogMode != MistFogMode.Off && m_PreferredFogMode == MistFogMode.Volumetric)
                fogMode = MistFogMode.Volumetric;

            if (cloudMode != CloudMode.Off &&
                (m_PreferredCloudMode == CloudMode.Hybrid || m_PreferredCloudMode == CloudMode.Volumetric3D))
            {
                cloudMode = m_PreferredCloudMode;
            }
        }

        [Tooltip("Stack up to 6 simultaneous cloud layers of any shape type (Cumulus, Stratocumulus, Stratus, Altocumulus, Cirrus). Automatically sorted by altitude.")]
        public List<CloudLayerSettings> cloudLayers = new List<CloudLayerSettings>
        {
            CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 0),
            CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1)
        };

        [Header("Starlight & Milky Way")]
        [Tooltip("Enable procedural multi-magnitude blackbody starfield & Milky Way galactic plane.")]
        public bool enableStars = true;

        [Tooltip("Brightness multiplier for stars (automatically fades out during daylight).")]
        [Range(0f, 6f)] public float starIntensity = 1.6f;

        [Tooltip("Star density across the celestial sphere.")]
        [Range(0.1f, 2f)] public float starDensity = 1.0f;

        [Tooltip("Atmospheric scintillation / twinkling strength (stronger near horizon).")]
        [Range(0f, 1f)] public float starTwinkleStrength = 0.65f;

        [Tooltip("Brightness of the procedural Milky Way band and galactic bulge.")]
        [Range(0f, 5f)] public float milkyWayIntensity = 1.35f;

        [Tooltip("Inclination tilt of the Milky Way galactic plane in degrees (Earth ≈ 62°).")]
        [Range(-90f, 90f)] public float milkyWayTilt = 62f;

        [Tooltip("Sidereal rotation angle of the starfield & Milky Way in degrees.")]
        [Range(0f, 360f)] public float celestialRotation = 0f;

        [Header("Physical Moon & Moonlight")]
        [Tooltip("Enable physical 3D-shaded Moon with realistic Sun-driven phases & lunar corona.")]
        public bool enableMoon = true;

        [Tooltip("OppositeSun rises automatically as the sun sets; CustomAngles lets you place a crescent moon at twilight.")]
        public MoonControlMode moonControlMode = MoonControlMode.OppositeSun;

        [Tooltip("Moon elevation angle above the horizon in degrees (used when Moon Control Mode = CustomAngles).")]
        [Range(-25f, 90f)] public float moonElevation = 28f;

        [Tooltip("Moon compass azimuth in degrees (used when Moon Control Mode = CustomAngles).")]
        [Range(0f, 360f)] public float moonAzimuth = 315f;

        [Tooltip("Apparent angular diameter of the Moon in degrees (Earth real = 0.52°, 1.2-2.5° looks cinematic).")]
        [Range(0.3f, 12f)] public float moonAngularDiameter = 1.6f;

        [Tooltip("Brightness of the visible sunlit lunar disc.")]
        [Range(0f, 20f)] public float moonDiscIntensity = 4.2f;

        [Tooltip("Intensity of lunar Mie corona, night-sky scattering, and silver moonlight on clouds/fog.")]
        [Range(0f, 3f)] public float moonScatterIntensity = 0.55f;

        [Tooltip("Subtle Earthshine faintly lighting the unlit dark side of crescent moons.")]
        [Range(0f, 1f)] public float moonEarthshine = 0.35f;

        [Tooltip("Base lunar albedo/moonlight tint (slightly cool silver-white).")]
        public Color moonTint = new Color(0.86f, 0.91f, 1.0f, 1.0f);

        [Tooltip("Base Directional Light intensity for full moonlight at zenith.")]
        [Range(0f, 2f)] public float moonLightBaseIntensity = 0.38f;

        [Header("Exposure, Night Floor & Quality")]
        [Tooltip("Overall skybox radiance exposure multiplier calibrated for URP + AgX.")]
        [Range(0.1f, 5f)] public float skyExposure = 1.25f;

        [Tooltip("Per-pixel raymarch steps when Direct Raymarch mode is active (higher = cleaner horizon/twilight).")]
        [Range(16, 96)] public int raymarchSteps = 48;

        [Tooltip("Use precomputed Sky-View LUT instead of per-pixel direct raymarching.")]
        public bool useSkyViewLUT = false;

        [Tooltip("Subtle natural night airglow floor when the sun is deep below the horizon.")]
        [ColorUsage(false, true)]
        public Color nightAirglowColor = new Color(0.0025f, 0.0045f, 0.0095f, 1.0f);

        [Header("Scene Lighting Sync")]
        [Tooltip("Base directional light intensity at zenith before atmospheric attenuation.")]
        [Range(0f, 12f)] public float sunLightBaseIntensity = 3.8f;

        [Tooltip("Sun elevation (degrees) where directional light finishes fading out below horizon.")]
        [Range(-6f, 0f)] public float minSunElevationForLight = -1.5f;

        [Tooltip("Multiplier for synchronized scene ambient skylight.")]
        [Range(0f, 3f)] public float ambientIntensityMultiplier = 1.0f;

        // Computed physical vectors in km^-1
        public Vector3 GetRayleighScattering()
        {
            Color lin = rayleighTint.linear;
            return new Vector3(
                EarthRayleighCoeff.x * rayleighDensity * lin.r,
                EarthRayleighCoeff.y * rayleighDensity * lin.g,
                EarthRayleighCoeff.z * rayleighDensity * lin.b
            );
        }

        public Vector3 GetMieScattering()
        {
            Color lin = mieTint.linear;
            return new Vector3(
                EarthMieScatterCoeff.x * mieDensity * lin.r,
                EarthMieScatterCoeff.y * mieDensity * lin.g,
                EarthMieScatterCoeff.z * mieDensity * lin.b
            );
        }

        public Vector3 GetMieAbsorption()
        {
            return EarthMieAbsorbCoeff * (mieDensity * mieAbsorptionScale);
        }

        public Vector3 GetOzoneAbsorption()
        {
            Color lin = ozoneTint.linear;
            return new Vector3(
                EarthOzoneAbsorbCoeff.x * ozoneDensity * lin.r,
                EarthOzoneAbsorbCoeff.y * ozoneDensity * lin.g,
                EarthOzoneAbsorbCoeff.z * ozoneDensity * lin.b
            );
        }

        public Vector3 GetSunIrradiance()
        {
            Color lin = sunTint.linear;
            return new Vector3(lin.r, lin.g, lin.b) * solarIrradiance;
        }

        /// <summary>
        /// Applies a physically-tuned atmosphere preset and outputs its suggested sun Elevation and Azimuth (degrees).
        /// </summary>
        public void ApplyPreset(AtmospherePreset preset, out float suggestedElevation, out float suggestedAzimuth)
        {
            // Start from clean Earth physical baseline
            solarIrradiance = 28f;
            sunTint = new Color(1.0f, 0.985f, 0.96f, 1.0f);
            sunAngularDiameter = 0.533f;
            sunDiscIntensity = 18f;
            sunLimbDarkening = 0.78f;

            rayleighDensity = 1.0f;
            rayleighTint = Color.white;
            rayleighScaleHeightKm = 8.0f;

            mieDensity = 1.15f;
            mieTint = new Color(1.0f, 0.98f, 0.95f, 1.0f);
            mieAbsorptionScale = 1.0f;
            mieScaleHeightKm = 1.2f;
            mieAnisotropy = 0.80f;
            mieBackscatterAnisotropy = -0.15f;
            mieBackscatterBlend = 0.16f;

            ozoneDensity = 1.15f;
            ozoneTint = Color.white;
            ozoneCenterAltitudeKm = 25.0f;
            ozoneHalfWidthKm = 15.0f;

            planetRadiusKm = 6360.0f;
            atmosphereHeightKm = 100.0f;
            baseAltitudeKm = 0.2f;
            worldMetersToKm = 1.0f;
            multiScatteringStrength = 1.05f;
            groundAlbedo = new Color(0.24f, 0.26f, 0.29f, 1.0f);
            groundHazeStrength = 1.0f;

            skyExposure = 1.25f;
            nightAirglowColor = new Color(0.0025f, 0.0045f, 0.0095f, 1.0f);
            sunLightBaseIntensity = 3.8f;
            minSunElevationForLight = -1.5f;
            ambientIntensityMultiplier = 1.0f;

            enableAerialPerspective = true;
            aerialDistanceScale = 4.0f;
            aerialStartDistanceMeters = 0.0f;
            aerialMaxOpacity = 1.0f;
            aerialMieBoost = 1.1f;
            aerialHeightFalloffBoost = 1.0f;

            fogMode = MistFogMode.AnalyticScattering;
            mistDensity = 0.008f;
            mistAlbedo = new Color(0.95f, 0.97f, 1.0f, 1.0f);
            mistBaseHeight = 0.0f;
            mistHeightFalloff = 18.0f;
            mistMaxDistance = 600.0f;
            mistStartDistance = 0.0f;
            mistAnisotropy = 0.78f;
            mistSunScatterIntensity = 2.2f;
            mistAmbientIntensity = 1.0f;
            mistShadowStrength = 0.95f;
            mistNoiseStrength = 0.55f;
            mistNoiseScale = 0.015f;
            mistWindSpeed = new Vector3(1.5f, 0.15f, 0.6f);
            mistRaymarchSteps = 16;
            mistHalfResolution = false;

            // Preserve Volumetric 3D if the user already enabled it; otherwise default to Procedural Layered
            if (cloudMode == CloudMode.Off)
                cloudMode = CloudMode.ProceduralLayered;
            cloudShadowInMist = 0.7f;
            if (cloudLayers == null)
                cloudLayers = new List<CloudLayerSettings>();
            cloudLayers.Clear();

            enableStars = true;
            starIntensity = 1.6f;
            starDensity = 1.0f;
            starTwinkleStrength = 0.65f;
            milkyWayIntensity = 1.35f;
            milkyWayTilt = 62f;
            celestialRotation = 0f;

            enableMoon = true;
            moonControlMode = MoonControlMode.OppositeSun;
            moonElevation = 28f;
            moonAzimuth = 315f;
            moonAngularDiameter = 1.6f;
            moonDiscIntensity = 4.2f;
            moonScatterIntensity = 0.55f;
            moonEarthshine = 0.35f;
            moonTint = new Color(0.86f, 0.91f, 1.0f, 1.0f);
            moonLightBaseIntensity = 0.38f;

            switch (preset)
            {
                case AtmospherePreset.EarthClearMidday:
                    // Crisp cerulean zenith, airy horizon haze, sparse puffy cumulus + light high cirrus
                    mieDensity = 1.35f;
                    mieScaleHeightKm = 1.35f;
                    mieAnisotropy = 0.78f;
                    mieBackscatterBlend = 0.22f;
                    ozoneDensity = 1.05f;
                    groundAlbedo = new Color(0.32f, 0.33f, 0.34f, 1.0f);
                    skyExposure = 1.35f;
                    aerialDistanceScale = 2.2f;
                    aerialMieBoost = 1.0f;
                    mistDensity = 0.0012f;
                    mistHeightFalloff = 12.0f;
                    mistNoiseStrength = 0.3f;
                    {
                        var cum = CloudLayerSettings.CreateDefault(CloudShapeType.Cumulus, 0);
                        cum.coverage = 0.20f;
                        cum.density = 0.95f;
                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1);
                        cir.coverage = 0.34f;
                        cir.density = 0.40f;
                        cloudLayers.Add(cum);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = 42f;
                    suggestedAzimuth = 135f;
                    break;

                case AtmospherePreset.PastelTwilight:
                    // Layered pastel twilight sky (Stratocumulus + dappled Altocumulus + feathery Cirrus)
                    rayleighDensity = 1.05f;
                    mieDensity = 1.65f;
                    mieTint = new Color(1.0f, 0.86f, 0.88f, 1.0f);
                    mieScaleHeightKm = 1.6f;
                    mieAnisotropy = 0.72f;
                    mieBackscatterBlend = 0.28f;
                    ozoneDensity = 1.75f;
                    multiScatteringStrength = 1.35f;
                    groundAlbedo = new Color(0.28f, 0.26f, 0.30f, 1.0f);
                    skyExposure = 1.75f;
                    aerialDistanceScale = 5.5f;
                    aerialMieBoost = 1.35f;
                    mistDensity = 0.006f;
                    mistHeightFalloff = 14.0f;
                    mistNoiseStrength = 0.5f;
                    mistSunScatterIntensity = 2.4f;
                    {
                        var sc = CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 0);
                        sc.altitudeKm = 4.4f;
                        sc.coverage = 0.36f;
                        sc.density = 1.05f;
                        sc.sunLightIntensity = 1.65f;
                        sc.translucency = 1.25f;

                        var ac = CloudLayerSettings.CreateDefault(CloudShapeType.Altocumulus, 1);
                        ac.altitudeKm = 6.6f;
                        ac.coverage = 0.46f;
                        ac.density = 0.85f;
                        ac.sunLightIntensity = 1.70f;
                        ac.translucency = 1.35f;

                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 2);
                        cir.altitudeKm = 10.8f;
                        cir.coverage = 0.50f;
                        cir.density = 0.55f;

                        cloudLayers.Add(sc);
                        cloudLayers.Add(ac);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = 1.2f;
                    suggestedAzimuth = 250f;
                    break;

                case AtmospherePreset.AlpineGoldenBreakthrough:
                    // High-altitude cold blue shadow sky + dramatic overcast Stratocumulus + golden breaks
                    baseAltitudeKm = 2.2f;
                    rayleighDensity = 1.1f;
                    mieDensity = 1.9f;
                    mieScaleHeightKm = 1.8f;
                    mieTint = new Color(1.0f, 0.94f, 0.86f, 1.0f);
                    mieAnisotropy = 0.83f;
                    ozoneDensity = 1.35f;
                    multiScatteringStrength = 1.2f;
                    groundAlbedo = new Color(0.45f, 0.50f, 0.58f, 1.0f);
                    skyExposure = 1.45f;
                    aerialDistanceScale = 7.0f;
                    aerialMieBoost = 1.5f;
                    aerialHeightFalloffBoost = 1.35f;
                    fogMode = MistFogMode.Volumetric;
                    mistDensity = 0.022f;
                    mistAlbedo = new Color(0.92f, 0.96f, 1.0f, 1.0f);
                    mistHeightFalloff = 42.0f;
                    mistMaxDistance = 900.0f;
                    mistAnisotropy = 0.82f;
                    mistSunScatterIntensity = 3.2f;
                    mistAmbientIntensity = 1.25f;
                    mistShadowStrength = 1.0f;
                    mistNoiseStrength = 0.72f;
                    mistNoiseScale = 0.012f;
                    cloudShadowInMist = 0.85f;
                    {
                        var sc = CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 0);
                        sc.altitudeKm = 3.8f;
                        sc.coverage = 0.66f;
                        sc.density = 1.55f;
                        sc.silverLining = 1.65f;

                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1);
                        cir.coverage = 0.38f;
                        cir.density = 0.45f;

                        cloudLayers.Add(sc);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = 7.5f;
                    suggestedAzimuth = 68f;
                    break;

                case AtmospherePreset.DustyAmberHaze:
                    // Brooding low Stratus storm blanket + mid Stratocumulus backlit deck
                    rayleighDensity = 0.85f;
                    mieDensity = 4.8f;
                    mieTint = new Color(1.0f, 0.78f, 0.48f, 1.0f);
                    mieAbsorptionScale = 2.6f;
                    mieScaleHeightKm = 2.2f;
                    mieAnisotropy = 0.76f;
                    mieBackscatterBlend = 0.25f;
                    ozoneDensity = 0.9f;
                    multiScatteringStrength = 1.3f;
                    groundAlbedo = new Color(0.22f, 0.18f, 0.13f, 1.0f);
                    skyExposure = 1.6f;
                    aerialDistanceScale = 11.0f;
                    aerialMieBoost = 1.9f;
                    aerialHeightFalloffBoost = 1.4f;
                    mistDensity = 0.035f;
                    mistAlbedo = new Color(1.0f, 0.86f, 0.64f, 1.0f);
                    mistHeightFalloff = 8.5f;
                    mistMaxDistance = 750.0f;
                    mistAnisotropy = 0.80f;
                    mistSunScatterIntensity = 2.8f;
                    mistAmbientIntensity = 1.1f;
                    mistNoiseStrength = 0.60f;
                    mistNoiseScale = 0.018f;
                    {
                        var st = CloudLayerSettings.CreateDefault(CloudShapeType.Stratus, 0);
                        st.altitudeKm = 2.9f;
                        st.coverage = 0.70f;
                        st.density = 1.80f;
                        st.silverLining = 1.85f;
                        st.tint = new Color(0.95f, 0.82f, 0.62f, 1.0f);

                        var sc = CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 1);
                        sc.altitudeKm = 5.2f;
                        sc.coverage = 0.45f;
                        sc.density = 1.10f;
                        sc.tint = new Color(0.98f, 0.85f, 0.66f, 1.0f);

                        cloudLayers.Add(st);
                        cloudLayers.Add(sc);
                    }
                    suggestedElevation = 5.5f;
                    suggestedAzimuth = 215f;
                    break;

                case AtmospherePreset.GoldenHour:
                    mieDensity = 2.2f;
                    mieScaleHeightKm = 1.4f;
                    mieAnisotropy = 0.84f;
                    ozoneDensity = 1.3f;
                    multiScatteringStrength = 1.15f;
                    skyExposure = 1.45f;
                    aerialDistanceScale = 5.0f;
                    aerialMieBoost = 1.4f;
                    mistDensity = 0.014f;
                    mistHeightFalloff = 16.0f;
                    mistAnisotropy = 0.82f;
                    mistSunScatterIntensity = 2.8f;
                    {
                        var cum = CloudLayerSettings.CreateDefault(CloudShapeType.Cumulus, 0);
                        cum.coverage = 0.44f;
                        cum.silverLining = 1.65f;
                        var ac = CloudLayerSettings.CreateDefault(CloudShapeType.Altocumulus, 1);
                        ac.coverage = 0.40f;
                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 2);
                        cir.coverage = 0.45f;
                        cloudLayers.Add(cum);
                        cloudLayers.Add(ac);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = 6.0f;
                    suggestedAzimuth = 240f;
                    break;

                case AtmospherePreset.ArcticDawn:
                    // Crisp frigid polar sunrise: clean blue-cyan zenith, rose-peach horizon, crisp ice mist & feathery cirrus
                    baseAltitudeKm = 0.6f;
                    rayleighDensity = 1.12f;
                    mieDensity = 0.85f;
                    mieScaleHeightKm = 1.0f;
                    mieTint = new Color(1.0f, 0.90f, 0.88f, 1.0f);
                    mieAnisotropy = 0.84f;
                    ozoneDensity = 1.85f;
                    multiScatteringStrength = 1.25f;
                    groundAlbedo = new Color(0.55f, 0.60f, 0.68f, 1.0f);
                    skyExposure = 1.65f;
                    aerialDistanceScale = 3.8f;
                    aerialMieBoost = 1.15f;
                    mistDensity = 0.008f;
                    mistAlbedo = new Color(0.90f, 0.95f, 1.0f, 1.0f);
                    mistHeightFalloff = 11.0f;
                    mistSunScatterIntensity = 2.5f;
                    {
                        var ac = CloudLayerSettings.CreateDefault(CloudShapeType.Altocumulus, 0);
                        ac.altitudeKm = 5.8f;
                        ac.coverage = 0.34f;
                        ac.density = 0.78f;
                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1);
                        cir.altitudeKm = 10.2f;
                        cir.coverage = 0.58f;
                        cir.density = 0.52f;
                        cloudLayers.Add(ac);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = 2.5f;
                    suggestedAzimuth = 75f;
                    break;

                case AtmospherePreset.OvercastStorm:
                    // Heavy moody storm sky: dense layered stratus & stratocumulus, cool slate ambience, misty air
                    rayleighDensity = 0.95f;
                    mieDensity = 3.4f;
                    mieAbsorptionScale = 2.2f;
                    mieTint = new Color(0.84f, 0.90f, 0.96f, 1.0f);
                    mieScaleHeightKm = 2.0f;
                    mieAnisotropy = 0.68f;
                    ozoneDensity = 1.1f;
                    multiScatteringStrength = 1.1f;
                    groundAlbedo = new Color(0.18f, 0.20f, 0.23f, 1.0f);
                    skyExposure = 1.15f;
                    sunLightBaseIntensity = 1.6f;
                    aerialDistanceScale = 9.0f;
                    aerialMieBoost = 1.75f;
                    fogMode = MistFogMode.AnalyticScattering;
                    mistDensity = 0.018f;
                    mistAlbedo = new Color(0.82f, 0.87f, 0.92f, 1.0f);
                    mistHeightFalloff = 32.0f;
                    mistSunScatterIntensity = 1.2f;
                    mistAmbientIntensity = 1.35f;
                    {
                        var st = CloudLayerSettings.CreateDefault(CloudShapeType.Stratus, 0);
                        st.altitudeKm = 2.2f;
                        st.coverage = 0.88f;
                        st.density = 2.35f;
                        st.softness = 0.50f;
                        st.sunLightIntensity = 0.85f;
                        st.ambientIntensity = 0.85f;
                        st.tint = new Color(0.76f, 0.80f, 0.86f, 1.0f);

                        var sc = CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 1);
                        sc.altitudeKm = 4.0f;
                        sc.coverage = 0.78f;
                        sc.density = 1.85f;
                        sc.tint = new Color(0.82f, 0.85f, 0.90f, 1.0f);

                        cloudLayers.Add(st);
                        cloudLayers.Add(sc);
                    }
                    suggestedElevation = 22.0f;
                    suggestedAzimuth = 160f;
                    break;

                case AtmospherePreset.AstronomicalTwilight:
                    rayleighDensity = 1.0f;
                    mieDensity = 1.0f;
                    ozoneDensity = 1.8f;
                    multiScatteringStrength = 1.4f;
                    skyExposure = 2.1f;
                    nightAirglowColor = new Color(0.004f, 0.008f, 0.018f, 1.0f);
                    aerialDistanceScale = 3.5f;
                    aerialMieBoost = 1.0f;
                    mistDensity = 0.010f;
                    mistHeightFalloff = 18.0f;
                    mistAmbientIntensity = 1.2f;
                    moonControlMode = MoonControlMode.CustomAngles;
                    moonElevation = 22f;
                    moonAzimuth = 225f;
                    moonAngularDiameter = 1.8f;
                    starIntensity = 1.9f;
                    milkyWayIntensity = 1.5f;
                    {
                        var sc = CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 0);
                        sc.coverage = 0.38f;
                        sc.density = 0.95f;
                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1);
                        cir.coverage = 0.40f;
                        cloudLayers.Add(sc);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = -4.2f;
                    suggestedAzimuth = 265f;
                    break;

                case AtmospherePreset.StarlitMoonlight:
                    // Deep astronomical night: blazing starfield, Milky Way core, glowing Moon & silver-rimmed clouds
                    rayleighDensity = 1.0f;
                    mieDensity = 0.9f;
                    ozoneDensity = 1.4f;
                    skyExposure = 1.8f;
                    nightAirglowColor = new Color(0.002f, 0.0045f, 0.011f, 1.0f);
                    aerialDistanceScale = 3.0f;
                    mistDensity = 0.009f;
                    mistHeightFalloff = 16.0f;
                    starIntensity = 2.4f;
                    starDensity = 1.25f;
                    milkyWayIntensity = 2.1f;
                    milkyWayTilt = 56f;
                    celestialRotation = 35f;
                    moonControlMode = MoonControlMode.CustomAngles;
                    moonElevation = 24f;
                    moonAzimuth = 150f;
                    moonAngularDiameter = 2.1f;
                    moonDiscIntensity = 4.8f;
                    moonScatterIntensity = 0.72f;
                    moonLightBaseIntensity = 0.45f;
                    {
                        var sc = CloudLayerSettings.CreateDefault(CloudShapeType.Stratocumulus, 0);
                        sc.coverage = 0.34f;
                        sc.density = 1.05f;
                        sc.silverLining = 1.8f;
                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1);
                        cir.coverage = 0.35f;
                        cir.density = 0.40f;
                        cloudLayers.Add(sc);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = -22f;
                    suggestedAzimuth = 310f;
                    break;

                case AtmospherePreset.MartianDust:
                    // Alien / Mars-inspired dusty butterscotch sky with thin high ice-crystal cirrus + dust veil
                    planetRadiusKm = 3389.5f;
                    atmosphereHeightKm = 80.0f;
                    rayleighDensity = 0.45f;
                    rayleighTint = new Color(1.0f, 0.62f, 0.40f, 1.0f);
                    rayleighScaleHeightKm = 11.0f;
                    mieDensity = 5.5f;
                    mieTint = new Color(1.0f, 0.68f, 0.45f, 1.0f);
                    mieAbsorptionScale = 1.8f;
                    mieScaleHeightKm = 4.5f;
                    mieAnisotropy = 0.70f;
                    ozoneDensity = 0.1f;
                    multiScatteringStrength = 1.35f;
                    groundAlbedo = new Color(0.36f, 0.18f, 0.11f, 1.0f);
                    skyExposure = 1.4f;
                    aerialDistanceScale = 13.0f;
                    aerialMieBoost = 1.75f;
                    mistDensity = 0.028f;
                    mistAlbedo = new Color(0.95f, 0.65f, 0.42f, 1.0f);
                    mistHeightFalloff = 22.0f;
                    mistNoiseStrength = 0.70f;
                    mistWindSpeed = new Vector3(6.0f, 0.4f, 2.0f);
                    {
                        var st = CloudLayerSettings.CreateDefault(CloudShapeType.Stratus, 0);
                        st.name = "Dust Veil";
                        st.altitudeKm = 3.5f;
                        st.coverage = 0.22f;
                        st.density = 0.55f;
                        st.tint = new Color(0.98f, 0.76f, 0.54f, 1.0f);
                        var cir = CloudLayerSettings.CreateDefault(CloudShapeType.Cirrus, 1);
                        cir.name = "High CO2 Cirrus";
                        cir.coverage = 0.48f;
                        cir.density = 0.40f;
                        cir.tint = new Color(1.0f, 0.84f, 0.66f, 1.0f);
                        cloudLayers.Add(st);
                        cloudLayers.Add(cir);
                    }
                    suggestedElevation = 18.0f;
                    suggestedAzimuth = 160f;
                    break;

                default:
                    suggestedElevation = 35f;
                    suggestedAzimuth = 135f;
                    break;
            }

            // Snapshot this Sky Preset's native fog/cloud intent BEFORE applying the active Quality Tier
            // so switching Performance -> Medium/High/Ultra always restores Volumetric fog & clouds!
            m_PreferredFogMode = fogMode;
            if (cloudMode != CloudMode.Off && qualityTier != AtmosphereQualityTier.Performance)
                m_PreferredCloudMode = cloudMode;
            else if (m_PreferredCloudMode == CloudMode.Off || m_PreferredCloudMode == CloudMode.ProceduralLayered)
                m_PreferredCloudMode = CloudMode.Hybrid;

            // Re-apply the active Quality Tier so every Sky Preset automatically respects Performance / Medium / High / Ultra!
            if (qualityTier != AtmosphereQualityTier.Custom)
                ApplyQualityTier(qualityTier);
        }
    }
}

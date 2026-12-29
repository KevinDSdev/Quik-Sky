using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace PhysicalAtmosphere
{
    public enum SunControlMode
    {
        ElevationAndAzimuth,
        FollowSunLightTransform
    }

    public enum AmbientSyncMode
    {
        Disabled,
        TrilightFast,
        SkyboxRealtimeGI
    }

    /// <summary>
    /// Central scene controller for Physical Atmosphere.
    /// Manages GPU scattering LUTs, binds global atmosphere parameters, synchronizes
    /// the Directional Sun/Moon Lights, Skybox material, and scene ambient lighting.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Physical Atmosphere/Physical Atmosphere Controller")]
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    public partial class PhysicalAtmosphereController : MonoBehaviour
    {
        public static PhysicalAtmosphereController Active { get; private set; }

        public const int TransmittanceLutWidth = 256;
        public const int TransmittanceLutHeight = 64;
        public const int MultiScatterLutSize = 32;
        public const int SkyViewLutWidth = 256;
        public const int SkyViewLutHeight = 128;
        public const int CloudNoiseTexSize = 256;
        public const int CloudNoise3DSize = 128;
        public const int CloudErosion3DSize = 32;
        public const int StarMapSize = 2048;
        public const int AerialFroxelXY = 32;
        public const int AerialFroxelZ = 32;
        public const int MaxCloudLayers = 6;

        // Shader property IDs (matching AtmosphereCommon.hlsl)
        public static readonly int PropPlanetParams = Shader.PropertyToID("_PA_PlanetParams");
        public static readonly int PropRayleighScattering = Shader.PropertyToID("_PA_RayleighScattering");
        public static readonly int PropMieScattering = Shader.PropertyToID("_PA_MieScattering");
        public static readonly int PropMieAbsorption = Shader.PropertyToID("_PA_MieAbsorption");
        public static readonly int PropOzoneAbsorption = Shader.PropertyToID("_PA_OzoneAbsorption");
        public static readonly int PropOzoneParams = Shader.PropertyToID("_PA_OzoneParams");
        public static readonly int PropGroundAlbedo = Shader.PropertyToID("_PA_GroundAlbedo");
        public static readonly int PropSunDirection = Shader.PropertyToID("_PA_SunDirection");
        public static readonly int PropSunRadiance = Shader.PropertyToID("_PA_SunRadiance");
        public static readonly int PropExposureParams = Shader.PropertyToID("_PA_ExposureParams");
        public static readonly int PropAerialParams = Shader.PropertyToID("_PA_AerialParams");
        public static readonly int PropAerialParams2 = Shader.PropertyToID("_PA_AerialParams2");
        public static readonly int PropMistParams = Shader.PropertyToID("_PA_MistParams");
        public static readonly int PropMistParams2 = Shader.PropertyToID("_PA_MistParams2");
        public static readonly int PropMistParams3 = Shader.PropertyToID("_PA_MistParams3");
        public static readonly int PropMistAlbedo = Shader.PropertyToID("_PA_MistAlbedo");
        public static readonly int PropMistWind = Shader.PropertyToID("_PA_MistWind");
        public static readonly int PropCloudGlobal = Shader.PropertyToID("_PA_CloudGlobal");
        public static readonly int PropCloudLayerGeom = Shader.PropertyToID("_PA_CloudLayerGeom");
        public static readonly int PropCloudLayerShape = Shader.PropertyToID("_PA_CloudLayerShape");
        public static readonly int PropCloudLayerWind = Shader.PropertyToID("_PA_CloudLayerWind");
        public static readonly int PropCloudLayerLight = Shader.PropertyToID("_PA_CloudLayerLight");
        public static readonly int PropCloudLayerTint = Shader.PropertyToID("_PA_CloudLayerTint");
        public static readonly int PropVolCloudQuality = Shader.PropertyToID("_PA_VolCloudQuality");
        public static readonly int PropVolCloudParams = Shader.PropertyToID("_PA_VolCloudParams");
        public static readonly int PropStarParams = Shader.PropertyToID("_PA_StarParams");
        public static readonly int PropMilkyWayParams = Shader.PropertyToID("_PA_MilkyWayParams");
        public static readonly int PropMoonDirection = Shader.PropertyToID("_PA_MoonDirection");
        public static readonly int PropMoonParams = Shader.PropertyToID("_PA_MoonParams");
        public static readonly int PropMoonColor = Shader.PropertyToID("_PA_MoonColor");

        public static readonly int PropTransmittanceLut = Shader.PropertyToID("_PATransmittanceLUT");
        public static readonly int PropMultiScatteringLut = Shader.PropertyToID("_PAMultiScatteringLUT");
        public static readonly int PropSkyViewLut = Shader.PropertyToID("_PASkyViewLUT");
        public static readonly int PropCloudNoiseTex = Shader.PropertyToID("_PACloudNoiseTex");
        public static readonly int PropCloudNoise3D = Shader.PropertyToID("_PACloudNoise3D");
        public static readonly int PropCloudErosion3D = Shader.PropertyToID("_PACloudErosion3D");
        public static readonly int PropStarMapTex = Shader.PropertyToID("_PAStarMapTex");

        private static readonly int PropTransmittanceLutRW = Shader.PropertyToID("_PATransmittanceLUT_RW");
        private static readonly int PropMultiScatteringLutRW = Shader.PropertyToID("_PAMultiScatteringLUT_RW");
        private static readonly int PropSkyViewLutRW = Shader.PropertyToID("_PASkyViewLUT_RW");
        private static readonly int PropCloudNoiseTexRW = Shader.PropertyToID("_PACloudNoiseTex_RW");
        private static readonly int PropCloudNoise3DRW = Shader.PropertyToID("_PACloudNoise3D_RW");
        private static readonly int PropCloudErosion3DRW = Shader.PropertyToID("_PACloudErosion3D_RW");
        private static readonly int PropStarMapTexRW = Shader.PropertyToID("_PAStarMapTex_RW");
        private static readonly int PropNightAirglowColor = Shader.PropertyToID("_NightAirglowColor");

        [Header("Profile & Resources")]
        public PhysicalAtmosphereProfile profile;
        public ComputeShader lutComputeShader;
        public Material skyboxMaterial;

        [Header("Sun & Moon Control")]
        public SunControlMode sunControlMode = SunControlMode.ElevationAndAzimuth;

        [Tooltip("Sun angle above the horizon in degrees (-18 to 90 covers full twilight to zenith).")]
        [Range(-25f, 90f)] public float sunElevation = 18f;

        [Tooltip("Sun compass direction in degrees (0 = +Z North, 90 = +X East, 180 = -Z South, 270 = -X West).")]
        [Range(0f, 360f)] public float sunAzimuth = 135f;

        [Tooltip("Scene Directional Light representing the Sun.")]
        public Light sunLight;

        [Tooltip("Automatically drive Directional Light rotation, physically attenuated color, and intensity.")]
        public bool syncSunLight = true;

        [Tooltip("Optional dedicated Directional Light for Moonlight. If left empty and Allow Sun Light Night Moon Fallback is checked, Sun Light seamlessly switches to Moonlight at night.")]
        public Light moonLight;

        [Tooltip("When no separate Moon Light is assigned, smoothly hand over Sun Light to cast cool moonlight once the sun sets below the horizon.")]
        public bool allowSunLightNightMoonFallback = true;

        // Editable manual overrides for Sun & Moon light intensity/color (edited directly in the Live Lighting box!)
        [HideInInspector] public bool overrideSunIntensity = false;
        [HideInInspector] [Min(0f)] public float manualSunIntensity = 3.8f;
        [HideInInspector] public bool overrideSunColor = false;
        [HideInInspector] public Color manualSunColor = Color.white;
        [HideInInspector] public bool overrideMoonIntensity = false;
        [HideInInspector] [Min(0f)] public float manualMoonIntensity = 0.38f;
        [HideInInspector] public bool overrideMoonColor = false;
        [HideInInspector] public Color manualMoonColor = new Color(0.86f, 0.91f, 1f, 1f);

        [Header("Skybox & Scene Lighting Sync")]
        [Tooltip("Automatically assign skyboxMaterial to RenderSettings.skybox.")]
        public bool syncRenderSettingsSkybox = true;

        [Tooltip("How scene ambient lighting stays in sync with the physical sky.")]
        public AmbientSyncMode ambientSyncMode = AmbientSyncMode.SkyboxRealtimeGI;

        [Tooltip("Minimum seconds between DynamicGI.UpdateEnvironment() calls in SkyboxRealtimeGI mode.")]
        [Range(0.05f, 2f)] public float giUpdateInterval = 0.25f;

        [Tooltip("Optional realtime Reflection Probe to re-render when atmosphere changes.")]
        public ReflectionProbe realtimeReflectionProbe;

        // Persistent high-precision GPU LUTs & One-Time Seamless Cloud Noise Volumes
        public RenderTexture TransmittanceLUT { get; private set; }
        public RenderTexture MultiScatteringLUT { get; private set; }
        public RenderTexture SkyViewLUT { get; private set; }
        public RenderTexture CloudNoiseTexture { get; private set; }
        public RenderTexture CloudNoise3DTexture { get; private set; }
        public RenderTexture CloudErosion3DTexture { get; private set; }
        public RenderTexture StarMapTexture { get; private set; }

        public int KernelAerialFroxel { get; private set; } = -1;

        private int m_KernelTransmittance = -1;
        private int m_KernelMultiScattering = -1;
        private int m_KernelSkyView = -1;
        private int m_KernelCloudNoise = -1;
        private int m_KernelCloudNoise3D = -1;
        private int m_KernelCloudErosion3D = -1;
        private int m_KernelStarMap = -1;

        private bool m_StaticLutsDirty = true;
        private bool m_SkyViewDirty = true;
        private bool m_StarMapDirty = true;
        private bool m_CloudNoiseGenerated = false;
        private bool m_CloudNoise3DGenerated = false;
        private bool m_CloudErosion3DGenerated = false;
        private int m_LastStarHash;

        // Preallocated zero-GC arrays for uploading up to 6 altitude-sorted cloud layers
        private readonly List<CloudLayerSettings> m_SortedCloudLayers = new List<CloudLayerSettings>(MaxCloudLayers);
        private readonly Vector4[] m_CloudGeomArr = new Vector4[MaxCloudLayers];
        private readonly Vector4[] m_CloudShapeArr = new Vector4[MaxCloudLayers];
        private readonly Vector4[] m_CloudWindArr = new Vector4[MaxCloudLayers];
        private readonly Vector4[] m_CloudLightArr = new Vector4[MaxCloudLayers];
        private readonly Vector4[] m_CloudTintArr = new Vector4[MaxCloudLayers];
        private int m_LastStaticHash;
        private int m_LastDynamicHash;
        private int m_LastUpdatedFrame = -1;
        private bool m_ForceNextUpdate = true;
        private double m_LastGiUpdateTime = -100.0;
        private bool m_PendingGiUpdate;

        public Vector3 SunDirection { get; private set; } = new Vector3(0.3f, 0.5f, 0.8f).normalized;
        public Vector3 MoonDirection { get; private set; } = new Vector3(-0.3f, 0.4f, -0.8f).normalized;
        public float MoonPhaseIllumination { get; private set; } = 1.0f;

        private void OnEnable()
        {
            Active = this;
            PhysicalAtmosphereProfile.ProfileChanged += HandleProfileChanged;

            // Ensure clean Unity RenderSettings defaults (in case a previous custom cubemap/ambient mode was left set)
            if (RenderSettings.customReflectionTexture != null && RenderSettings.customReflectionTexture.name == "PA_SkyReflectionCubemap")
                RenderSettings.customReflectionTexture = null;
            if (RenderSettings.defaultReflectionMode == DefaultReflectionMode.Custom && RenderSettings.customReflectionTexture == null)
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            if (RenderSettings.ambientMode == AmbientMode.Custom)
                RenderSettings.ambientMode = AmbientMode.Skybox;

            AutoFindMissingReferences();
            EnsureRenderTextures();
            CacheComputeKernels();
            MarkAllDirty();
            UpdateAtmosphere(forceImmediate: true);
        }

        private void OnDisable()
        {
            PhysicalAtmosphereProfile.ProfileChanged -= HandleProfileChanged;
            if (Active == this)
                Active = null;

            ReleaseRenderTextures();
        }

        private void OnDestroy()
        {
            PhysicalAtmosphereProfile.ProfileChanged -= HandleProfileChanged;
            if (Active == this)
                Active = null;

            ReleaseRenderTextures();
        }

        private void HandleProfileChanged(PhysicalAtmosphereProfile changedProfile)
        {
            if (changedProfile != null && changedProfile == profile)
            {
                MarkAllDirty();
                UpdateAtmosphere(forceImmediate: false);
            }
        }

        private void OnValidate()
        {
            MarkAllDirty();
        }

        private void LateUpdate()
        {
            if (Active == null)
                Active = this;

            UpdateAtmosphere(forceImmediate: false);
        }

        public void MarkAllDirty()
        {
            m_StaticLutsDirty = true;
            m_SkyViewDirty = true;
            m_PendingGiUpdate = true;
            m_ForceNextUpdate = true;
        }

        public void ApplyPreset(AtmospherePreset preset)
        {
            if (profile == null)
                return;

            profile.ApplyPreset(preset, out float el, out float az);
            sunElevation = el;
            sunAzimuth = az;
            MarkAllDirty();
            UpdateAtmosphere(forceImmediate: true);
        }

        private void AutoFindMissingReferences()
        {
            if (sunLight == null)
            {
                if (RenderSettings.sun != null)
                {
                    sunLight = RenderSettings.sun;
                }
                else
                {
                    Light[] lights = FindObjectsByType<Light>();
                    foreach (Light l in lights)
                    {
                        if (l.type == LightType.Directional)
                        {
                            sunLight = l;
                            break;
                        }
                    }
                }
            }
        }

        private void CacheComputeKernels()
        {
            if (lutComputeShader == null)
            {
                m_KernelTransmittance = -1;
                m_KernelMultiScattering = -1;
                m_KernelSkyView = -1;
                m_KernelCloudNoise = -1;
                m_KernelCloudNoise3D = -1;
                m_KernelCloudErosion3D = -1;
                m_KernelStarMap = -1;
                KernelAerialFroxel = -1;
                return;
            }

            m_KernelTransmittance = lutComputeShader.FindKernel("ComputeTransmittanceLUT");
            m_KernelMultiScattering = lutComputeShader.FindKernel("ComputeMultiScatteringLUT");
            m_KernelSkyView = lutComputeShader.FindKernel("ComputeSkyViewLUT");
            m_KernelCloudNoise = lutComputeShader.FindKernel("ComputeCloudNoiseTex");
            m_KernelCloudNoise3D = lutComputeShader.FindKernel("ComputeCloudNoise3D");
            m_KernelCloudErosion3D = lutComputeShader.FindKernel("ComputeCloudErosion3D");
            m_KernelStarMap = lutComputeShader.FindKernel("ComputeStarMap");
            KernelAerialFroxel = lutComputeShader.FindKernel("ComputeAerialPerspectiveLUT");
        }

        private void EnsureRenderTextures()
        {
            TransmittanceLUT = EnsureLutRT(TransmittanceLUT, TransmittanceLutWidth, TransmittanceLutHeight, "PA_TransmittanceLUT");
            MultiScatteringLUT = EnsureLutRT(MultiScatteringLUT, MultiScatterLutSize, MultiScatterLutSize, "PA_MultiScatteringLUT");
            SkyViewLUT = EnsureLutRT(SkyViewLUT, SkyViewLutWidth, SkyViewLutHeight, "PA_SkyViewLUT");

            if (CloudNoiseTexture == null || !CloudNoiseTexture.IsCreated())
            {
                if (CloudNoiseTexture != null)
                    CloudNoiseTexture.Release();

                var desc = new RenderTextureDescriptor(CloudNoiseTexSize, CloudNoiseTexSize)
                {
                    graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat,
                    depthBufferBits = 0,
                    msaaSamples = 1,
                    enableRandomWrite = true,
                    useMipMap = false,
                    autoGenerateMips = false,
                    sRGB = false
                };
                CloudNoiseTexture = new RenderTexture(desc)
                {
                    name = "PA_CloudNoiseTex",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.DontSave
                };
                CloudNoiseTexture.Create();
                m_CloudNoiseGenerated = false;
            }

            GraphicsFormat shape3DFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.LoadStore)
                ? GraphicsFormat.R8_UNorm
                : GraphicsFormat.R16_SFloat;

            if (CloudNoise3DTexture == null || !CloudNoise3DTexture.IsCreated() || CloudNoise3DTexture.width != CloudNoise3DSize || CloudNoise3DTexture.graphicsFormat != shape3DFormat)
            {
                if (CloudNoise3DTexture != null)
                    CloudNoise3DTexture.Release();

                var desc3D = new RenderTextureDescriptor(CloudNoise3DSize, CloudNoise3DSize)
                {
                    dimension = TextureDimension.Tex3D,
                    volumeDepth = CloudNoise3DSize,
                    graphicsFormat = shape3DFormat,
                    depthBufferBits = 0,
                    msaaSamples = 1,
                    enableRandomWrite = true,
                    useMipMap = false,
                    autoGenerateMips = false,
                    sRGB = false
                };
                CloudNoise3DTexture = new RenderTexture(desc3D)
                {
                    name = "PA_CloudNoise3D",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.DontSave
                };
                CloudNoise3DTexture.Create();
                m_CloudNoise3DGenerated = false;
            }

            if (CloudErosion3DTexture == null || !CloudErosion3DTexture.IsCreated() || CloudErosion3DTexture.width != CloudErosion3DSize)
            {
                if (CloudErosion3DTexture != null)
                    CloudErosion3DTexture.Release();

                var descErosion = new RenderTextureDescriptor(CloudErosion3DSize, CloudErosion3DSize)
                {
                    dimension = TextureDimension.Tex3D,
                    volumeDepth = CloudErosion3DSize,
                    graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm,
                    depthBufferBits = 0,
                    msaaSamples = 1,
                    enableRandomWrite = true,
                    useMipMap = false,
                    autoGenerateMips = false,
                    sRGB = false
                };
                CloudErosion3DTexture = new RenderTexture(descErosion)
                {
                    name = "PA_CloudErosion3D",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.DontSave
                };
                CloudErosion3DTexture.Create();
                m_CloudErosion3DGenerated = false;
            }

            // [3.7] One-time baked 2048x2048 pole-free Octahedral Starfield & Milky Way map
            GraphicsFormat starMapFormat = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.LoadStore)
                ? GraphicsFormat.B10G11R11_UFloatPack32
                : GraphicsFormat.R16G16B16A16_SFloat;

            if (StarMapTexture == null || !StarMapTexture.IsCreated() || StarMapTexture.width != StarMapSize || StarMapTexture.graphicsFormat != starMapFormat)
            {
                if (StarMapTexture != null)
                    StarMapTexture.Release();

                var descStar = new RenderTextureDescriptor(StarMapSize, StarMapSize)
                {
                    graphicsFormat = starMapFormat,
                    depthBufferBits = 0,
                    msaaSamples = 1,
                    enableRandomWrite = true,
                    useMipMap = false,
                    autoGenerateMips = false,
                    sRGB = false
                };
                StarMapTexture = new RenderTexture(descStar)
                {
                    name = "PA_StarMapTex",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.DontSave
                };
                StarMapTexture.Create();
                m_StarMapDirty = true;
            }
        }

        private static RenderTexture EnsureLutRT(RenderTexture rt, int width, int height, string rtName)
        {
            if (rt != null && rt.IsCreated() && rt.width == width && rt.height == height)
                return rt;

            if (rt != null)
                rt.Release();

            var desc = new RenderTextureDescriptor(width, height)
            {
                graphicsFormat = GraphicsFormat.R32G32B32A32_SFloat,
                depthBufferBits = 0,
                msaaSamples = 1,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                sRGB = false
            };

            rt = new RenderTexture(desc)
            {
                name = rtName,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            rt.Create();
            return rt;
        }

        private void ReleaseRenderTextures()
        {
            ReleaseRT(TransmittanceLUT);
            TransmittanceLUT = null;
            ReleaseRT(MultiScatteringLUT);
            MultiScatteringLUT = null;
            ReleaseRT(SkyViewLUT);
            SkyViewLUT = null;
            ReleaseRT(CloudNoiseTexture);
            CloudNoiseTexture = null;
            m_CloudNoiseGenerated = false;
            ReleaseRT(CloudNoise3DTexture);
            CloudNoise3DTexture = null;
            m_CloudNoise3DGenerated = false;
            ReleaseRT(CloudErosion3DTexture);
            CloudErosion3DTexture = null;
            m_CloudErosion3DGenerated = false;
            ReleaseRT(StarMapTexture);
            StarMapTexture = null;
            m_StarMapDirty = true;
        }

        private static void ReleaseRT(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            if (Application.isPlaying)
                Destroy(rt);
            else
                DestroyImmediate(rt);
        }

        /// <summary>
        /// Synchronizes sun direction, uniforms, GPU LUTs, directional light, skybox, and ambient lighting.
        /// Safe to call both in Edit Mode and Play Mode.
        /// </summary>
        public void UpdateAtmosphere(bool forceImmediate)
        {
            if (profile == null)
                return;

            // [2.4] Per-frame deduplication: skip redundant CPU work when both LateUpdate()
            // and RenderGraph RecordRenderGraph() invoke UpdateAtmosphere() in the same frame
            bool sunTransformMoved =
                sunControlMode == SunControlMode.FollowSunLightTransform &&
                sunLight != null &&
                Vector3.Dot(-sunLight.transform.forward, SunDirection) < 0.999999f;

            if (!forceImmediate && !m_ForceNextUpdate && !sunTransformMoved && m_LastUpdatedFrame == Time.frameCount)
                return;

            m_LastUpdatedFrame = Time.frameCount;
            m_ForceNextUpdate = false;

            // 1. Resolve sun & moon directions (either from Elevation/Azimuth sliders or existing Directional Light transform)
            ResolveSunDirection();

            // 2. Detect parameter changes so we only re-dispatch compute LUTs when needed
            int staticHash = ComputeStaticParamsHash();
            int dynamicHash = ComputeDynamicParamsHash();
            int starHash = ComputeStarParamsHash();

            if (forceImmediate || staticHash != m_LastStaticHash || TransmittanceLUT == null || !TransmittanceLUT.IsCreated())
            {
                m_StaticLutsDirty = true;
                m_SkyViewDirty = true;
                m_PendingGiUpdate = true;
                m_LastStaticHash = staticHash;
            }

            if (forceImmediate || dynamicHash != m_LastDynamicHash)
            {
                m_SkyViewDirty = true;
                m_PendingGiUpdate = true;
                m_LastDynamicHash = dynamicHash;
            }

            if (forceImmediate || starHash != m_LastStarHash || StarMapTexture == null || !StarMapTexture.IsCreated())
            {
                m_StarMapDirty = true;
                m_LastStarHash = starHash;
            }

            // 3. Push all uniform parameters to global shader state
            UploadGlobalUniforms();

            // 4. Dispatch LUT compute kernels if needed
            EnsureRenderTextures();
            if (m_KernelTransmittance < 0)
                CacheComputeKernels();

            if (lutComputeShader != null && m_KernelTransmittance >= 0)
            {
                if (m_StaticLutsDirty)
                {
                    DispatchTransmittanceAndMultiScattering();
                    m_StaticLutsDirty = false;
                }

                if (m_SkyViewDirty)
                {
                    DispatchSkyView();
                    m_SkyViewDirty = false;
                }

                // Generate seamless 4-channel cloud noise atlas ONCE (zero per-frame cost!)
                if (!m_CloudNoiseGenerated && CloudNoiseTexture != null && m_KernelCloudNoise >= 0)
                {
                    lutComputeShader.SetTexture(m_KernelCloudNoise, PropCloudNoiseTexRW, CloudNoiseTexture);
                    int groups = Mathf.CeilToInt(CloudNoiseTexSize / 8f);
                    lutComputeShader.Dispatch(m_KernelCloudNoise, groups, groups, 1);
                    m_CloudNoiseGenerated = true;
                }

                // Generate seamless 128x128x128 3D Perlin-Worley shape volume ONCE (zero per-frame cost!)
                if (!m_CloudNoise3DGenerated && CloudNoise3DTexture != null && m_KernelCloudNoise3D >= 0)
                {
                    lutComputeShader.SetTexture(m_KernelCloudNoise3D, PropCloudNoise3DRW, CloudNoise3DTexture);
                    int groups3D = Mathf.CeilToInt(CloudNoise3DSize / 4f);
                    lutComputeShader.Dispatch(m_KernelCloudNoise3D, groups3D, groups3D, groups3D);
                    m_CloudNoise3DGenerated = true;
                }

                // Generate seamless 32x32x32 3D Worley detail erosion volume ONCE (zero per-frame cost!)
                if (!m_CloudErosion3DGenerated && CloudErosion3DTexture != null && m_KernelCloudErosion3D >= 0)
                {
                    lutComputeShader.SetTexture(m_KernelCloudErosion3D, PropCloudErosion3DRW, CloudErosion3DTexture);
                    int groupsErosion = Mathf.CeilToInt(CloudErosion3DSize / 4f);
                    lutComputeShader.Dispatch(m_KernelCloudErosion3D, groupsErosion, groupsErosion, groupsErosion);
                    m_CloudErosion3DGenerated = true;
                }

                // [3.7] Bake 2048x2048 Octahedral Starfield & Milky Way ONCE (re-baked only if star/Milky Way params change!)
                if (m_StarMapDirty && profile.enableStars && StarMapTexture != null && CloudNoiseTexture != null && m_KernelStarMap >= 0)
                {
                    lutComputeShader.SetTexture(m_KernelStarMap, PropCloudNoiseTex, CloudNoiseTexture);
                    lutComputeShader.SetTexture(m_KernelStarMap, PropStarMapTexRW, StarMapTexture);
                    int groupsStar = Mathf.CeilToInt(StarMapSize / 8f);
                    lutComputeShader.Dispatch(m_KernelStarMap, groupsStar, groupsStar, 1);
                    m_StarMapDirty = false;
                }
            }

            // 5. Bind persistent LUTs & cloud noise volumes globally
            if (TransmittanceLUT != null) Shader.SetGlobalTexture(PropTransmittanceLut, TransmittanceLUT);
            if (MultiScatteringLUT != null) Shader.SetGlobalTexture(PropMultiScatteringLut, MultiScatteringLUT);
            if (SkyViewLUT != null) Shader.SetGlobalTexture(PropSkyViewLut, SkyViewLUT);
            if (CloudNoiseTexture != null) Shader.SetGlobalTexture(PropCloudNoiseTex, CloudNoiseTexture);
            if (CloudNoise3DTexture != null) Shader.SetGlobalTexture(PropCloudNoise3D, CloudNoise3DTexture);
            if (CloudErosion3DTexture != null) Shader.SetGlobalTexture(PropCloudErosion3D, CloudErosion3DTexture);
            if (StarMapTexture != null) Shader.SetGlobalTexture(PropStarMapTex, StarMapTexture);

            // 6. Sync skybox material settings & RenderSettings.skybox
            SyncSkyboxMaterial();

            // 7. Sync Unity Directional Light (rotation, physically attenuated color & intensity)
            if (syncSunLight && sunLight != null)
                SyncDirectionalLight();

            // 8. Sync Scene Ambient Lighting / Realtime GI
            SyncAmbientLighting(forceImmediate);
        }

        private void ResolveSunDirection()
        {
            if (sunControlMode == SunControlMode.FollowSunLightTransform && sunLight != null)
            {
                // Light forward points AWAY from the sun, so -forward points TO the sun
                SunDirection = (-sunLight.transform.forward).normalized;
                PhysicalAtmospherePhysics.AnglesFromSunDirection(SunDirection, out sunElevation, out sunAzimuth);
            }
            else
            {
                SunDirection = PhysicalAtmospherePhysics.SunDirectionFromAngles(sunElevation, sunAzimuth);
            }

            // Resolve physical Moon direction & illuminated phase fraction (0 = New Moon, 1 = Full Moon)
            if (profile.moonControlMode == MoonControlMode.CustomAngles)
            {
                MoonDirection = PhysicalAtmospherePhysics.SunDirectionFromAngles(profile.moonElevation, profile.moonAzimuth);
            }
            else
            {
                // Opposite the Sun with a natural ~8° lunar orbital inclination offset
                Vector3 opp = -SunDirection;
                MoonDirection = new Vector3(opp.x + 0.10f, opp.y, opp.z - 0.08f).normalized;
            }

            MoonPhaseIllumination = 0.5f * (1.0f - Vector3.Dot(MoonDirection, SunDirection));
        }

        public void UploadGlobalUniforms()
        {
            float bottomR = Mathf.Max(100f, profile.planetRadiusKm);
            float topR = bottomR + Mathf.Max(10f, profile.atmosphereHeightKm);
            float baseAlt = Mathf.Max(0.001f, profile.baseAltitudeKm);

            Vector3 rayleigh = profile.GetRayleighScattering();
            Vector3 mieScat = profile.GetMieScattering();
            Vector3 mieAbs = profile.GetMieAbsorption();
            Vector3 ozoneAbs = profile.GetOzoneAbsorption();
            Color groundLin = profile.groundAlbedo.linear;
            Vector3 sunIrrad = profile.GetSunIrradiance();
            float sunAngRadiusRad = Mathf.Max(0.05f, profile.sunAngularDiameter) * 0.5f * Mathf.Deg2Rad;

            Shader.SetGlobalVector(PropPlanetParams, new Vector4(bottomR, topR, baseAlt, profile.worldMetersToKm));
            Shader.SetGlobalVector(PropRayleighScattering, new Vector4(rayleigh.x, rayleigh.y, rayleigh.z, profile.rayleighScaleHeightKm));
            Shader.SetGlobalVector(PropMieScattering, new Vector4(mieScat.x, mieScat.y, mieScat.z, profile.mieScaleHeightKm));
            Shader.SetGlobalVector(PropMieAbsorption, new Vector4(mieAbs.x, mieAbs.y, mieAbs.z, profile.mieAnisotropy));
            Shader.SetGlobalVector(PropOzoneAbsorption, new Vector4(ozoneAbs.x, ozoneAbs.y, ozoneAbs.z, profile.ozoneCenterAltitudeKm));
            Shader.SetGlobalVector(PropOzoneParams, new Vector4(profile.ozoneHalfWidthKm, profile.multiScatteringStrength, profile.mieBackscatterAnisotropy, profile.mieBackscatterBlend));
            Shader.SetGlobalVector(PropGroundAlbedo, new Vector4(groundLin.r, groundLin.g, groundLin.b, profile.groundHazeStrength));
            Shader.SetGlobalVector(PropSunDirection, new Vector4(SunDirection.x, SunDirection.y, SunDirection.z, sunAngRadiusRad));
            Shader.SetGlobalVector(PropSunRadiance, new Vector4(sunIrrad.x, sunIrrad.y, sunIrrad.z, profile.sunDiscIntensity));
            Shader.SetGlobalVector(PropExposureParams, new Vector4(profile.skyExposure, profile.sunLimbDarkening, profile.aerialDistanceScale, profile.raymarchSteps));
            Shader.SetGlobalVector(PropAerialParams, new Vector4(profile.aerialDistanceScale, profile.aerialStartDistanceMeters, profile.aerialMaxOpacity, profile.aerialMieBoost));
            Shader.SetGlobalVector(PropAerialParams2, new Vector4(profile.aerialHeightFalloffBoost, profile.aerialRaymarchSteps, profile.enableAerialPerspective ? 1.0f : 0.0f, 1.0f));

            Color mistAlbedoLin = profile.mistAlbedo.linear;
            float windTime = Application.isPlaying ? Time.time : (float)Time.realtimeSinceStartupAsDouble;
            Vector3 windOffset = profile.mistWindSpeed * windTime;

            Shader.SetGlobalVector(PropMistParams, new Vector4((float)profile.fogMode, profile.mistDensity, profile.mistBaseHeight, profile.mistHeightFalloff));
            Shader.SetGlobalVector(PropMistParams2, new Vector4(profile.mistMaxDistance, profile.mistStartDistance, profile.mistAnisotropy, profile.mistSunScatterIntensity));
            Shader.SetGlobalVector(PropMistParams3, new Vector4(profile.mistAmbientIntensity, profile.mistShadowStrength, profile.mistNoiseStrength, profile.mistNoiseScale));
            Shader.SetGlobalVector(PropMistAlbedo, new Vector4(mistAlbedoLin.r, mistAlbedoLin.g, mistAlbedoLin.b, profile.mistRaymarchSteps));
            Shader.SetGlobalVector(PropMistWind, new Vector4(windOffset.x, windOffset.y, windOffset.z, profile.mistHalfResolution ? 1.0f : 0.0f));

            UploadCloudLayerUniforms(windTime);
            UploadStarlightAndMoonUniforms(windTime);
        }

        private void UploadStarlightAndMoonUniforms(float timeSec)
        {
            Shader.SetGlobalVector(PropStarParams, new Vector4(
                profile.enableStars ? 1.0f : 0.0f,
                profile.starIntensity,
                profile.starDensity,
                profile.starTwinkleStrength));

            Shader.SetGlobalVector(PropMilkyWayParams, new Vector4(
                profile.milkyWayIntensity,
                profile.milkyWayTilt * Mathf.Deg2Rad,
                profile.celestialRotation * Mathf.Deg2Rad,
                timeSec));

            float moonAngRadiusRad = Mathf.Max(0.1f, profile.moonAngularDiameter) * 0.5f * Mathf.Deg2Rad;
            Color moonTintLin = profile.moonTint.linear;

            Shader.SetGlobalVector(PropMoonDirection, new Vector4(MoonDirection.x, MoonDirection.y, MoonDirection.z, moonAngRadiusRad));
            Shader.SetGlobalVector(PropMoonParams, new Vector4(
                profile.enableMoon ? 1.0f : 0.0f,
                profile.moonDiscIntensity,
                profile.moonScatterIntensity,
                profile.moonEarthshine));
            Shader.SetGlobalVector(PropMoonColor, new Vector4(moonTintLin.r, moonTintLin.g, moonTintLin.b, MoonPhaseIllumination));
        }

        private void UploadCloudLayerUniforms(float windTime)
        {
            float cloudModeVal = (float)profile.cloudMode;
            m_SortedCloudLayers.Clear();

            if (profile.cloudMode != CloudMode.Off && profile.cloudLayers != null)
            {
                for (int i = 0; i < profile.cloudLayers.Count; i++)
                {
                    var layer = profile.cloudLayers[i];
                    if (layer != null && layer.enabled && layer.coverage > 0.001f && layer.density > 0.001f)
                        m_SortedCloudLayers.Add(layer);
                }

                // Sort ascending by altitudeKm so lower clouds naturally occlude higher clouds front-to-back
                m_SortedCloudLayers.Sort((a, b) => a.altitudeKm.CompareTo(b.altitudeKm));
            }

            int activeCount = Mathf.Min(m_SortedCloudLayers.Count, MaxCloudLayers);

            for (int i = 0; i < activeCount; i++)
            {
                var l = m_SortedCloudLayers[i];
                float windRad = l.windDirectionDeg * Mathf.Deg2Rad;
                Vector2 windDir = new Vector2(Mathf.Cos(windRad), Mathf.Sin(windRad));
                Vector2 totalOffset = l.seedOffset + windDir * (l.windSpeedKmPerSec * windTime);
                Color tintLin = l.tint.linear;

                // Resolve per-layer volumetric flag:
                // - ProceduralLayered -> all shells
                // - Volumetric3D      -> all volumetric (except Cirrus ice wisps)
                // - Hybrid            -> respect each layer's own renderMode!
                bool layerIsVolumetric =
                    l.shapeType != CloudShapeType.Cirrus &&
                    (profile.cloudMode == CloudMode.Volumetric3D ||
                     (profile.cloudMode == CloudMode.Hybrid && l.renderMode == CloudLayerRenderMode.Volumetric3D));

                float encodedShapeFlags = (float)((int)l.shapeType + (layerIsVolumetric ? 16 : 0));

                m_CloudGeomArr[i]  = new Vector4(l.altitudeKm, l.thicknessKm, l.scale, encodedShapeFlags);
                m_CloudShapeArr[i] = new Vector4(l.coverage, l.density, l.softness, l.detailStrength);
                m_CloudWindArr[i]  = new Vector4(totalOffset.x, totalOffset.y, l.stretch, windRad);
                m_CloudLightArr[i] = new Vector4(l.sunLightIntensity, l.ambientIntensity, l.silverLining, l.translucency);
                m_CloudTintArr[i]  = new Vector4(tintLin.r, tintLin.g, tintLin.b, l.castMistShadows ? 1.0f : 0.0f);
            }

            profile.GetResolvedVolumetricCloudQuality(
                out int volSteps,
                out int volSunSteps,
                out int volMsOctaves,
                out float volMaxHorizonKm,
                out bool volDetail,
                out bool volTemporal,
                out bool volFastWeather,
                out VolumetricCloudResolution volRes);

            // Uses scaled/bilateral pass whenever resolution != Full OR Temporal 2x2 Reprojection is enabled
            float usesScaledOrTemporalPass = (volRes != VolumetricCloudResolution.Full || volTemporal) ? 1.0f : 0.0f;
            // [2.1] Pack lowest active cloud altitude in .w for instant foreground depth early-out
            float minCloudAltKm = (activeCount > 0) ? Mathf.Max(0.25f, m_SortedCloudLayers[0].altitudeKm) : 0.0f;

            Shader.SetGlobalVector(PropCloudGlobal, new Vector4(cloudModeVal, activeCount, profile.cloudShadowInMist, minCloudAltKm));
            Shader.SetGlobalVector(PropVolCloudQuality, new Vector4(volSteps, volSunSteps, volDetail ? 1.0f : 0.0f, usesScaledOrTemporalPass));
            Shader.SetGlobalVector(PropVolCloudParams, new Vector4(volMaxHorizonKm, volMsOctaves, volTemporal ? 1.0f : 0.0f, volFastWeather ? 1.0f : 0.0f));
            Shader.SetGlobalVectorArray(PropCloudLayerGeom, m_CloudGeomArr);
            Shader.SetGlobalVectorArray(PropCloudLayerShape, m_CloudShapeArr);
            Shader.SetGlobalVectorArray(PropCloudLayerWind, m_CloudWindArr);
            Shader.SetGlobalVectorArray(PropCloudLayerLight, m_CloudLightArr);
            Shader.SetGlobalVectorArray(PropCloudLayerTint, m_CloudTintArr);
        }

        private void DispatchTransmittanceAndMultiScattering()
        {
            // 1. Transmittance LUT (256 x 64)
            lutComputeShader.SetTexture(m_KernelTransmittance, PropTransmittanceLutRW, TransmittanceLUT);
            lutComputeShader.Dispatch(
                m_KernelTransmittance,
                Mathf.CeilToInt(TransmittanceLutWidth / 8f),
                Mathf.CeilToInt(TransmittanceLutHeight / 8f),
                1
            );

            // 2. Multi-Scattering LUT (32 x 32)
            lutComputeShader.SetTexture(m_KernelMultiScattering, PropTransmittanceLut, TransmittanceLUT);
            lutComputeShader.SetTexture(m_KernelMultiScattering, PropMultiScatteringLutRW, MultiScatteringLUT);
            lutComputeShader.Dispatch(
                m_KernelMultiScattering,
                Mathf.CeilToInt(MultiScatterLutSize / 8f),
                Mathf.CeilToInt(MultiScatterLutSize / 8f),
                1
            );
        }

        private void DispatchSkyView()
        {
            lutComputeShader.SetTexture(m_KernelSkyView, PropTransmittanceLut, TransmittanceLUT);
            lutComputeShader.SetTexture(m_KernelSkyView, PropMultiScatteringLut, MultiScatteringLUT);
            lutComputeShader.SetTexture(m_KernelSkyView, PropSkyViewLutRW, SkyViewLUT);
            lutComputeShader.Dispatch(
                m_KernelSkyView,
                Mathf.CeilToInt(SkyViewLutWidth / 8f),
                Mathf.CeilToInt(SkyViewLutHeight / 8f),
                1
            );
        }

        private void SyncSkyboxMaterial()
        {
            if (skyboxMaterial == null)
                return;

            if (profile.useSkyViewLUT)
                skyboxMaterial.EnableKeyword("_PA_USE_SKYVIEW_LUT");
            else
                skyboxMaterial.DisableKeyword("_PA_USE_SKYVIEW_LUT");

            skyboxMaterial.SetColor(PropNightAirglowColor, profile.nightAirglowColor);

            if (syncRenderSettingsSkybox && RenderSettings.skybox != skyboxMaterial)
                RenderSettings.skybox = skyboxMaterial;

            if (sunLight != null && RenderSettings.sun != sunLight)
                RenderSettings.sun = sunLight;
        }

        private void SyncDirectionalLight()
        {
            PhysicalAtmospherePhysics.ComputeDirectionalLight(
                profile,
                SunDirection,
                profile.baseAltitudeKm,
                out Color sunColor,
                out float sunIntensity
            );

            PhysicalAtmospherePhysics.ComputeMoonDirectionalLight(
                profile,
                MoonDirection,
                MoonPhaseIllumination,
                profile.baseAltitudeKm,
                out Color moonColor,
                out float moonIntensity
            );

            Color finalSunColor = overrideSunColor ? manualSunColor : sunColor;
            float finalSunIntensity = overrideSunIntensity ? Mathf.Max(0f, manualSunIntensity) : sunIntensity;
            Color finalMoonColor = overrideMoonColor ? manualMoonColor : moonColor;
            float finalMoonIntensity = overrideMoonIntensity ? Mathf.Max(0f, manualMoonIntensity) : moonIntensity;

            // Dedicated Moon Light if assigned
            if (moonLight != null)
            {
                Vector3 moonForward = -MoonDirection;
                if (moonForward.sqrMagnitude > 1e-6f)
                    moonLight.transform.rotation = Quaternion.LookRotation(moonForward, Vector3.up);
                moonLight.useColorTemperature = false;
                moonLight.color = finalMoonColor;
                moonLight.intensity = finalMoonIntensity;
            }

            // Seamless 1-light night handover: when Sun is below horizon & no separate Moon Light exists,
            // cast soft cool moonlight from Sun Light (skipped if user manually overrode Sun Intensity!)
            bool useNightMoonFallback =
                !overrideSunIntensity &&
                moonLight == null &&
                allowSunLightNightMoonFallback &&
                sunControlMode == SunControlMode.ElevationAndAzimuth &&
                sunIntensity <= 0.001f &&
                finalMoonIntensity > 0.001f;

            if (useNightMoonFallback)
            {
                Vector3 moonForward = -MoonDirection;
                if (moonForward.sqrMagnitude > 1e-6f)
                    sunLight.transform.rotation = Quaternion.LookRotation(moonForward, Vector3.up);
                sunLight.useColorTemperature = false;
                sunLight.color = finalMoonColor;
                sunLight.intensity = finalMoonIntensity;
                return;
            }

            if (sunControlMode == SunControlMode.ElevationAndAzimuth)
            {
                Vector3 lightForward = -SunDirection;
                if (lightForward.sqrMagnitude > 1e-6f)
                    sunLight.transform.rotation = Quaternion.LookRotation(lightForward, Vector3.up);
            }

            sunLight.useColorTemperature = false;
            sunLight.color = finalSunColor;
            sunLight.intensity = finalSunIntensity;
        }

        private void SyncAmbientLighting(bool forceImmediate)
        {
            if (ambientSyncMode == AmbientSyncMode.Disabled)
                return;

            if (ambientSyncMode == AmbientSyncMode.TrilightFast)
            {
                RenderSettings.ambientMode = AmbientMode.Trilight;
                PhysicalAtmospherePhysics.EstimateTrilightAmbient(
                    profile,
                    SunDirection,
                    profile.baseAltitudeKm,
                    out Color sky,
                    out Color equator,
                    out Color ground
                );
                RenderSettings.ambientSkyColor = sky;
                RenderSettings.ambientEquatorColor = equator;
                RenderSettings.ambientGroundColor = ground;
                return;
            }

            if (ambientSyncMode == AmbientSyncMode.SkyboxRealtimeGI)
            {
                RenderSettings.ambientMode = AmbientMode.Skybox;
                RenderSettings.ambientIntensity = profile.ambientIntensityMultiplier;

                double now = Time.realtimeSinceStartupAsDouble;
                if (m_PendingGiUpdate && (forceImmediate || (now - m_LastGiUpdateTime) >= giUpdateInterval))
                {
                    m_PendingGiUpdate = false;
                    m_LastGiUpdateTime = now;
                    DynamicGI.UpdateEnvironment();

                    if (realtimeReflectionProbe != null && realtimeReflectionProbe.mode == ReflectionProbeMode.Realtime)
                        realtimeReflectionProbe.RenderProbe();
                }
            }
        }

        private int ComputeStaticParamsHash()
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + profile.planetRadiusKm.GetHashCode();
                h = h * 31 + profile.atmosphereHeightKm.GetHashCode();
                h = h * 31 + profile.rayleighDensity.GetHashCode();
                h = h * 31 + profile.rayleighTint.GetHashCode();
                h = h * 31 + profile.rayleighScaleHeightKm.GetHashCode();
                h = h * 31 + profile.mieDensity.GetHashCode();
                h = h * 31 + profile.mieTint.GetHashCode();
                h = h * 31 + profile.mieAbsorptionScale.GetHashCode();
                h = h * 31 + profile.mieScaleHeightKm.GetHashCode();
                h = h * 31 + profile.ozoneDensity.GetHashCode();
                h = h * 31 + profile.ozoneTint.GetHashCode();
                h = h * 31 + profile.ozoneCenterAltitudeKm.GetHashCode();
                h = h * 31 + profile.ozoneHalfWidthKm.GetHashCode();
                h = h * 31 + profile.groundAlbedo.GetHashCode();
                return h;
            }
        }

        private int ComputeDynamicParamsHash()
        {
            unchecked
            {
                int h = 23;
                h = h * 31 + SunDirection.GetHashCode();
                h = h * 31 + profile.baseAltitudeKm.GetHashCode();
                h = h * 31 + profile.solarIrradiance.GetHashCode();
                h = h * 31 + profile.sunTint.GetHashCode();
                h = h * 31 + profile.mieAnisotropy.GetHashCode();
                h = h * 31 + profile.mieBackscatterAnisotropy.GetHashCode();
                h = h * 31 + profile.mieBackscatterBlend.GetHashCode();
                h = h * 31 + profile.multiScatteringStrength.GetHashCode();
                h = h * 31 + profile.groundHazeStrength.GetHashCode();
                h = h * 31 + profile.skyExposure.GetHashCode();
                return h;
            }
        }

        private int ComputeStarParamsHash()
        {
            unchecked
            {
                int h = 31;
                h = h * 31 + profile.enableStars.GetHashCode();
                h = h * 31 + profile.starIntensity.GetHashCode();
                h = h * 31 + profile.starDensity.GetHashCode();
                h = h * 31 + profile.milkyWayIntensity.GetHashCode();
                h = h * 31 + profile.milkyWayTilt.GetHashCode();
                return h;
            }
        }
    }
}

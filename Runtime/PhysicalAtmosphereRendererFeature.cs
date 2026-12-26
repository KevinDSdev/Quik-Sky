using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace PhysicalAtmosphere
{
    /// <summary>
    /// URP 17 (Unity 6) RenderGraph Renderer Feature for Physical Atmosphere.
    /// - Pass 1 (BeforeRenderingOpaques): Synchronizes atmosphere globals, LUTs & cloud noise volumes.
    /// - Pass 2 (BeforeRenderingTransparents): Unified Aerial Perspective, Stackable 3D Volumetric Clouds
    ///   (with quality-scaled bilateral upsampling), and Analytic / Volumetric Ground Mist & God Rays.
    /// </summary>
    public class PhysicalAtmosphereRendererFeature : ScriptableRendererFeature
    {
        [Tooltip("Optional reference to PhysicalAtmosphere/AerialPerspective shader (auto-located if empty).")]
        [SerializeField] private Shader aerialPerspectiveShader;

        private AtmosphereSyncPass m_SyncPass;
        private AerialPerspectivePass m_AerialPass;
        private Material m_AerialMaterial;

        public override void Create()
        {
            m_SyncPass = new AtmosphereSyncPass
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingOpaques
            };

            m_AerialPass = new AerialPerspectivePass
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents,
                requiresIntermediateTexture = true
            };
            m_AerialPass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(m_AerialMaterial);
            m_AerialMaterial = null;
        }

        private bool EnsureAerialMaterial()
        {
            if (m_AerialMaterial != null)
                return true;

            if (aerialPerspectiveShader == null)
                aerialPerspectiveShader = Shader.Find("PhysicalAtmosphere/AerialPerspective");

            if (aerialPerspectiveShader == null)
                return false;

            m_AerialMaterial = CoreUtils.CreateEngineMaterial(aerialPerspectiveShader);
            return m_AerialMaterial != null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var controller = PhysicalAtmosphereController.Active;
            if (controller == null || controller.profile == null)
                return;

            m_SyncPass.Setup(controller);
            renderer.EnqueuePass(m_SyncPass);

            // Skip fullscreen aerial/volumetric passes on Preview, Reflection, and OffscreenDepth cameras
            var cameraType = renderingData.cameraData.cameraType;
            if (cameraType == CameraType.Preview ||
                cameraType == CameraType.Reflection ||
                UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                return;

            var profile = controller.profile;
            bool fogActive = profile.fogMode != MistFogMode.Off && profile.mistDensity > 1e-6f;
            bool volumetricMistActive = profile.fogMode == MistFogMode.Volumetric && profile.mistDensity > 1e-6f;
            bool volumetricCloudsActive =
                (profile.cloudMode == CloudMode.Volumetric3D || profile.cloudMode == CloudMode.Hybrid) &&
                profile.cloudLayers != null && profile.cloudLayers.Count > 0;

            if ((profile.enableAerialPerspective || fogActive || volumetricCloudsActive) && EnsureAerialMaterial())
            {
                profile.GetResolvedVolumetricCloudQuality(out _, out _, out _, out VolumetricCloudResolution volCloudRes);
                m_AerialPass.Setup(controller, m_AerialMaterial, profile.enableAerialPerspective, volumetricMistActive, profile.mistHalfResolution, volumetricCloudsActive, volCloudRes);
                renderer.EnqueuePass(m_AerialPass);
            }
        }

        private sealed class AtmosphereSyncPass : ScriptableRenderPass
        {
            private PhysicalAtmosphereController m_Controller;

            public AtmosphereSyncPass()
            {
                profilingSampler = new ProfilingSampler("PhysicalAtmosphere.Sync");
            }

            public void Setup(PhysicalAtmosphereController controller)
            {
                m_Controller = controller;
            }

            private class PassData
            {
                public PhysicalAtmosphereController controller;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (m_Controller == null)
                    return;

                m_Controller.UpdateAtmosphere(forceImmediate: false);

                using (var builder = renderGraph.AddUnsafePass<PassData>("PhysicalAtmosphere.BindGlobals", out var passData, profilingSampler))
                {
                    passData.controller = m_Controller;
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);

                    builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
                    {
                        var ctrl = data.controller;
                        if (ctrl == null || ctrl.profile == null)
                            return;

                        var cmd = context.cmd;
                        if (ctrl.TransmittanceLUT != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropTransmittanceLut, (RenderTargetIdentifier)ctrl.TransmittanceLUT);
                        if (ctrl.MultiScatteringLUT != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropMultiScatteringLut, (RenderTargetIdentifier)ctrl.MultiScatteringLUT);
                        if (ctrl.SkyViewLUT != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropSkyViewLut, (RenderTargetIdentifier)ctrl.SkyViewLUT);
                        if (ctrl.CloudNoiseTexture != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropCloudNoiseTex, (RenderTargetIdentifier)ctrl.CloudNoiseTexture);
                        if (ctrl.CloudNoise3DTexture != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropCloudNoise3D, (RenderTargetIdentifier)ctrl.CloudNoise3DTexture);
                        if (ctrl.CloudErosion3DTexture != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropCloudErosion3D, (RenderTargetIdentifier)ctrl.CloudErosion3DTexture);
                        if (ctrl.StarMapTexture != null)
                            cmd.SetGlobalTexture(PhysicalAtmosphereController.PropStarMapTex, (RenderTargetIdentifier)ctrl.StarMapTexture);
                    });
                }
            }
        }

        private sealed class AerialPerspectivePass : ScriptableRenderPass
        {
            private static readonly int PropVolumetricMistTex = Shader.PropertyToID("_PAVolumetricMistTex");
            private static readonly int PropVolumetricCloudsTex = Shader.PropertyToID("_PAVolumetricCloudsTex");
            private static readonly int PropAerialFroxelLut = Shader.PropertyToID("_PAAerialFroxelLUT");
            private static readonly int PropAerialFroxelLutRW = Shader.PropertyToID("_PAAerialFroxelLUT_RW");
            private static readonly int PropFroxelCamPos = Shader.PropertyToID("_PA_FroxelCamPos");
            private static readonly int PropFroxelRayBL = Shader.PropertyToID("_PA_FroxelRayBL");
            private static readonly int PropFroxelRayBR = Shader.PropertyToID("_PA_FroxelRayBR");
            private static readonly int PropFroxelRayTL = Shader.PropertyToID("_PA_FroxelRayTL");
            private static readonly int PropFroxelRayTR = Shader.PropertyToID("_PA_FroxelRayTR");
            private static readonly int PropAerialFroxelParams = Shader.PropertyToID("_PA_AerialFroxelParams");

            private readonly ProfilingSampler m_AerialFroxelSampler = new ProfilingSampler("PhysicalAtmosphere.AerialFroxelLUT");
            private readonly ProfilingSampler m_MistHalfResSampler = new ProfilingSampler("PhysicalAtmosphere.VolumetricMistHalfRes");
            private readonly ProfilingSampler m_VolCloudsSampler = new ProfilingSampler("PhysicalAtmosphere.VolumetricClouds");

            private PhysicalAtmosphereController m_Controller;
            private Material m_Material;
            private bool m_AerialActive;
            private bool m_MistActive;
            private bool m_MistHalfRes;
            private bool m_VolCloudsActive;
            private VolumetricCloudResolution m_VolCloudRes;

            public AerialPerspectivePass()
            {
                profilingSampler = new ProfilingSampler("PhysicalAtmosphere.AerialAndComposite");
            }

            public void Setup(PhysicalAtmosphereController controller, Material material, bool aerialActive, bool mistActive, bool mistHalfRes, bool volCloudsActive, VolumetricCloudResolution volCloudRes)
            {
                m_Controller = controller;
                m_Material = material;
                m_AerialActive = aerialActive;
                m_MistActive = mistActive;
                m_MistHalfRes = mistHalfRes;
                m_VolCloudsActive = volCloudsActive;
                m_VolCloudRes = volCloudRes;
            }

            private class FroxelPassData
            {
                public ComputeShader compute;
                public int kernel;
                public TextureHandle froxelTex;
                public RenderTexture transLut;
                public RenderTexture msLut;
                public Vector4 camPosAndMaxDist;
                public Vector4 rayBL;
                public Vector4 rayBR;
                public Vector4 rayTL;
                public Vector4 rayTR;
            }

            private class SubPassData
            {
                public Material material;
                public int passIndex;
            }

            private class CompositePassData
            {
                public TextureHandle source;
                public Material material;
                public Vector4 aerialFroxelParams;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (m_Material == null)
                    return;

                var resourcesData = frameData.Get<UniversalResourceData>();
                if (resourcesData.isActiveTargetBackBuffer || !resourcesData.cameraColor.IsValid() || !resourcesData.cameraDepthTexture.IsValid())
                    return;

                TextureHandle source = resourcesData.activeColorTexture;
                var sourceDesc = renderGraph.GetTextureDesc(source);

                TextureHandle froxelTex = TextureHandle.nullHandle;
                TextureHandle mistTex = TextureHandle.nullHandle;
                TextureHandle cloudsTex = TextureHandle.nullHandle;
                float froxelMaxDistMeters = 10000f;

                // [3.1] Per-Camera 32x32x32 Froxel Aerial Perspective LUT (Hillaire 2020 / UE5 method!)
                if (m_AerialActive &&
                    m_Controller != null &&
                    m_Controller.lutComputeShader != null &&
                    m_Controller.KernelAerialFroxel >= 0 &&
                    m_Controller.TransmittanceLUT != null &&
                    m_Controller.MultiScatteringLUT != null)
                {
                    var cameraData = frameData.Get<UniversalCameraData>();
                    Camera cam = cameraData.camera;
                    if (cam != null)
                    {
                        froxelMaxDistMeters = Mathf.Clamp(cam.farClipPlane, 200f, 50000f);
                        Vector3 camPos = cam.transform.position;
                        Vector3 fwd = cam.transform.forward;

                        Vector3 rBL = cam.ViewportPointToRay(new Vector3(0f, 0f, 0f)).direction;
                        Vector3 rBR = cam.ViewportPointToRay(new Vector3(1f, 0f, 0f)).direction;
                        Vector3 rTL = cam.ViewportPointToRay(new Vector3(0f, 1f, 0f)).direction;
                        Vector3 rTR = cam.ViewportPointToRay(new Vector3(1f, 1f, 0f)).direction;

                        // Project onto camera z=1 plane so bilinear UV interpolation matches perspective rays exactly!
                        rBL /= Mathf.Max(0.01f, Vector3.Dot(rBL, fwd));
                        rBR /= Mathf.Max(0.01f, Vector3.Dot(rBR, fwd));
                        rTL /= Mathf.Max(0.01f, Vector3.Dot(rTL, fwd));
                        rTR /= Mathf.Max(0.01f, Vector3.Dot(rTR, fwd));

                        var froxelDesc = new TextureDesc(PhysicalAtmosphereController.AerialFroxelXY, PhysicalAtmosphereController.AerialFroxelXY)
                        {
                            name = "_PAAerialFroxelLUT",
                            dimension = TextureDimension.Tex3D,
                            slices = PhysicalAtmosphereController.AerialFroxelZ,
                            colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                            enableRandomWrite = true,
                            filterMode = FilterMode.Bilinear,
                            wrapMode = TextureWrapMode.Clamp,
                            clearBuffer = false,
                            msaaSamples = MSAASamples.None
                        };
                        froxelTex = renderGraph.CreateTexture(froxelDesc);

                        using (var builder = renderGraph.AddUnsafePass<FroxelPassData>("PhysicalAtmosphere.AerialFroxelLUT", out var fData, m_AerialFroxelSampler))
                        {
                            fData.compute = m_Controller.lutComputeShader;
                            fData.kernel = m_Controller.KernelAerialFroxel;
                            fData.froxelTex = froxelTex;
                            fData.transLut = m_Controller.TransmittanceLUT;
                            fData.msLut = m_Controller.MultiScatteringLUT;
                            fData.camPosAndMaxDist = new Vector4(camPos.x, camPos.y, camPos.z, froxelMaxDistMeters);
                            fData.rayBL = new Vector4(rBL.x, rBL.y, rBL.z, 0f);
                            fData.rayBR = new Vector4(rBR.x, rBR.y, rBR.z, 0f);
                            fData.rayTL = new Vector4(rTL.x, rTL.y, rTL.z, 0f);
                            fData.rayTR = new Vector4(rTR.x, rTR.y, rTR.z, 0f);

                            builder.UseTexture(froxelTex, AccessFlags.Write);
                            builder.SetGlobalTextureAfterPass(froxelTex, PropAerialFroxelLut);

                            builder.SetRenderFunc(static (FroxelPassData data, UnsafeGraphContext context) =>
                            {
                                var cmd = context.cmd;
                                cmd.SetComputeVectorParam(data.compute, PropFroxelCamPos, data.camPosAndMaxDist);
                                cmd.SetComputeVectorParam(data.compute, PropFroxelRayBL, data.rayBL);
                                cmd.SetComputeVectorParam(data.compute, PropFroxelRayBR, data.rayBR);
                                cmd.SetComputeVectorParam(data.compute, PropFroxelRayTL, data.rayTL);
                                cmd.SetComputeVectorParam(data.compute, PropFroxelRayTR, data.rayTR);
                                cmd.SetComputeTextureParam(data.compute, data.kernel, PhysicalAtmosphereController.PropTransmittanceLut, (RenderTargetIdentifier)data.transLut);
                                cmd.SetComputeTextureParam(data.compute, data.kernel, PhysicalAtmosphereController.PropMultiScatteringLut, (RenderTargetIdentifier)data.msLut);
                                cmd.SetComputeTextureParam(data.compute, data.kernel, PropAerialFroxelLutRW, data.froxelTex);

                                int groupsXY = Mathf.CeilToInt(PhysicalAtmosphereController.AerialFroxelXY / 8f);
                                cmd.DispatchCompute(data.compute, data.kernel, groupsXY, groupsXY, 1);
                            });
                        }
                    }
                }

                // Optional Pass 0: Half-Resolution Volumetric Mist & God Rays (~4x fewer pixels)
                if (m_MistActive && m_MistHalfRes)
                {
                    var mistDesc = sourceDesc;
                    mistDesc.name = "_PAVolumetricMistTex";
                    mistDesc.width = Mathf.Max(1, sourceDesc.width / 2);
                    mistDesc.height = Mathf.Max(1, sourceDesc.height / 2);
                    mistDesc.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
                    mistDesc.clearBuffer = false;
                    mistDesc.msaaSamples = MSAASamples.None;

                    mistTex = renderGraph.CreateTexture(mistDesc);

                    using (var builder = renderGraph.AddRasterRenderPass<SubPassData>("PhysicalAtmosphere.VolumetricMistHalfRes", out var mistData, m_MistHalfResSampler))
                    {
                        mistData.material = m_Material;
                        mistData.passIndex = 0;

                        builder.UseTexture(resourcesData.cameraDepthTexture, AccessFlags.Read);
                        if (resourcesData.mainShadowsTexture.IsValid())
                            builder.UseTexture(resourcesData.mainShadowsTexture, AccessFlags.Read);

                        builder.SetRenderAttachment(mistTex, 0, AccessFlags.Write);
                        builder.SetGlobalTextureAfterPass(mistTex, PropVolumetricMistTex);

                        builder.SetRenderFunc(static (SubPassData data, RasterGraphContext context) =>
                        {
                            Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), data.material, data.passIndex);
                        });
                    }
                }

                // Optional Pass 2: Quality-Scaled Full 3D Volumetric Clouds (Half or Three-Quarter Res)
                if (m_VolCloudsActive && m_VolCloudRes != VolumetricCloudResolution.Full)
                {
                    float scale = (m_VolCloudRes == VolumetricCloudResolution.ThreeQuarter) ? 0.75f : 0.5f;
                    var cloudDesc = sourceDesc;
                    cloudDesc.name = "_PAVolumetricCloudsTex";
                    cloudDesc.width = Mathf.Max(1, Mathf.RoundToInt(sourceDesc.width * scale));
                    cloudDesc.height = Mathf.Max(1, Mathf.RoundToInt(sourceDesc.height * scale));
                    cloudDesc.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
                    cloudDesc.clearBuffer = false;
                    cloudDesc.msaaSamples = MSAASamples.None;

                    cloudsTex = renderGraph.CreateTexture(cloudDesc);

                    using (var builder = renderGraph.AddRasterRenderPass<SubPassData>("PhysicalAtmosphere.VolumetricClouds", out var cloudData, m_VolCloudsSampler))
                    {
                        cloudData.material = m_Material;
                        cloudData.passIndex = 2;

                        builder.UseTexture(resourcesData.cameraDepthTexture, AccessFlags.Read);
                        builder.SetRenderAttachment(cloudsTex, 0, AccessFlags.Write);
                        builder.SetGlobalTextureAfterPass(cloudsTex, PropVolumetricCloudsTex);

                        builder.SetRenderFunc(static (SubPassData data, RasterGraphContext context) =>
                        {
                            Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), data.material, data.passIndex);
                        });
                    }
                }

                // Pass 1: Full-Resolution Aerial Perspective + Depth-Aware Bilateral Cloud & Mist Composite
                var destDesc = sourceDesc;
                destDesc.name = "_PAAerialPerspectiveColor";
                destDesc.clearBuffer = false;
                destDesc.msaaSamples = MSAASamples.None;

                TextureHandle destination = renderGraph.CreateTexture(destDesc);

                using (var builder = renderGraph.AddRasterRenderPass<CompositePassData>("PhysicalAtmosphere.AerialAndComposite", out var passData, profilingSampler))
                {
                    passData.source = source;
                    passData.material = m_Material;
                    passData.aerialFroxelParams = new Vector4(froxelMaxDistMeters, froxelTex.IsValid() ? 1f : 0f, 0f, 0f);

                    builder.UseTexture(source, AccessFlags.Read);
                    builder.UseTexture(resourcesData.cameraDepthTexture, AccessFlags.Read);

                    if (froxelTex.IsValid())
                        builder.UseTexture(froxelTex, AccessFlags.Read);

                    if (cloudsTex.IsValid())
                        builder.UseTexture(cloudsTex, AccessFlags.Read);

                    if (mistTex.IsValid())
                        builder.UseTexture(mistTex, AccessFlags.Read);
                    else if (m_MistActive && resourcesData.mainShadowsTexture.IsValid())
                        builder.UseTexture(resourcesData.mainShadowsTexture, AccessFlags.Read);

                    builder.SetRenderAttachment(destination, 0, AccessFlags.Write);

                    builder.SetRenderFunc(static (CompositePassData data, RasterGraphContext context) =>
                    {
                        data.material.SetVector(PropAerialFroxelParams, data.aerialFroxelParams);
                        Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), data.material, 1);
                    });
                }

                // Zero-copy RenderGraph color buffer swap
                resourcesData.cameraColor = destination;
            }
        }
    }
}

using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace PhysicalAtmosphere
{
    /// <summary>
    /// URP 17 (Unity 6) RenderGraph Renderer Feature for Physical Atmosphere.
    /// - Pass 1 (BeforeRenderingOpaques): Synchronizes atmosphere globals & LUT bindings.
    /// - Pass 2 (BeforeRenderingTransparents): Unified Aerial Perspective & Volumetric Mist / God Rays
    ///   (with optional half-resolution volumetric raymarching + depth-aware bilateral upsampling).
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
            if ((profile.enableAerialPerspective || fogActive) && EnsureAerialMaterial())
            {
                m_AerialPass.Setup(m_AerialMaterial, volumetricMistActive, profile.mistHalfResolution);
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
                    });
                }
            }
        }

        private sealed class AerialPerspectivePass : ScriptableRenderPass
        {
            private static readonly int PropVolumetricMistTex = Shader.PropertyToID("_PAVolumetricMistTex");

            private readonly ProfilingSampler m_MistHalfResSampler = new ProfilingSampler("PhysicalAtmosphere.VolumetricMistHalfRes");
            private Material m_Material;
            private bool m_MistActive;
            private bool m_MistHalfRes;

            public AerialPerspectivePass()
            {
                profilingSampler = new ProfilingSampler("PhysicalAtmosphere.AerialAndComposite");
            }

            public void Setup(Material material, bool mistActive, bool mistHalfRes)
            {
                m_Material = material;
                m_MistActive = mistActive;
                m_MistHalfRes = mistHalfRes;
            }

            private class MistPassData
            {
                public Material material;
            }

            private class CompositePassData
            {
                public TextureHandle source;
                public Material material;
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

                TextureHandle mistTex = TextureHandle.nullHandle;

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

                    using (var builder = renderGraph.AddRasterRenderPass<MistPassData>("PhysicalAtmosphere.VolumetricMistHalfRes", out var mistData, m_MistHalfResSampler))
                    {
                        mistData.material = m_Material;

                        builder.UseTexture(resourcesData.cameraDepthTexture, AccessFlags.Read);
                        if (resourcesData.mainShadowsTexture.IsValid())
                            builder.UseTexture(resourcesData.mainShadowsTexture, AccessFlags.Read);

                        builder.SetRenderAttachment(mistTex, 0, AccessFlags.Write);
                        builder.SetGlobalTextureAfterPass(mistTex, PropVolumetricMistTex);

                        builder.SetRenderFunc(static (MistPassData data, RasterGraphContext context) =>
                        {
                            Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), data.material, 0);
                        });
                    }
                }

                // Pass 1: Full-Resolution Aerial Perspective + Depth-Aware Bilateral Mist Composite
                var destDesc = sourceDesc;
                destDesc.name = "_PAAerialPerspectiveColor";
                destDesc.clearBuffer = false;
                destDesc.msaaSamples = MSAASamples.None;

                TextureHandle destination = renderGraph.CreateTexture(destDesc);

                using (var builder = renderGraph.AddRasterRenderPass<CompositePassData>("PhysicalAtmosphere.AerialAndComposite", out var passData, profilingSampler))
                {
                    passData.source = source;
                    passData.material = m_Material;

                    builder.UseTexture(source, AccessFlags.Read);
                    builder.UseTexture(resourcesData.cameraDepthTexture, AccessFlags.Read);

                    if (mistTex.IsValid())
                        builder.UseTexture(mistTex, AccessFlags.Read);
                    else if (m_MistActive && resourcesData.mainShadowsTexture.IsValid())
                        builder.UseTexture(resourcesData.mainShadowsTexture, AccessFlags.Read);

                    builder.SetRenderAttachment(destination, 0, AccessFlags.Write);

                    builder.SetRenderFunc(static (CompositePassData data, RasterGraphContext context) =>
                    {
                        Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), data.material, 1);
                    });
                }

                // Zero-copy RenderGraph color buffer swap
                resourcesData.cameraColor = destination;
            }
        }
    }
}

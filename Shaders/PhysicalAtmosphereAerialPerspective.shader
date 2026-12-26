Shader "PhysicalAtmosphere/AerialPerspective"
{
    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        ZWrite Off
        ZTest Always

        // ====================================================================
        // Pass 0: Half-Resolution Volumetric Mist & God Rays
        // Outputs (inScatter.rgb, transmittance) into half-res HDR target.
        // ====================================================================
        Pass
        {
            Name "PhysicalAtmosphereVolumetricMistHalfRes"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragMistHalfRes
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #include "AtmosphereCommon.hlsl"
            #include "ProceduralClouds.hlsl"
            #include "VolumetricMist.hlsl"

            Texture2D<float4> _PATransmittanceLUT;
            Texture2D<float4> _PAMultiScatteringLUT;

            float4 FragMistHalfRes(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 screenUV = input.texcoord;
                float rawDepth = SampleSceneDepth(screenUV);

                #if UNITY_REVERSED_Z
                    bool isSky = (rawDepth <= 1e-6);
                #else
                    bool isSky = (rawDepth >= 1.0 - 1e-6);
                #endif

                float3 camPos = _WorldSpaceCameraPos.xyz;
                float3 viewDir;
                float distMeters;

                if (isSky)
                {
                    float3 midWorldPos = ComputeWorldSpacePosition(screenUV, 0.5, UNITY_MATRIX_I_VP);
                    viewDir = normalize(midWorldPos - camPos);
                    distMeters = 100000.0;
                }
                else
                {
                    float3 worldPos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                    float3 camToWorld = worldPos - camPos;
                    distMeters = length(camToWorld);
                    viewDir = camToWorld / max(1e-5, distMeters);
                }

                PAAtmosphereParams p = GetAtmosphereParams();

                PAVolumetricMistResult mist = IntegrateVolumetricMist(
                    camPos,
                    viewDir,
                    distMeters,
                    isSky,
                    p,
                    _PATransmittanceLUT,
                    _PAMultiScatteringLUT,
                    sampler_LinearClamp,
                    input.positionCS.xy
                );

                return float4(max(0.0, mist.inScatter), saturate(mist.transmittance));
            }
            ENDHLSL
        }

        // ====================================================================
        // Pass 1: Full-Resolution Aerial Perspective + Mist Composite
        // Uses 4-tap depth-aware bilateral upsample when half-res mist is active
        // (eliminating silhouette haloing while smoothing 16-step jitter).
        // ====================================================================
        Pass
        {
            Name "PhysicalAtmosphereComposite"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragComposite
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #include "AtmosphereCommon.hlsl"
            #include "ProceduralClouds.hlsl"
            #include "VolumetricMist.hlsl"

            Texture2D<float4> _PATransmittanceLUT;
            Texture2D<float4> _PAMultiScatteringLUT;
            TEXTURE2D_X(_PAVolumetricMistTex);
            float4 _PAVolumetricMistTex_TexelSize;

            float GetLinearDepthSafe(float rawDepth, out bool isSky)
            {
                #if UNITY_REVERSED_Z
                    isSky = (rawDepth <= 1e-6);
                #else
                    isSky = (rawDepth >= 1.0 - 1e-6);
                #endif
                return isSky ? 100000.0 : LinearEyeDepth(rawDepth, _ZBufferParams);
            }

            float4 SampleMistBilateral(float2 screenUV, float centerDepth, bool centerIsSky)
            {
                float2 halfRes = _PAVolumetricMistTex_TexelSize.zw;
                float2 invHalfRes = _PAVolumetricMistTex_TexelSize.xy;

                float2 texelPos = screenUV * halfRes - 0.5;
                float2 baseTexel = floor(texelPos);
                float2 f = frac(texelPos);

                float4 accum = float4(0.0, 0.0, 0.0, 0.0);
                float weightSum = 0.0;

                float4 fallbackSample = float4(0.0, 0.0, 0.0, 1.0);
                float bestDepthDiff = 1e20;

                [unroll]
                for (int dy = 0; dy <= 1; ++dy)
                {
                    [unroll]
                    for (int dx = 0; dx <= 1; ++dx)
                    {
                        float2 tapUV = saturate((baseTexel + float2(dx, dy) + 0.5) * invHalfRes);
                        float4 mistSample = SAMPLE_TEXTURE2D_X_LOD(_PAVolumetricMistTex, sampler_LinearClamp, tapUV, 0);

                        bool tapIsSky;
                        float tapDepth = GetLinearDepthSafe(SampleSceneDepth(tapUV), tapIsSky);
                        float depthDiff = abs(centerDepth - tapDepth);

                        if (depthDiff < bestDepthDiff)
                        {
                            bestDepthDiff = depthDiff;
                            fallbackSample = mistSample;
                        }

                        // Reject sky/geometry cross-bleeding and sharp depth discontinuities
                        float relDiff = depthDiff / max(1.0, min(centerDepth, tapDepth));
                        float depthWeight = (centerIsSky == tapIsSky) ? exp(-relDiff * 24.0) : 0.0;

                        float bilinearWeight = (dx == 0 ? (1.0 - f.x) : f.x) * (dy == 0 ? (1.0 - f.y) : f.y);
                        float w = bilinearWeight * depthWeight;

                        accum += mistSample * w;
                        weightSum += w;
                    }
                }

                return (weightSum > 1e-4) ? (accum / weightSum) : fallbackSample;
            }

            float4 FragComposite(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv = input.texcoord;
                float4 sceneColor = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);

                bool aerialEnabled = (_PA_AerialParams2.z >= 0.5);
                int fogMode        = (int)round(_PA_MistParams.x);
                bool fogActive     = (fogMode > 0 && _PA_MistParams.y > 1e-6);

                if (!aerialEnabled && !fogActive)
                    return sceneColor;

                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float rawDepth = SampleSceneDepth(screenUV);

                bool isSky;
                float centerLinearDepth = GetLinearDepthSafe(rawDepth, isSky);

                float3 camPos = _WorldSpaceCameraPos.xyz;
                float3 color = sceneColor.rgb;

                // Lazy-shared world position & view ray reconstruction
                float3 worldPos = float3(0.0, 0.0, 0.0);
                float3 viewDir  = float3(0.0, 1.0, 0.0);
                float  distMeters = 100000.0;
                bool   rayComputed = false;

                // 1. Unified Aerial Perspective (opaque scene geometry only)
                if (aerialEnabled && !isSky)
                {
                    worldPos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                    float3 camToWorld = worldPos - camPos;
                    distMeters = length(camToWorld);
                    viewDir = camToWorld / max(1e-5, distMeters);
                    rayComputed = true;

                    float startDistanceMeters = max(0.0, _PA_AerialParams.y);
                    float effectiveDistMeters = distMeters - startDistanceMeters;

                    if (effectiveDistMeters > 1e-3)
                    {
                        PAAtmosphereParams p = GetAtmosphereParams();
                        int steps = clamp((int)round(_PA_AerialParams2.y), 6, 32);
                        float jitter = PA_InterleavedGradientNoise(input.positionCS.xy);

                        PAScatteringResult scat = IntegrateAerialPerspective(
                            camPos,
                            worldPos,
                            viewDir,
                            effectiveDistMeters,
                            p,
                            _PATransmittanceLUT,
                            _PAMultiScatteringLUT,
                            sampler_LinearClamp,
                            steps,
                            jitter
                        );

                        float maxOpacity = saturate(_PA_AerialParams.z);
                        float3 finalTrans = lerp(float3(1.0, 1.0, 1.0), scat.transmittance, maxOpacity);
                        float3 finalInScatter = scat.luminance * p.skyExposure * maxOpacity;

                        color = color * finalTrans + finalInScatter;
                    }
                }

                // 2. Atmospheric Height Fog (Mode 1 = Non-Volumetric Analytic Scattering, Mode 2 = Full Volumetric Mist & God Rays)
                if (fogActive)
                {
                    if (fogMode == 1)
                    {
                        // Fast closed-form analytic atmospheric scattering fog (zero raymarching!)
                        if (!rayComputed)
                        {
                            if (isSky)
                            {
                                float3 midWorldPos = ComputeWorldSpacePosition(screenUV, 0.5, UNITY_MATRIX_I_VP);
                                viewDir = normalize(midWorldPos - camPos);
                                distMeters = 100000.0;
                            }
                            else
                            {
                                worldPos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                                float3 camToWorld = worldPos - camPos;
                                distMeters = length(camToWorld);
                                viewDir = camToWorld / max(1e-5, distMeters);
                            }
                        }

                        PAAtmosphereParams p = GetAtmosphereParams();
                        PAVolumetricMistResult fog = EvaluateAnalyticScatteringFog(
                            camPos,
                            viewDir,
                            distMeters,
                            isSky,
                            p,
                            _PATransmittanceLUT,
                            _PAMultiScatteringLUT,
                            sampler_LinearClamp
                        );
                        color = color * fog.transmittance + fog.inScatter;
                    }
                    else if (_PA_MistWind.w >= 0.5)
                    {
                        // Volumetric Mode (Half-Res): 4-tap depth-aware bilateral upsample
                        float4 mistSample = SampleMistBilateral(screenUV, centerLinearDepth, isSky);
                        color = color * mistSample.a + mistSample.rgb;
                    }
                    else
                    {
                        // Volumetric Mode (Full-Res): direct raymarch with 3D noise & shadow-map god rays
                        if (!rayComputed)
                        {
                            if (isSky)
                            {
                                float3 midWorldPos = ComputeWorldSpacePosition(screenUV, 0.5, UNITY_MATRIX_I_VP);
                                viewDir = normalize(midWorldPos - camPos);
                                distMeters = 100000.0;
                            }
                            else
                            {
                                worldPos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                                float3 camToWorld = worldPos - camPos;
                                distMeters = length(camToWorld);
                                viewDir = camToWorld / max(1e-5, distMeters);
                            }
                        }

                        PAAtmosphereParams p = GetAtmosphereParams();
                        PAVolumetricMistResult mist = IntegrateVolumetricMist(
                            camPos,
                            viewDir,
                            distMeters,
                            isSky,
                            p,
                            _PATransmittanceLUT,
                            _PAMultiScatteringLUT,
                            sampler_LinearClamp,
                            input.positionCS.xy
                        );
                        color = color * mist.transmittance + mist.inScatter;
                    }
                }

                return float4(max(0.0, color), sceneColor.a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}

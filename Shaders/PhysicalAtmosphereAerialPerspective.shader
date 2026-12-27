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
        // Pass 1: Full-Resolution Aerial Perspective + Volumetric Clouds + Fog Composite
        // Uses 4-tap depth-aware bilateral upsampling for scaled volumetric passes
        // to keep silhouettes razor-sharp while smoothing raymarch jitter.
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
            #include "VolumetricClouds.hlsl"

            Texture2D<float4> _PATransmittanceLUT;
            Texture2D<float4> _PAMultiScatteringLUT;
            Texture3D<float4> _PAAerialFroxelLUT;
            float4 _PA_AerialFroxelParams; // x: maxDistMeters, y: froxelEnabled (0/1)
            TEXTURE2D_X(_PAVolumetricMistTex);
            float4 _PAVolumetricMistTex_TexelSize;
            TEXTURE2D_X(_PAVolumetricCloudsTex);
            float4 _PAVolumetricCloudsTex_TexelSize;

            float GetLinearDepthSafe(float rawDepth, out bool isSky)
            {
                #if UNITY_REVERSED_Z
                    isSky = (rawDepth <= 1e-6);
                #else
                    isSky = (rawDepth >= 1.0 - 1e-6);
                #endif
                return isSky ? 100000.0 : LinearEyeDepth(rawDepth, _ZBufferParams);
            }

            float4 SampleVolumetricBilateral(TEXTURE2D_X_PARAM(volTex, volSamp), float4 volTexelSize, float2 screenUV, float centerDepth, bool centerIsSky)
            {
                float2 lowRes = volTexelSize.zw;
                float2 invLowRes = volTexelSize.xy;

                float2 texelPos = screenUV * lowRes - 0.5;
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
                        float2 tapUV = saturate((baseTexel + float2(dx, dy) + 0.5) * invLowRes);
                        float4 volSample = SAMPLE_TEXTURE2D_X_LOD(volTex, volSamp, tapUV, 0);

                        bool tapIsSky;
                        float tapDepth = GetLinearDepthSafe(SampleSceneDepth(tapUV), tapIsSky);
                        float depthDiff = abs(centerDepth - tapDepth);

                        if (depthDiff < bestDepthDiff)
                        {
                            bestDepthDiff = depthDiff;
                            fallbackSample = volSample;
                        }

                        // Reject sky/geometry cross-bleeding and sharp depth discontinuities
                        float relDiff = depthDiff / max(1.0, min(centerDepth, tapDepth));
                        float depthWeight = (centerIsSky == tapIsSky) ? exp(-relDiff * 24.0) : 0.0;

                        float bilinearWeight = (dx == 0 ? (1.0 - f.x) : f.x) * (dy == 0 ? (1.0 - f.y) : f.y);
                        float w = bilinearWeight * depthWeight;

                        accum += volSample * w;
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

                bool aerialEnabled    = (_PA_AerialParams2.z >= 0.5);
                bool volCloudsEnabled = (_PA_CloudGlobal.x >= 1.5 && _PA_CloudGlobal.y > 0.5);
                int  fogMode          = (int)round(_PA_MistParams.x);
                bool fogActive        = (fogMode > 0 && _PA_MistParams.y > 1e-6);

                if (!aerialEnabled && !volCloudsEnabled && !fogActive)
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

                    float maxOpacity = saturate(_PA_AerialParams.z);

                    if (_PA_AerialFroxelParams.y >= 0.5)
                    {
                        if (distMeters > max(0.0, _PA_AerialParams.y))
                        {
                            // [3.1] 32x32x32 Froxel Aerial Perspective LUT: ONE hardware trilinear 3D lookup!
                            float froxelMaxDist = max(100.0, _PA_AerialFroxelParams.x);
                            float sliceU = sqrt(saturate(distMeters / froxelMaxDist));
                            float4 ap = _PAAerialFroxelLUT.SampleLevel(sampler_LinearClamp, float3(screenUV, sliceU), 0);

                            float finalTrans = lerp(1.0, saturate(ap.a), maxOpacity);
                            color = color * finalTrans + ap.rgb * maxOpacity;
                        }
                    }
                    else
                    {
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

                            float3 finalTrans = lerp(float3(1.0, 1.0, 1.0), scat.transmittance, maxOpacity);
                            float3 finalInScatter = scat.luminance * p.skyExposure * maxOpacity;

                            color = color * finalTrans + finalInScatter;
                        }
                    }
                }

                // 2. Stackable Full 3D Volumetric Clouds (intersects scene depth & attenuates Sky/Sun/Moon/Stars!)
                if (volCloudsEnabled)
                {
                    if (_PA_VolCloudQuality.w >= 0.5)
                    {
                        // Scaled quality preset (Low/Medium/High/3/4): depth-aware bilateral upsample
                        float4 cloudSample = SampleVolumetricBilateral(
                            TEXTURE2D_X_ARGS(_PAVolumetricCloudsTex, sampler_LinearClamp),
                            _PAVolumetricCloudsTex_TexelSize,
                            screenUV,
                            centerLinearDepth,
                            isSky
                        );
                        color = color * cloudSample.a + cloudSample.rgb;
                    }
                    else
                    {
                        // Ultra / Full-Resolution direct 3D raymarch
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
                            rayComputed = true;
                        }

                        PAAtmosphereParams p = GetAtmosphereParams();
                        PACloudResult clouds = EvaluateVolumetricClouds3D(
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
                        color = color * clouds.transmittance + clouds.luminance * p.skyExposure;
                    }
                }

                // 3. Atmospheric Height Fog (Mode 1 = Non-Volumetric Analytic Scattering, Mode 2 = Full Volumetric Mist & God Rays)
                if (fogActive)
                {
                    if (fogMode == 1)
                    {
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
                            rayComputed = true;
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
                        float4 mistSample = SampleVolumetricBilateral(
                            TEXTURE2D_X_ARGS(_PAVolumetricMistTex, sampler_LinearClamp),
                            _PAVolumetricMistTex_TexelSize,
                            screenUV,
                            centerLinearDepth,
                            isSky
                        );
                        color = color * mistSample.a + mistSample.rgb;
                    }
                    else
                    {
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

        // ====================================================================
        // Pass 2: Quality-Scaled Full 3D Volumetric Clouds (Quarter / Half / 3/4 Res)
        // Supports optional [3.2] 2x2 Temporal Checkerboard sub-pixel offset!
        // Outputs (cloudInScatter.rgb * skyExposure, cloudTransmittance).
        // ====================================================================
        Pass
        {
            Name "PhysicalAtmosphereVolumetricClouds"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragVolumetricClouds

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "AtmosphereCommon.hlsl"
            #include "ProceduralClouds.hlsl"
            #include "VolumetricClouds.hlsl"

            Texture2D<float4> _PATransmittanceLUT;
            Texture2D<float4> _PAMultiScatteringLUT;
            // x: bayerX (0/1), y: bayerY (0/1), z: fullCloudTargetWidth (0 = non-temporal), w: fullCloudTargetHeight
            float4 _PA_CloudTemporalParams;

            float4 FragVolumetricClouds(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 screenUV = input.texcoord;
                float2 jitterPixelPos = input.positionCS.xy;

                // [3.2] When Temporal 2x2 Reprojection is active, Pass 2 runs at 1/2 x 1/2 of the cloud target
                // (4x fewer raymarched pixels!) and evaluates the active Bayer sub-pixel inside each 2x2 block!
                if (_PA_CloudTemporalParams.z > 0.5)
                {
                    float2 subPixel = floor(input.positionCS.xy);
                    float2 targetPixel = subPixel * 2.0 + _PA_CloudTemporalParams.xy;
                    screenUV = saturate((targetPixel + 0.5) / max(float2(1.0, 1.0), _PA_CloudTemporalParams.zw));
                    TransformNormalizedScreenUV(screenUV);
                    jitterPixelPos = targetPixel;
                }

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

                PACloudResult clouds = EvaluateVolumetricClouds3D(
                    camPos,
                    viewDir,
                    distMeters,
                    isSky,
                    p,
                    _PATransmittanceLUT,
                    _PAMultiScatteringLUT,
                    sampler_LinearClamp,
                    jitterPixelPos
                );

                return float4(max(0.0, clouds.luminance * p.skyExposure), saturate(clouds.transmittance));
            }
            ENDHLSL
        }

        // ====================================================================
        // Pass 3: [3.2] 2x2 Temporal Checkerboard Reprojection & Neighborhood Clamp
        // Reconstructs full cloud target resolution from 1/4-count Bayer sub-pass
        // + reprojected previous-frame cloud history with 3x3 AABB anti-ghosting.
        // ====================================================================
        Pass
        {
            Name "PhysicalAtmosphereVolumetricCloudsReproject"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragVolumetricCloudsReproject

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D_X(_PAVolumetricCloudsSubTex);
            float4 _PAVolumetricCloudsSubTex_TexelSize;
            TEXTURE2D_X(_PACloudHistoryTex);

            float4 _PA_CloudTemporalParams;  // x: bayerX, y: bayerY, z: cloudW, w: cloudH
            float4 _PA_CloudHistoryParams;   // x: historyValid (0/1), y: subW, z: subH, w: unused
            float4x4 _PA_CloudPrevVP;        // Previous frame standard non-flipped (Projection * View) matrix

            float4 FragVolumetricCloudsReproject(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                int2 targetPx = int2(floor(input.positionCS.xy));
                int2 bayerOff = int2(round(_PA_CloudTemporalParams.xy));
                bool isFreshPixel = ((targetPx.x & 1) == bayerOff.x) && ((targetPx.y & 1) == bayerOff.y);

                // Exact integer texel load from Pass 2 sub-buffer (zero UV Y-flip ambiguity on any API!)
                int2 subMaxPx = max(int2(0, 0), int2(round(_PA_CloudHistoryParams.yz)) - 1);
                int2 subCenterPx = clamp(targetPx >> 1, int2(0, 0), subMaxPx);

                float4 freshSample = LOAD_TEXTURE2D_X(_PAVolumetricCloudsSubTex, subCenterPx);

                if (_PA_CloudHistoryParams.x < 0.5)
                    return freshSample;

                // 3x3 neighborhood AABB clamp prevents ghosting/trails during fast camera pans
                float4 minCol = freshSample;
                float4 maxCol = freshSample;
                [unroll]
                for (int dy = -1; dy <= 1; ++dy)
                {
                    [unroll]
                    for (int dx = -1; dx <= 1; ++dx)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int2 nbPx = clamp(subCenterPx + int2(dx, dy), int2(0, 0), subMaxPx);
                        float4 nb = LOAD_TEXTURE2D_X(_PAVolumetricCloudsSubTex, nbPx);
                        minCol = min(minCol, nb);
                        maxCol = max(maxCol, nb);
                    }
                }

                // Reproject cloud ray into previous frame's screen UV using exact URP ComputeNormalizedDeviceCoordinates
                float rawDepth = SampleSceneDepth(screenUV);
                #if UNITY_REVERSED_Z
                    bool isSky = (rawDepth <= 1e-6);
                #else
                    bool isSky = (rawDepth >= 1.0 - 1e-6);
                #endif

                float3 camPos = _WorldSpaceCameraPos.xyz;
                float3 reprojWorldPos;
                if (isSky)
                {
                    float3 midWorld = ComputeWorldSpacePosition(screenUV, 0.5, UNITY_MATRIX_I_VP);
                    float3 viewDir = normalize(midWorld - camPos);
                    reprojWorldPos = camPos + viewDir * 12000.0;
                }
                else
                {
                    reprojWorldPos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                }

                float4 prevClip = mul(_PA_CloudPrevVP, float4(reprojWorldPos, 1.0));
                if (prevClip.w <= 1e-4)
                    return freshSample;

                float2 prevUV = ComputeNormalizedDeviceCoordinates(reprojWorldPos, _PA_CloudPrevVP);
                if (prevUV.x < 0.002 || prevUV.x > 0.998 || prevUV.y < 0.002 || prevUV.y > 0.998)
                    return freshSample;

                float4 historySample = SAMPLE_TEXTURE2D_X_LOD(_PACloudHistoryTex, sampler_LinearClamp, prevUV, 0);
                float4 clampedHist = clamp(historySample, minCol, maxCol);

                if (isFreshPixel)
                    return lerp(clampedHist, freshSample, 0.85);
                else
                    return lerp(clampedHist, freshSample, 0.08);
            }
            ENDHLSL
        }
    }

    Fallback Off
}

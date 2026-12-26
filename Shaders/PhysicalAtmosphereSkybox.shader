Shader "PhysicalAtmosphere/Skybox"
{
    Properties
    {
        [Toggle(_PA_USE_SKYVIEW_LUT)] _UseSkyViewLUT("Use Fast Sky-View LUT (Instead of Direct Raymarch)", Float) = 0
        _NightAirglowColor("Night Airglow Floor", Color) = (0.0025, 0.0045, 0.009, 1)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        ZWrite Off
        ZTest LEqual

        Pass
        {
            Name "PhysicalAtmosphereSkybox"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ _PA_USE_SKYVIEW_LUT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "AtmosphereCommon.hlsl"
            #include "ProceduralClouds.hlsl"
            #include "StarlightAndMoon.hlsl"

            // Global LUTs bound by PhysicalAtmosphereController / RendererFeature
            // (sampler_LinearClamp is already declared by URP Core.hlsl -> GlobalSamplers.hlsl)
            Texture2D<float4> _PATransmittanceLUT;
            Texture2D<float4> _PAMultiScatteringLUT;
            Texture2D<float4> _PASkyViewLUT;

            CBUFFER_START(UnityPerMaterial)
                float4 _NightAirglowColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 viewDirWS  : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.viewDirWS  = input.positionOS.xyz;
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                PAAtmosphereParams p = GetAtmosphereParams();

                float3 viewDir = normalize(input.viewDirWS);

                // Camera position in planet-centered km coordinates
                // Use world camera Y scaled to km on top of profile base altitude
                float camAltKm = max(0.001, p.cameraAltitude + max(0.0, _WorldSpaceCameraPos.y) * p.worldMetersToKm * 0.001);
                float viewHeight = p.bottomRadius + camAltKm;
                float3 worldPosKm = float3(0.0, viewHeight, 0.0);

                float3 skyLuminance = float3(0.0, 0.0, 0.0);

                #if defined(_PA_USE_SKYVIEW_LUT)
                    float viewZenithCos = clamp(viewDir.y, -1.0, 1.0);
                    bool hitGround = (RaySphereIntersectNearest(worldPosKm, viewDir, p.bottomRadius) >= 0.0);

                    float2 viewHoriz = viewDir.xz;
                    float2 sunHoriz = p.sunDirection.xz;
                    float viewHorizLen = length(viewHoriz);
                    float sunHorizLen = length(sunHoriz);
                    float lightViewCos = (viewHorizLen > 1e-5 && sunHorizLen > 1e-5)
                        ? dot(viewHoriz / viewHorizLen, sunHoriz / sunHorizLen)
                        : 1.0;

                    float2 skyUv = SkyViewLutParamsToUv(p, hitGround, viewZenithCos, lightViewCos, viewHeight);
                    skyLuminance = _PASkyViewLUT.SampleLevel(sampler_LinearClamp, skyUv, 0).rgb;
                #else
                    int steps = clamp((int)round(_PA_ExposureParams.w), 16, 96);
                    float jitter = PA_InterleavedGradientNoise(input.positionCS.xy);

                    PAScatteringResult scat = IntegrateScatteredLuminance(
                        worldPosKm,
                        viewDir,
                        p,
                        _PATransmittanceLUT,
                        _PAMultiScatteringLUT,
                        sampler_LinearClamp,
                        steps,
                        jitter,
                        true
                    );
                    skyLuminance = scat.luminance;
                #endif

                // Add physical limb-darkened sun disc
                float3 sunDisc = EvaluateSunDisc(worldPosKm, viewDir, p, _PATransmittanceLUT, sampler_LinearClamp);

                // Evaluate Physical Phased Moon, Lunar Corona, Starfield & Milky Way
                PAMoonResult moon = EvaluateMoonAndCorona(worldPosKm, viewDir, p, _PATransmittanceLUT, sampler_LinearClamp);
                skyLuminance += moon.skyScatterRadiance;

                float3 skyTransToSpace = SampleTransmittanceLUT(_PATransmittanceLUT, sampler_LinearClamp, p, viewHeight, max(viewDir.y, 0.001));
                float3 starlight = EvaluateStarfieldAndMilkyWay(viewDir, p, skyTransToSpace, skyLuminance) * (1.0 - moon.discMask);

                float3 celestialDiscs = sunDisc + moon.discRadiance + starlight;

                // Multi-Layer Procedural Sky Clouds (Mode 1 = Layered Shells; Mode 2 = Volumetric3D renders in RenderGraph pass)
                // Sun, Moon, Stars & Milky Way pass realistically through translucent clouds!
                if (_PA_CloudGlobal.x >= 0.5 && _PA_CloudGlobal.x < 1.5 && _PA_CloudGlobal.y > 0.5)
                {
                    PACloudResult clouds = EvaluateProceduralClouds(
                        worldPosKm,
                        viewDir,
                        p,
                        _PATransmittanceLUT,
                        _PAMultiScatteringLUT,
                        sampler_LinearClamp,
                        input.positionCS.xy
                    );
                    skyLuminance = skyLuminance * clouds.transmittance + clouds.luminance;
                    celestialDiscs *= clouds.transmittance;
                }

                // Combine & apply exposure
                float3 color = (skyLuminance + celestialDiscs) * p.skyExposure;

                // Subtle physical night airglow floor (brighter near horizon due to van Rhijn effect)
                float horizonGlow = lerp(1.0, 1.8, pow(1.0 - abs(viewDir.y), 3.0));
                float groundMask = smoothstep(-0.08, 0.02, viewDir.y);
                color += _NightAirglowColor.rgb * horizonGlow * groundMask;

                // Very subtle dithering to eliminate banding on 8-bit displays in twilight gradients
                float dither = (PA_InterleavedGradientNoise(input.positionCS.xy) - 0.5) * (1.0 / 1024.0);
                color = max(0.0, color + dither);

                return float4(color, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}

using UnityEditor;
using UnityEngine;

namespace PhysicalAtmosphere.Editor
{
    [CustomEditor(typeof(PhysicalAtmosphereProfile))]
    public class PhysicalAtmosphereProfileEditor : UnityEditor.Editor
    {
        private const string PrefPrefix = "PA_ProfileFoldout_";

        /// <summary>
        /// Set to false when embedded inside PhysicalAtmosphereControllerEditor (which already draws presets at the top).
        /// </summary>
        public bool ShowPresetButtons { get; set; } = true;

        private static bool GetFoldout(string key, bool defaultOpen) => SessionState.GetBool(PrefPrefix + key, defaultOpen);
        private static void SetFoldout(string key, bool value) => SessionState.SetBool(PrefPrefix + key, value);

        public override void OnInspectorGUI()
        {
            var profile = (PhysicalAtmosphereProfile)target;
            serializedObject.Update();

            // Preset Library Grid (10 built-in presets + Quality Tier dropdown; hidden when embedded under Controller's top preset bar)
            if (ShowPresetButtons)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("Load Atmosphere Preset", EditorStyles.boldLabel);

                EditorGUI.BeginChangeCheck();
                var newTier = (AtmosphereQualityTier)EditorGUILayout.EnumPopup(
                    new GUIContent("Quality Preset", "Applies Performance, Medium, High (Default), or Ultra quality across Skybox, Aerial Perspective, Mist, and Volumetric Clouds for any Sky Preset."),
                    profile.qualityTier);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(profile, $"Set Atmosphere Quality ({newTier})");
                    profile.ApplyQualityTier(newTier);
                    NotifyProfileEdited(profile);
                    serializedObject.Update();
                }

                EditorGUILayout.Space(3);

                EditorGUILayout.BeginHorizontal();
                DrawPresetButton(profile, "Clear Midday", AtmospherePreset.EarthClearMidday);
                DrawPresetButton(profile, "Pastel Twilight", AtmospherePreset.PastelTwilight);
                DrawPresetButton(profile, "Alpine Gold", AtmospherePreset.AlpineGoldenBreakthrough);
                DrawPresetButton(profile, "Dusty Amber", AtmospherePreset.DustyAmberHaze);
                DrawPresetButton(profile, "Golden Hour", AtmospherePreset.GoldenHour);
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                DrawPresetButton(profile, "Arctic Dawn", AtmospherePreset.ArcticDawn);
                DrawPresetButton(profile, "Overcast Storm", AtmospherePreset.OvercastStorm);
                DrawPresetButton(profile, "Blue Hour", AtmospherePreset.AstronomicalTwilight);
                DrawPresetButton(profile, "Starlit Night", AtmospherePreset.StarlitMoonlight);
                DrawPresetButton(profile, "Mars", AtmospherePreset.MartianDust);
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.EndVertical();
                EditorGUILayout.Space(4);
            }

            EditorGUI.BeginChangeCheck();

            // 1. Sun
            if (DrawSectionHeader("Sun", "Sun", false))
            {
                DrawProp("solarIrradiance");
                DrawProp("sunTint");
                DrawProp("sunAngularDiameter");
                DrawProp("sunDiscIntensity");
                DrawProp("sunLimbDarkening");
            }

            // 2. Atmosphere (Rayleigh, Mie, Ozone)
            if (DrawSectionHeader("Atmosphere", "Atmosphere (Air, Aerosols & Ozone)", false))
            {
                EditorGUILayout.LabelField("Air (Rayleigh Scattering)", EditorStyles.miniBoldLabel);
                DrawProp("rayleighDensity");
                DrawProp("rayleighTint");
                DrawProp("rayleighScaleHeightKm");

                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Aerosols & Dust (Mie Scattering)", EditorStyles.miniBoldLabel);
                DrawProp("mieDensity");
                DrawProp("mieTint");
                DrawProp("mieAbsorptionScale");
                DrawProp("mieScaleHeightKm");
                DrawProp("mieAnisotropy");
                DrawProp("mieBackscatterAnisotropy");
                DrawProp("mieBackscatterBlend");

                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Ozone (Chappuis Twilight Band)", EditorStyles.miniBoldLabel);
                DrawProp("ozoneDensity");
                DrawProp("ozoneTint");
                DrawProp("ozoneCenterAltitudeKm");
                DrawProp("ozoneHalfWidthKm");
            }

            // 3. Aerial Perspective
            if (DrawSectionHeader("Aerial", "Aerial Perspective (Distance Haze)", true))
            {
                var enableProp = DrawProp("enableAerialPerspective");
                if (enableProp != null && enableProp.boolValue)
                {
                    EditorGUI.indentLevel++;
                    DrawProp("aerialDistanceScale");
                    DrawProp("aerialStartDistanceMeters");
                    DrawProp("aerialMaxOpacity");
                    DrawProp("aerialMieBoost");
                    DrawProp("aerialHeightFalloffBoost");
                    DrawProp("aerialRaymarchSteps");
                    EditorGUI.indentLevel--;
                }
            }

            // 4. Height Fog & Volumetric Mist (Smart Mode-Filtered UI)
            if (DrawSectionHeader("Fog", "Height Fog & Volumetric Mist", true))
            {
                var fogModeProp = DrawProp("fogMode");
                var mode = fogModeProp != null ? (MistFogMode)fogModeProp.enumValueIndex : MistFogMode.Off;

                if (mode != MistFogMode.Off)
                {
                    EditorGUI.indentLevel++;
                    DrawProp("mistDensity");
                    DrawProp("mistAlbedo");
                    DrawProp("mistBaseHeight");
                    DrawProp("mistHeightFalloff");
                    DrawProp("mistMaxDistance");
                    DrawProp("mistStartDistance");
                    DrawProp("mistAnisotropy");
                    DrawProp("mistSunScatterIntensity");
                    DrawProp("mistAmbientIntensity");

                    if (mode == MistFogMode.Volumetric)
                    {
                        EditorGUILayout.Space(4);
                        EditorGUILayout.LabelField("Volumetric Mist & God Ray Options", EditorStyles.miniBoldLabel);
                        DrawProp("mistShadowStrength");
                        DrawProp("mistNoiseStrength");
                        DrawProp("mistNoiseScale");
                        DrawProp("mistWindSpeed");
                        DrawProp("mistRaymarchSteps");
                        DrawProp("mistHalfResolution");
                    }
                    EditorGUI.indentLevel--;
                }
            }

            // 5. Clouds (Multi-Layer Procedural & Volumetric 3D Stack)
            if (DrawSectionHeader("Clouds", "Clouds (Multi-Layer Stack)", true))
            {
                var cloudModeProp = DrawProp("cloudMode");
                var cMode = cloudModeProp != null ? (CloudMode)cloudModeProp.enumValueIndex : CloudMode.Off;

                if (cMode != CloudMode.Off)
                {
                    if (cMode == CloudMode.Volumetric3D || cMode == CloudMode.Hybrid)
                    {
                        EditorGUI.indentLevel++;
                        var qualProp = DrawProp("volumetricCloudQuality");
                        if (qualProp != null && (VolumetricCloudQuality)qualProp.enumValueIndex == VolumetricCloudQuality.Custom)
                        {
                            DrawProp("volumetricCloudSteps");
                            DrawProp("volumetricCloudSunSteps");
                            DrawProp("volumetricCloudMsOctaves");
                            DrawProp("volumetricCloudMaxHorizonKm");
                            DrawProp("volumetricCloudDetailErosion");
                            DrawProp("volumetricCloudTemporalReprojection");
                            DrawProp("volumetricCloudResolution");
                        }
                        EditorGUI.indentLevel--;
                        EditorGUILayout.Space(2);
                    }

                    DrawProp("cloudShadowInMist");
                    EditorGUILayout.Space(4);

                    // Quick Cloud Layer Stack Builder
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                    int layerCount = profile.cloudLayers != null ? profile.cloudLayers.Count : 0;
                    string modeLabel = cMode == CloudMode.Volumetric3D
                        ? "Volumetric 3D"
                        : (cMode == CloudMode.Hybrid ? "Hybrid: Per-Layer Shell / Volumetric" : "Layered Shells");
                    EditorGUILayout.LabelField($"Add Cloud Layer ({layerCount} / {PhysicalAtmosphereController.MaxCloudLayers} max — {modeLabel})", EditorStyles.miniBoldLabel);

                    EditorGUILayout.BeginHorizontal();
                    DrawAddCloudLayerButton(profile, "+ Cumulus", CloudShapeType.Cumulus);
                    DrawAddCloudLayerButton(profile, "+ Stratocumulus", CloudShapeType.Stratocumulus);
                    DrawAddCloudLayerButton(profile, "+ Stratus", CloudShapeType.Stratus);
                    EditorGUILayout.EndHorizontal();

                    EditorGUILayout.BeginHorizontal();
                    DrawAddCloudLayerButton(profile, "+ Altocumulus", CloudShapeType.Altocumulus);
                    DrawAddCloudLayerButton(profile, "+ Cirrus", CloudShapeType.Cirrus);
                    if (GUILayout.Button("Clear Layers", EditorStyles.miniButton))
                    {
                        Undo.RecordObject(profile, "Clear Cloud Layers");
                        profile.cloudLayers?.Clear();
                        NotifyProfileEdited(profile);
                    }
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.EndVertical();

                    EditorGUILayout.Space(2);
                    DrawProp("cloudLayers");
                }
            }

            // 6. Starlight & Milky Way
            if (DrawSectionHeader("Stars", "Starlight & Milky Way", false))
            {
                var enableStarsProp = DrawProp("enableStars");
                if (enableStarsProp != null && enableStarsProp.boolValue)
                {
                    EditorGUI.indentLevel++;
                    DrawProp("starIntensity");
                    DrawProp("starDensity");
                    DrawProp("starTwinkleStrength");
                    DrawProp("milkyWayIntensity");
                    DrawProp("milkyWayTilt");
                    DrawProp("celestialRotation");
                    EditorGUI.indentLevel--;
                }
            }

            // 7. Physical Moon & Moonlight
            if (DrawSectionHeader("Moon", "Physical Moon & Moonlight", false))
            {
                var enableMoonProp = DrawProp("enableMoon");
                if (enableMoonProp != null && enableMoonProp.boolValue)
                {
                    EditorGUI.indentLevel++;
                    var moonModeProp = DrawProp("moonControlMode");
                    if (moonModeProp != null && (MoonControlMode)moonModeProp.enumValueIndex == MoonControlMode.CustomAngles)
                    {
                        DrawProp("moonElevation");
                        DrawProp("moonAzimuth");
                    }
                    DrawProp("moonAngularDiameter");
                    DrawProp("moonDiscIntensity");
                    DrawProp("moonScatterIntensity");
                    DrawProp("moonEarthshine");
                    DrawProp("moonTint");
                    DrawProp("moonLightBaseIntensity");
                    EditorGUI.indentLevel--;
                }
            }

            // 8. Planet, Exposure & Lighting Sync
            if (DrawSectionHeader("Planet", "Planet, Exposure & Lighting Sync", false))
            {
                EditorGUILayout.LabelField("Planet & Multi-Scattering", EditorStyles.miniBoldLabel);
                DrawProp("planetRadiusKm");
                DrawProp("atmosphereHeightKm");
                DrawProp("baseAltitudeKm");
                DrawProp("worldMetersToKm");
                DrawProp("multiScatteringStrength");
                DrawProp("groundAlbedo");
                DrawProp("groundHazeStrength");

                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Exposure, Night Floor & Sky Quality", EditorStyles.miniBoldLabel);
                DrawProp("skyExposure");
                DrawProp("raymarchSteps");
                DrawProp("useSkyViewLUT");
                DrawProp("nightAirglowColor");

                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Scene Lighting Sync", EditorStyles.miniBoldLabel);
                DrawProp("sunLightBaseIntensity");
                DrawProp("minSunElevationForLight");
                DrawProp("ambientIntensityMultiplier");
            }

            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                NotifyProfileEdited(profile);
            }
        }

        private bool DrawSectionHeader(string key, string title, bool defaultOpen)
        {
            EditorGUILayout.Space(2);
            bool open = GetFoldout(key, defaultOpen);
            bool next = EditorGUILayout.BeginFoldoutHeaderGroup(open, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (next != open)
                SetFoldout(key, next);
            return next;
        }

        private SerializedProperty DrawProp(string propertyName)
        {
            var prop = serializedObject.FindProperty(propertyName);
            if (prop != null)
                EditorGUILayout.PropertyField(prop, true);
            return prop;
        }

        private static void DrawAddCloudLayerButton(PhysicalAtmosphereProfile profile, string label, CloudShapeType shapeType)
        {
            if (GUILayout.Button(label, EditorStyles.miniButton))
            {
                Undo.RecordObject(profile, $"Add {shapeType} Cloud Layer");
                if (profile.cloudLayers == null)
                    profile.cloudLayers = new System.Collections.Generic.List<CloudLayerSettings>();
                var newLayer = CloudLayerSettings.CreateDefault(shapeType, profile.cloudLayers.Count);

                // Match the currently active Cloud Mode (preserve Volumetric3D / Hybrid instead of resetting!)
                if (profile.cloudMode == CloudMode.ProceduralLayered)
                    newLayer.renderMode = CloudLayerRenderMode.LayeredShell;
                else if (profile.cloudMode == CloudMode.Volumetric3D && shapeType != CloudShapeType.Cirrus)
                    newLayer.renderMode = CloudLayerRenderMode.Volumetric3D;
                else if (profile.cloudMode == CloudMode.Off)
                    profile.cloudMode = CloudMode.Hybrid;

                profile.cloudLayers.Add(newLayer);
                NotifyProfileEdited(profile);
            }
        }

        private static void NotifyProfileEdited(PhysicalAtmosphereProfile profile)
        {
            EditorUtility.SetDirty(profile);
            var ctrl = PhysicalAtmosphereController.Active;
            if (ctrl != null && ctrl.profile == profile)
            {
                ctrl.MarkAllDirty();
                ctrl.UpdateAtmosphere(forceImmediate: false);
                SceneView.RepaintAll();
            }
        }

        private static void DrawPresetButton(PhysicalAtmosphereProfile profile, string label, AtmospherePreset preset)
        {
            if (GUILayout.Button(label, EditorStyles.miniButton))
            {
                Undo.RecordObject(profile, $"Load Preset {label}");
                profile.ApplyPreset(preset, out float el, out float az);
                EditorUtility.SetDirty(profile);

                var ctrl = PhysicalAtmosphereController.Active;
                if (ctrl != null && ctrl.profile == profile)
                {
                    Undo.RecordObject(ctrl, $"Update Sun Angles ({label})");
                    ctrl.sunElevation = el;
                    ctrl.sunAzimuth = az;
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    EditorUtility.SetDirty(ctrl);
                    SceneView.RepaintAll();
                }
            }
        }
    }
}

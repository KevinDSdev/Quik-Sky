using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace PhysicalAtmosphere.Editor
{
    [CustomEditor(typeof(PhysicalAtmosphereController))]
    public class PhysicalAtmosphereControllerEditor : UnityEditor.Editor
    {
        private UnityEditor.Editor m_ProfileEditor;
        private bool m_ShowEmbeddedProfile = true;

        private void OnDisable()
        {
            if (m_ProfileEditor != null)
            {
                DestroyImmediate(m_ProfileEditor);
                m_ProfileEditor = null;
            }
        }

        public override void OnInspectorGUI()
        {
            var ctrl = (PhysicalAtmosphereController)target;

            // Header banner
            EditorGUILayout.Space(4);
            var headerStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 14
            };
            EditorGUILayout.LabelField("Physical Atmosphere", headerStyle);
            EditorGUILayout.LabelField("Multi-scattering sky, aerial perspective, layered clouds, fog, starlight & moon", EditorStyles.miniLabel);
            EditorGUILayout.Space(6);

            // Missing resource warnings + 1-click repair
            if (ctrl.profile == null || ctrl.lutComputeShader == null || ctrl.skyboxMaterial == null)
            {
                EditorGUILayout.HelpBox(
                    "One or more required Atmosphere resources (Profile, Compute Shader, or Skybox Material) are missing.",
                    MessageType.Warning);
                if (GUILayout.Button("Auto-Configure Missing Resources"))
                {
                    PhysicalAtmosphereMenu.EnsureResourcesOnController(ctrl);
                }
                EditorGUILayout.Space(4);
            }

            // Quick Presets Bar (10 built-in atmospheric presets + unified Quality Tier dropdown)
            if (ctrl.profile != null)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("Quick Atmosphere Presets", EditorStyles.boldLabel);

                // Quality Preset Dropdown (Performance / Medium / High / Ultra / Custom)
                // Affects every Sky Preset automatically and preserves High as the default baseline!
                EditorGUI.BeginChangeCheck();
                var newTier = (AtmosphereQualityTier)EditorGUILayout.EnumPopup(
                    new GUIContent("Quality Preset", "Applies Performance, Medium, High (Default), or Ultra quality across Skybox, Aerial Perspective, Mist, and Volumetric Clouds for any Sky Preset."),
                    ctrl.profile.qualityTier);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(ctrl.profile, $"Set Atmosphere Quality ({newTier})");
                    ctrl.profile.ApplyQualityTier(newTier);
                    EditorUtility.SetDirty(ctrl.profile);
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    SceneView.RepaintAll();
                }

                EditorGUILayout.Space(3);

                EditorGUILayout.BeginHorizontal();
                DrawPresetButton(ctrl, "Clear Midday", AtmospherePreset.EarthClearMidday);
                DrawPresetButton(ctrl, "Pastel Twilight", AtmospherePreset.PastelTwilight);
                DrawPresetButton(ctrl, "Alpine Gold", AtmospherePreset.AlpineGoldenBreakthrough);
                DrawPresetButton(ctrl, "Dusty Amber", AtmospherePreset.DustyAmberHaze);
                DrawPresetButton(ctrl, "Golden Hour", AtmospherePreset.GoldenHour);
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                DrawPresetButton(ctrl, "Arctic Dawn", AtmospherePreset.ArcticDawn);
                DrawPresetButton(ctrl, "Overcast Storm", AtmospherePreset.OvercastStorm);
                DrawPresetButton(ctrl, "Blue Hour", AtmospherePreset.AstronomicalTwilight);
                DrawPresetButton(ctrl, "Starlit Night", AtmospherePreset.StarlitMoonlight);
                DrawPresetButton(ctrl, "Mars", AtmospherePreset.MartianDust);
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.EndVertical();
                EditorGUILayout.Space(4);
            }

            // Optional Time-of-Day quick helper
            var tod = ctrl.GetComponent<PhysicalAtmosphereTimeOfDay>();
            if (tod != null)
            {
                EditorGUILayout.HelpBox(
                    $"Time-of-Day Cycle active: {tod.GetFormattedTime()} (Lat {tod.latitude:F0}°, Day {tod.dayOfYear}). Edit Time of Day below to drive Sun & Star rotation automatically.",
                    MessageType.None);
            }

            // Main controller properties
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
            {
                ctrl.MarkAllDirty();
                ctrl.UpdateAtmosphere(forceImmediate: false);
                SceneView.RepaintAll();
            }

            // Live Physical Evaluation & Tools
            if (ctrl.profile != null)
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("Live Physical Lighting Evaluation", EditorStyles.boldLabel);

                PhysicalAtmospherePhysics.ComputeDirectionalLight(
                    ctrl.profile,
                    ctrl.SunDirection,
                    ctrl.profile.baseAltitudeKm,
                    out Color sunColor,
                    out float sunIntensity);

                PhysicalAtmospherePhysics.ComputeMoonDirectionalLight(
                    ctrl.profile,
                    ctrl.MoonDirection,
                    ctrl.MoonPhaseIllumination,
                    ctrl.profile.baseAltitudeKm,
                    out Color moonColor,
                    out float moonIntensity);

                // Fully editable Live Sun & Moon Light Controls (zero greyed-out fields!)
                // Editing any field switches it to manual override; click "Auto" to return to physical auto-sync.
                Color displayedSunColor = ctrl.overrideSunColor ? ctrl.manualSunColor : sunColor;
                float displayedSunIntensity = ctrl.overrideSunIntensity ? ctrl.manualSunIntensity : sunIntensity;

                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                Color nextSunColor = EditorGUILayout.ColorField(
                    new GUIContent(ctrl.overrideSunColor ? "Sun Color (Manual)" : "Attenuated Sun Color",
                        "Directly edit the Sun Directional Light color. Click Auto to return to atmospheric attenuation."),
                    displayedSunColor);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(ctrl, "Set Manual Sun Color");
                    ctrl.overrideSunColor = true;
                    ctrl.manualSunColor = nextSunColor;
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    EditorUtility.SetDirty(ctrl);
                    SceneView.RepaintAll();
                }
                if (ctrl.overrideSunColor && GUILayout.Button("Auto", EditorStyles.miniButton, GUILayout.Width(42)))
                {
                    Undo.RecordObject(ctrl, "Reset Sun Color to Auto");
                    ctrl.overrideSunColor = false;
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    EditorUtility.SetDirty(ctrl);
                    SceneView.RepaintAll();
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                float nextSunIntensity = Mathf.Max(0f, EditorGUILayout.FloatField(
                    new GUIContent(ctrl.overrideSunIntensity ? "Sun Intensity (Manual)" : "Sun Intensity",
                        "Directly set the Sun Directional Light intensity. Click Auto to return to physical attenuation."),
                    displayedSunIntensity));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(ctrl, "Set Manual Sun Intensity");
                    ctrl.overrideSunIntensity = true;
                    ctrl.manualSunIntensity = nextSunIntensity;
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    EditorUtility.SetDirty(ctrl);
                    SceneView.RepaintAll();
                }
                if (ctrl.overrideSunIntensity && GUILayout.Button("Auto", EditorStyles.miniButton, GUILayout.Width(42)))
                {
                    Undo.RecordObject(ctrl, "Reset Sun Intensity to Auto");
                    ctrl.overrideSunIntensity = false;
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    EditorUtility.SetDirty(ctrl);
                    SceneView.RepaintAll();
                }
                EditorGUILayout.EndHorizontal();

                if (ctrl.profile.enableMoon)
                {
                    Color displayedMoonColor = ctrl.overrideMoonColor ? ctrl.manualMoonColor : moonColor;
                    float displayedMoonIntensity = ctrl.overrideMoonIntensity ? ctrl.manualMoonIntensity : moonIntensity;

                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    Color nextMoonColor = EditorGUILayout.ColorField(
                        new GUIContent(ctrl.overrideMoonColor ? "Moon Color (Manual)" : "Attenuated Moon Color",
                            "Directly edit the Moon Directional Light color. Click Auto to return to atmospheric attenuation."),
                        displayedMoonColor);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(ctrl, "Set Manual Moon Color");
                        ctrl.overrideMoonColor = true;
                        ctrl.manualMoonColor = nextMoonColor;
                        ctrl.MarkAllDirty();
                        ctrl.UpdateAtmosphere(forceImmediate: true);
                        EditorUtility.SetDirty(ctrl);
                        SceneView.RepaintAll();
                    }
                    if (ctrl.overrideMoonColor && GUILayout.Button("Auto", EditorStyles.miniButton, GUILayout.Width(42)))
                    {
                        Undo.RecordObject(ctrl, "Reset Moon Color to Auto");
                        ctrl.overrideMoonColor = false;
                        ctrl.MarkAllDirty();
                        ctrl.UpdateAtmosphere(forceImmediate: true);
                        EditorUtility.SetDirty(ctrl);
                        SceneView.RepaintAll();
                    }
                    EditorGUILayout.EndHorizontal();

                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    float nextMoonIntensity = Mathf.Max(0f, EditorGUILayout.FloatField(
                        new GUIContent(ctrl.overrideMoonIntensity ? $"Moon Intensity ({Mathf.RoundToInt(ctrl.MoonPhaseIllumination * 100f)}% Phase, Manual)" : $"Moon Intensity ({Mathf.RoundToInt(ctrl.MoonPhaseIllumination * 100f)}% Phase)",
                            "Directly set the Moon Directional Light intensity. Click Auto to return to phase-driven attenuation."),
                        displayedMoonIntensity));
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(ctrl, "Set Manual Moon Intensity");
                        ctrl.overrideMoonIntensity = true;
                        ctrl.manualMoonIntensity = nextMoonIntensity;
                        ctrl.MarkAllDirty();
                        ctrl.UpdateAtmosphere(forceImmediate: true);
                        EditorUtility.SetDirty(ctrl);
                        SceneView.RepaintAll();
                    }
                    if (ctrl.overrideMoonIntensity && GUILayout.Button("Auto", EditorStyles.miniButton, GUILayout.Width(42)))
                    {
                        Undo.RecordObject(ctrl, "Reset Moon Intensity to Auto");
                        ctrl.overrideMoonIntensity = false;
                        ctrl.MarkAllDirty();
                        ctrl.UpdateAtmosphere(forceImmediate: true);
                        EditorUtility.SetDirty(ctrl);
                        SceneView.RepaintAll();
                    }
                    EditorGUILayout.EndHorizontal();
                }

                EditorGUILayout.Space(2);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Rebuild LUTs & Refresh GI"))
                {
                    ctrl.MarkAllDirty();
                    ctrl.UpdateAtmosphere(forceImmediate: true);
                    SceneView.RepaintAll();
                }
                if (GUILayout.Button("Add URP Renderer Feature"))
                {
                    PhysicalAtmosphereMenu.AddRendererFeatureToActiveURP();
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Enable SSR Reflect Sky"))
                {
                    PhysicalAtmosphereMenu.ConfigureSSRForAtmosphere();
                }
                if (tod == null && GUILayout.Button("Add Time-of-Day Cycle"))
                {
                    Undo.AddComponent<PhysicalAtmosphereTimeOfDay>(ctrl.gameObject);
                }
                else if (GUILayout.Button("Convert Baked Probes → Realtime"))
                {
                    PhysicalAtmosphereMenu.ConvertBakedProbesToRealtime();
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();

                DrawReflectionDiagnostics();

                // Embedded collapsible Profile Inspector right inside the Controller
                EditorGUILayout.Space(6);
                m_ShowEmbeddedProfile = EditorGUILayout.Foldout(m_ShowEmbeddedProfile, "Atmosphere Profile Settings", true, EditorStyles.foldoutHeader);
                if (m_ShowEmbeddedProfile)
                {
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                    CreateCachedEditor(ctrl.profile, null, ref m_ProfileEditor);
                    if (m_ProfileEditor != null)
                    {
                        if (m_ProfileEditor is PhysicalAtmosphereProfileEditor profileEditor)
                            profileEditor.ShowPresetButtons = false;

                        EditorGUI.BeginChangeCheck();
                        m_ProfileEditor.OnInspectorGUI();
                        if (EditorGUI.EndChangeCheck())
                        {
                            ctrl.MarkAllDirty();
                            ctrl.UpdateAtmosphere(forceImmediate: false);
                            SceneView.RepaintAll();
                        }
                    }
                    EditorGUILayout.EndVertical();
                }
            }
        }

        private static void DrawReflectionDiagnostics()
        {
            ReflectionProbe[] probes = FindObjectsByType<ReflectionProbe>();
            int bakedCount = 0;
            foreach (var p in probes)
            {
                if (p != null && p.enabled && p.mode == ReflectionProbeMode.Baked)
                    bakedCount++;
            }

            if (bakedCount > 0)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.HelpBox(
                    $"Found {bakedCount} active Baked ReflectionProbe(s) in this scene. Baked probes contain a static skybox and may not match live atmosphere transitions.",
                    MessageType.Warning);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Switch Probes to Realtime"))
                    PhysicalAtmosphereMenu.ConvertBakedProbesToRealtime();
                if (GUILayout.Button("Disable Baked Probes"))
                    PhysicalAtmosphereMenu.DisableBakedProbesInScene();
                EditorGUILayout.EndHorizontal();
            }

            Volume[] volumes = FindObjectsByType<Volume>();
            bool ssrReflectSkyOff = false;
            foreach (var v in volumes)
            {
                if (v != null && v.isGlobal && v.enabled && v.sharedProfile != null &&
                    v.sharedProfile.TryGet<ScreenSpaceReflectionVolumeSettings>(out var ssr) &&
                    ssr.active && ssr.mode.value != ScreenSpaceReflectionVolumeSettings.ReflectionMode.Disabled &&
                    !ssr.reflectSky.value)
                {
                    ssrReflectSkyOff = true;
                    break;
                }
            }

            if (ssrReflectSkyOff)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.HelpBox(
                    "Active URP Screen Space Reflection Volume has 'Reflect Sky' disabled. Enable it so SSR directly reflects the Physical Atmosphere sky.",
                    MessageType.Info);
                if (GUILayout.Button("Enable 'Reflect Sky' on Active Volume"))
                    PhysicalAtmosphereMenu.ConfigureSSRForAtmosphere();
            }
        }

        private static void DrawPresetButton(PhysicalAtmosphereController ctrl, string label, AtmospherePreset preset)
        {
            if (GUILayout.Button(label, EditorStyles.miniButton))
            {
                Undo.RecordObjects(new Object[] { ctrl, ctrl.profile }, $"Apply Atmosphere Preset ({label})");
                ctrl.ApplyPreset(preset);
                EditorUtility.SetDirty(ctrl);
                EditorUtility.SetDirty(ctrl.profile);
                SceneView.RepaintAll();
            }
        }
    }
}

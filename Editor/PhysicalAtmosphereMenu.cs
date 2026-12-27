using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace PhysicalAtmosphere.Editor
{
    public static class PhysicalAtmosphereMenu
    {
        private const string RootFolder = "Assets/PhysicalAtmosphere";
        private const string MaterialsFolder = RootFolder + "/Materials";
        private const string ProfilesFolder = RootFolder + "/Profiles";
        private const string RootGlobalVolumePrefabPath = RootFolder + "/Global Volume.prefab";
        private const string DefaultMaterialPath = MaterialsFolder + "/PhysicalAtmosphereSkybox.mat";
        private const string DefaultProfilePath = ProfilesFolder + "/DefaultEarthProfile.asset";
        private const string DefaultVolumeProfilePath = ProfilesFolder + "/PhysicalAtmosphere_AgX_Volume.asset";

        [MenuItem("Tools/Physical Atmosphere/Quick Setup in Current Scene", priority = 1)]
        [MenuItem("GameObject/Light/Physical Atmosphere", priority = 10)]
        public static void QuickSetupInScene()
        {
            EnsureFolder(MaterialsFolder);
            EnsureFolder(ProfilesFolder);

            // 1. Find or create Controller in active scene
            PhysicalAtmosphereController ctrl = UnityEngine.Object.FindAnyObjectByType<PhysicalAtmosphereController>();
            if (ctrl == null)
            {
                var go = new GameObject("Physical Atmosphere");
                Undo.RegisterCreatedObjectUndo(go, "Create Physical Atmosphere");
                ctrl = go.AddComponent<PhysicalAtmosphereController>();
            }

            // 2. Wire up resources (Compute shader, Skybox material, Profile, Sun light)
            EnsureResourcesOnController(ctrl);

            // 3. Add root Global Volume prefab from Assets/PhysicalAtmosphere/Global Volume.prefab (if not already in scene)
            EnsureRootGlobalVolumePrefab();

            // 4. Ensure AgX Tonemapping + subtle Bloom Global Volume (strictly at most one, skipped if already covered)
            EnsureAgXPostProcessVolume();

            // 5. Enable Post Processing on scene cameras if not already checked
            EnsureCameraPostProcessingEnabled();

            // 6. Configure URP Screen Space Reflections (reflectSky = true) and disable legacy Unity flat fog
            ConfigureSSRForAtmosphere();
            RenderSettings.fog = false;

            // 7. Add URP Renderer Feature to active renderer asset if not already present
            AddRendererFeatureToActiveURP();

            // 8. Force immediate LUT generation & scene sync
            ctrl.MarkAllDirty();
            ctrl.UpdateAtmosphere(forceImmediate: true);

            Selection.activeGameObject = ctrl.gameObject;
            EditorUtility.SetDirty(ctrl);
            SceneView.RepaintAll();

            Debug.Log("[Physical Atmosphere] Quick Setup complete! Try the preset buttons in the Physical Atmosphere Inspector.");
        }

        [MenuItem("Tools/Physical Atmosphere/Remove from Current Scene (Restore Default Sky)", priority = 2)]
        public static void RemoveFromCurrentScene()
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Remove Physical Atmosphere from Scene");

            int removedCount = 0;

            // 1. Remove all PhysicalAtmosphereController objects from the active scene
            PhysicalAtmosphereController[] controllers = UnityEngine.Object.FindObjectsByType<PhysicalAtmosphereController>();
            Light primaryDirLight = null;
            foreach (var ctrl in controllers)
            {
                if (ctrl == null)
                    continue;
                if (primaryDirLight == null && ctrl.sunLight != null)
                    primaryDirLight = ctrl.sunLight;

                Undo.DestroyObjectImmediate(ctrl.gameObject);
                removedCount++;
            }

            // Also remove any standalone PhysicalAtmosphereTimeOfDay components left behind
            PhysicalAtmosphereTimeOfDay[] tods = UnityEngine.Object.FindObjectsByType<PhysicalAtmosphereTimeOfDay>();
            foreach (var tod in tods)
            {
                if (tod != null)
                {
                    Undo.DestroyObjectImmediate(tod);
                    removedCount++;
                }
            }

            // 2. Remove Global Volumes added by Physical Atmosphere (AgX Volume + root Global Volume prefab)
            var rootVolumePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RootGlobalVolumePrefabPath);
            var rootVolumeProfile = rootVolumePrefab != null && rootVolumePrefab.TryGetComponent<Volume>(out var pv) ? pv.sharedProfile : null;
            var agxVolumeProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(DefaultVolumeProfilePath);

            Volume[] volumes = UnityEngine.Object.FindObjectsByType<Volume>();
            foreach (var v in volumes)
            {
                if (v == null)
                    continue;

                bool isAgxVol = v.gameObject.name == "Atmosphere Post-Process Volume (AgX)" ||
                                (agxVolumeProfile != null && v.sharedProfile == agxVolumeProfile);
                bool isRootPrefabVol = (rootVolumePrefab != null && PrefabUtility.GetCorrespondingObjectFromSource(v.gameObject) == rootVolumePrefab) ||
                                       (rootVolumeProfile != null && v.sharedProfile == rootVolumeProfile);

                if (isAgxVol || isRootPrefabVol)
                {
                    Undo.DestroyObjectImmediate(v.gameObject);
                    removedCount++;
                }
            }

            // 3. Reset directional light to clean neutral Unity URP default lighting (don't delete the user's sun light!)
            if (primaryDirLight == null)
                primaryDirLight = RenderSettings.sun;
            if (primaryDirLight == null)
            {
                Light[] lights = UnityEngine.Object.FindObjectsByType<Light>();
                foreach (var l in lights)
                {
                    if (l != null && l.type == LightType.Directional)
                    {
                        primaryDirLight = l;
                        break;
                    }
                }
            }

            if (primaryDirLight != null)
            {
                Undo.RecordObject(primaryDirLight, "Restore Default Sun Light");
                Undo.RecordObject(primaryDirLight.transform, "Restore Default Sun Rotation");
                primaryDirLight.color = new Color(1.0f, 0.95686275f, 0.8392157f, 1.0f);
                primaryDirLight.intensity = 2.0f;
                primaryDirLight.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                EditorUtility.SetDirty(primaryDirLight);
            }

            // 4. Restore Unity's built-in Default-Skybox & clean RenderSettings
            Material defaultSkybox = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Skybox.mat");
            RenderSettings.skybox = defaultSkybox;
            RenderSettings.sun = primaryDirLight;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1.0f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.customReflectionTexture = null;
            RenderSettings.fog = false;

            // 5. Clear global atmosphere shader switches so no residual state lingers
            Shader.SetGlobalVector(PhysicalAtmosphereController.PropAerialParams2, Vector4.zero);
            Shader.SetGlobalVector(PhysicalAtmosphereController.PropMistParams, Vector4.zero);
            Shader.SetGlobalVector(PhysicalAtmosphereController.PropCloudGlobal, Vector4.zero);

            DynamicGI.UpdateEnvironment();
            Undo.CollapseUndoOperations(undoGroup);
            SceneView.RepaintAll();

            Debug.Log($"[Physical Atmosphere] Removed {removedCount} object(s) from the current scene and restored Unity's default Skybox & lighting.");
        }

        [MenuItem("Tools/Physical Atmosphere/Create All Preset Profile Assets", priority = 20)]
        public static void CreateAllPresetProfiles()
        {
            EnsureFolder(ProfilesFolder);

            foreach (AtmospherePreset preset in Enum.GetValues(typeof(AtmospherePreset)))
            {
                string path = $"{ProfilesFolder}/Preset_{preset}.asset";
                var existing = AssetDatabase.LoadAssetAtPath<PhysicalAtmosphereProfile>(path);
                if (existing == null)
                {
                    existing = ScriptableObject.CreateInstance<PhysicalAtmosphereProfile>();
                    existing.ApplyPreset(preset, out _, out _);
                    AssetDatabase.CreateAsset(existing, path);
                }
                else
                {
                    existing.ApplyPreset(preset, out _, out _);
                    EditorUtility.SetDirty(existing);
                }
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[Physical Atmosphere] Created/updated preset profiles in {ProfilesFolder}.");
        }

        [MenuItem("Tools/Physical Atmosphere/Configure Scene SSR for Atmosphere", priority = 25)]
        public static void ConfigureSSRForAtmosphere()
        {
            Volume[] volumes = UnityEngine.Object.FindObjectsByType<Volume>();
            int updatedCount = 0;

            foreach (var vol in volumes)
            {
                if (vol == null || !vol.isGlobal || vol.sharedProfile == null)
                    continue;

                if (vol.sharedProfile.TryGet<ScreenSpaceReflectionVolumeSettings>(out var ssr))
                {
                    Undo.RecordObject(ssr, "Enable SSR Reflect Sky");
                    ssr.active = true;
                    if (!ssr.mode.overrideState || ssr.mode.value == ScreenSpaceReflectionVolumeSettings.ReflectionMode.Disabled)
                    {
                        ssr.mode.overrideState = true;
                        ssr.mode.value = ScreenSpaceReflectionVolumeSettings.ReflectionMode.OpaquesAndTransparents;
                    }
                    ssr.reflectSky.overrideState = true;
                    ssr.reflectSky.value = true;

                    EditorUtility.SetDirty(ssr);
                    EditorUtility.SetDirty(vol.sharedProfile);
                    updatedCount++;
                }
            }

            if (updatedCount == 0)
            {
                // Add SSR override to our default AgX Volume Profile if present (or create it)
                EnsureAgXPostProcessVolume();
                var volProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(DefaultVolumeProfilePath);
                if (volProfile != null)
                {
                    if (!volProfile.TryGet<ScreenSpaceReflectionVolumeSettings>(out var ssr))
                        ssr = volProfile.Add<ScreenSpaceReflectionVolumeSettings>(overrides: true);

                    ssr.active = true;
                    ssr.mode.overrideState = true;
                    ssr.mode.value = ScreenSpaceReflectionVolumeSettings.ReflectionMode.OpaquesAndTransparents;
                    ssr.reflectSky.overrideState = true;
                    ssr.reflectSky.value = true;
                    ssr.resolution.overrideState = true;
                    ssr.resolution.value = ScreenSpaceReflectionVolumeSettings.Resolution.Full;
                    ssr.marchingMethod.overrideState = true;
                    ssr.marchingMethod.value = ScreenSpaceReflectionVolumeSettings.MarchingMethod.Hierarchical;
                    ssr.upscalingMethod.overrideState = true;
                    ssr.upscalingMethod.value = ScreenSpaceReflectionVolumeSettings.UpscalingMethod.Bilateral;
                    ssr.roughnessFilter.overrideState = true;
                    ssr.roughnessFilter.value = ScreenSpaceReflectionVolumeSettings.RoughReflectionsQuality.GaussianBlur;

                    EditorUtility.SetDirty(ssr);
                    EditorUtility.SetDirty(volProfile);
                    updatedCount++;
                }
            }

            AssetDatabase.SaveAssets();
            SceneView.RepaintAll();
            Debug.Log($"[Physical Atmosphere] Configured URP Screen Space Reflections (reflectSky = true) on {updatedCount} Volume profile(s).");
        }

        [MenuItem("Tools/Physical Atmosphere/Convert Baked Reflection Probes to Realtime", priority = 26)]
        public static void ConvertBakedProbesToRealtime()
        {
            ReflectionProbe[] probes = UnityEngine.Object.FindObjectsByType<ReflectionProbe>();
            int converted = 0;

            foreach (var probe in probes)
            {
                if (probe == null || !probe.enabled)
                    continue;

                if (probe.mode == ReflectionProbeMode.Baked)
                {
                    Undo.RecordObject(probe, "Convert Reflection Probe to Realtime");
                    probe.mode = ReflectionProbeMode.Realtime;
                    probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
                    probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
                    probe.clearFlags = ReflectionProbeClearFlags.Skybox;
                    probe.RenderProbe();
                    EditorUtility.SetDirty(probe);
                    converted++;
                }
            }

            if (PhysicalAtmosphereController.Active != null)
            {
                PhysicalAtmosphereController.Active.MarkAllDirty();
                PhysicalAtmosphereController.Active.UpdateAtmosphere(forceImmediate: true);
            }

            SceneView.RepaintAll();
            Debug.Log(converted > 0
                ? $"[Physical Atmosphere] Converted {converted} baked ReflectionProbe(s) to Realtime (ViaScripting) and synced with the live atmosphere."
                : "[Physical Atmosphere] No enabled Baked ReflectionProbes found in the scene.");
        }

        public static void DisableBakedProbesInScene()
        {
            ReflectionProbe[] probes = UnityEngine.Object.FindObjectsByType<ReflectionProbe>();
            int disabled = 0;
            foreach (var probe in probes)
            {
                if (probe != null && probe.enabled && probe.mode == ReflectionProbeMode.Baked)
                {
                    Undo.RecordObject(probe, "Disable Stale Baked ReflectionProbe");
                    probe.enabled = false;
                    EditorUtility.SetDirty(probe);
                    disabled++;
                }
            }

            SceneView.RepaintAll();
            Debug.Log($"[Physical Atmosphere] Disabled {disabled} stale Baked ReflectionProbe(s). Surfaces now fall back directly to the live GGX Physical Atmosphere cubemap.");
        }

        [MenuItem("Tools/Physical Atmosphere/Add Renderer Feature to Active URP Renderer", priority = 30)]
        public static void AddRendererFeatureToActiveURP()
        {
            var urpAsset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urpAsset == null)
            {
                Debug.LogWarning("[Physical Atmosphere] Active Render Pipeline is not URP. Assign PC_RPAsset in Graphics/Quality Settings.");
                return;
            }

            // Access m_RendererDataList via SerializedObject so we work reliably across URP versions
            var rpSO = new SerializedObject(urpAsset);
            var rendererListProp = rpSO.FindProperty("m_RendererDataList");
            if (rendererListProp == null || rendererListProp.arraySize == 0)
                return;

            int addedCount = 0;
            for (int i = 0; i < rendererListProp.arraySize; i++)
            {
                var rendererData = rendererListProp.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableRendererData;
                if (rendererData == null)
                    continue;

                bool alreadyHasFeature = false;
                foreach (var feature in rendererData.rendererFeatures)
                {
                    if (feature is PhysicalAtmosphereRendererFeature)
                    {
                        alreadyHasFeature = true;
                        break;
                    }
                }

                if (alreadyHasFeature)
                    continue;

                var newFeature = ScriptableObject.CreateInstance<PhysicalAtmosphereRendererFeature>();
                newFeature.name = "PhysicalAtmosphereRendererFeature";
                newFeature.hideFlags |= HideFlags.HideInHierarchy;

                var featureSO = new SerializedObject(newFeature);
                var aerialShaderProp = featureSO.FindProperty("aerialPerspectiveShader");
                if (aerialShaderProp != null)
                {
                    aerialShaderProp.objectReferenceValue = Shader.Find("PhysicalAtmosphere/AerialPerspective");
                    featureSO.ApplyModifiedPropertiesWithoutUndo();
                }

                AssetDatabase.AddObjectToAsset(newFeature, rendererData);
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(newFeature, out _, out long localId);

                var rdSO = new SerializedObject(rendererData);
                rdSO.Update();
                var featuresProp = rdSO.FindProperty("m_RendererFeatures");
                var mapProp = rdSO.FindProperty("m_RendererFeatureMap");

                featuresProp.arraySize++;
                featuresProp.GetArrayElementAtIndex(featuresProp.arraySize - 1).objectReferenceValue = newFeature;

                if (mapProp != null && mapProp.isArray)
                {
                    mapProp.arraySize++;
                    mapProp.GetArrayElementAtIndex(mapProp.arraySize - 1).longValue = localId;
                }

                rdSO.ApplyModifiedProperties();
                rendererData.SetDirty();
                EditorUtility.SetDirty(rendererData);
                addedCount++;
            }

            if (addedCount > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[Physical Atmosphere] Added PhysicalAtmosphereRendererFeature to {addedCount} URP Renderer asset(s).");
            }
            else
            {
                Debug.Log("[Physical Atmosphere] PhysicalAtmosphereRendererFeature is already present on the active URP Renderer(s).");
            }
        }

        public static void EnsureResourcesOnController(PhysicalAtmosphereController ctrl)
        {
            EnsureFolder(MaterialsFolder);
            EnsureFolder(ProfilesFolder);

            // Compute Shader
            if (ctrl.lutComputeShader == null)
            {
                string[] guids = AssetDatabase.FindAssets("AtmosphereLUTs t:ComputeShader");
                if (guids.Length > 0)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                    ctrl.lutComputeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                }
            }

            // Skybox Material
            if (ctrl.skyboxMaterial == null)
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(DefaultMaterialPath);
                if (mat == null)
                {
                    Shader skyShader = Shader.Find("PhysicalAtmosphere/Skybox");
                    if (skyShader != null)
                    {
                        mat = new Material(skyShader) { name = "PhysicalAtmosphereSkybox" };
                        AssetDatabase.CreateAsset(mat, DefaultMaterialPath);
                    }
                    else
                    {
                        Debug.LogError("[Physical Atmosphere] Could not find shader 'PhysicalAtmosphere/Skybox'. Check Console for shader compile errors.");
                    }
                }
                ctrl.skyboxMaterial = mat;
            }

            // Atmosphere Profile
            if (ctrl.profile == null)
            {
                var prof = AssetDatabase.LoadAssetAtPath<PhysicalAtmosphereProfile>(DefaultProfilePath);
                if (prof == null)
                {
                    prof = ScriptableObject.CreateInstance<PhysicalAtmosphereProfile>();
                    prof.ApplyPreset(AtmospherePreset.EarthClearMidday, out float el, out float az);
                    ctrl.sunElevation = el;
                    ctrl.sunAzimuth = az;
                    AssetDatabase.CreateAsset(prof, DefaultProfilePath);
                }
                ctrl.profile = prof;
            }

            // Directional Sun Light
            if (ctrl.sunLight == null)
            {
                Light[] lights = UnityEngine.Object.FindObjectsByType<Light>();
                foreach (var l in lights)
                {
                    if (l.type == LightType.Directional)
                    {
                        ctrl.sunLight = l;
                        break;
                    }
                }

                if (ctrl.sunLight == null)
                {
                    var lightGo = new GameObject("Sun Light (Physical Atmosphere)");
                    Undo.RegisterCreatedObjectUndo(lightGo, "Create Sun Light");
                    var dirLight = lightGo.AddComponent<Light>();
                    dirLight.type = LightType.Directional;
                    dirLight.shadows = LightShadows.Soft;
                    ctrl.sunLight = dirLight;
                }
            }

            AssetDatabase.SaveAssets();
            EditorUtility.SetDirty(ctrl);
        }

        private static void EnsureRootGlobalVolumePrefab()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RootGlobalVolumePrefabPath);
            if (prefab == null)
                return;

            var prefabVol = prefab.GetComponent<Volume>();
            var prefabProfile = prefabVol != null ? prefabVol.sharedProfile : null;

            // Check if this Global Volume prefab (or its VolumeProfile) is already present in the scene
            Volume[] existingVolumes = UnityEngine.Object.FindObjectsByType<Volume>();
            foreach (var v in existingVolumes)
            {
                if (v == null)
                    continue;

                if (PrefabUtility.GetCorrespondingObjectFromSource(v.gameObject) == prefab)
                    return;

                if (prefabProfile != null && v.isGlobal && v.sharedProfile == prefabProfile)
                    return;
            }

            var instance = PrefabUtility.InstantiatePrefab(prefab) as GameObject;
            if (instance != null)
            {
                Undo.RegisterCreatedObjectUndo(instance, "Add Physical Atmosphere Global Volume");
                EditorUtility.SetDirty(instance);
            }
        }

        private static void EnsureCameraPostProcessingEnabled()
        {
            Camera[] cameras = UnityEngine.Object.FindObjectsByType<Camera>();
            int enabledCount = 0;

            foreach (var cam in cameras)
            {
                if (cam == null)
                    continue;

                var camData = cam.GetUniversalAdditionalCameraData();
                if (camData != null && !camData.renderPostProcessing)
                {
                    Undo.RecordObject(camData, "Enable Camera Post Processing");
                    camData.renderPostProcessing = true;
                    EditorUtility.SetDirty(camData);
                    enabledCount++;
                }
            }

            if (enabledCount > 0)
                Debug.Log($"[Physical Atmosphere] Enabled Post Processing on {enabledCount} camera(s).");
        }

        private static void EnsureAgXPostProcessVolume()
        {
            const string agxVolumeName = "Atmosphere Post-Process Volume (AgX)";
            var existingProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(DefaultVolumeProfilePath);

            // Prevent duplicate AgX volumes: skip if one already exists by name, profile, or active Tonemapping
            Volume[] volumes = UnityEngine.Object.FindObjectsByType<Volume>();
            foreach (var v in volumes)
            {
                if (v == null)
                    continue;

                if (v.gameObject.name == agxVolumeName)
                    return;

                if (existingProfile != null && v.isGlobal && v.sharedProfile == existingProfile)
                    return;

                if (v.isGlobal && v.sharedProfile != null && v.sharedProfile.TryGet<Tonemapping>(out var tm) && tm.active && tm.mode.overrideState)
                    return;
            }

            var volProfile = existingProfile;
            if (volProfile == null)
            {
                volProfile = ScriptableObject.CreateInstance<VolumeProfile>();

                var tonemapping = volProfile.Add<Tonemapping>(overrides: true);
                tonemapping.mode.overrideState = true;
                tonemapping.mode.value = TonemappingMode.AgX;

                var bloom = volProfile.Add<Bloom>(overrides: true);
                bloom.threshold.overrideState = true;
                bloom.threshold.value = 1.25f;
                bloom.intensity.overrideState = true;
                bloom.intensity.value = 0.22f;
                bloom.scatter.overrideState = true;
                bloom.scatter.value = 0.72f;

                AssetDatabase.CreateAsset(volProfile, DefaultVolumeProfilePath);
                AssetDatabase.SaveAssets();
            }

            var volGo = new GameObject(agxVolumeName);
            Undo.RegisterCreatedObjectUndo(volGo, "Create AgX Volume");
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 10;
            vol.sharedProfile = volProfile;
        }

        private static void EnsureFolder(string assetFolderPath)
        {
            if (AssetDatabase.IsValidFolder(assetFolderPath))
                return;

            string[] parts = assetFolderPath.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }
    }
}

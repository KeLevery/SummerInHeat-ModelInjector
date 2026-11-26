using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using TriLibCore;
using TriLibCore.General;
using UnityEngine;
using UnityEngine.Rendering;
using NVector = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;
using NMatrix = System.Numerics.Matrix4x4;

namespace ModelInjector
{
    // Game scripts with an explicit order were inspected: their maximum is 10000.
    [DefaultExecutionOrder(30000)]
    [BepInPlugin("com.workbuddy.modelinjector14", "Model Injector V14", Version)]
    public sealed partial class InjectorPluginV14 : BaseUnityPlugin
    {
        const string Version = "14.4.12";
        static InjectorPluginV14 eyeDrawOwner;
        Harmony eyeDrawPatch;
        ModelProfile profile;
        ModelKind selectedModel;
        KafkaAppearance appearance;
        ImportedClothing clothing;
        ExpressionBridge expressions;
        enum Phase { Off, Loading, WaitingForCharacter, Active, Failed }

        sealed class Rig
        {
            public Transform Root, Skeleton;
            public Transform PoseRoot { get { return Skeleton.parent; } }
            public Dictionary<string, Transform> Bones;
        }

        sealed class BindPose
        {
            public NVector Position;
            public NQuaternion Rotation;
            public NVector Scale;
            public string Origin;
        }

        sealed class Pair
        {
            public RigDefinition.Joint Definition;
            public Transform Model, Game, GameOrigin, GameTip;
            public RetargetMath.Calibration Calibration;
            public Quaternion Last;
            public bool HasLast;
            public Vector3 InitialLocalPosition, InitialLocalScale;
            public Vector3 SourcePosition;
            public Quaternion SourceRotation;
        }

        readonly LoadGeneration generations = new LoadGeneration();
        readonly Dictionary<Renderer, bool> rendererStates = new Dictionary<Renderer, bool>();
        readonly HashSet<Renderer> preservedRenderers = new HashSet<Renderer>();
        readonly HashSet<OverrideEye> skippedEyeDraws = new HashSet<OverrideEye>();
        readonly Dictionary<Animator, AnimatorCullingMode> animatorStates = new Dictionary<Animator, AnimatorCullingMode>();
        readonly Dictionary<Animation, AnimationCullingType> animationStates = new Dictionary<Animation, AnimationCullingType>();
        readonly List<Pair> pairs = new List<Pair>();
        readonly List<SkinnedMeshRenderer> modelMeshes = new List<SkinnedMeshRenderer>();
        Phase phase;
        GameObject ownedRoot;
        Transform modelHips, gameHips;
        Rig rig;
        Dictionary<string, Transform> modelBones;
        Dictionary<string, BindPose> modelBind;
        Quaternion facing = Quaternion.identity;
        Vector3 baseScale = Vector3.one, sourceRootScale;
        bool hierarchyReady, materialsReady, transferTwist = true, virtualBonesCreated;
        float loadStarted, nextRigSearch, nextDiscovery, scale = 1, chainScale = 1, statureScale = 1;
        int appliedFrame = -1, frameCount, rebindCount, loads, cameraCorrections, degenerateFrames;
        int headContactFrames, clampedHeadContactFrames;
        int armEndpointCorrections;
        float maxDirectionError, hipError, maxHeadContactEndpointError, maxArmEndpointError;
        string status = "Off", logPath;
        string sourceBindOrigin = "";
        GUIStyle overlayStyle;
        bool showModelMenu;

        void Awake()
        {
            logPath = Path.Combine(Paths.BepInExRootPath, "model_injector_log14.txt");
            selectedModel = Config.Bind("Model", "ActiveModel", ModelKind.Kafka, "Choose an installed model from the in-game menu.").Value;
            enableBodyFit = Config.Bind("BodyFit", "EnableSegmentAdaptation", true, "Adapt body segment proportions to the live native skeleton while keeping the head undistorted.").Value;
            enableSkirtAvoidance = Config.Bind("BodyFit", "EnableSkirtAvoidance", true, "Push skirt and coat-tail bones outside thigh/calf capsules to prevent leg clipping.").Value;
            profile = ModelProfile.Select(selectedModel);
            Log("=== " + Version + " === model=" + profile.Name + " F5=models F7=bind F8=restore F9=diagnostics F6=twist");
            Log("Restore inputs: F8 polling + IMGUI key events + Restore original button.");
            Log("Pose source: authored bind data, not the frame in which F7 is pressed. LateUpdate order=30000.");
            InstallEyeDrawFilter();
            Camera.onPreCull += OnCameraPreCull;
        }

        void OnDestroy()
        {
            Camera.onPreCull -= OnCameraPreCull;
            Stop(Phase.Off, "Plugin unloaded");
            if (eyeDrawOwner == this) eyeDrawOwner = null;
            if (eyeDrawPatch != null) eyeDrawPatch.UnpatchSelf();
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.F5)) showModelMenu = !showModelMenu;
            if (Input.GetKeyDown(KeyCode.F7) && (phase == Phase.Off || phase == Phase.Failed)) Begin();
            if (Input.GetKeyDown(KeyCode.F8)) RestoreOriginal("Input.GetKeyDown(F8)");
            if (Input.GetKeyDown(KeyCode.F9)) Dump();
            if (Input.GetKeyDown(KeyCode.F6))
            {
                transferTwist = !transferTwist;
                Log("Twist=" + transferTwist);
            }
            if (phase == Phase.Loading && Time.realtimeSinceStartup - loadStarted > 60)
                Fail("Model load timed out; no original renderers were hidden.");
            if (phase == Phase.WaitingForCharacter && Time.realtimeSinceStartup >= nextRigSearch)
            {
                nextRigSearch = Time.realtimeSinceStartup + 0.5f;
                TryBind();
            }
        }

        void LateUpdate()
        {
            if (phase != Phase.Active) return;
            if (!ValidSource()) { WaitForNewRig("Source skeleton was destroyed, replaced, or deactivated"); return; }
            if (Time.realtimeSinceStartup >= nextDiscovery)
            {
                nextDiscovery = Time.realtimeSinceStartup + 0.5f;
                if ((rig.PoseRoot.lossyScale - sourceRootScale).sqrMagnitude > 1e-8f)
                { WaitForNewRig("Source root scale changed"); return; }
                DiscoverVisibility();
            }
            try { ApplyPose(); }
            catch (Exception error) { Fail("Pose update failed: " + error); }
        }

        void OnCameraPreCull(Camera camera)
        {
            if (phase != Phase.Active || !ValidSource()) return;
            // Some games write IK after ordinary LateUpdate. Sample the real source,
            // not camera count, and correct only if the already-sampled pose changed.
            bool changed = appliedFrame != Time.frameCount;
            foreach (var pair in pairs)
                if ((pair.Game.position - pair.SourcePosition).sqrMagnitude > 1e-10f ||
                    Quaternion.Angle(pair.Game.rotation, pair.SourceRotation) > 0.01f) { changed = true; break; }
            if (expressions != null) expressions.Sync();
            if (clothing != null) clothing.Sync();
            if (!changed)
            {
                if (FingerPoseChanged()) ApplyFingerPose();
                return;
            }
            try { cameraCorrections++; ApplyPose(); }
            catch (Exception error) { Fail("Final-pose update failed: " + error); }
        }

        void Begin()
        {
            Stop(Phase.Off, "Preparing load");
            int generation = generations.Next();
            var wrapper = new GameObject("ModelInjector." + profile.Name + ".Owned");
            ownedRoot = wrapper;
            baseScale = wrapper.transform.localScale;
            wrapper.SetActive(false);
            DontDestroyOnLoad(wrapper);
            phase = Phase.Loading;
            status = "Loading " + profile.Name;
            hierarchyReady = materialsReady = false;
            virtualBonesCreated = false;
            loadStarted = Time.realtimeSinceStartup;
            loads++;
            Log("Load #" + loads + " -> " + profile.RelativePath);
            try
            {
                string path = profile.VerifyFiles(Paths.GameRootPath);
                var options = AssetLoader.CreateDefaultLoaderOptions(false);
                // In this shipped TriLib, None suppresses bind poses AND creation
                // of SkinnedMeshRenderer (ParseGeometry IL_001a/IL_0118/IL_0162).
                // Generic retains skinning; playback is disabled on the imported
                // hierarchy before it is ever made visible.
                options.AnimationType = AnimationType.Generic;
                options.AutomaticallyPlayLegacyAnimations = false;
                options.EnforceAnimatorWithLegacyAnimations = false;
                options.SampleBindPose = true;
                if (selectedModel != ModelKind.Soldier)
                {
                    options.ImportBlendShapes = true;
                    options.OptimizeMeshes = false;
                    // The shipped GenerateMesh casts VerticesData to List<T> at
                    // IL_0599. MergeVertices materializes that list and remaps
                    // the BlendShape index maps; disabling it crashes all three
                    // expression models while the reader still uses its list.
                    options.MergeVertices = true;
                    options.DisableObjectsRenaming = true;
                    options.MergeSingleChild = false;
                }
                options.AddAssetUnloader = true;
                options.DestroyOnError = true;
                if (profile.IsKafka)
                {
                    // Preserve the exact FBX object/material inventory. Textures
                    // are resolved explicitly from the supplied material JSON.
                    options.DisableObjectsRenaming = true;
                    options.MergeSingleChild = false;
                    options.OptimizeMeshes = false;
                    options.ReadEnabled = true;
                    options.ReadAndWriteEnabled = true;
                    options.ImportTextures = false;
                    options.AlphaMaterialMode = AlphaMaterialMode.None;
                }
                AssetLoader.LoadModelFromFile(path,
                    context => Loaded(context, wrapper, generation, false),
                    context => Loaded(context, wrapper, generation, true),
                    null,
                    error =>
                    {
                        var errorContext = error == null ? null : error.GetContext() as AssetLoaderContext;
                        if (!generations.IsCurrent(generation)) { DestroyRequest(errorContext, wrapper); return; }
                        string reason = error == null || error.GetInnerException() == null ? "Unknown import error" : error.GetInnerException().ToString();
                        DestroyRequest(errorContext, wrapper);
                        Fail("TriLib: " + reason);
                    },
                    wrapper, options, null, false);
            }
            catch (Exception error) { if (generations.IsCurrent(generation)) Fail("Load failed: " + error); }
        }

        void Loaded(AssetLoaderContext context, GameObject wrapper, int generation, bool materials)
        {
            if (!generations.IsCurrent(generation) || !wrapper || wrapper != ownedRoot)
            { DestroyRequest(context, wrapper); return; }
            try
            {
                if (context == null || !context.RootGameObject ||
                    (context.RootGameObject != wrapper && !context.RootGameObject.transform.IsChildOf(wrapper.transform)))
                    throw new InvalidOperationException("TriLib returned an object outside the owned model wrapper.");
                DisableModelAnimations(wrapper.transform);
                if (materials) materialsReady = true; else hierarchyReady = true;
                if (!hierarchyReady || !materialsReady) return;
                if (!virtualBonesCreated) { CreateVirtualBones(wrapper.transform); virtualBonesCreated = true; }
                modelBones = CollectBones(wrapper.transform, false);
                string missing = Missing(modelBones);
                if (missing.Length > 0) throw new InvalidOperationException("Model bones missing: " + missing);
                modelMeshes.Clear();
                modelMeshes.AddRange(wrapper.GetComponentsInChildren<SkinnedMeshRenderer>(true));
                Log("Imported skin inventory: " + string.Join(", ", modelMeshes.Select(x => x.name + "[slots=" + (x.sharedMesh ? x.sharedMesh.subMeshCount : 0) + ",bones=" + x.bones.Length + "]").ToArray()));
                if (profile.Name == "Hikari" || profile.Name == "Mutsuki") ReduceImportedExposure(modelMeshes);
                if (!profile.IsKafka) LogImportedMaterials(modelMeshes);
                int expectedMeshes = profile.ExpectedMeshCount;
                if (modelMeshes.Count != expectedMeshes) throw new InvalidOperationException("Expected " + profile.Name + " skinned meshes=" + expectedMeshes + ", got " + modelMeshes.Count);
                modelBind = ReadBindPoses(wrapper.transform, modelBones, modelMeshes, null);
                CompleteVirtualBind(wrapper.transform);
                if (profile.IsKafka) CompleteStaticFbxBind(wrapper.transform);
                missing = Missing(modelBind);
                if (missing.Length > 0) throw new InvalidOperationException("Model bind matrices missing: " + missing);
                PrepareImportedFingers(wrapper.transform);
                PrepareBodyFitAndSkirts(wrapper.transform);
                foreach (var mesh in modelMeshes) mesh.updateWhenOffscreen = true;
                if (profile.IsKafka)
                {
                    appearance = new KafkaAppearance(profile, Paths.GameRootPath, Log);
                    appearance.Prepare(modelMeshes);
                }
                if (profile.HasIndependentClothing)
                {
                    try { clothing = new ImportedClothing(profile, modelMeshes, Log); }
                    catch (Exception error) { Log("OUTFIT unavailable; original imported outfit retained: " + error.Message); }
                }
                if (selectedModel != ModelKind.Soldier)
                {
                    try { expressions = new ExpressionBridge(profile.Name, modelMeshes, Log); }
                    catch (Exception error) { Log("EXPRESSION unavailable; body binding retained: " + error.Message); }
                }
                modelHips = modelBones[RigDefinition.Joints[0].Model];
                phase = Phase.WaitingForCharacter;
                status = "Waiting for an active character";
                nextRigSearch = 0;
                Log("Import ready: Generic skinning, owned meshes=" + modelMeshes.Count + ", bind matrices=" + modelBind.Count);
            }
            catch (Exception error) { Fail("Import validation failed: " + error); }
        }

        static void DisableModelAnimations(Transform root)
        {
            foreach (var animator in root.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
            foreach (var animation in root.GetComponentsInChildren<Animation>(true))
            { animation.Stop(); animation.enabled = false; }
        }

        static void DestroyOwned(GameObject wrapper)
        {
            if (!wrapper) return;
            wrapper.SetActive(false);
            UnityEngine.Object.Destroy(wrapper);
        }

        static void DestroyRequest(AssetLoaderContext context, GameObject wrapper)
        {
            // A late import can finish after its wrapper has already been destroyed.
            // The callback context belongs to this exact request, so its detached
            // result is still ours. Never scan the scene by a model/bone name.
            if (context != null && context.RootGameObject && context.RootGameObject != wrapper)
                DestroyOwned(context.RootGameObject);
            DestroyOwned(wrapper);
        }

        void Stop(Phase target, string message)
        {
            generations.Next(); // Invalidate async callbacks before touching their resources.
            phase = target;
            if (expressions != null) { expressions.Dispose(); expressions = null; }
            ResetBodyFitAndSkirts();
            RestoreVisibility();
            DestroyOwned(ownedRoot);
            if (appearance != null) { appearance.Dispose(); appearance = null; }
            clothing = null;
            ownedRoot = null;
            pairs.Clear(); limbContacts.Clear(); modelMeshes.Clear();
            adaptedBones.Clear(); segmentChains.Clear(); clothChains.Clear(); partnerRigs.Clear();
            pelvisFit = null; leftHandAdapted = rightHandAdapted = null; nativeBodyManager = null; kafkaCoatRenderer = null;
            gameLeftUpLeg = gameRightUpLeg = modelLeftUpLeg = modelRightUpLeg = null;
            gameHeadTransform = modelHeadTransform = gameLeftKneePivot = gameRightKneePivot = gameNeck1Pivot = null;
            gameLeftArmTransform = gameRightArmTransform = gameLeftMiddle1 = gameRightMiddle1 = null;
            modelSpineTransform = modelSpine1Transform = modelSpine2Transform = modelNeckTransform = null;
            modelLeftArmTransform = modelRightArmTransform = modelLeftHandTransform = modelRightHandTransform = null;
            lastPartnerSignature = "";
            fingerPairs.Clear(); importedFingers.Clear(); importedFingerBind.Clear();
            modelBones = null; modelBind = null; modelHips = gameHips = null; rig = null;
            hierarchyReady = materialsReady = false;
            appliedFrame = -1; scale = chainScale = statureScale = 1; facing = Quaternion.identity;
            status = message;
            if (logPath != null) Log(message);
        }

        void Fail(string message)
        {
            Stop(Phase.Failed, message);
            Logger.LogError(message);
        }

        void RestoreOriginal(string input)
        {
            // Both input paths can observe the same press. Restore is idempotent;
            // never toggle back on when IMGUI sees a key already handled by Update.
            if (phase == Phase.Off) return;
            Log("Restore requested via " + input + "; phase=" + phase + "; saved renderers=" + rendererStates.Count);
            Stop(Phase.Off, "Original appearance restored");
            Dump();
        }

        void WaitForNewRig(string reason)
        {
            phase = Phase.WaitingForCharacter;
            RestoreVisibility();
            if (appearance != null) appearance.Detach();
            if (clothing != null) clothing.Detach();
            if (expressions != null) expressions.Detach();
            if (ownedRoot)
            {
                ResetBodyFitAndSkirts();
                ownedRoot.SetActive(false);
                ownedRoot.transform.localScale = baseScale;
                ownedRoot.transform.rotation = Quaternion.identity;
            }
            rig = null; gameHips = null; pairs.Clear(); limbContacts.Clear(); fingerPairs.Clear(); partnerRigs.Clear();
            nativeBodyManager = null; gameLeftUpLeg = gameRightUpLeg = gameHeadTransform = null;
            gameLeftArmTransform = gameRightArmTransform = gameLeftMiddle1 = gameRightMiddle1 = null;
            gameLeftKneePivot = gameRightKneePivot = gameNeck1Pivot = null;
            lastPartnerSignature = "";
            rebindCount++; nextRigSearch = 0; appliedFrame = -1;
            status = "Waiting for character: " + reason;
            Log(status);
        }

        bool ValidSource()
        {
            if (rig == null || !rig.Root || !rig.Skeleton || !gameHips || !ownedRoot ||
                !rig.Root.gameObject.activeInHierarchy || !gameHips.gameObject.activeInHierarchy ||
                !rig.Root.gameObject.scene.IsValid() || !rig.Root.gameObject.scene.isLoaded) return false;
            foreach (var pair in pairs)
                if (!pair.Model || !pair.Game || !pair.Game.IsChildOf(rig.Skeleton) ||
                    !pair.Game.gameObject.activeInHierarchy) return false;
            return true;
        }

        Dictionary<string, Transform> CollectBones(Transform root, bool game)
        {
            var names = game ? RigDefinition.Joints.ToDictionary(x => x.Game, x => x.Game, StringComparer.Ordinal) :
                profile.BoneAliases.ToDictionary(x => x.Value, x => x.Key, StringComparer.Ordinal);
            var result = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                string key;
                if (!names.TryGetValue(transform.name, out key)) continue;
                if (result.ContainsKey(key)) throw new InvalidOperationException("Duplicate bone " + transform.name + " under " + PathOf(root));
                result.Add(key, transform);
            }
            return result;
        }

        void CreateVirtualBones(Transform root)
        {
            if (profile.VirtualBones == null) return;
            foreach (var item in profile.VirtualBones)
            {
                string parentName = profile.BoneAliases[item.Value[0]];
                string childName = profile.BoneAliases[item.Value[1]];
                Transform parent = FindUniqueNamedTransform(root, parentName);
                Transform child = FindUniqueNamedTransform(root, childName);
                if (child.parent != parent)
                    throw new InvalidOperationException("Virtual joint endpoints are not direct model parents: " + item.Key);
                var pivot = new GameObject(profile.BoneAliases[item.Key]).transform;
                pivot.SetParent(parent, false);
                pivot.position = Vector3.Lerp(parent.position, child.position, 0.5f);
                pivot.rotation = Quaternion.Slerp(parent.rotation, child.rotation, 0.5f);
                pivot.localScale = Vector3.one;
                child.SetParent(pivot, true);
                if (item.Key == "mixamorig:Spine2")
                {
                    foreach (string shoulderKey in new[] { "mixamorig:LeftShoulder", "mixamorig:RightShoulder" })
                    {
                        string shoulderName;
                        if (profile.BoneAliases.TryGetValue(shoulderKey, out shoulderName))
                        {
                            Transform shoulder = FindUniqueNamedTransform(root, shoulderName);
                            if (shoulder.parent == parent)
                            {
                                shoulder.SetParent(pivot, true);
                                Log("Attached " + shoulderKey + " (" + shoulderName + ") under virtual " + item.Key);
                            }
                        }
                    }
                }
                Log("Virtual humanoid joint inserted at bind pose: " + item.Key + " between " + parentName + " and " + childName);
            }
        }

        static Transform FindUniqueNamedTransform(Transform root, string name)
        {
            var matches = root.GetComponentsInChildren<Transform>(true).Where(x => x.name == name).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("Expected exactly one model bone named " + name + ", got " + matches.Length);
            return matches[0];
        }

        void CompleteVirtualBind(Transform root)
        {
            if (profile.VirtualBones == null) return;
            foreach (string name in profile.RestOnlyBones)
            {
                Transform bone;
                if (!modelBones.TryGetValue(name, out bone) || !bone)
                    throw new InvalidOperationException("Virtual model bone is missing: " + name);
                if (modelBind.ContainsKey(name))
                    throw new InvalidOperationException("Virtual rest bone unexpectedly has weighted bind data: " + name);
                NVector position, size; NQuaternion rotation;
                if (!RetargetMath.TryDecompose(N(root.worldToLocalMatrix * bone.localToWorldMatrix), out position, out rotation, out size))
                    throw new InvalidOperationException("Unsupported virtual rest matrix: " + name);
                modelBind.Add(name, new BindPose
                { Position = position, Rotation = rotation, Scale = size, Origin = "validated virtual humanoid joint: " + PathOf(bone) });
            }
        }

        static string Missing<T>(Dictionary<string, T> data)
        {
            return string.Join(", ", RigDefinition.Joints.Where(x => !data.ContainsKey(x.Model)).Select(x => x.Model).ToArray());
        }

        Rig FindRig()
        {
            var found = new List<Rig>();
            foreach (var pelvis in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!pelvis || pelvis.name != "bip01 Pelvisxx" || !pelvis.gameObject.activeInHierarchy ||
                    !pelvis.gameObject.scene.IsValid() || !pelvis.gameObject.scene.isLoaded) continue;
                Transform root = null;
                for (var p = pelvis; p; p = p.parent)
                    if (p.name.StartsWith("CH_Prefub", StringComparison.Ordinal)) root = p;
                if (!root || !pelvis.parent || pelvis.parent.name != "bip01" ||
                    !pelvis.parent.parent || pelvis.parent.parent.name != "HS_kiten") continue;
                var bones = CollectBones(pelvis.parent, true);
                if (RigDefinition.Joints.Any(x => !bones.ContainsKey(x.Game))) continue;
                found.Add(new Rig { Root = root, Skeleton = pelvis.parent, Bones = bones });
            }
            // The current game logs identify CH_Prefub_A. Never bind another live
            // character merely because it happened to be closest to the camera.
            var exact = found.Where(x => x.Root.name == "CH_Prefub_A").ToArray();
            if (exact.Length == 1) return exact[0];
            if (found.Count == 1) return found[0];
            if (found.Count > 1) throw new InvalidOperationException("Multiple active character rigs; target selection is ambiguous: " +
                string.Join(", ", found.Select(x => PathOf(x.Root)).ToArray()));
            return null;
        }

        void TryBind()
        {
            if (!ownedRoot || modelBind == null) { Fail("Imported model was lost"); return; }
            if (eyeDrawPatch == null) { Fail("Native eye render filter unavailable; cannot safely hide the original model."); return; }
            try
            {
                var source = FindRig();
                if (source == null) return;
                ownedRoot.transform.localScale = baseScale;
                ownedRoot.transform.rotation = Quaternion.identity;
                ownedRoot.transform.position = Vector3.zero;
                ResetBodyFitAndSkirts();
                var sourceByModelName = RigDefinition.Joints.ToDictionary(x => x.Model, x => source.Bones[x.Game], StringComparer.Ordinal);
                // The shipped DummyBone prefab contains the full authored hierarchy,
                // including helper bones omitted by individual clothing/prop skins.
                // Its bundle hash and every runtime relative bone path are checked.
                var sourceBind = AuthoredRigReference.Read(Paths.GameRootPath, source.PoseRoot, sourceByModelName);
                sourceBindOrigin = AuthoredRigReference.Description;

                NQuaternion sourceBody, targetBody;
                if (!BodyFrame(sourceBind, out sourceBody) || !BodyFrame(modelBind, out targetBody))
                    throw new InvalidOperationException("Degenerate authored body coordinate frame.");
                facing = U(NQuaternion.Normalize(sourceBody * NQuaternion.Inverse(targetBody)));
                var sourceSegments = new List<NVector>();
                var targetSegments = new List<NVector>();
                foreach (var definition in RigDefinition.Joints)
                {
                    if (definition.Parent == null || definition.Model.Contains("Shoulder") || definition.Model.Contains("Hand") ||
                        definition.Model.Contains("Arm") || definition.Model.Contains("Toe")) continue;
                    var sv = sourceBind[definition.Model].Position - sourceBind[definition.Parent].Position;
                    var tv = modelBind[definition.Model].Position - modelBind[definition.Parent].Position;
                    sourceSegments.Add(N(source.PoseRoot.TransformVector(U(sv))));
                    targetSegments.Add(N(ownedRoot.transform.TransformVector(U(tv))));
                }
                if (!RetargetMath.TryScale(sourceSegments, targetSegments, out chainScale))
                    throw new InvalidOperationException("Invalid bind-chain scale; refusing a guessed scale.");

                pairs.Clear();
                foreach (var definition in RigDefinition.Joints)
                {
                    var sb = sourceBind[definition.Model];
                    var mb = modelBind[definition.Model];
                    bool useBodyFrame = BodyFitMath.IsTorsoJoint(definition.Model);
                    NVector sd, md, sg, mg;
                    if (useBodyFrame)
                    {
                        // Calibrate axial torso joints with the authored upright body frame so
                        // differing internal spine S-curves (e.g. Kafka/Mutsuki +13.5 deg chest pitch)
                        // do not inject permanent forward slump at rest or during forward bends.
                        sd = NVector.Transform(NVector.UnitY, sourceBody);
                        sg = NVector.Transform(NVector.UnitX, sourceBody);
                        md = NVector.Transform(NVector.UnitY, targetBody);
                        mg = NVector.Transform(NVector.UnitX, targetBody);
                    }
                    else
                    {
                        sd = BindDirection(definition, sourceBind);
                        md = BindDirection(definition, modelBind);
                        if (!RetargetMath.TryGuides(sd, sourceBody, md, targetBody, out sg, out mg))
                            throw new InvalidOperationException("Cannot establish anatomical guides for " + definition.Model);
                    }
                    RetargetMath.Calibration calibration;
                    if (!RetargetMath.TryCalibrate(sb.Rotation, sd, sg, mb.Rotation, md, mg, out calibration))
                        throw new InvalidOperationException("Bone calibration failed: " + definition.Model);
                    var model = modelBones[definition.Model];
                    pairs.Add(new Pair
                    {
                        Definition = definition, Model = model, Game = source.Bones[definition.Game],
                        GameTip = useBodyFrame || definition.Tip == null ? null : sourceByModelName[definition.Tip],
                        Calibration = calibration, InitialLocalPosition = model.localPosition, InitialLocalScale = model.localScale
                    });
                }
                pairs.Sort((a, b) => Depth(a.Model).CompareTo(Depth(b.Model)));
                var pairsByModel = pairs.ToDictionary(x => x.Definition.Model, StringComparer.Ordinal);
                InitializeBodyFitForRig(source, sourceBind, sourceByModelName, pairsByModel);
                rig = source; gameHips = sourceByModelName["mixamorig:Hips"];
                BindFingers(sourceBind);
                if (appearance != null) appearance.Attach(source.Root);
                if (clothing != null) clothing.Attach(source.Root);
                if (expressions != null) expressions.Attach(source.Root);
                sourceRootScale = rig.PoseRoot.lossyScale;
                ownedRoot.SetActive(true);
                DisableModelAnimations(ownedRoot.transform);
                frameCount = cameraCorrections = degenerateFrames = 0;
                headContactFrames = clampedHeadContactFrames = 0;
                armEndpointCorrections = legEndpointCorrections = spineArcCorrections = 0;
                maxDirectionError = hipError = maxHeadContactEndpointError = maxArmEndpointError = maxLegEndpointError = maxSpineArcDeg = maxHipAlignDeg = 0;
                DiscoverVisibility();
                ApplyPose();
                if (phase == Phase.Failed) return;
                phase = Phase.Active;
                nextDiscovery = Time.realtimeSinceStartup + 0.5f;
                status = "Bound 22/22";
                Log("BIND OK 22/22 root=" + PathOf(rig.Root) + " scale=" + scale.ToString("F6") +
                    " statureScale=" + statureScale.ToString("F6") + " chainScale=" + chainScale.ToString("F6") +
                    " liveHeightRatio=" + activeProportionPlan.LiveHeightRatio.ToString("F4") +
                    " bodyFit=" + enableBodyFit + " skirtAvoidance=" + enableSkirtAvoidance +
                    " baseline=" + sourceBindOrigin);
                DumpBodyFitDiagnostics();
            }
            catch (Exception error) { Fail("Binding refused: " + error); }
        }

        static NVector BindDirection(RigDefinition.Joint joint, Dictionary<string, BindPose> bind)
        {
            return joint.Tip != null ? bind[joint.Tip].Position - bind[joint.Model].Position :
                bind[joint.Model].Position - bind[joint.Parent].Position;
        }

        static bool BodyFrame(Dictionary<string, BindPose> bind, out NQuaternion frame)
        {
            return RetargetMath.TryFrame(bind["mixamorig:Head"].Position - bind["mixamorig:Hips"].Position,
                bind["mixamorig:LeftUpLeg"].Position - bind["mixamorig:RightUpLeg"].Position, out frame);
        }

        static Dictionary<string, BindPose> ReadBindPoses(Transform root, Dictionary<string, Transform> bones,
            IEnumerable<SkinnedMeshRenderer> meshes, Transform animatedSkeleton)
        {
            var byTransform = bones.ToDictionary(x => x.Value, x => x.Key);
            var result = new Dictionary<string, BindPose>(StringComparer.Ordinal);
            foreach (var mesh in meshes)
            {
                if (!mesh || !mesh.sharedMesh) continue;
                // A prop attached inside an animated skeleton cannot supply a
                // character-root-space rest matrix using its live mesh transform.
                if (animatedSkeleton && mesh.transform.IsChildOf(animatedSkeleton)) continue;
                var transforms = mesh.bones;
                var matrices = mesh.sharedMesh.bindposes;
                if (transforms == null || matrices == null || transforms.Length != matrices.Length)
                    throw new InvalidOperationException("Skin bone/matrix count mismatch: " + PathOf(mesh.transform));
                for (int i = 0; i < transforms.Length; i++)
                {
                    string key;
                    if (!transforms[i] || !byTransform.TryGetValue(transforms[i], out key)) continue;
                    var bindMatrix = matrices[i];
                    if (!RetargetMath.Finite(bindMatrix.determinant) || Math.Abs(bindMatrix.determinant) < 1e-12f)
                        throw new InvalidOperationException("Singular bind matrix: " + key);
                    NVector position, size; NQuaternion rotation;
                    var local = root.worldToLocalMatrix * mesh.transform.localToWorldMatrix * bindMatrix.inverse;
                    if (!RetargetMath.TryDecompose(N(local), out position, out rotation, out size))
                        throw new InvalidOperationException("Unsupported reflected/sheared bind matrix: " + key + " at " + PathOf(mesh.transform));
                    var sample = new BindPose { Position = position, Rotation = rotation, Scale = size, Origin = PathOf(mesh.transform) };
                    BindPose old;
                    if (result.TryGetValue(key, out old))
                    {
                        float tolerance = Math.Max(1e-5f, Math.Max(old.Position.Length(), position.Length()) * 0.002f);
                        if (NVector.Distance(old.Position, position) > tolerance || RetargetMath.AngleDegrees(old.Rotation, rotation) > 0.5f)
                            throw new InvalidOperationException("Conflicting authored bind matrices for " + key + " from " + old.Origin + " and " + sample.Origin);
                    }
                    else result.Add(key, sample);
                }
            }
            return result;
        }

        void CompleteStaticFbxBind(Transform root)
        {
            // The hashed FBX has no animation objects and contains an authored
            // RestPose for all 363 nodes. Six semantic joints are unweighted;
            // capture their sampled rest hierarchy, never the live game pose.
            // Every directly weighted semantic joint must agree with its skin
            // inverse-bind matrix before any unweighted joint can be accepted.
            var sampled = new Dictionary<string, BindPose>(StringComparer.Ordinal);
            foreach (var bone in modelBones)
            {
                NVector position, size; NQuaternion rotation;
                if (!RetargetMath.TryDecompose(N(root.worldToLocalMatrix * bone.Value.localToWorldMatrix), out position, out rotation, out size))
                    throw new InvalidOperationException("Unsupported FBX sampled rest matrix: " + bone.Key);
                var rest = new BindPose { Position = position, Rotation = rotation, Scale = size, Origin = "hashed static FBX RestPose: " + PathOf(bone.Value) };
                sampled.Add(bone.Key, rest);
                BindPose skin;
                if (modelBind.TryGetValue(bone.Key, out skin))
                {
                    float tolerance = Math.Max(1e-5f, Math.Max(position.Length(), skin.Position.Length()) * 0.002f);
                    if (NVector.Distance(position, skin.Position) > tolerance || RetargetMath.AngleDegrees(rotation, skin.Rotation) > 0.5f)
                        throw new InvalidOperationException("FBX sampled RestPose disagrees with skin bind: " + bone.Key);
                }
                else if (!profile.RestOnlyBones.Contains(bone.Key))
                    throw new InvalidOperationException("Unexpected unweighted FBX joint: " + bone.Key);
            }
            foreach (var bone in sampled)
                if (!modelBind.ContainsKey(bone.Key)) { modelBind.Add(bone.Key, bone.Value); Log("FBX unweighted authored joint: " + bone.Key); }
        }

        void ApplyPose()
        {
            if (!ownedRoot || rig == null || !rig.Root || !modelHips || !gameHips)
                throw new InvalidOperationException("Pose source/target is no longer valid.");
            UpdateLiveBodyFit(rig, false);
            ownedRoot.transform.rotation = rig.PoseRoot.rotation * facing;
            float directionError = 0;
            int degenerate = 0;
            foreach (var pair in pairs)
            {
                pair.SourcePosition = pair.Game.position;
                pair.SourceRotation = pair.Game.rotation;
                NVector? direction = pair.GameTip
                    ? (NVector?)N(pair.GameTip.position - (pair.GameOrigin ? pair.GameOrigin.position : pair.Game.position))
                    : null;
                NQuaternion rotation;
                if (!RetargetMath.TrySolve(pair.Calibration, N(pair.SourceRotation), N(rig.PoseRoot.rotation),
                    direction, transferTwist, N(pair.Last), pair.HasLast, out rotation))
                {
                    degenerate++;
                    if (!pair.HasLast) throw new InvalidOperationException("Degenerate first-frame pose: " + pair.Definition.Model);
                    pair.Model.rotation = pair.Last;
                    continue;
                }
                pair.Last = U(rotation); pair.HasLast = true;
                pair.Model.rotation = pair.Last;
                if (direction.HasValue)
                    directionError = Math.Max(directionError, RetargetMath.DirectionError(rotation, pair.Calibration.TargetLocalFrame, direction.Value));
                VerifyAdaptedBoneInvariant(pair);
            }
            AlignPelvisAnchor();
            ApplySpineArcAlignment();
            ApplyLimbEndpointCorrection();
            ApplyFingerPose();
            ApplySkirtAvoidance();
            maxDirectionError = Math.Max(maxDirectionError, directionError);
            if (degenerate > 0) degenerateFrames++;
            foreach (var entry in rendererStates) if (entry.Key) entry.Key.enabled = false;
            foreach (var entry in animatorStates) if (entry.Key) entry.Key.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            foreach (var entry in animationStates) if (entry.Key) entry.Key.cullingType = AnimationCullingType.AlwaysAnimate;
            if (appearance != null) appearance.Sync();
            if (clothing != null) clothing.Sync();
            if (expressions != null) expressions.Sync();
            appliedFrame = Time.frameCount; frameCount++;
            if (frameCount == 120)
                DumpBodyFitDiagnostics();
            if (frameCount % 600 == 0)
                Log("SYNC frames=" + frameCount + " directionMaxDeg=" + maxDirectionError.ToString("F3") +
                    " hips=" + hipError.ToString("F6") + " spineArcMaxDeg=" + maxSpineArcDeg.ToString("F2") +
                    " headContactFrames=" + headContactFrames +
                    " clampedHeadContacts=" + clampedHeadContactFrames + " headEndpointMax=" + maxHeadContactEndpointError.ToString("F5") +
                    " armEndpointCorrections=" + armEndpointCorrections + " armEndpointResidualMax=" + maxArmEndpointError.ToString("F5") +
                    " legEndpointCorrections=" + legEndpointCorrections + " legEndpointResidualMax=" + maxLegEndpointError.ToString("F5") +
                    " clothPushed=" + skirtPushBonesLastFrame + "/" + ribbonPushedLastFrame + "/" + cuffPushedLastFrame +
                    " partnerCapsules=" + partnerCapsuleCountLastFrame +
                    " lateIKCorrections=" + cameraCorrections + " degenerateFrames=" + degenerateFrames);
        }

        void InstallEyeDrawFilter()
        {
            var patch = new Harmony("com.workbuddy.modelinjector14.eye-draw");
            try
            {
                var parameters = new[] { typeof(CommandBuffer), typeof(OverrideEye), typeof(int) };
                var prefix = new HarmonyMethod(AccessTools.Method(typeof(InjectorPluginV14), nameof(AllowEyeDraw)));
                foreach (var name in new[] { "drawOverrideEyeMat", "drawSlefMat" })
                {
                    var method = AccessTools.DeclaredMethod(typeof(RenderOverrideEye), name, parameters);
                    if (method == null) throw new MissingMethodException(typeof(RenderOverrideEye).FullName, name);
                    patch.Patch(method, prefix: prefix);
                }
                eyeDrawPatch = patch;
                eyeDrawOwner = this;
                Log("EYE DRAW filter installed for both Override Eye draw methods.");
            }
            catch (Exception error)
            {
                patch.UnpatchSelf();
                Logger.LogError("Override Eye filter installation failed: " + error);
            }
        }

        static bool AllowEyeDraw(OverrideEye __1)
        {
            var owner = eyeDrawOwner;
            return !owner || !owner.SkipNativeEyeDraw(__1);
        }

        bool SkipNativeEyeDraw(OverrideEye eye)
        {
            if (phase != Phase.Active || !eye || rig == null || !rig.Root || !rig.Skeleton ||
                !rig.Root.gameObject.activeInHierarchy || !ownedRoot || !ownedRoot.activeInHierarchy) return false;

            // The game's camera command buffer draws these meshes even when Renderer.enabled
            // is false. Match the actual renderer selected by the game, even for eyes added
            // after binding. Leave the eye components and their registration untouched.
            Renderer renderer = eye.Mr ? (Renderer)eye.Mr : eye.SkinMr;
            if (!renderer || renderer.transform.IsChildOf(ownedRoot.transform)) return false;
            string path = PathOf(renderer.transform);
            if (renderer.GetType().Name == "ParticleSystemRenderer" || BodyFitMath.ShouldPreserveNativeRenderer(renderer.name, path))
            {
                if (preservedRenderers.Add(renderer))
                    Log("Preserved partner/scene OverrideEye draw: " + path);
                return false;
            }
            if (!renderer.transform.IsChildOf(rig.Root) && !UsesRig(renderer)) return false;
            if (skippedEyeDraws.Add(eye)) Log("EYE DRAW suppressed " + path);
            return true;
        }

        void DiscoverVisibility()
        {
            if (rig == null || !rig.Root) return;
            if (clothing != null) clothing.Refresh(rig.Root);
            foreach (var renderer in rig.Root.GetComponentsInChildren<Renderer>(true))
            {
                HideOriginalRenderer(renderer, false);
            }
            // Some facial/eye renderers are parented outside CH_Prefub_A while
            // their SkinnedMeshRenderer still references this character's bones.
            // The hierarchy-only pass above misses them, leaving the original
            // eyes visible over the imported face. Match the live rig by bone
            // identity, never by a broad renderer name or scene-wide visibility.
            foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!renderer || !renderer.gameObject.scene.IsValid() || !renderer.gameObject.scene.isLoaded ||
                    renderer.transform.IsChildOf(rig.Root) ||
                    (ownedRoot && renderer.transform.IsChildOf(ownedRoot.transform)) || !UsesRig(renderer)) continue;
                HideOriginalRenderer(renderer, true);
            }
            if (expressions != null) expressions.Refresh(rendererStates.Keys);
            foreach (var animator in rig.Root.GetComponentsInChildren<Animator>(true))
            {
                if (!animatorStates.ContainsKey(animator)) animatorStates.Add(animator, animator.cullingMode);
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            foreach (var animation in rig.Root.GetComponentsInChildren<Animation>(true))
            {
                if (!animationStates.ContainsKey(animation)) animationStates.Add(animation, animation.cullingType);
                animation.cullingType = AnimationCullingType.AlwaysAnimate;
            }
            DiscoverPartnerRigs();
        }

        bool UsesRig(Renderer renderer)
        {
            if (renderer.transform == rig.Skeleton || renderer.transform.IsChildOf(rig.Skeleton)) return true;
            var skinned = renderer as SkinnedMeshRenderer;
            if (!skinned) return false;
            if (skinned.rootBone && (skinned.rootBone == rig.Skeleton || skinned.rootBone.IsChildOf(rig.Skeleton))) return true;
            foreach (var bone in skinned.bones)
                if (bone && (bone == rig.Skeleton || bone.IsChildOf(rig.Skeleton))) return true;
            return false;
        }

        void HideOriginalRenderer(Renderer renderer, bool detached)
        {
            if (!renderer || (ownedRoot && renderer.transform.IsChildOf(ownedRoot.transform))) return;
            string path = PathOf(renderer.transform);
            if (renderer.GetType().Name == "ParticleSystemRenderer" || BodyFitMath.ShouldPreserveNativeRenderer(renderer.name, path))
            {
                if (preservedRenderers.Add(renderer))
                    Log("Preserved partner/scene renderer: " + path);
                return;
            }
            if (!rendererStates.ContainsKey(renderer))
            {
                rendererStates.Add(renderer, renderer.enabled);
                if (detached)
                    Log("Hidden detached same-rig renderer: " + path + " type=" + renderer.GetType().Name +
                        " mesh=" + (renderer is SkinnedMeshRenderer && ((SkinnedMeshRenderer)renderer).sharedMesh ? ((SkinnedMeshRenderer)renderer).sharedMesh.name : "n/a"));
            }
            renderer.enabled = false;
        }

        void RestoreVisibility()
        {
            skippedEyeDraws.Clear();
            preservedRenderers.Clear();
            int restored = 0;
            foreach (var entry in rendererStates) if (entry.Key) { entry.Key.enabled = entry.Value; restored++; }
            foreach (var entry in animatorStates) if (entry.Key) entry.Key.cullingMode = entry.Value;
            foreach (var entry in animationStates) if (entry.Key) entry.Key.cullingType = entry.Value;
            rendererStates.Clear(); animatorStates.Clear(); animationStates.Clear();
            if (restored > 0) Log("Restored exact states of " + restored + " original renderers.");
        }

        void Dump()
        {
            Log("DUMP phase=" + phase + " status=" + status);
            Log("EYE DRAW filter=" + (eyeDrawPatch != null) + " suppressedSources=" + skippedEyeDraws.Count +
                " preservedPartnerOrScene=" + preservedRenderers.Count);
            Log("FINGERS bound=" + fingerPairs.Count + "/" + HandRig.SegmentCount + " moved=" + fingerPairs.Count(x => x.Moved));
            if (expressions != null) expressions.Dump();
            Log("model=" + profile.Name + " file=" + profile.RelativePath + " clothing=" +
                (appearance != null ? appearance.Describe() : clothing != null ? clothing.Describe() : "n/a"));
            Log("owned=" + (ownedRoot ? PathOf(ownedRoot.transform) : "none") + " loads=" + loads + " pairs=" + pairs.Count +
                " rebinds=" + rebindCount + " scale=" + scale.ToString("F6") + " statureScale=" + statureScale.ToString("F6") +
                " chainScale=" + chainScale.ToString("F6") + " source=" + sourceBindOrigin);
            Log("frames=" + frameCount + " maxDirectionDeg=" + maxDirectionError.ToString("F3") +
                " hipError=" + hipError.ToString("F6") + " headContactFrames=" + headContactFrames +
                " clampedHeadContacts=" + clampedHeadContactFrames + " headEndpointMax=" + maxHeadContactEndpointError.ToString("F5") +
                " armEndpointCorrections=" + armEndpointCorrections + " armEndpointResidualMax=" + maxArmEndpointError.ToString("F5") +
                " lateIKCorrections=" + cameraCorrections + " degenerateFrames=" + degenerateFrames);
            DumpBodyFitDiagnostics();
            foreach (var pair in pairs)
                Log("PAIR " + pair.Definition.Model + " [target=" + pair.Model.name + "] -> " + PathOf(pair.Game) + " tip=" + (pair.GameTip ? pair.GameTip.name : "full rotation") +
                    " sourceLocalFrame=" + pair.Calibration.SourceLocalFrame + " targetLocalFrame=" + pair.Calibration.TargetLocalFrame);
            if (ownedRoot) LogImportedMaterials(modelMeshes);
        }

        void LogImportedMaterials(IEnumerable<SkinnedMeshRenderer> renderers)
        {
            var seen = new HashSet<Material>();
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material || !seen.Add(material)) continue;
                    var shader = material.shader;
                    string shaderName = shader ? shader.name : "missing";
                    Color color = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") :
                        material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
                    Color emission = material.HasProperty("_EmissionColor") ? material.GetColor("_EmissionColor") : Color.black;
                    Log("IMPORTED MATERIAL " + material.name + " shader=" + shaderName +
                        " color=" + color + " emission=" + emission + " queue=" + material.renderQueue +
                        " keywords=" + string.Join("|", material.shaderKeywords));
                }
            }
        }

        void ReduceImportedExposure(IEnumerable<SkinnedMeshRenderer> renderers)
        {
            // The player strips Unity's Unlit shaders. Keep TriLib's working
            // material passes and dampen the lighting inputs of these VRM imports.
            const float rgbScale = 0.5f;
            var seen = new HashSet<Material>();
            int adjusted = 0;
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material || !seen.Add(material)) continue;
                    if (!material.HasProperty("_Color"))
                    {
                        Log("EXPOSURE skipped model=" + profile.Name + " material=" + material.name + " (no _Color)");
                        continue;
                    }
                    Color tint = material.GetColor("_Color");
                    material.SetColor("_Color", new Color(tint.r * rgbScale, tint.g * rgbScale, tint.b * rgbScale, tint.a));

                    if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", Color.black);
                    if (material.HasProperty("_EmissionMap")) material.SetTexture("_EmissionMap", null);
                    material.DisableKeyword("_EMISSION");
                    if (material.HasProperty("_MetallicGlossMap")) material.SetTexture("_MetallicGlossMap", null);
                    material.DisableKeyword("_METALLICGLOSSMAP");
                    if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0);
                    if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", 0);
                    if (material.HasProperty("_GlossMapScale")) material.SetFloat("_GlossMapScale", 0);
                    if (material.HasProperty("_SpecularHighlights"))
                    {
                        material.SetFloat("_SpecularHighlights", 0);
                        material.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                    }
                    if (material.HasProperty("_GlossyReflections"))
                    {
                        material.SetFloat("_GlossyReflections", 0);
                        material.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
                    }
                    adjusted++;
                }
            }
            Log("EXPOSURE model=" + profile.Name + " adjusted=" + adjusted + "/" + seen.Count + " rgbScale=" + rgbScale);
        }

        void OnGUI()
        {
            // Input.GetKeyDown alone can be missed when another overlay resets
            // legacy input. Keep IMGUI as an independent restore path. Do not
            // consume the event or alter the game's own function-key handling.
            var input = Event.current;
            if (input != null && input.rawType == EventType.KeyDown && input.keyCode == KeyCode.F8)
                RestoreOriginal("OnGUI(F8)");
            if (overlayStyle == null)
                overlayStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 14, wordWrap = true };

            if (GUI.Button(new Rect(10, 10, 230, 28), (showModelMenu ? "隐藏模型菜单" : "切换角色模型") + "  (F5)"))
                showModelMenu = !showModelMenu;

            if (showModelMenu)
            {
                GUI.Box(new Rect(10, 44, 390, 290), "本地模型 · 点击切换");
                GUI.Label(new Rect(22, 70, 364, 22), "当前选择：" + DisplayName(selectedModel));
                DrawModelButton(ModelKind.Kafka, new Rect(22, 96, 364, 30));
                DrawModelButton(ModelKind.Soldier, new Rect(22, 130, 364, 30));
                DrawModelButton(ModelKind.Hikari, new Rect(22, 164, 364, 30));
                DrawModelButton(ModelKind.Mutsuki, new Rect(22, 198, 364, 30));
                if (GUI.Button(new Rect(22, 234, 364, 28), "身材分段比例适配（头部不变形）：" + (enableBodyFit ? "开" : "关")))
                {
                    enableBodyFit = !enableBodyFit;
                    Config.Bind("BodyFit", "EnableSegmentAdaptation", true, "Adapt body segment proportions to the live native skeleton while keeping the head undistorted.").Value = enableBodyFit;
                    Config.Save();
                    if (phase == Phase.Active && rig != null) UpdateLiveBodyFit(rig, true);
                    Log("BodyFit=" + enableBodyFit);
                }
                if (GUI.Button(new Rect(22, 266, 364, 28), "裙摆/丝带/袖口防穿模：" + (enableSkirtAvoidance ? "开" : "关")))
                {
                    enableSkirtAvoidance = !enableSkirtAvoidance;
                    Config.Bind("BodyFit", "EnableSkirtAvoidance", true, "Push skirt and coat-tail bones outside thigh/calf capsules to prevent leg clipping.").Value = enableSkirtAvoidance;
                    Config.Save();
                    if (!enableSkirtAvoidance) ResetSkirtChains();
                    Log("SkirtAvoidance=" + enableSkirtAvoidance);
                }
                GUI.Label(new Rect(22, 302, 364, 22), "VRM 骨骼已适配；PMX/Blend 暂未适配");
            }

            if (phase == Phase.Off || phase == Phase.Failed)
            {
                if (GUI.Button(new Rect(10, showModelMenu ? 340 : 44, 230, 28), "载入 " + DisplayName(selectedModel) + " (F7)")) Begin();
            }
            else if (GUI.Button(new Rect(10, showModelMenu ? 340 : 82, 230, 28), "恢复游戏原角色 (F8)"))
            {
                RestoreOriginal("Restore original button");
                return;
            }
            string text = phase == Phase.Active ?
                DisplayName(selectedModel) + " " + Version + " · 身体 22/22 · 手指 " + fingerPairs.Count + "/30 · 适配 " + (enableBodyFit ? "开" : "关") + "\nF8 恢复原角色   F9 诊断   F6 扭转 " + (transferTwist ? "开" : "关") :
                DisplayName(selectedModel) + " " + Version + " · " + status.Split('\n')[0] + "\nF7 重试   F8 恢复原角色   F9 诊断";
            if (phase != Phase.Off)
                GUI.Box(new Rect(420, 10, 600, phase == Phase.Failed ? 92 : 62), text, overlayStyle);
        }

        void DrawModelButton(ModelKind model, Rect rect)
        {
            bool current = selectedModel == model;
            GUI.enabled = !current || phase == Phase.Off || phase == Phase.Failed;
            if (GUI.Button(rect, DisplayName(model) + (current ? "  · 已选择" : "  · 即时切换")))
                SelectModel(model);
            GUI.enabled = true;
        }

        static string DisplayName(ModelKind model)
        {
            switch (model)
            {
                case ModelKind.Kafka: return "卡芙卡";
                case ModelKind.Soldier: return "Soldier";
                case ModelKind.Hikari: return "小光（VRM）";
                case ModelKind.Mutsuki: return "睦月（VRM）";
                default: return model.ToString();
            }
        }

        void SelectModel(ModelKind model)
        {
            if (selectedModel == model && phase != Phase.Off && phase != Phase.Failed) return;
            try
            {
                // Stop restores every saved native renderer/animator state before
                // destroying the old imported model. Generation tokens reject
                // callbacks from an import that was still in flight.
                Stop(Phase.Off, "Switching to " + model);
                selectedModel = model;
                profile = ModelProfile.Select(model);
                Config.Bind("Model", "ActiveModel", ModelKind.Kafka, "Choose an installed model from the in-game menu.").Value = model;
                Config.Save();
                Log("In-game selection -> " + profile.Name);
                Begin();
            }
            catch (Exception error) { Fail("Model selection failed: " + error); }
        }

        void Log(string text)
        {
            try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss") + " [" + Version + "] " + text + Environment.NewLine); }
            catch { }
            Logger.LogInfo("[" + Version + "] " + text);
        }

        internal static string RelativePath(Transform transform, Transform root)
        {
            var parts = new List<string>();
            for (var p = transform; p && p != root; p = p.parent) parts.Add(p.name);
            if (!transform || (transform != root && !transform.IsChildOf(root)))
                throw new InvalidOperationException("Transform is outside the expected root.");
            parts.Reverse(); return string.Join("/", parts.ToArray());
        }

        static string PathOf(Transform transform)
        {
            if (!transform) return "null";
            var parts = new List<string>();
            for (var p = transform; p; p = p.parent) parts.Add(p.name);
            parts.Reverse(); return string.Join("/", parts.ToArray());
        }

        static int Depth(Transform transform) { int depth = 0; for (var p = transform; p; p = p.parent) depth++; return depth; }
        static NVector N(Vector3 v) { return new NVector(v.x, v.y, v.z); }
        static Vector3 U(NVector v) { return new Vector3(v.X, v.Y, v.Z); }
        static NQuaternion N(Quaternion q) { return new NQuaternion(q.x, q.y, q.z, q.w); }
        static Quaternion U(NQuaternion q) { return new Quaternion(q.X, q.Y, q.Z, q.W); }
        static NMatrix N(Matrix4x4 m)
        {
            // Unity uses column vectors; System.Numerics uses row vectors.
            return new NMatrix(m.m00, m.m10, m.m20, m.m30, m.m01, m.m11, m.m21, m.m31,
                m.m02, m.m12, m.m22, m.m32, m.m03, m.m13, m.m23, m.m33);
        }

        static class AuthoredRigReference
        {
            public static string Description { get; private set; }

            public static Dictionary<string, BindPose> Read(string gameRoot, Transform root, Dictionary<string, Transform> bones)
            {
                var reference = SourceRigReference.LoadVerified(gameRoot);
                var result = new Dictionary<string, BindPose>(StringComparer.Ordinal);
                foreach (var definition in RigDefinition.Joints)
                {
                    var record = reference.Bones.SingleOrDefault(x => x.Model == definition.Model);
                    if (record == null || RelativePath(bones[definition.Model], root) != record.Path)
                        throw new InvalidOperationException("Authored skeleton path mismatch for " + definition.Model);
                    var position = new NVector(record.Position[0], record.Position[1], record.Position[2]);
                    var rotation = new NQuaternion(record.Rotation[0], record.Rotation[1], record.Rotation[2], record.Rotation[3]);
                    var size = new NVector(record.Scale[0], record.Scale[1], record.Scale[2]);
                    if (!RetargetMath.Finite(position) || !RetargetMath.Finite(size) || !RetargetMath.TryRotation(rotation, out rotation))
                        throw new InvalidOperationException("Invalid authored source bone " + definition.Model);
                    result.Add(definition.Model, new BindPose { Position = position, Rotation = rotation, Scale = size, Origin = reference.AssetPath });
                }
                Description = reference.AssetPath + " SHA256=" + reference.BundleSha256;
                return result;
            }
        }
    }
}

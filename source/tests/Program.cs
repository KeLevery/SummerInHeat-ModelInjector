using System.Numerics;
using System.Text.Json;
using ModelInjector;

static class Program
{
    sealed class Bone
    {
        public string Model { get; set; }
        public float[] Position { get; set; }
        public float[] Rotation { get; set; }
        public float[] Scale { get; set; }
        public Vector3 P => new Vector3(Position[0], Position[1], Position[2]);
        public Quaternion Q => new Quaternion(Rotation[0], Rotation[1], Rotation[2], Rotation[3]);
    }
    sealed class Fixture
    {
        public Bone[] Source { get; set; }
        public Bone[] Target { get; set; }
    }
    static int checks;
    static Dictionary<string, Bone> source, target;
    static Dictionary<string, RetargetMath.Calibration> calibrated;
    static void Check(bool condition, string message)
    {
        checks++;
        if (!condition) throw new Exception(message);
    }
    static Quaternion Rot(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180);
    static Vector3 Direction(RigDefinition.Joint j, Dictionary<string, Bone> data) => j.Tip != null ?
        data[j.Tip].P - data[j.Model].P : data[j.Model].P - data[j.Parent].P;

    static void Main(string[] args)
    {
        RunFixture("rig-fixture.json");
        RunFixture("kafka-rig-fixture.json");
        TwoBoneContact();
        HeadContactFalloff();
        EndpointCorrectionFalloff();
        BodyProportionFit(args.Length > 0 ? args[0] : null, args.Length > 1 ? args[1] : args.Length > 0 ? args[0] : null);
        LimbIKAndHeadContactMath();
        SpineArcAndRibbonDrape();
        SkirtCapsuleAvoidance();
        FingerRetarget(args.Length > 0 ? args[0] : null);
        AsyncGeneration();
        ReferenceIntegrity(args.Length > 0 ? args[0] : null);
        Profiles(args.Length > 0 ? args[0] : null, args.Length > 1 ? args[1] : args.Length > 0 ? args[0] : null);
        Console.WriteLine($"PASS: {checks} assertions. Source/Kafka/Soldier fixtures, VRM profile and GLB structure/hash checks; no Unity runtime claims.");
    }

    static void FingerRetarget(string gameRoot)
    {
        // Same anatomical orientation, but authored bone axes are rolled differently in each rig.
        var sourceBind = Rot(Vector3.UnitY, 70);
        var targetBind = Rot(Vector3.UnitY, -35);
        var sourceParent = Rot(Vector3.UnitZ, 20);
        var targetParent = Rot(Vector3.UnitZ, -80);
        Check(HandRig.TryCalibrate(sourceParent, sourceBind, Vector3.UnitY, Vector3.UnitX,
            targetParent, targetBind, Vector3.UnitY, Vector3.UnitX, out var joint), "Finger rest calibration");
        Check(RetargetMath.AngleDegrees(HandRig.Apply(joint, joint.SourceRest), joint.TargetRest) < 0.05f, "No bend keeps the target's rest pose");
        foreach (float amount in new[] { -45f, 25f, 80f })
        {
            var bend = Rot(Vector3.UnitX, amount);
            var posedSource = Quaternion.Inverse(sourceParent) * bend * sourceBind;
            var expected = Quaternion.Inverse(targetParent) * bend * targetBind;
            Check(RetargetMath.AngleDegrees(HandRig.Apply(joint, posedSource), expected) < 0.05f, "Finger bend remaps across different bone axes");
        }
        if (gameRoot != null)
        {
            var reference = SourceRigReference.LoadVerified(gameRoot);
            var map = reference.Fingers.ToDictionary(x => x.Model);
            for (int side = 0; side < 2; side++)
                for (int digit = 0; digit < 5; digit++)
                {
                    string path = reference.Bones.Single(x => x.Model == HandRig.Wrist(side)).Path;
                    for (int segment = 0; segment < 3; segment++)
                    {
                        string native = HandRig.Native(side, digit, segment);
                        path += "/" + native;
                        var bone = map[HandRig.Semantic(side, digit, segment)];
                        Check(bone.Game == native && bone.Path == path, "Each finger follows its authored wrist and digit path");
                    }
                }
        }
        Console.WriteLine("PASS finger rest, axis remapping and authored native paths");
    }

    static void RunFixture(string name)
    {
        Console.WriteLine("FIXTURE " + name);
        var data = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)));
        source = data.Source.ToDictionary(x => x.Model); target = data.Target.ToDictionary(x => x.Model);
        calibrated = Calibrate();
        FixtureAtRest();
        MotionSweep();
        BindingMomentIndependence();
        RootAndTwist();
        DegenerateAndAntipodal();
        ScaleAndMatrices();
    }

    static void Profiles(string gameRoot, string assetRoot)
    {
        var kafka = ModelProfile.Select(ModelKind.Kafka);
        var soldier = ModelProfile.Select(ModelKind.Soldier);
        var hikari = ModelProfile.Select(ModelKind.Hikari);
        var mutsuki = ModelProfile.Select(ModelKind.Mutsuki);
        Check(kafka.BoneAliases.Count == 22 && soldier.BoneAliases.All(x => x.Key == x.Value), "Both bone maps preserve canonical semantics");
        Check(hikari.BoneAliases.Count == 22 && hikari.VirtualBones.Count == 1 &&
            hikari.VirtualBones.ContainsKey("mixamorig:Spine2") && hikari.RestOnlyBones.SequenceEqual(new[] { "mixamorig:Spine2" }),
            "Hikari uses a single authored-rest virtual spine joint");
        Check(hikari.BoneAliases["mixamorig:Hips"] == "hips", "Hikari pelvis follows its weighted pelvis transform");
        Check(mutsuki.BoneAliases.Count == 22 && mutsuki.VirtualBones.Count == 0 && mutsuki.ExpectedMeshCount == 8,
            "Mutsuki has 22 direct weighted aliases");
        Check(kafka.RestOnlyBones.Length == 6 && kafka.RestOnlyBones.All(kafka.BoneAliases.ContainsKey), "Six exact unweighted FBX joints");
        Check(kafka.SkirtChainRoots.Length == 6 && kafka.RibbonChainRoots.Length == 6 && kafka.CuffChainRoots.Length == 8,
            "Kafka skirt/coat, hanging ribbon, and flared cuff chains explicitly configured");
        Check(!kafka.SkirtChainRoots.Intersect(kafka.RibbonChainRoots).Any() &&
            !kafka.SkirtChainRoots.Intersect(kafka.CuffChainRoots).Any() &&
            !kafka.RibbonChainRoots.Intersect(kafka.CuffChainRoots).Any(),
            "Kafka cloth chain groups are mutually disjoint");
        Check(kafka.Files.Count == 39 && kafka.MeshMaterials.Count == 22, "Supplied archive inventory");
        foreach (int tops in new[] { 0, 1, 2 })
            foreach (bool glass in new[] { false, true })
                foreach (var mesh in kafka.MeshMaterials.Keys)
                {
                    bool visible = kafka.MeshVisible(mesh, tops, glass);
                    if (kafka.CoverageMeshes.Contains(mesh)) Check(visible, "Mixed base coverage always visible: " + mesh);
                    if (kafka.HiddenMeshes.Contains(mesh)) Check(!visible, "Source props/shadow never become visible: " + mesh);
                    if (mesh == kafka.CoatMesh) Check(visible == (tops != 1), "Native full-off/normal/half coat behavior");
                    if (mesh == kafka.GlassMesh) Check(visible == glass, "Native glasses behavior");
                }
        Check(kafka.MeshVisible(kafka.CoatMesh, -1, true) && kafka.MeshVisible(kafka.CoatMesh, 99, true), "Unknown clothing status retains coat");
        bool invalidMesh = false;
        try { kafka.MeshVisible("not-an-asset-mesh", 1, false); } catch (InvalidOperationException) { invalidMesh = true; }
        Check(invalidMesh, "Unrecognized mesh fails closed");
        foreach (var unsafePath in new[] { "../escape.fbx", "../../escape.png", Path.GetPathRoot(Path.GetTempPath()) + "escape.fbx" })
        {
            bool refused = false;
            try { ModelProfile.Within(Path.GetTempPath(), unsafePath); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "Path traversal/absolute asset path rejected");
        }
        if (assetRoot != null)
        {
            Check(File.Exists(kafka.VerifyFiles(assetRoot)), "All 39 actual Kafka files match SHA256");
            Check(File.Exists(soldier.VerifyFiles(gameRoot)), "Existing Soldier remains available");
            Check(File.Exists(hikari.VerifyFiles(assetRoot)), "Hikari VRM-derived GLB matches its package hash");
            Check(File.Exists(mutsuki.VerifyFiles(assetRoot)), "Mutsuki VRM-derived GLB matches its package hash");
            ValidateVrmAsset(hikari, assetRoot);
            ValidateVrmAsset(mutsuki, assetRoot);
            var copy = ModelProfile.Select(ModelKind.Kafka);
            copy.Files[copy.ModelFile] = new string('0', 64);
            bool refused = false;
            try { copy.VerifyFiles(assetRoot); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "Changed Kafka asset rejected before import");
        }
        Console.WriteLine("PASS four model profiles, VRM bone maps, virtual spine, Kafka clothing, asset hashes and path containment");
    }

    static void ValidateVrmAsset(ModelProfile profile, string root)
    {
        byte[] bytes = File.ReadAllBytes(profile.VerifyFiles(root));
        Check(bytes.Length >= 20 && bytes[0] == (byte)'g' && bytes[1] == (byte)'l' && bytes[2] == (byte)'T' && bytes[3] == (byte)'F',
            profile.Name + " uses a GLB container");
        Check(BitConverter.ToUInt32(bytes, 4) == 2 && BitConverter.ToUInt32(bytes, 8) == bytes.Length,
            profile.Name + " GLB v2 header and total length are valid");
        int jsonLength = BitConverter.ToInt32(bytes, 12);
        Check(jsonLength > 0 && jsonLength <= bytes.Length - 20 && BitConverter.ToUInt32(bytes, 16) == 0x4e4f534a,
            profile.Name + " GLB JSON chunk is in bounds");
        using (var document = JsonDocument.Parse(new ReadOnlyMemory<byte>(bytes, 20, jsonLength)))
        {
            JsonElement data = document.RootElement;
            Check(data.GetProperty("nodes").EnumerateArray().Count(n => n.TryGetProperty("mesh", out _)) == profile.ExpectedMeshCount,
                profile.Name + " imported mesh inventory matches its explicit profile");
            var nodeNames = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            JsonElement nodes = data.GetProperty("nodes");
            for (int i = 0; i < nodes.GetArrayLength(); i++)
            {
                JsonElement node = nodes[i];
                if (node.TryGetProperty("name", out JsonElement name) && !string.IsNullOrEmpty(name.GetString()))
                {
                    List<int> indices;
                    if (!nodeNames.TryGetValue(name.GetString(), out indices))
                        nodeNames.Add(name.GetString(), indices = new List<int>());
                    indices.Add(i);
                }
            }
            if (profile.HasIndependentClothing)
            {
                var detachable = profile.TopsAccessories.Concat(profile.BottomAccessories).ToArray();
                foreach (string name in detachable.Concat(profile.CoverageMeshes))
                    Check(nodeNames.TryGetValue(name, out var indices) && indices.Count == 1 &&
                        nodes[indices[0]].TryGetProperty("mesh", out _) && nodes[indices[0]].TryGetProperty("skin", out _),
                        profile.Name + " outfit mesh is a unique skinned node: " + name);
                Check(profile.CoverageMeshes.Contains("YF") && profile.CoverageMeshes.Contains("body.001") &&
                    !detachable.Intersect(profile.CoverageMeshes).Any(), "Hikari coverage must survive both clothing switches");
            }
            var weighted = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement skin in data.GetProperty("skins").EnumerateArray())
                foreach (JsonElement joint in skin.GetProperty("joints").EnumerateArray())
                    weighted.Add(nodes[joint.GetInt32()].GetProperty("name").GetString());
            foreach (var alias in profile.BoneAliases)
            {
                if (profile.VirtualBones.ContainsKey(alias.Key))
                {
                    Check(!nodeNames.ContainsKey(alias.Value), profile.Name + " virtual joint is separate from authored nodes: " + alias.Key);
                    continue;
                }
                Check(nodeNames.ContainsKey(alias.Value) && nodeNames[alias.Value].Count == 1, profile.Name + " mapped node is unique: " + alias.Value);
                Check(weighted.Contains(alias.Value), profile.Name + " mapped node has authored skin bind data: " + alias.Value);
            }
            foreach (var item in profile.VirtualBones)
            {
                int parent = nodeNames[profile.BoneAliases[item.Value[0]]][0];
                int child = nodeNames[profile.BoneAliases[item.Value[1]]][0];
                Check(nodes[parent].GetProperty("children").EnumerateArray().Any(x => x.GetInt32() == child),
                    profile.Name + " virtual bone endpoints are adjacent in the authored skeleton");
            }
            if (profile.SkirtChainRoots != null)
            {
                foreach (string skirtRoot in profile.SkirtChainRoots)
                    Check(nodeNames.ContainsKey(skirtRoot) && nodeNames[skirtRoot].Count == 1,
                        profile.Name + " skirt chain root is a unique node: " + skirtRoot);
            }
        }
        Console.WriteLine("PASS " + profile.Name + " 22-joint node/bind coverage, skirt chain roots, GLB inventory and profile hash");
    }

    static void BodyProportionFit(string gameRoot, string assetRoot)
    {
        var refDoc = gameRoot != null ? SourceRigReference.LoadVerified(gameRoot) : null;
        Dictionary<string, Vector3> sourcePos = refDoc != null
            ? refDoc.Bones.ToDictionary(b => b.Model, b => new Vector3(b.Position[0], b.Position[1], b.Position[2]))
            : source.ToDictionary(kv => kv.Key, kv => kv.Value.P);
        if (refDoc != null && refDoc.Fingers != null)
        {
            foreach (var f in refDoc.Fingers)
                if (f.Model == "mixamorig:LeftHandMiddle1" || f.Model == "mixamorig:RightHandMiddle1")
                    sourcePos[f.Model] = new Vector3(f.Position[0], f.Position[1], f.Position[2]);
        }
        Check(BodyFitMath.TryFromBindPositions(sourcePos, out var sourceRef), "Source bind metrics valid");

        // Test live height scaling across Summer in Heat's full 136cm..173cm range (~0.88x..1.12x)
        var fixtures = new List<(string Name, Dictionary<string, Vector3> Pos)>
        {
            ("Soldier", JsonSerializer.Deserialize<Fixture>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rig-fixture.json"))).Target.ToDictionary(b => b.Model, b => b.P)),
            ("Kafka", JsonSerializer.Deserialize<Fixture>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "kafka-rig-fixture.json"))).Target.ToDictionary(b => b.Model, b => b.P))
        };
        if (assetRoot != null)
        {
            fixtures.Add(("Hikari", ReadGlbBindPositions(ModelProfile.Select(ModelKind.Hikari), assetRoot)));
            fixtures.Add(("Mutsuki", ReadGlbBindPositions(ModelProfile.Select(ModelKind.Mutsuki), assetRoot)));
        }

        foreach (var item in fixtures)
        {
            Check(BodyFitMath.TryFromBindPositions(item.Pos, out var modelBind), item.Name + " bind metrics valid");
            foreach (float heightScale in new[] { 0.88f, 1.00f, 1.12f })
            {
                Check(BodyFitMath.TryCombineLiveMetrics(
                    sourceRef, heightScale,
                    sourceRef.HipWidth * heightScale,
                    sourceRef.ShoulderWidth * heightScale,
                    sourceRef.LeftClavicle * heightScale, sourceRef.RightClavicle * heightScale,
                    sourceRef.LeftThigh * heightScale, sourceRef.RightThigh * heightScale,
                    sourceRef.LeftCalf * heightScale, sourceRef.RightCalf * heightScale,
                    sourceRef.LeftUpperArm * heightScale, sourceRef.RightUpperArm * heightScale,
                    sourceRef.LeftForearm * heightScale, sourceRef.RightForearm * heightScale,
                    out var live), item.Name + " live metrics at scale " + heightScale);

                Check(BodyFitMath.TryBuildPlan(sourceRef, live, modelBind, true, out var plan), item.Name + " proportion plan valid");
                Check(Math.Abs(plan.LiveHeightRatio - heightScale) < 1e-4f, item.Name + " live height ratio tracks BodyHeight");
                Check(plan.TorsoScale >= BodyFitMath.MinFitRatio && plan.TorsoScale <= BodyFitMath.MaxFitRatio, item.Name + " torso bounded");
                Check(plan.NeckScale >= BodyFitMath.MinNeckRatio && plan.NeckScale <= BodyFitMath.MaxNeckRatio, item.Name + " neck bounded");
                Check(plan.HipWidthScale >= BodyFitMath.MinFitRatio && plan.HipWidthScale <= BodyFitMath.MaxFitRatio, item.Name + " hip width bounded");
                Check(plan.LeftThighScale >= BodyFitMath.MinFitRatio && plan.LeftThighScale <= BodyFitMath.MaxFitRatio, item.Name + " thigh bounded");
                Check(plan.LeftCalfScale >= BodyFitMath.MinFitRatio && plan.LeftCalfScale <= BodyFitMath.MaxFitRatio, item.Name + " calf bounded");
                Check(plan.LeftUpperArmScale >= BodyFitMath.MinFitRatio && plan.LeftUpperArmScale <= BodyFitMath.MaxFitRatio, item.Name + " upper arm bounded");
                Check(plan.LeftForearmScale >= BodyFitMath.MinFitRatio && plan.LeftForearmScale <= BodyFitMath.MaxFitRatio, item.Name + " forearm bounded");
                Check(plan.LeftHandScale >= BodyFitMath.MinHandScale && plan.LeftHandScale <= BodyFitMath.MaxHandScale, item.Name + " left hand scale bounded");
                Check(plan.RightHandScale >= BodyFitMath.MinHandScale && plan.RightHandScale <= BodyFitMath.MaxHandScale, item.Name + " right hand scale bounded");
                if (item.Name == "Hikari" || item.Name == "Mutsuki")
                    Check(plan.LeftHandScale < 0.90f && plan.RightHandScale < 0.90f, item.Name + " oversized palm scaled down toward native");

                float fittedTorso = modelBind.TorsoSpan * plan.RootScale * plan.TorsoScale;
                float fittedLeg = (modelBind.LeftThigh * plan.LeftThighScale + modelBind.LeftCalf * plan.LeftCalfScale) * plan.RootScale;
                Check(Math.Abs(fittedTorso - live.TorsoSpan) / live.TorsoSpan < 0.01f, item.Name + " fitted torso matches live native torso");
                Check(Math.Abs(fittedLeg - (live.LeftThigh + live.LeftCalf)) / (live.LeftThigh + live.LeftCalf) < 0.01f, item.Name + " fitted leg matches live native leg");

                // Disabled mode keeps uniform live root scale and identity segment ratios.
                Check(BodyFitMath.TryBuildPlan(sourceRef, live, modelBind, false, out var uniformPlan), item.Name + " uniform plan valid");
                Check(Math.Abs(uniformPlan.RootScale - plan.RootScale) < 1e-6f &&
                    uniformPlan.TorsoScale == 1f && uniformPlan.HipWidthScale == 1f && uniformPlan.LeftForearmScale == 1f &&
                    uniformPlan.LeftHandScale == 1f && uniformPlan.RightHandScale == 1f,
                    item.Name + " disabled segment fit preserves uniform scale");
            }
        }

        // Degenerate live measurements must fall back cleanly to static baseline.
        Check(BodyFitMath.TryCombineLiveMetrics(sourceRef, float.NaN, 0f, -1f, 999f, 0f, 0f, float.PositiveInfinity,
            sourceRef.LeftCalf, sourceRef.RightCalf, 0f, 0f, 0f, 0f, out var fallback), "Degenerate live metrics recover safely");
        Check(Math.Abs(fallback.FullStature - sourceRef.FullStature) < 1e-4f, "Degenerate fallback preserves authored stature");

        // Helper projection moves intermediate twist bones linearly and skips unrelated children.
        var seg = new Vector3(0.4f, 0f, 0f);
        var midHelper = BodyFitMath.ProjectHelperOffset(new Vector3(0.2f, 0.01f, 0f), seg, 1.10f);
        Check(Math.Abs(midHelper.X - 0.22f) < 1e-5f && Math.Abs(midHelper.Y - 0.01f) < 1e-5f, "Mid-segment helper scales linearly");
        var backHelper = BodyFitMath.ProjectHelperOffset(new Vector3(-0.05f, 0f, 0f), seg, 1.10f);
        Check(Vector3.Distance(backHelper, new Vector3(-0.05f, 0f, 0f)) < 1e-6f, "Negative-projection helper untouched");
        var pelvisHelper = BodyFitMath.ProjectLateralOffset(new Vector3(0.08f, 0.02f, 0.01f), Vector3.Zero, new Vector3(0.08f, 0f, 0f), 1.10f);
        Check(Math.Abs(pelvisHelper.X - 0.088f) < 1e-5f && Math.Abs(pelvisHelper.Y - 0.02f) < 1e-5f, "Pelvis lateral helper tracks hip width");
        var spineAtCenter = BodyFitMath.ProjectLateralOffset(new Vector3(0f, 0.10f, 0f), Vector3.Zero, new Vector3(0.08f, 0f, 0f), 1.10f);
        Check(Vector3.Distance(spineAtCenter, new Vector3(0f, 0.10f, 0f)) < 1e-6f, "Midline spine unaffected by lateral hip fit");

        Console.WriteLine("PASS live BodyHeight scaling, ThighMid stature, bounded segment fit and helper projection across all models");
    }

    static Dictionary<string, Vector3> ReadGlbBindPositions(ModelProfile profile, string assetRoot)
    {
        byte[] bytes = File.ReadAllBytes(profile.VerifyFiles(assetRoot));
        int jsonLength = BitConverter.ToInt32(bytes, 12);
        using (var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(bytes, 20, jsonLength)))
        {
            var nodes = doc.RootElement.GetProperty("nodes");
            int count = nodes.GetArrayLength();
            var parents = new int[count];
            Array.Fill(parents, -1);
            for (int i = 0; i < count; i++)
                if (nodes[i].TryGetProperty("children", out var children))
                    foreach (var c in children.EnumerateArray()) parents[c.GetInt32()] = i;

            var local = new Matrix4x4[count];
            for (int i = 0; i < count; i++)
            {
                var n = nodes[i];
                if (n.TryGetProperty("matrix", out var m))
                {
                    var f = m.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    local[i] = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
                }
                else
                {
                    var t = n.TryGetProperty("translation", out var tp) ? tp.EnumerateArray().Select(x => x.GetSingle()).ToArray() : new[] { 0f, 0f, 0f };
                    var r = n.TryGetProperty("rotation", out var rp) ? rp.EnumerateArray().Select(x => x.GetSingle()).ToArray() : new[] { 0f, 0f, 0f, 1f };
                    var s = n.TryGetProperty("scale", out var sp) ? sp.EnumerateArray().Select(x => x.GetSingle()).ToArray() : new[] { 1f, 1f, 1f };
                    local[i] = Matrix4x4.CreateScale(s[0], s[1], s[2]) *
                        Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3]))) *
                        Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
                }
            }
            var world = new Matrix4x4?[count];
            Matrix4x4 GetWorld(int i)
            {
                if (world[i].HasValue) return world[i].Value;
                var m = parents[i] >= 0 ? local[i] * GetWorld(parents[i]) : local[i];
                world[i] = m;
                return m;
            }
            var byName = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
                if (nodes[i].TryGetProperty("name", out var nm) && !string.IsNullOrEmpty(nm.GetString()) && !byName.ContainsKey(nm.GetString()))
                    byName[nm.GetString()] = GetWorld(i).Translation;

            var result = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            foreach (var alias in profile.BoneAliases)
                if (byName.TryGetValue(alias.Value, out var pos)) result[alias.Key] = pos;
            ModelKind kind = profile.Name == "Hikari" ? ModelKind.Hikari : ModelKind.Mutsuki;
            for (int side = 0; side < 2; side++)
            {
                string midName = HandRig.Imported(kind, side, 2, 0);
                if (byName.TryGetValue(midName, out var midPos))
                    result[HandRig.Semantic(side, 2, 0)] = midPos;
            }
            foreach (var vb in profile.VirtualBones)
                result[vb.Key] = 0.5f * (result[vb.Value[0]] + result[vb.Value[1]]);
            return result;
        }
    }

    static void LimbIKAndHeadContactMath()
    {
        // Axis-independent head-relative wrist contact preserves exact clearance in world space
        // regardless of head bone local-axis orientation differences.
        var gameHead = new Vector3(0.0f, 1.40f, 0.0f);
        var modelHead = new Vector3(0.01f, 1.38f, -0.02f);
        var gameHandInFrontOfFace = new Vector3(0.0f, 1.40f, 0.14f);
        var contact = BodyFitMath.ComputeHeadRelativeContact(modelHead, gameHead, gameHandInFrontOfFace);
        Check(Vector3.Distance(contact - modelHead, gameHandInFrontOfFace - gameHead) < 1e-6f,
            "Head-relative hand contact preserves exact world clearance without mixing local bone axes");

        // Native elbow/knee bend pole takes priority over fallback when bent, and falls back smoothly when straight.
        var pole = BodyFitMath.SelectPoleGuide(
            Vector3.Zero, new Vector3(0f, -0.5f, 0f),
            Vector3.Zero, new Vector3(0f, -0.25f, 0.15f), new Vector3(0f, -0.5f, 0f),
            new Vector3(0f, -0.25f, -0.15f), new Vector3(0f, 0f, -1f));
        Check(pole.Z > 0f, "Pole guide follows native knee bend plane instead of flipping");

        var straightPole = BodyFitMath.SelectPoleGuide(
            Vector3.Zero, new Vector3(0f, -0.5f, 0f),
            Vector3.Zero, new Vector3(0f, -0.25f, 0f), new Vector3(0f, -0.5f, 0f),
            new Vector3(0f, -0.25f, 0f), new Vector3(0f, 0f, 1f));
        Check(straightPole.Z > 0f, "Straight limb uses anatomical fallback pole cleanly");

        Check(BodyFitMath.LimbCorrectionWeight(0.004f, 0.006f, 0.024f, 1.0f) == 0f, "Tight limb deadzone untouched");
        Check(Math.Abs(BodyFitMath.LimbCorrectionWeight(0.05f, 0.006f, 0.024f, 1.0f) - 1.0f) < 1e-6f, "Tight limb weight reaches full authority");
        Check(BodyFitMath.LimbCorrectionWeight(float.NaN, 0.006f, 0.024f, 1.0f) == 0f, "NaN limb error ignored");
        Console.WriteLine("PASS axis-independent head contact, flip-free limb pole selection and tighter arm/leg IK falloff");
    }

    static void SpineArcAndRibbonDrape()
    {
        // Hip-socket axis alignment handles independent native bip01 Spine vs Pelvisxx rotation.
        var modelSpan = new Vector3(0.18f, 0f, 0f);
        var tiltedSpan = Vector3.Transform(modelSpan, Rot(Vector3.UnitZ, 18f));
        Check(!BodyFitMath.TryAlignHipSocketLine(modelSpan, modelSpan, 0.2f, 35f, out _, out _),
            "Aligned hip sockets need zero pelvis swing");
        Check(BodyFitMath.TryAlignHipSocketLine(modelSpan, tiltedSpan, 0.2f, 35f, out var hipQ, out var hipDeg),
            "Tilted native hip-socket line triggers alignment swing");
        Check(Math.Abs(hipDeg - 18f) < 0.1f && Vector3.Distance(Vector3.Transform(modelSpan, hipQ), tiltedSpan) < 1e-4f,
            "Hip-socket swing aligns thigh origins accurately");

        // Spine-arc alignment: deadzone untouched, moderate forward-lean drift corrected, extreme drift bounded.
        var anchor = new Vector3(0f, 0.85f, 0f);
        var desiredSh = new Vector3(0f, 1.15f, 0.25f);
        Check(!BodyFitMath.TryComputeSpineArcCorrection(anchor, desiredSh, desiredSh, 0.5f, 12f, out _, out _),
            "Aligned shoulder arc needs zero spine correction");

        var driftedSh = anchor + Vector3.Transform(desiredSh - anchor, Rot(Vector3.UnitX, 8f));
        Check(BodyFitMath.TryComputeSpineArcCorrection(anchor, driftedSh, desiredSh, 0.5f, 12f, out var smallCorr, out var smallDeg),
            "8 deg shoulder arc drift triggers spine correction");
        Check(Math.Abs(smallDeg - 7.5f) < 0.05f, "Spine correction subtracts deadzone smoothly");
        var correctedSh = anchor + Vector3.Transform(driftedSh - anchor, smallCorr);
        Check(Vector3.Distance(correctedSh, desiredSh) < Vector3.Distance(driftedSh, desiredSh) * 0.15f,
            "Spine correction pulls shoulder midpoint onto native arc");

        var extremeSh = anchor + Vector3.Transform(desiredSh - anchor, Rot(Vector3.UnitX, 30f));
        Check(BodyFitMath.TryComputeSpineArcCorrection(anchor, extremeSh, desiredSh, 0.5f, 12f, out var clampedCorr, out var clampedDeg),
            "Large shoulder drift returns bounded spine correction");
        Check(clampedDeg <= 12.01f && RetargetMath.AngleDegrees(Quaternion.Identity, clampedCorr) <= 12.05f,
            "Spine-arc correction strictly clamped to maxAngleDeg");

        // Ribbon gravity drape: standing ribbon untouched, forward-leaning ribbon hangs downward,
        // lying-on-back ribbon never sinks inward into chest.
        var rOrigin = new Vector3(0f, 1.0f, 0.12f);
        var standingTip = rOrigin + new Vector3(0f, -0.10f, 0.005f);
        Check(!BodyFitMath.TryDrapeRibbon(rOrigin, standingTip, -Vector3.UnitY, Vector3.UnitZ, 0.70f, 12f, 45f, out _, out _),
            "Standing vertical ribbon stays at exact rest pose");

        var forwardLeanTip = rOrigin + new Vector3(0f, -0.02f, 0.10f);
        Check(BodyFitMath.TryDrapeRibbon(rOrigin, forwardLeanTip, -Vector3.UnitY, Vector3.UnitZ, 0.70f, 12f, 45f, out var drapeQ, out var drapedTip),
            "Forward-leaning ribbon drapes downward under gravity");
        Check(Math.Abs(Vector3.Distance(rOrigin, drapedTip) - Vector3.Distance(rOrigin, forwardLeanTip)) < 1e-4f,
            "Draped ribbon preserves exact segment length");
        Check(drapedTip.Y < forwardLeanTip.Y - 0.04f && RetargetMath.AngleDegrees(Quaternion.Identity, drapeQ) <= 45.05f,
            "Forward-leaning ribbon bends downward within angle limit");

        var supineTip = rOrigin + new Vector3(0f, 0.02f, 0.10f);
        Check(!BodyFitMath.TryDrapeRibbon(rOrigin, supineTip, -Vector3.UnitY, Vector3.UnitY, 0.70f, 12f, 45f, out _, out _),
            "Supine chest ribbon blocked from sinking backward into body");

        var reclinedOutward = Vector3.Normalize(new Vector3(0f, 1f, 1f));
        var reclinedTip = rOrigin + Vector3.Normalize(new Vector3(0f, 0.8f, 0.6f)) * 0.10f;
        Check(BodyFitMath.TryDrapeRibbon(rOrigin, reclinedTip, -Vector3.UnitY, reclinedOutward, 0.70f, 12f, 45f, out _, out var reclinedDraped),
            "Reclined ribbon slides tangentially along chest slope");
        Check(Vector3.Dot(Vector3.Normalize(reclinedDraped - rOrigin), reclinedOutward) >= -1e-4f,
            "Reclined ribbon never penetrates inward past chest surface");

        // Partner thigh capsule pushes Kafka cuff/ribbon cleanly out of partner leg.
        var partnerThigh = new BodyFitMath.Capsule(new Vector3(0.08f, 0.75f, 0.25f), new Vector3(0.08f, 0.45f, 0.55f), 0.10f);
        var cuffOrigin = new Vector3(0.08f, 0.62f, 0.22f);
        var cuffTip = new Vector3(0.08f, 0.60f, 0.34f); // pokes straight into partner thigh
        Check(BodyFitMath.TryPushSegmentOutOfCapsules(cuffOrigin, cuffTip, new Vector3(0f, 0.3f, -1f),
            new[] { partnerThigh }, 1.0f, 45f, out _, out var pushedCuff),
            "Partner thigh capsule pushes colliding cuff/ribbon outward");
        Check(BodyFitMath.DistanceToSegment(pushedCuff, partnerThigh.A, partnerThigh.B) >
            BodyFitMath.DistanceToSegment(cuffTip, partnerThigh.A, partnerThigh.B) + 0.02f,
            "Cuff/ribbon moves cleanly away from partner thigh centerline");

        // Male partner anatomy, foreplay tools, and room props under CH_Prefub_A must stay visible,
        // while all native female body/face/eye/clothing renderers remain hidden.
        foreach (var keep in new[] {
            ("PC_penis", "CH_Prefub_A/CHbase/PC_penis"),
            ("PC_penis_moza", "CH_Prefub_A/CHbase/PC_penis_moza"),
            ("PC_penis_moza_Sub", "CH_Prefub_A/CHbase/PC_penis_moza_Sub"),
            ("PC_penis_fera", "CH_Prefub_A/CHbase/PC_penis_fera"),
            ("PC_penis_handR", "CH_Prefub_A/CHbase/PC_penis_handR"),
            ("PC_penis_footL", "CH_Prefub_A/CHbase/PC_penis_footL"),
            ("PC_penis_anal", "CH_Prefub_A/CHbase/PC_penis_anal"),
            ("Zng_penis", "CH_Prefub_A/CHbase/Zng_penis"),
            ("Zng_penis_moza", "CH_Prefub_A/CHbase/Zng_penis_moza"),
            ("Zng_Rhand", "CH_Prefub_A/CHbase/Zng_Rhand"),
            ("Zng_baibu", "CH_Prefub_A/CHbase/Zng_baibu"),
            ("PC01_peniSUB", "CH_Prefub_A/CHbase/PC01_peniSUB"),
            ("wall01", "CH_Prefub_A/BG20item01/wall01"),
            ("floor", "CH_Prefub_A/BG20item01/floor")
        })
        {
            Check(BodyFitMath.ShouldPreserveNativeRenderer(keep.Item1, keep.Item2),
                "Partner/scene renderer must be preserved: " + keep.Item2);
        }
        foreach (var hide in new[] {
            ("BD0000", "CH_Prefub_A/CHbase/BD0000"),
            ("BD20_pussy", "CH_Prefub_A/CHbase/BD20_pussy"),
            ("BD20_pussy_moza", "CH_Prefub_A/CHbase/BD20_pussy_moza"),
            ("FC00", "CH_Prefub_A/CHbase/FC00"),
            ("FC00_eye", "CH_Prefub_A/CHbase/FC00_eye"),
            ("FC00_WhiteEye", "CH_Prefub_A/CHbase/FC00_WhiteEye"),
            ("FC00_hitomiL", "CH_Prefub_A/CHbase/FC00_hitomiL"),
            ("OverrideEye_DelL", "CH_Prefub_A/CHbase/HS_kiten/bip01/.../HS_eyeL/OverrideEye_DelL"),
            ("UT01_01_bra00_(D)", "CH_Prefub_A/CHbase/UT01_01_bra00_(D)"),
            ("UB01_02_panty06", "CH_Prefub_A/CHbase/UB01_02_panty06"),
            ("SX03_01_panst00", "CH_Prefub_A/CHbase/SX03_01_panst00"),
            ("HF04_01", "CH_Prefub_A/CHbase/HF04_01"),
            ("nipple", "CH_Prefub_A/CHbase/nipple")
        })
        {
            Check(!BodyFitMath.ShouldPreserveNativeRenderer(hide.Item1, hide.Item2),
                "Native female renderer must stay hidden: " + hide.Item2);
        }

        Console.WriteLine("PASS bounded spine-arc alignment, ribbon drape, partner collision and partner/scene renderer preservation");
    }

    static void SkirtCapsuleAvoidance()
    {
        var lThigh = new BodyFitMath.Capsule(new Vector3(-0.08f, 0.80f, 0f), new Vector3(-0.08f, 0.45f, 0.02f), 0.075f);
        var rThigh = new BodyFitMath.Capsule(new Vector3(0.08f, 0.80f, 0f), new Vector3(0.08f, 0.45f, 0.02f), 0.075f);
        var standingCapsules = new[] { lThigh, rThigh };

        // Standing rest skirt bone cleanly outside thighs must receive zero push.
        var origin = new Vector3(-0.08f, 0.85f, 0.11f);
        var tip = new Vector3(-0.08f, 0.72f, 0.13f);
        Check(!BodyFitMath.TryPushSegmentOutOfCapsules(origin, tip, Vector3.UnitZ, standingCapsules, 1.0f, 75f, out _, out _),
            "Clear standing skirt keeps exact rest rotation");

        // Left thigh swings forward into front-left skirt -> pushes cleanly forward and preserves segment length.
        var liftedL = new BodyFitMath.Capsule(new Vector3(-0.08f, 0.80f, 0f), new Vector3(-0.08f, 0.65f, 0.30f), 0.075f);
        Check(BodyFitMath.TryPushSegmentOutOfCapsules(origin, tip, Vector3.UnitZ, new[] { liftedL, rThigh }, 1.0f, 75f, out var delta, out var pushedTip),
            "Lifted thigh triggers skirt collision avoidance");
        float restLen = Vector3.Distance(origin, tip);
        Check(Math.Abs(Vector3.Distance(origin, pushedTip) - restLen) < 1e-4f, "Skirt bone length preserved");
        Check(pushedTip.Z > tip.Z && pushedTip.Y > tip.Y, "Skirt bone drapes up and forward over lifted thigh");
        Check(BodyFitMath.DistanceToSegment(pushedTip, liftedL.A, liftedL.B) >= liftedL.Radius - 1e-3f,
            "Pushed skirt tip clears thigh capsule surface");
        Check(RetargetMath.AngleDegrees(Quaternion.Identity, delta) <= 75.05f, "Skirt bend angle clamped safely");

        // Symmetric dual-thigh lift against central front skirt pushes forward without sideways bias.
        var sitL = new BodyFitMath.Capsule(new Vector3(-0.075f, 0.80f, 0f), new Vector3(-0.065f, 0.65f, 0.30f), 0.082f);
        var sitR = new BodyFitMath.Capsule(new Vector3(0.075f, 0.80f, 0f), new Vector3(0.065f, 0.65f, 0.30f), 0.082f);
        var centerOrigin = new Vector3(0f, 0.85f, 0.09f);
        var centerTip = new Vector3(0f, 0.72f, 0.10f);
        Check(BodyFitMath.TryPushSegmentOutOfCapsules(centerOrigin, centerTip, Vector3.UnitZ, new[] { sitL, sitR }, 1.0f, 75f, out _, out var centerPushed),
            "Symmetric sitting thighs push central front skirt");
        Check(Math.Abs(centerPushed.X) < 1e-3f && centerPushed.Z > centerTip.Z && centerPushed.Y > centerTip.Y,
            "Central front skirt lifts symmetrically forward and up");
        Console.WriteLine("PASS skirt/coat capsule avoidance, rest clearance, symmetric lift and angle clamping");
    }

    static Quaternion sourceBodyFrame, targetBodyFrame;

    static Dictionary<string, RetargetMath.Calibration> Calibrate()
    {
        Check(source.Count == 22 && target.Count == 22, "Fixture coverage");
        Check(RetargetMath.TryFrame(source["mixamorig:Head"].P - source["mixamorig:Hips"].P,
            source["mixamorig:LeftUpLeg"].P - source["mixamorig:RightUpLeg"].P, out sourceBodyFrame), "Source body frame");
        Check(RetargetMath.TryFrame(target["mixamorig:Head"].P - target["mixamorig:Hips"].P,
            target["mixamorig:LeftUpLeg"].P - target["mixamorig:RightUpLeg"].P, out targetBodyFrame), "Target body frame");
        var result = new Dictionary<string, RetargetMath.Calibration>();
        foreach (var j in RigDefinition.Joints)
        {
            Vector3 sd, td, sg, tg;
            if (BodyFitMath.IsTorsoJoint(j.Model))
            {
                sd = Vector3.Transform(Vector3.UnitY, sourceBodyFrame);
                sg = Vector3.Transform(Vector3.UnitX, sourceBodyFrame);
                td = Vector3.Transform(Vector3.UnitY, targetBodyFrame);
                tg = Vector3.Transform(Vector3.UnitX, targetBodyFrame);
            }
            else
            {
                sd = Direction(j, source); td = Direction(j, target);
                Check(RetargetMath.TryGuides(sd, sourceBodyFrame, td, targetBodyFrame, out sg, out tg), "Guides " + j.Model);
            }
            RetargetMath.Calibration c;
            Check(RetargetMath.TryCalibrate(source[j.Model].Q, sd, sg, target[j.Model].Q, td, tg, out c), "Calibration " + j.Model);
            result[j.Model] = c;
        }
        return result;
    }

    static Vector3 ReferenceDirection(RigDefinition.Joint j)
    {
        return BodyFitMath.IsTorsoJoint(j.Model)
            ? Vector3.Transform(Vector3.UnitY, sourceBodyFrame)
            : Direction(j, source);
    }

    static Quaternion Solve(RigDefinition.Joint j, Quaternion delta, Quaternion root, bool twist = true,
        Quaternion? previous = null, Dictionary<string, RetargetMath.Calibration> c = null)
    {
        var sourceWorld = root * delta * source[j.Model].Q;
        bool useBodyFrame = BodyFitMath.IsTorsoJoint(j.Model);
        Vector3? direction = (useBodyFrame || j.Tip == null) ? null : Vector3.Transform(Direction(j, source), root * delta);
        Quaternion solved;
        Check(RetargetMath.TrySolve((c ?? calibrated)[j.Model], sourceWorld, root, direction, twist,
            previous ?? Quaternion.Identity, previous.HasValue, out solved), "Solve " + j.Model);
        Check(RetargetMath.Finite(solved) && Math.Abs(solved.Length() - 1) < 1e-5, "Finite unit result");
        return solved;
    }

    static void FixtureAtRest()
    {
        Quaternion facing = Quaternion.Normalize(sourceBodyFrame * Quaternion.Inverse(targetBodyFrame));
        foreach (var j in RigDefinition.Joints)
        {
            var solved = Solve(j, Quaternion.Identity, Quaternion.Identity);
            var expected = calibrated[j.Model].SourceBindFrame * Quaternion.Inverse(calibrated[j.Model].TargetLocalFrame);
            Check(RetargetMath.AngleDegrees(solved, expected) < 0.08, "Initial correction " + j.Model);
            Check(RetargetMath.DirectionError(solved, calibrated[j.Model].TargetLocalFrame, ReferenceDirection(j)) < 0.08,
                "Authored anatomical direction " + j.Model);
            if (BodyFitMath.IsTorsoJoint(j.Model))
            {
                // Torso joints preserve exact upright authored chest/spine pitch with zero vertebra slump.
                var authoredUpright = Quaternion.Normalize(facing * target[j.Model].Q);
                Check(RetargetMath.AngleDegrees(solved, authoredUpright) < 0.05, "Zero rest-pose torso pitch bias " + j.Model);
            }
        }
        Console.WriteLine("PASS authored bind axes, upright torso calibration, semantic directions and rest-pose correction (22/22)");
    }

    static void MotionSweep()
    {
        foreach (var j in RigDefinition.Joints)
        {
            Quaternion? previous = null;
            foreach (float a in new[] { -179.99f, -135, -90, -30, 0, 30, 90, 135, 179.99f, 180, 180.01f, 270, 360 })
            {
                var motion = Rot(new Vector3(1,2,3), a);
                var root = Rot(Vector3.UnitY, 180) * Rot(Vector3.UnitZ, 27);
                var solved = Solve(j, motion, root, previous: previous);
                var rest = Solve(j, Quaternion.Identity, Quaternion.Identity);
                var expected = root * motion * rest;
                Check(RetargetMath.AngleDegrees(solved, expected) < 0.1, "Rotation covariance " + j.Model + " " + a);
                var desired = Vector3.Transform(ReferenceDirection(j), root * motion);
                Check(RetargetMath.DirectionError(solved, calibrated[j.Model].TargetLocalFrame, desired) < 0.08,
                    "Direction sweep " + j.Model + " " + a);
                if (previous.HasValue) Check(Quaternion.Dot(previous.Value, solved) >= -1e-6, "Quaternion representation continuity");
                previous = solved;
            }
        }
        Console.WriteLine("PASS head/limb/body turns, bends, root rotation and 180-degree motion sweep");
    }

    static void BindingMomentIndependence()
    {
        var first = Calibrate(); var second = Calibrate();
        foreach (var j in RigDefinition.Joints)
        {
            // Different motions can precede reloading; none enter the calibration input.
            Solve(j, Rot(Vector3.UnitZ, -80), Rot(Vector3.UnitY, 90), c: first);
            Solve(j, Rot(Vector3.UnitX, 145), Rot(Vector3.UnitY, -160), c: second);
            var a = Solve(j, Rot(Vector3.UnitY, 43), Quaternion.Identity, c: first);
            var b = Solve(j, Rot(Vector3.UnitY, 43), Quaternion.Identity, c: second);
            Check(RetargetMath.AngleDegrees(a, b) < 0.08, "Bind moment independence " + j.Model);
        }
        Console.WriteLine("PASS deterministic recalibration after different starting poses");
    }

    static void RootAndTwist()
    {
        foreach (var j in RigDefinition.Joints)
        {
            Vector3 axis = Vector3.Normalize(ReferenceDirection(j));
            var roll = Rot(axis, 120);
            var root = Rot(Vector3.UnitZ, 67);
            var withRoll = Solve(j, roll, root);
            var withoutRoll = Solve(j, roll, root, false);
            var baseline = Solve(j, Quaternion.Identity, root, false);
            Check(RetargetMath.AngleDegrees(withoutRoll, baseline) < 0.1, "Twist-off diagnostic " + j.Model);
            Check(Math.Abs(RetargetMath.AngleDegrees(withRoll, withoutRoll) - 120) < 0.1, "Twist transfer " + j.Model);
        }
        Console.WriteLine("PASS anatomical roll transfer, terminal rotations and twist diagnostic");
    }

    static void DegenerateAndAntipodal()
    {
        Quaternion q;
        Check(RetargetMath.TrySwing(Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, out q), "Exact reverse swing");
        Check(Vector3.Distance(Vector3.Transform(Vector3.UnitY, q), -Vector3.UnitY) < 1e-5, "Reverse swing alignment");
        Check(!RetargetMath.TrySwing(Vector3.Zero, Vector3.UnitY, Vector3.UnitX, out q), "Zero direction rejected");
        Check(!RetargetMath.TryFrame(Vector3.UnitY, Vector3.UnitY, out q), "Parallel guides rejected");
        var j = RigDefinition.Joints[7]; var c = calibrated[j.Model];
        var previous = Solve(j, Quaternion.Identity, Quaternion.Identity);
        Check(!RetargetMath.TrySolve(c, source[j.Model].Q, Quaternion.Identity, Vector3.Zero, true, previous, true, out q), "Collapsed live segment rejected");
        Check(q == previous, "Degenerate pose preserves last rotation");
        Check(!RetargetMath.TrySolve(c, new Quaternion(float.NaN,0,0,1), Quaternion.Identity, null, true, previous, true, out q), "NaN rejected");
        Check(RetargetMath.TrySolve(c, source[j.Model].Q, Quaternion.Identity, -Vector3.Normalize(Direction(j,source)), true, previous, true, out q), "Geometry reverse remains valid");
        Check(RetargetMath.DirectionError(q, c.TargetLocalFrame, -Direction(j, source)) < 0.08, "Reverse geometric direction aligned");
        Console.WriteLine("PASS degeneracy, exact antipodal rotation and invalid-number handling");
    }

    static void ScaleAndMatrices()
    {
        var sourceChain = new List<Vector3>(); var targetChain = new List<Vector3>();
        foreach (var j in RigDefinition.Joints)
        {
            if (j.Parent == null || j.Model.Contains("Shoulder") || j.Model.Contains("Hand") || j.Model.Contains("Arm") || j.Model.Contains("Toe")) continue;
            sourceChain.Add(source[j.Model].P - source[j.Parent].P);
            targetChain.Add(target[j.Model].P - target[j.Parent].P);
        }
        float scale, again;
        Check(RetargetMath.TryScale(sourceChain, targetChain, out scale), "Authored chain scale");
        Check(scale > 0.1f && scale < 3, "Plausible model unit scale");
        float statureScale;
        var sourceStature = source["mixamorig:Head"].P - source["mixamorig:Hips"].P;
        var targetStature = target["mixamorig:Head"].P - target["mixamorig:Hips"].P;
        Check(RetargetMath.TryScale(new[] { sourceStature }, new[] { targetStature }, out statureScale), "Authored stature scale");
        Check(Math.Abs(targetStature.Length() * statureScale - sourceStature.Length()) < 1e-5f,
            "Uniform root scale matches the static hip-to-head height");
        for (int i = 0; i < 10; i++)
        {
            Check(RetargetMath.TryScale(sourceChain.Select(v => Vector3.Transform(v, Rot(Vector3.UnitX,i*15))).ToList(),
                targetChain, out again), "Rebind chain scale");
            Check(Math.Abs(scale-again) < 1e-6, "No cumulative or pose-dependent scale");
        }
        var matrix = Matrix4x4.CreateScale(0.01f) * Matrix4x4.CreateFromQuaternion(Rot(new Vector3(1,2,3), 173)) * Matrix4x4.CreateTranslation(1,2,3);
        Vector3 p,s; Quaternion r;
        Check(RetargetMath.TryDecompose(matrix, out p, out r, out s), "Bind matrix decomposition");
        Check(Vector3.Distance(p,new Vector3(1,2,3)) < 1e-5, "Bind translation");
        Check(RetargetMath.AngleDegrees(r, Rot(new Vector3(1,2,3),173)) < 0.08, "Bind rotation");
        Check(!RetargetMath.TryDecompose(Matrix4x4.CreateScale(-1,1,1),out p,out r,out s), "Reflected rig rejected");
        matrix.M12 += 0.1f;
        Check(!RetargetMath.TryDecompose(matrix,out p,out r,out s), "Sheared rig rejected");
        Check(!RetargetMath.TryScale(new[] {Vector3.Zero}, new[] {Vector3.UnitY}, out again), "Degenerate chain rejected");
        Console.WriteLine($"PASS authored scale={scale:F6}, ten independent rebinds and matrix validation");
    }

    static void AsyncGeneration()
    {
        var owner = new LoadGeneration();
        int first = owner.Next();
        Check(owner.IsCurrent(first), "First load owns callbacks");
        owner.Next(); // F8 while asynchronous loading
        Check(!owner.IsCurrent(first), "Cancelled completion cannot re-enable model");
        int next = owner.Next();
        Check(owner.IsCurrent(next) && !owner.IsCurrent(first), "Only newest load owns completion/error callbacks");
        Console.WriteLine("PASS cancelled/late model callback ownership");
    }

    static void TwoBoneContact()
    {
        var shoulder = Vector3.Zero;
        var requested = new Vector3(0.12f, 0.28f, 0.03f);
        Vector3 elbow, hand; bool exact;
        Check(RetargetMath.TrySolveTwoBone(shoulder, requested, new Vector3(0, 0, 1),
            0.24f, 0.20f, out elbow, out hand, out exact), "Reachable head-contact arm solve");
        Check(exact && Vector3.Distance(hand, requested) < 1e-5f, "Reachable wrist reaches the mapped contact point");
        Check(Math.Abs(Vector3.Distance(shoulder, elbow) - 0.24f) < 1e-5f, "Upper arm keeps its authored length");
        Check(Math.Abs(Vector3.Distance(elbow, hand) - 0.20f) < 1e-5f, "Forearm keeps its authored length");
        Check(elbow.Z > 0, "Elbow bend follows the retargeted pose pole");

        var unreachable = new Vector3(0, 0.8f, 0);
        Check(RetargetMath.TrySolveTwoBone(shoulder, unreachable, Vector3.UnitX,
            0.24f, 0.20f, out elbow, out hand, out exact), "Unreachable contact clamps safely");
        Check(!exact && Vector3.Distance(hand, shoulder) < 0.4401f, "Clamped wrist stays within arm reach");
        Check(Math.Abs(Vector3.Distance(shoulder, elbow) - 0.24f) < 1e-5f &&
            Math.Abs(Vector3.Distance(elbow, hand) - 0.20f) < 1e-5f, "Clamped solve preserves both arm lengths");
        Check(!RetargetMath.TrySolveTwoBone(shoulder, shoulder, Vector3.UnitZ,
            0.24f, 0.20f, out elbow, out hand, out exact), "Collapsed contact direction rejected");
        Console.WriteLine("PASS head-contact two-bone IK, pole preservation, reach clamp and degenerate rejection");
    }

    static void HeadContactFalloff()
    {
        Check(RetargetMath.HeadContactWeight(0.04f) == 1, "Direct head contact uses full correction");
        Check(Math.Abs(RetargetMath.HeadContactWeight(0.16f) - 0.5f) < 1e-6f, "Head contact correction fades smoothly");
        Check(RetargetMath.HeadContactWeight(0.24f) == 0, "Ordinary face-distance gestures do not trigger head IK");
        Check(RetargetMath.HeadContactWeight(0.80f) == 0, "Torso-distance gestures keep regular retargeting");
        Check(RetargetMath.HeadContactWeight(float.NaN) == 0, "Invalid proximity never activates IK");
        Console.WriteLine("PASS narrow head-contact activation and smooth falloff");
    }

    static void EndpointCorrectionFalloff()
    {
        Check(RetargetMath.EndpointCorrectionWeight(0.02f) == 0, "Small wrist drift keeps rotation retargeting");
        Check(RetargetMath.EndpointCorrectionWeight(0.035f) == 0, "Endpoint correction starts above the noise threshold");
        Check(Math.Abs(RetargetMath.EndpointCorrectionWeight(0.09f) - 0.425f) < 1e-6f,
            "Meaningful wrist drift blends smoothly into endpoint IK");
        Check(Math.Abs(RetargetMath.EndpointCorrectionWeight(0.20f) - 0.85f) < 1e-6f,
            "Large wrist drift receives bounded correction");
        Check(RetargetMath.EndpointCorrectionWeight(float.NaN) == 0, "Invalid endpoint error never activates IK");
        Console.WriteLine("PASS adaptive wrist endpoint correction threshold and falloff");
    }

    static void ReferenceIntegrity(string gameRoot)
    {
        if (gameRoot != null)
        {
            var verified = SourceRigReference.LoadVerified(gameRoot);
            Check(verified.Bones.Length == 22 && verified.PoseRoot == "HS_kiten", "Actual shipped bundle SHA256");
        }
        string temp = Path.Combine(Path.GetTempPath(), "ModelInjectorTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(temp,"SummerInHeat_Data","Data"));
        try
        {
            bool missing = false;
            try { SourceRigReference.LoadVerified(temp); } catch (FileNotFoundException) { missing = true; }
            Check(missing, "Missing reference bundle rejected");
            File.WriteAllText(Path.Combine(temp,"SummerInHeat_Data","Data","modeldata"), "incompatible bundle");
            bool mismatched = false;
            try { SourceRigReference.LoadVerified(temp); } catch (InvalidOperationException) { mismatched = true; }
            Check(mismatched, "Changed reference bundle rejected");
        }
        finally { Directory.Delete(temp,true); }
        Console.WriteLine("PASS original reference hash and incompatible/missing bundle rejection");
    }
}

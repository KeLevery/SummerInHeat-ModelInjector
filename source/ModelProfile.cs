using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;

namespace ModelInjector
{
    public enum ModelKind { Kafka, Soldier, Hikari, Mutsuki }

    public sealed class ModelProfile
    {
        public string Name, AssetDirectory, ModelFile, CoatMesh, GlassMesh;
        public Dictionary<string, string> BoneAliases, Files;
        public Dictionary<string, string[]> MeshMaterials;
        public string[] RestOnlyBones, HiddenMeshes, CoverageMeshes;
        public string[] TopsAccessories, BottomAccessories, SkirtChainRoots, RibbonChainRoots, CuffChainRoots;
        public Dictionary<string, string[]> VirtualBones;
        public int ExpectedMeshCount;
        public bool IsKafka { get { return Name == "Kafka"; } }
        public string RelativePath { get { return AssetDirectory + "/" + ModelFile; } }

        public static ModelProfile Select(ModelKind kind)
        {
            if (kind == ModelKind.Soldier)
                return new ModelProfile
                {
                    Name = "Soldier", AssetDirectory = "models", ModelFile = "Soldier.glb",
                    BoneAliases = RigDefinition.Joints.ToDictionary(x => x.Model, x => x.Model, StringComparer.Ordinal),
                    RestOnlyBones = new string[0], HiddenMeshes = new string[0], CoverageMeshes = new string[0],
                    SkirtChainRoots = new string[0], RibbonChainRoots = new string[0], CuffChainRoots = new string[0],
                    ExpectedMeshCount = 2
                };
            string resource;
            if (kind == ModelKind.Kafka) resource = "ModelInjector.kafka-model-profile.json";
            else if (kind == ModelKind.Hikari) resource = "ModelInjector.hikari-model-profile.json";
            else if (kind == ModelKind.Mutsuki) resource = "ModelInjector.mutsuki-model-profile.json";
            else throw new InvalidOperationException("Unknown model profile.");
            using (var stream = typeof(ModelProfile).Assembly.GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidOperationException("Model profile resource is missing: " + resource);
                using (var reader = new StreamReader(stream))
                {
                    var profile = JsonConvert.DeserializeObject<ModelProfile>(reader.ReadToEnd());
                    if (kind == ModelKind.Kafka)
                    {
                        if (profile.ExpectedMeshCount == 0 && profile.MeshMaterials != null)
                            profile.ExpectedMeshCount = profile.MeshMaterials.Count;
                        ValidateKafka(profile);
                    }
                    else ValidateHumanoid(profile, kind);
                    return profile;
                }
            }
        }

        public static void ValidateHumanoid(ModelProfile profile, ModelKind kind)
        {
            int expectedVirtual = kind == ModelKind.Hikari ? 1 : 0;
            if (profile == null || profile.Name != kind.ToString() || profile.BoneAliases == null ||
                profile.VirtualBones == null || profile.VirtualBones.Count != expectedVirtual ||
                profile.BoneAliases.Count != RigDefinition.Joints.Length ||
                profile.BoneAliases.Values.Distinct(StringComparer.Ordinal).Count() != profile.BoneAliases.Count ||
                profile.RestOnlyBones == null || profile.HiddenMeshes == null || profile.CoverageMeshes == null ||
                profile.Files == null || !profile.Files.ContainsKey(profile.ModelFile) ||
                profile.ExpectedMeshCount <= 0 ||
                RigDefinition.Joints.Any(x => !profile.BoneAliases.ContainsKey(x.Model)) ||
                profile.RestOnlyBones.Any(x => !profile.VirtualBones.ContainsKey(x)) ||
                profile.VirtualBones.Keys.Any(x => !profile.RestOnlyBones.Contains(x)))
                throw new InvalidOperationException("Invalid humanoid model profile: " + kind);
            foreach (var item in profile.VirtualBones)
                if (item.Value == null || item.Value.Length != 2 ||
                    !profile.BoneAliases.ContainsKey(item.Value[0]) || !profile.BoneAliases.ContainsKey(item.Value[1]))
                    throw new InvalidOperationException("Invalid virtual bone chain: " + item.Key);
            if (profile.HasIndependentClothing)
            {
                var all = (profile.TopsAccessories ?? new string[0]).Concat(profile.BottomAccessories ?? new string[0]).ToArray();
                if (profile.CoverageMeshes.Length == 0 || all.Any(string.IsNullOrEmpty) ||
                    all.Distinct(StringComparer.Ordinal).Count() != all.Length ||
                    all.Intersect(profile.CoverageMeshes, StringComparer.Ordinal).Any())
                    throw new InvalidOperationException("Invalid independent clothing mesh groups: " + kind);
            }
            ValidateChainRoots(profile.SkirtChainRoots, "skirt", kind.ToString());
            ValidateChainRoots(profile.RibbonChainRoots, "ribbon", kind.ToString());
            ValidateChainRoots(profile.CuffChainRoots, "cuff", kind.ToString());
        }

        static void ValidateChainRoots(string[] roots, string label, string owner)
        {
            if (roots != null &&
                (roots.Any(string.IsNullOrEmpty) ||
                 roots.Distinct(StringComparer.Ordinal).Count() != roots.Length))
                throw new InvalidOperationException("Invalid " + label + " chain roots: " + owner);
        }

        public static void ValidateKafka(ModelProfile profile)
        {
            if (profile == null || profile.Name != "Kafka" || profile.BoneAliases == null || profile.BoneAliases.Count != 22 ||
                profile.BoneAliases.Values.Distinct(StringComparer.Ordinal).Count() != 22 ||
                RigDefinition.Joints.Any(x => !profile.BoneAliases.ContainsKey(x.Model)) ||
                profile.MeshMaterials == null || profile.MeshMaterials.Count != 22 ||
                profile.ExpectedMeshCount != profile.MeshMaterials.Count ||
                profile.RestOnlyBones == null || profile.HiddenMeshes == null || profile.CoverageMeshes == null ||
                profile.Files == null || !profile.Files.ContainsKey(profile.ModelFile) ||
                !profile.MeshMaterials.ContainsKey(profile.CoatMesh) || !profile.MeshMaterials.ContainsKey(profile.GlassMesh) ||
                profile.CoverageMeshes.Length != 2 || profile.CoverageMeshes.Any(x => profile.HiddenMeshes.Contains(x)) ||
                profile.CoverageMeshes.Contains(profile.CoatMesh) || profile.CoverageMeshes.Contains(profile.GlassMesh))
                throw new InvalidOperationException("Invalid Kafka profile.");
            ValidateChainRoots(profile.SkirtChainRoots, "skirt", "Kafka");
            ValidateChainRoots(profile.RibbonChainRoots, "ribbon", "Kafka");
            ValidateChainRoots(profile.CuffChainRoots, "cuff", "Kafka");
        }

        public string VerifyFiles(string gameRoot)
        {
            string directory = Path.GetFullPath(Path.Combine(gameRoot, AssetDirectory));
            string path = Within(directory, ModelFile);
            if (!File.Exists(path)) throw new FileNotFoundException(Name + " model is missing", path);
            if (Files != null)
                foreach (var file in Files)
                {
                    string absolute = Within(directory, file.Key);
                    string actual;
                    using (var input = File.OpenRead(absolute))
                    using (var sha = SHA256.Create())
                        actual = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                    if (!string.Equals(actual, file.Value, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Model asset SHA256 mismatch: " + file.Key);
                }
            return path;
        }

        public static string Within(string directory, string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative)) throw new InvalidOperationException("Invalid relative asset path.");
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Asset path leaves its model directory.");
            return full;
        }

        // This asset has a separate coat and glasses. Body_1/Body_3 contain
        // mixed skin/clothes with missing covered geometry, so they stay visible.
        public static bool CoatVisible(int nativeTopsStatus) { return nativeTopsStatus != 1; }

        public bool HasIndependentClothing { get { return (TopsAccessories != null && TopsAccessories.Length > 0) ||
            (BottomAccessories != null && BottomAccessories.Length > 0); } }

        public bool MeshVisible(string meshName, int nativeTopsStatus, bool nativeGlass)
        {
            if (MeshMaterials == null || !MeshMaterials.ContainsKey(meshName))
                throw new InvalidOperationException("Unknown profile mesh: " + meshName);
            return !HiddenMeshes.Contains(meshName) && (meshName != CoatMesh || CoatVisible(nativeTopsStatus)) &&
                (meshName != GlassMesh || nativeGlass);
        }
    }
}

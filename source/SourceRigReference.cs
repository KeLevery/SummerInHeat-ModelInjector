using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;

namespace ModelInjector
{
    public sealed class SourceRigReference
    {
        public sealed class Bone
        {
            public string Model, Game, Path;
            public float[] Position, Rotation, Scale;
        }

        public int SchemaVersion;
        public string BundleRelativePath, BundleSha256, AssetPath, PoseRoot;
        public Bone[] Bones, Fingers;
        static SourceRigReference cached;
        static string cachedPath;
        static long cachedLength, cachedWriteTime;

        public static SourceRigReference LoadVerified(string gameRoot)
        {
            var assembly = typeof(SourceRigReference).Assembly;
            SourceRigReference reference;
            using (var stream = assembly.GetManifestResourceStream("ModelInjector.source-rig-reference.json"))
            {
                if (stream == null) throw new InvalidOperationException("Authored source skeleton resource is missing.");
                using (var reader = new StreamReader(stream))
                    reference = JsonConvert.DeserializeObject<SourceRigReference>(reader.ReadToEnd());
            }
            Validate(reference);
            string bundle = Path.GetFullPath(Path.Combine(gameRoot, reference.BundleRelativePath));
            var info = new FileInfo(bundle);
            if (!info.Exists) throw new FileNotFoundException("Cannot verify source skeleton against its original bundle", bundle);
            if (cached != null && cachedPath == bundle && cachedLength == info.Length && cachedWriteTime == info.LastWriteTimeUtc.Ticks)
                return cached;
            string digest;
            using (var stream = File.OpenRead(bundle))
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            if (!string.Equals(digest, reference.BundleSha256, StringComparison.Ordinal))
                throw new InvalidOperationException("modeldata SHA256 changed. Re-export the authored skeleton; binding is disabled.");
            cached = reference; cachedPath = bundle;
            cachedLength = info.Length; cachedWriteTime = info.LastWriteTimeUtc.Ticks;
            return reference;
        }

        public static void Validate(SourceRigReference reference)
        {
            if (reference == null || reference.SchemaVersion != 1 || reference.Bones == null || reference.Bones.Length != 22 ||
                reference.BundleRelativePath != "SummerInHeat_Data/Data/modeldata" ||
                reference.AssetPath != "assets/data_assetbundle/model/chbase/dummybone.prefab" || reference.PoseRoot != "HS_kiten" ||
                reference.BundleSha256 == null || reference.BundleSha256.Length != 64)
                throw new InvalidOperationException("Invalid authored source skeleton schema.");
            if (reference.Bones.Any(x => x == null || x.Position == null || x.Position.Length != 3 ||
                x.Rotation == null || x.Rotation.Length != 4 || x.Scale == null || x.Scale.Length != 3))
                throw new InvalidOperationException("Invalid authored source skeleton values.");
            foreach (var joint in RigDefinition.Joints)
            {
                var matching = reference.Bones.Where(x => x.Model == joint.Model && x.Game == joint.Game).ToArray();
                if (matching.Length != 1 || string.IsNullOrEmpty(matching[0].Path))
                    throw new InvalidOperationException("Missing or ambiguous authored source bone " + joint.Model);
            }
            if (reference.Fingers == null || reference.Fingers.Length != HandRig.SegmentCount ||
                reference.Fingers.Any(x => x == null || string.IsNullOrEmpty(x.Path) || x.Position == null || x.Position.Length != 3 ||
                    x.Rotation == null || x.Rotation.Length != 4 || x.Scale == null || x.Scale.Length != 3) ||
                reference.Fingers.Select(x => x.Model).Distinct(StringComparer.Ordinal).Count() != HandRig.SegmentCount)
                throw new InvalidOperationException("Invalid authored finger reference.");
        }
    }
}

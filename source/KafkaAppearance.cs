using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ModelInjector
{
    // Own only newly allocated resources and imported renderers. Never touch
    // native materials, clothing state, skeletons, or saved character data.
    internal sealed class KafkaAppearance : IDisposable
    {
        readonly ModelProfile profile;
        readonly string directory;
        readonly Action<string> log;
        readonly List<UnityEngine.Object> allocations = new List<UnityEngine.Object>();
        readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        readonly Dictionary<string, Material> materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        readonly Dictionary<string, SkinnedMeshRenderer> meshes = new Dictionary<string, SkinnedMeshRenderer>(StringComparer.Ordinal);
        CustomDataInputCustomManager native;
        int lastTops = int.MinValue;
        bool lastGlass, loggedMissing;

        public KafkaAppearance(ModelProfile profile, string gameRoot, Action<string> log)
        { this.profile = profile; directory = Path.Combine(gameRoot, profile.AssetDirectory); this.log = log; }

        public void Prepare(IEnumerable<SkinnedMeshRenderer> imported)
        {
            foreach (var renderer in imported)
            {
                string name = renderer.gameObject.name;
                string[] expected;
                if (!profile.MeshMaterials.TryGetValue(name, out expected) || meshes.ContainsKey(name))
                    throw new InvalidOperationException("Unexpected/duplicate Kafka mesh: " + name);
                meshes.Add(name, renderer);
                if (profile.HiddenMeshes.Contains(name)) { renderer.enabled = false; continue; }
                var actual = renderer.sharedMaterials;
                if (!renderer.sharedMesh || actual.Length != expected.Length || renderer.sharedMesh.subMeshCount != expected.Length)
                    throw new InvalidOperationException("Kafka material slot count mismatch: " + name);
                var replacement = new Material[actual.Length];
                var doubleSided = new bool[actual.Length];
                for (int i = 0; i < actual.Length; i++)
                {
                    string materialName = actual[i] ? actual[i].name.Replace(" (Instance)", "") : "";
                    if (!expected.Contains(materialName))
                        throw new InvalidOperationException("Unknown Kafka material on " + name + ": " + materialName);
                    replacement[i] = ReadMaterial(materialName, out doubleSided[i]);
                }
                renderer.sharedMaterials = replacement;
                if (doubleSided.Any(x => x))
                {
                    var clone = UnityEngine.Object.Instantiate(renderer.sharedMesh);
                    allocations.Add(clone);
                    clone.name = renderer.sharedMesh.name + ".two-sided";
                    for (int i = 0; i < clone.subMeshCount; i++)
                    {
                        if (!doubleSided[i]) continue;
                        var front = clone.GetTriangles(i);
                        var both = new int[front.Length * 2];
                        Array.Copy(front, both, front.Length);
                        for (int j = 0; j < front.Length; j += 3)
                        { both[front.Length+j] = front[j]; both[front.Length+j+1] = front[j+2]; both[front.Length+j+2] = front[j+1]; }
                        clone.SetTriangles(both, i);
                    }
                    renderer.sharedMesh = clone;
                }
                renderer.enabled = true;
            }
            if (meshes.Count != profile.MeshMaterials.Count || profile.CoverageMeshes.Any(x => !meshes.ContainsKey(x)))
                throw new InvalidOperationException("Kafka mesh inventory is incomplete.");
            log("Kafka appearance ready: " + meshes.Count + " meshes; coat/glasses supported; mixed coverage meshes always visible; props and source-only hair shadow hidden.");
        }

        Material ReadMaterial(string name, out bool doubleSided)
        {
            var data = JObject.Parse(File.ReadAllText(ModelProfile.Within(directory, "Materials/" + name + ".json")));
            var saved = data["m_SavedProperties"];
            doubleSided = (float?)saved["m_Floats"]["_Cull"] == 0;
            Material existing;
            if (materials.TryGetValue(name, out existing)) return existing;
            string texName = (string)saved["m_TexEnvs"]["_MainTex"]["m_Texture"]["Name"];
            if (string.IsNullOrEmpty(texName)) throw new InvalidOperationException("Missing diffuse texture for " + name);
            Texture2D texture;
            if (!textures.TryGetValue(texName, out texture))
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { name = "ModelInjector." + texName };
                allocations.Add(texture);
                if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(ModelProfile.Within(directory, "Textures/" + texName + ".png")), true))
                    throw new InvalidOperationException("Cannot decode texture " + texName);
                texture.wrapMode = TextureWrapMode.Repeat;
                textures.Add(texName, texture);
            }
            bool transparent = name == "MAT_Kafka_Glass_T_UI";
            var shader = Shader.Find(transparent ? "Unlit/Transparent" : "Unlit/Texture");
            if (!shader || !shader.isSupported)
                shader = Shader.Find(transparent ? "Legacy Shaders/Unlit/Transparent" : "Legacy Shaders/Unlit/Texture");
            bool standard = !shader || !shader.isSupported;
            if (standard) shader = Shader.Find("Standard");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("No supported Kafka texture shader.");
            var material = new Material(shader) { name = "ModelInjector." + name, mainTexture = texture };
            allocations.Add(material);
            if (standard)
            {
                material.color = Color.gray;
                material.SetFloat("_Metallic", 0); material.SetFloat("_Glossiness", 0);
                material.SetTexture("_EmissionMap", null); material.SetColor("_EmissionColor", Color.black);
                material.DisableKeyword("_EMISSION");
                if (transparent)
                {
                    material.SetFloat("_Mode", 3); material.SetInt("_SrcBlend", 1); material.SetInt("_DstBlend", 10);
                    material.SetInt("_ZWrite", 0); material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                    material.renderQueue = 3000;
                }
            }
            var uv = saved["m_TexEnvs"]["_MainTex"];
            material.mainTextureScale = new Vector2((float)uv["m_Scale"]["X"], (float)uv["m_Scale"]["Y"]);
            material.mainTextureOffset = new Vector2((float)uv["m_Offset"]["X"], (float)uv["m_Offset"]["Y"]);
            materials.Add(name, material);
            bool unlit = shader.name.StartsWith("Unlit/", StringComparison.Ordinal) || shader.name.StartsWith("Legacy Shaders/Unlit/", StringComparison.Ordinal);
            log("Kafka material " + name + " -> " + texName + "; shader=" + shader.name + "; albedoScale=" + (standard ? "0.5" : "1.0") + "; emission=" + (standard || unlit ? "off" : "shader-default") + "; twoSided=" + doubleSided);
            return material;
        }

        public void Attach(Transform characterRoot)
        {
            native = null; lastTops = int.MinValue; loggedMissing = false;
            var found = characterRoot.GetComponentsInChildren<CustomDataInputCustomManager>(true);
            if (found.Length == 1)
            { native = found[0]; log("Native clothing manager: " + InjectorPluginV14.RelativePath(native.transform, characterRoot)); }
            else log("Native clothing manager unavailable/ambiguous under bound character; full Kafka outfit retained. Count=" + found.Length);
            Sync();
        }

        public void Detach() { native = null; lastTops = int.MinValue; }

        public void Sync()
        {
            bool coat = true, glass = true;
            if (native)
            {
                coat = ModelProfile.CoatVisible(native.CosTopsStatus); glass = native.Glass;
                if (lastTops != native.CosTopsStatus || lastGlass != glass)
                {
                    lastTops = native.CosTopsStatus; lastGlass = glass;
                    log("CLOTHING tops=" + lastTops + " -> coat=" + coat + "; glasses=" + glass + "; mixed coverage retained");
                }
            }
            else if (!loggedMissing) { loggedMissing = true; log("CLOTHING no native state: full outfit fallback."); }
            foreach (var item in meshes)
                if (item.Value)
                    item.Value.enabled = profile.MeshVisible(item.Key, native ? native.CosTopsStatus : 0, glass);
        }

        public string Describe()
        { return native ? "native tops=" + native.CosTopsStatus + " Glass=" + native.Glass + " coat=" + ModelProfile.CoatVisible(native.CosTopsStatus) : "native manager unavailable; full outfit"; }

        public void Dispose()
        {
            native = null;
            foreach (var allocation in allocations) if (allocation) UnityEngine.Object.Destroy(allocation);
            allocations.Clear(); textures.Clear(); materials.Clear(); meshes.Clear();
        }
    }
}

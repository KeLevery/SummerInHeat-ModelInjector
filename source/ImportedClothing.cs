using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ModelInjector
{
    internal sealed class ImportedClothing
    {
        readonly Action<string> log;
        readonly Dictionary<SkinnedMeshRenderer, bool> tops, bottom;
        CustomDataInputCustomManager native;
        int lastTops = int.MinValue, lastBottom = int.MinValue;

        public ImportedClothing(ModelProfile profile, IEnumerable<SkinnedMeshRenderer> imported, Action<string> log)
        {
            this.log = log;
            var byName = imported.ToLookup(x => x.name, StringComparer.Ordinal);
            foreach (string name in profile.CoverageMeshes)
                if (byName[name].Count() != 1) throw new InvalidOperationException("Coverage mesh unavailable: " + name);
            tops = Capture(profile.TopsAccessories, byName);
            bottom = Capture(profile.BottomAccessories, byName);
            log("OUTFIT ready model=" + profile.Name + " topsAccessories=" + string.Join(",", tops.Keys.Select(x => x.name).ToArray()) +
                " bottomAccessories=" + string.Join(",", bottom.Keys.Select(x => x.name).ToArray()) + " main outfit fixed by asset");
        }

        static Dictionary<SkinnedMeshRenderer, bool> Capture(string[] names, ILookup<string, SkinnedMeshRenderer> imported)
        {
            var result = new Dictionary<SkinnedMeshRenderer, bool>();
            foreach (string name in names ?? new string[0])
            {
                var mesh = imported[name].SingleOrDefault();
                if (!mesh || !mesh.sharedMesh) throw new InvalidOperationException("Independent clothing mesh unavailable: " + name);
                result.Add(mesh, mesh.enabled);
            }
            return result;
        }

        public void Attach(Transform characterRoot)
        {
            var found = characterRoot.GetComponentsInChildren<CustomDataInputCustomManager>(true);
            native = found.Length == 1 ? found[0] : null;
            lastTops = lastBottom = int.MinValue;
            Sync();
        }

        public void Refresh(Transform characterRoot)
        { if (!native) Attach(characterRoot); }

        public void Detach()
        {
            native = null;
            lastTops = lastBottom = int.MinValue;
            Apply(tops, 0); Apply(bottom, 0);
        }

        public void Sync()
        {
            // The game's full-hide state is 1; 2 uses a separate partial outfit
            // variant. The GLB only has one shape, so retain it at 2 or unknown.
            int top = native ? native.CosTopsStatus : 0, low = native ? native.CosBottomStatus : 0;
            if (lastTops == top && lastBottom == low) return;
            Apply(tops, top); Apply(bottom, low);
            lastTops = top; lastBottom = low;
            if (native) log("OUTFIT " + Describe());
        }

        static void Apply(Dictionary<SkinnedMeshRenderer, bool> group, int state)
        {
            foreach (var item in group)
                if (item.Key) item.Key.enabled = item.Value && ModelProfile.CoatVisible(state);
        }

        public string Describe()
        {
            return native ? "tops=" + lastTops + " bottom=" + lastBottom + " topsAccessoriesVisible=" + tops.Keys.Count(x => x && x.enabled) +
                " bottomAccessoriesVisible=" + bottom.Keys.Count(x => x && x.enabled) + "; main outfit fixed by asset" : "native clothing manager unavailable";
        }
    }
}

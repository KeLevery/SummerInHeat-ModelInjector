using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ModelInjector
{
    // Reads native state; writes only the imported renderers owned by this load.
    internal sealed class ExpressionBridge : IDisposable
    {
        sealed class Target
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Mesh;
            public int Index;
            public float Initial, End, Value;
            public readonly List<KeyValuePair<string, float>> Inputs = new List<KeyValuePair<string, float>>();
        }
        sealed class Source
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Mesh;
            public int Index;
            public ExpressionSource Rule;
        }
        readonly ExpressionMapping mapping;
        readonly Action<string> log;
        readonly List<Target> targets = new List<Target>();
        readonly List<Source> sources = new List<Source>();
        readonly Dictionary<string, float> values = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly HashSet<string> warnings = new HashSet<string>();
        readonly string model;
        Transform root, mouthRoot, upper, lower, left, right;
        Animator animator;
        bool paku, stopped, sourcesInitialized;
        SkinnedMeshRenderer face, brow;
        Mesh faceMesh, browMesh;
        long samples;
        public ExpressionBridge(string model, IEnumerable<SkinnedMeshRenderer> renderers, Action<string> log)
        {
            this.model = model; this.log = log;
            mapping = ExpressionMapping.Load();
            Dictionary<string, ExpressionTarget[]> outputs;
            if (!mapping.Models.TryGetValue(model, out outputs)) return;
            var meshes = renderers.ToArray();
            foreach (var control in outputs)
                foreach (var bind in control.Value)
                {
                    var found = meshes.Where(x => x && x.gameObject.name == bind.Mesh).ToArray();
                    if (found.Length != 1 || !found[0].sharedMesh)
                    { Warn("Missing/ambiguous target renderer " + bind.Mesh); continue; }
                    var renderer = found[0]; var mesh = renderer.sharedMesh;
                    int index = mesh.GetBlendShapeIndex(bind.Shape);
                    // TriLib may prefix FBX channel names with the deformer name.
                    if (index < 0 && model == "Kafka")
                    {
                        var matches = Enumerable.Range(0, mesh.blendShapeCount).Where(i =>
                            mesh.GetBlendShapeName(i).EndsWith("." + bind.Shape, StringComparison.Ordinal)).ToArray();
                        if (matches.Length == 1) index = matches[0];
                    }
                    if (mesh.blendShapeCount != bind.Count || index < 0 || (bind.Index >= 0 && index != bind.Index))
                    { Warn("Target inventory mismatch " + bind.Mesh + "/" + bind.Shape + " expected=" + bind.Count + " actual=" + mesh.blendShapeCount); continue; }
                    int frames = mesh.GetBlendShapeFrameCount(index);
                    float end = frames > 0 ? mesh.GetBlendShapeFrameWeight(index, frames-1) : 0;
                    if (!ExpressionMapping.Finite(end) || end <= 0) { Warn("Invalid morph endpoint " + bind.Shape); continue; }
                    var target = targets.FirstOrDefault(t => t.Renderer == renderer && t.Index == index);
                    if (target == null)
                    {
                        target = new Target { Renderer = renderer, Mesh = mesh, Index = index, End = end, Initial = renderer.GetBlendShapeWeight(index) };
                        targets.Add(target);
                    }
                    target.Inputs.Add(new KeyValuePair<string, float>(control.Key, bind.Scale));
                }
            log("EXPRESSION prepared model=" + model + " controlledTargets=" + targets.Count + " (cross-model approximation)");
        }

        void Warn(string reason) { if (warnings.Add(reason)) log("EXPRESSION " + model + ": " + reason); }

        public void Attach(Transform character)
        {
            Detach(); root = character; stopped = false;
            var bones = character.GetComponentsInChildren<Transform>(true);
            mouthRoot = Unique(bones, "HS_mouth00");
            upper = Unique(bones, "HS_mouth01"); lower = Unique(bones, "HS_mouth20");
            left = Unique(bones, "HS_mouth11"); right = Unique(bones, "HS_mouth29");
            if (!mouthRoot || !upper || !lower || !left || !right) Warn("Native mouth anchors unavailable; mouth mapping disabled");
            var baseRoot = character.Find("CHbase");
            animator = baseRoot ? baseRoot.GetComponent<Animator>() : null;
            paku = animator && animator.parameters.Any(x => x.name == "Paku" && x.type == AnimatorControllerParameterType.Float);
        }

        static Transform Unique(Transform[] bones, string name)
        { var found = bones.Where(t => t.name == name).ToArray(); return found.Length == 1 ? found[0] : null; }

        // The injector supplies only renderers proven to belong to this rig.
        // Disabled renderers still carry Animator BlendShape values.
        public void Refresh(IEnumerable<Renderer> nativeRenderers)
        {
            if (!root || stopped) return;
            var native = nativeRenderers.OfType<SkinnedMeshRenderer>().Where(r => r && r.sharedMesh && r.gameObject.activeInHierarchy).ToArray();
            var faces = native.Where(r => Regex.IsMatch(r.sharedMesh.name, @"^FC\d\d(?:\s|$|\.)") && r.sharedMesh.GetBlendShapeIndex("閉じ01") >= 0).ToArray();
            var brows = native.Where(r => r.sharedMesh.name.Contains("_mayu") && r.sharedMesh.GetBlendShapeIndex("Cus怒り") >= 0).ToArray();
            var nextFace = faces.Length == 1 ? faces[0] : null;
            var nextBrow = brows.Length == 1 ? brows[0] : null;
            if (sourcesInitialized && nextFace == face && nextBrow == brow && (!face || face.sharedMesh == faceMesh) && (!brow || brow.sharedMesh == browMesh)) return;
            sourcesInitialized = true;
            sources.Clear(); face = nextFace; brow = nextBrow;
            faceMesh = face ? face.sharedMesh : null; browMesh = brow ? brow.sharedMesh : null;
            foreach (var rule in mapping.Sources)
            {
                var renderer = rule.Part == "Face" ? face : brow;
                if (!renderer) continue;
                int index = renderer.sharedMesh.GetBlendShapeIndex(rule.Shape);
                if (index >= 0) sources.Add(new Source { Renderer = renderer, Mesh = renderer.sharedMesh, Index = index, Rule = rule });
            }
            if (!face) Warn("Native face unavailable/ambiguous; eyes stay neutral until a unique face is found");
            if (!brow) Warn("Native brow unavailable/ambiguous; brows stay neutral until a unique brow is found");
            log("EXPRESSION source face=" + (face ? face.name : "missing") + " brow=" + (brow ? brow.name : "missing") + " channels=" + sources.Count + " Paku=" + paku);
        }

        public void Sync()
        {
            if (!root || !root.gameObject.activeInHierarchy || stopped) { Reset(); return; }
            try
            {
                values.Clear();
                foreach (var source in sources)
                    if (source.Renderer && source.Renderer.gameObject.activeInHierarchy && source.Renderer.sharedMesh == source.Mesh)
                        ExpressionMapping.Max(values, source.Rule.Control, source.Renderer.GetBlendShapeWeight(source.Index) / 100f * source.Rule.Scale);
                if (mouthRoot && upper && lower && left && right)
                {
                    var u = mouthRoot.InverseTransformPoint(upper.position); var d = mouthRoot.InverseTransformPoint(lower.position);
                    var l = mouthRoot.InverseTransformPoint(left.position); var r = mouthRoot.InverseTransformPoint(right.position);
                    mapping.Mouth(values, Math.Abs(r.x-l.x), Math.Abs(u.z-d.z), (l.z+r.z-u.z-d.z)*0.5f,
                        paku && animator ? animator.GetFloat("Paku") : 0);
                }
                ExpressionMapping.Normalize(values);
                foreach (var target in targets)
                {
                    if (!target.Renderer || target.Renderer.sharedMesh != target.Mesh) { Warn("Target mesh was replaced; affected target disabled"); continue; }
                    float value = 0;
                    foreach (var input in target.Inputs) value += ExpressionMapping.Get(values, input.Key) * input.Value;
                    target.Value = ExpressionMapping.Unit(value) * target.End;
                    target.Renderer.SetBlendShapeWeight(target.Index, target.Value);
                }
                samples++;
            }
            catch (Exception error)
            {
                Reset(); stopped = true;
                Warn("Bridge stopped; body binding retained. " + error.Message);
            }
        }

        void Reset()
        {
            foreach (var target in targets)
                if (target.Renderer && target.Renderer.sharedMesh == target.Mesh)
                    target.Renderer.SetBlendShapeWeight(target.Index, target.Initial);
        }
        public void Dump()
        {
            log("EXPRESSION model=" + model + " samples=" + samples + " sources=" + sources.Count + " targets=" + targets.Count + " stopped=" + stopped);
            log("EXPRESSION controls " + string.Join(" ", values.Where(x => x.Value > .001f).Select(x => x.Key + "=" + x.Value.ToString("F3")).ToArray()));
            foreach (var target in targets)
                if (target.Renderer) log("EXPRESSION target " + target.Renderer.name + "/" + target.Mesh.GetBlendShapeName(target.Index) + "=" + target.Value.ToString("F2") + " endpoint=" + target.End);
            foreach (string warning in warnings) log("EXPRESSION limitation " + warning);
        }
        public void Detach()
        {
            Reset(); values.Clear(); sources.Clear(); root = mouthRoot = upper = lower = left = right = null;
            face = brow = null; faceMesh = browMesh = null; animator = null; paku = false; sourcesInitialized = false;
        }
        public void Dispose() { Detach(); targets.Clear(); }
    }
}

// Paste this class into RuntimeUnityEditor REPL, then run:
// ExpressionRuntimeCheck.Run(mi);
// mi is the active ModelInjector.InjectorPluginV14 component.
// Direct source injection checks the bridge, not Animator playback or keyboard input.
public static class ExpressionRuntimeCheck
{
    static System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    static object Get(object o, string name) { return o.GetType().GetField(name, F).GetValue(o); }
    static void Call(object o, string name) { o.GetType().GetMethod(name, F).Invoke(o, null); }
    static int checks;
    static void Check(bool ok, string message) { checks++; if (!ok) throw new System.Exception("EXPRESSION_QA FAIL " + message); }
    public static void Run(UnityEngine.MonoBehaviour p)
    {
        checks = 0;
        Check(Get(p, "phase").ToString() == "Active", "active body");
        var bridge = Get(p, "expressions");
        Check(bridge != null, "bridge exists");
        var targets = (System.Collections.IList)Get(bridge, "targets");
        var sources = (System.Collections.IList)Get(bridge, "sources");
        string model = Get(bridge, "model").ToString();
        Check(targets.Count > 0 && sources.Count > 0, "nonempty actual target and source inventories");
        Check(Get(bridge, "face") != null && Get(bridge, "brow") != null, "unique native face and brow");
        Check(Get(bridge, "mouthRoot") != null && (bool)Get(bridge, "paku"), "mouth anchors and native Paku");
        var snapshots = new System.Collections.Generic.Dictionary<UnityEngine.SkinnedMeshRenderer, float[]>();
        foreach (var source in sources)
        {
            var r = (UnityEngine.SkinnedMeshRenderer)Get(source, "Renderer");
            if (!snapshots.ContainsKey(r))
            {
                var weights = new float[r.sharedMesh.blendShapeCount];
                for (int i = 0; i < weights.Length; i++) weights[i] = r.GetBlendShapeWeight(i);
                snapshots.Add(r, weights);
            }
        }
        try
        {
            foreach (string control in new[] { "BlinkL", "BlinkR", "Squint", "AngryEye", "SadEye", "WideEye", "BrowAngryL", "BrowSadR", "BrowUpL" })
            {
                foreach (var item in snapshots) for (int i = 0; i < item.Value.Length; i++) item.Key.SetBlendShapeWeight(i, 0);
                object selected = null;
                foreach (var source in sources)
                {
                    var rule = Get(source, "Rule");
                    if ((string)Get(rule, "Control") != control) continue;
                    if (control == "BlinkL" && (string)Get(rule, "Shape") != "ウィンクAL") continue;
                    if (control == "BlinkR" && (string)Get(rule, "Shape") != "ウィンクAR") continue;
                    selected = source; break;
                }
                Check(selected != null, "native source for " + control);
                var sr = (UnityEngine.SkinnedMeshRenderer)Get(selected, "Renderer");
                int si = (int)Get(selected, "Index");
                sr.SetBlendShapeWeight(si, 100);
                Call(bridge, "Sync");
                var values = (System.Collections.Generic.Dictionary<string, float>)Get(bridge, "values");
                Check(values.ContainsKey(control) && values[control] > 0.1f, "native source sampled " + control);
                if (control == "BlinkL") Check(!values.ContainsKey("BlinkR") || values["BlinkR"] == 0, "left wink independent");
                if (control == "BlinkR") Check(!values.ContainsKey("BlinkL") || values["BlinkL"] == 0, "right wink independent");
                Check(sr.GetBlendShapeWeight(si) == 100, "source is read-only " + control);
                int affected = 0;
                foreach (var target in targets)
                {
                    var r = (UnityEngine.SkinnedMeshRenderer)Get(target, "Renderer");
                    int i = (int)Get(target, "Index");
                    float end = (float)Get(target, "End");
                    float actual = r.GetBlendShapeWeight(i);
                    Check(end > 0 && !float.IsNaN(actual) && actual >= 0 && actual <= end + 0.0001f, "finite imported morph weight");
                    float expected = 0;
                    foreach (var input in (System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, float>>)Get(target, "Inputs"))
                    {
                        float v;
                        if (values.TryGetValue(input.Key, out v)) expected += v * input.Value;
                        if (input.Key == control && actual > 0) affected++;
                    }
                    expected = System.Math.Max(0, System.Math.Min(1, expected)) * end;
                    Check(System.Math.Abs(expected - actual) < 0.001f, "actual imported target agrees " + control);
                }
                Check(affected > 0, "target responds to " + control);
                p.SendMessage("Log", "EXPRESSION_QA " + model + " source=" + sr.name + "/" + sr.sharedMesh.GetBlendShapeName(si) + " control=" + control + " affected=" + affected);
            }
            var animator = (UnityEngine.Animator)Get(bridge, "animator");
            float originalPaku = animator.GetFloat("Paku");
            try
            {
                animator.SetFloat("Paku", 0.8f);
                Call(bridge, "Sync");
                var values = (System.Collections.Generic.Dictionary<string, float>)Get(bridge, "values");
                float opening = 0;
                foreach (string vowel in new[] { "A", "I", "O" }) if (values.ContainsKey(vowel)) opening += values[vowel];
                Check(opening >= 0.59f, "actual Animator Paku drives mouth controls");
            }
            finally { animator.SetFloat("Paku", originalPaku); }
        }
        finally
        {
            foreach (var item in snapshots) if (item.Key)
                for (int i = 0; i < item.Value.Length; i++) item.Key.SetBlendShapeWeight(i, item.Value[i]);
            Call(bridge, "Sync");
        }
        Call(p, "Dump");
        p.SendMessage("Log", "EXPRESSION_QA PASS model=" + model + " assertions=" + checks + " sources=" + sources.Count + " targets=" + targets.Count + "; direct native weights/Paku, not Animator playback");
    }
}

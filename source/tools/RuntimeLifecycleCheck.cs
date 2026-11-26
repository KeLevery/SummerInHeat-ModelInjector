// Evaluate this class in Runtime Unity Editor's C# REPL, then run:
// mi.StartCoroutine(ModelLifecycleCheck.Run(mi));
// Uses the same Begin/Stop paths as F7/F8. Does not certify keyboard input.
public static class ModelLifecycleCheck
{
    static System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
    static object Get(UnityEngine.MonoBehaviour p, string name) { return p.GetType().GetField(name, Flags).GetValue(p); }
    static void Check(bool pass, string message) { if (!pass) throw new System.Exception("MODEL_LIFECYCLE_QA FAIL " + message); }
    static int Owned()
    {
        int count = 0;
        foreach (var go in UnityEngine.Resources.FindObjectsOfTypeAll<UnityEngine.GameObject>())
            if (go.name == "ModelInjector.Soldier.Owned" && go.scene.IsValid()) count++;
        return count;
    }
    static System.Collections.Generic.Dictionary<UnityEngine.Object, object> Snapshot(object source)
    {
        var result = new System.Collections.Generic.Dictionary<UnityEngine.Object, object>();
        foreach (System.Collections.DictionaryEntry item in (System.Collections.IDictionary)source)
            result.Add((UnityEngine.Object)item.Key, item.Value);
        return result;
    }
    public static System.Collections.IEnumerator Run(UnityEngine.MonoBehaviour p)
    {
        float baseline = (float)Get(p, "scale");
        for (int cycle = 1; cycle <= 10; cycle++)
        {
            Check(Get(p, "phase").ToString() == "Active", "initial phase");
            var renderers = Snapshot(Get(p, "rendererStates"));
            var animators = Snapshot(Get(p, "animatorStates"));
            var animations = Snapshot(Get(p, "animationStates"));
            var phaseType = p.GetType().GetNestedType("Phase", System.Reflection.BindingFlags.NonPublic);
            p.GetType().GetMethod("Stop", Flags).Invoke(p, new object[] { System.Enum.Parse(phaseType, "Off"), "Lifecycle QA restore" });
            yield return new UnityEngine.WaitForSeconds(0.2f);
            int disabled = 0;
            foreach (var item in renderers)
            {
                Check(item.Key != null && ((UnityEngine.Renderer)item.Key).enabled == (bool)item.Value, "renderer state");
                if (!(bool)item.Value) disabled++;
            }
            foreach (var item in animators)
                Check(item.Key != null && ((UnityEngine.Animator)item.Key).cullingMode.Equals(item.Value), "animator culling");
            foreach (var item in animations)
                Check(item.Key != null && ((UnityEngine.Animation)item.Key).cullingType.Equals(item.Value), "animation culling");
            Check(Get(p, "phase").ToString() == "Off" && Owned() == 0, "owned object cleanup");
            p.SendMessage("Begin");
            float deadline = UnityEngine.Time.realtimeSinceStartup + 60;
            while (Get(p, "phase").ToString() != "Active" && UnityEngine.Time.realtimeSinceStartup < deadline)
            {
                Check(Get(p, "phase").ToString() != "Failed", "reload failed");
                yield return null;
            }
            yield return new UnityEngine.WaitForSeconds(0.4f);
            Check(Get(p, "phase").ToString() == "Active" && Owned() == 1, "single active model");
            var root = (UnityEngine.GameObject)Get(p, "ownedRoot");
            Check(root.GetComponentsInChildren<UnityEngine.SkinnedMeshRenderer>(true).Length == 2, "two skinned meshes");
            foreach (var animator in root.GetComponentsInChildren<UnityEngine.Animator>(true)) Check(!animator.enabled, "model Animator disabled");
            foreach (var animation in root.GetComponentsInChildren<UnityEngine.Animation>(true)) Check(!animation.enabled, "model Animation disabled");
            Check(System.Math.Abs((float)Get(p, "scale") - baseline) < 0.000001f, "scale drift");
            Check((float)Get(p, "hipError") < 0.000001f && (int)Get(p, "degenerateFrames") == 0, "pose health");
            UnityEngine.Debug.Log("MODEL_LIFECYCLE_QA PASS cycle=" + cycle + " restored=" + renderers.Count + " keptDisabled=" + disabled + " owned=1 meshes=2 scale=" + baseline.ToString("F6"));
        }
        p.SendMessage("Dump");
        UnityEngine.Debug.Log("MODEL_LIFECYCLE_QA COMPLETE 10/10; Begin/Stop direct invocation, keyboard input not certified.");
    }
}

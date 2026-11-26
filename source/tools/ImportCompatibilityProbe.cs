// Temporary in-memory diagnostic for an already running 14.4.0 session.
// Evaluate in RuntimeUnityEditor REPL, then ImportCompatibilityProbe.Install().
// It applies the 14.4.1 loader option only to this plugin's owned loads.
// Restart discards it. No game assembly is written.
public static class ImportCompatibilityProbe
{
    static HarmonyLib.Harmony patch;
    public static void Prefix(object[] __args)
    {
        var owner = __args[5] as UnityEngine.GameObject;
        var options = __args[6] as TriLibCore.AssetLoaderOptions;
        if (owner && owner.name.StartsWith("ModelInjector.") && owner.name.EndsWith(".Owned") && options != null && !options.MergeVertices)
        {
            options.MergeVertices = true;
            UnityEngine.Debug.Log("IMPORT_COMPAT_PROBE MergeVertices=true owner=" + owner.name);
        }
    }
    public static void Install()
    {
        if (patch != null) return;
        patch = new HarmonyLib.Harmony("local.modelinjector.import-compatibility-probe");
        var method = HarmonyLib.AccessTools.Method(typeof(TriLibCore.AssetLoader), "LoadModelFromFile");
        patch.Patch(method, prefix: new HarmonyLib.HarmonyMethod(typeof(ImportCompatibilityProbe).GetMethod("Prefix")));
        UnityEngine.Debug.Log("IMPORT_COMPAT_PROBE installed; transient 14.4.1 option, current DLL remains 14.4.0");
    }
    public static void Remove()
    {
        if (patch != null) patch.UnpatchSelf();
        patch = null;
    }
}

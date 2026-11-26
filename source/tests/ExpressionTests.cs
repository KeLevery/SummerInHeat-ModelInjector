using System;
using System.Collections.Generic;
using System.Linq;
using ModelInjector;

static class ExpressionTests
{
    static int checks;
    static void Check(bool ok, string reason) { checks++; if (!ok) throw new Exception(reason); }
    static void Main()
    {
        var mapping = ExpressionMapping.Load();
        foreach (var model in mapping.Models)
        {
            Check(new[] { "BlinkL", "BlinkR", "Smile", "Frown", "A", "I", "U", "E", "O", "BrowAngryL", "BrowSadR" }.All(model.Value.ContainsKey), "Common controls: " + model.Key);
            Check(model.Value["BlinkL"].All(l => model.Value["BlinkR"].All(r => l.Mesh != r.Mesh || l.Shape != r.Shape)), "Independent eyes: " + model.Key);
        }
        Check(!mapping.Models.ContainsKey("Soldier"), "Soldier is not modified");
        var values = new Dictionary<string,float>();
        mapping.Mouth(values, mapping.NeutralMouth[0], mapping.NeutralMouth[0]*mapping.NeutralMouth[1], mapping.NeutralMouth[0]*mapping.NeutralMouth[2], 0);
        Check(values.Values.All(x => Math.Abs(x) < 1e-5), "Authored neutral mouth returns neutral weights");
        mapping.Mouth(values, .015f, .035f, 0, 1);
        ExpressionMapping.Normalize(values);
        Check(ExpressionMapping.Get(values,"A") > .5f, "Open native lips open target jaw");
        mapping.Mouth(values, mapping.NeutralMouth[0], mapping.NeutralMouth[0]*mapping.NeutralMouth[1], mapping.NeutralMouth[0]*mapping.NeutralMouth[2], .8f);
        Check(ExpressionMapping.Get(values,"A") >= .59f, "Original Paku drives speech even with a closed static pose");
        values["BlinkL"] = 1; values["BlinkR"] = 0; values["WideEye"] = 1; values["Squint"] = 1;
        ExpressionMapping.Normalize(values);
        Check(values["BlinkR"] == 0 && values["BlinkL"] == 1 && values["WideEye"] == 0, "Left wink does not close right eye; closure suppresses widening");
        values["Smile"] = .8f; values["Frown"] = .3f;
        ExpressionMapping.Normalize(values);
        Check(values["Smile"] == .5f && values["Frown"] == 0, "Conflicting mouth corners cancel");
        foreach(float x in new[] { -100f, 0, .25f, 1, 100, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Check(ExpressionMapping.Finite(ExpressionMapping.Unit(x)) && ExpressionMapping.Unit(x) >= 0 && ExpressionMapping.Unit(x) <= 1, "Non-finite/out-of-range input bounded");
            values.Clear(); foreach (string v in new[] { "A","I","U","E","O" }) values[v] = x;
            ExpressionMapping.Normalize(values);
            Check(new[] { "A","I","U","E","O" }.Sum(v=>ExpressionMapping.Get(values,v)) <= 1.00001f, "Exclusive mouth budget");
        }
        var random = new Random(42);
        for (int i=0;i<500;i++)
        {
            values.Clear();
            mapping.Mouth(values, .004f+(float)random.NextDouble()*.04f, (float)random.NextDouble()*.05f, -.02f+(float)random.NextDouble()*.04f, (float)random.NextDouble());
            ExpressionMapping.Normalize(values);
            Check(values.Values.All(x=>ExpressionMapping.Finite(x) && x>=0 && x<=1), "Geometric sweep stays bounded");
        }
        mapping.Models["Kafka"]["A"][0].Index = 999;
        bool refused=false; try { mapping.Validate(); } catch(InvalidOperationException) { refused=true; }
        Check(refused, "Invalid target index rejected before binding");
        Console.WriteLine("PASS: " + checks + " expression assertions; no Unity runtime claims.");
    }
}

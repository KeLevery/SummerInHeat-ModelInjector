using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace ModelInjector
{
    public sealed class ExpressionTarget
    {
        public string Mesh, Shape;
        public int Index, Count;
        public float Scale;
    }

    public sealed class ExpressionSource
    {
        public string Part, Shape, Control;
        public float Scale;
    }

    public sealed class ExpressionMapping
    {
        public Dictionary<string, Dictionary<string, ExpressionTarget[]>> Models;
        public ExpressionSource[] Sources;
        public float[] NeutralMouth;
        public string Evidence;

        public static ExpressionMapping Load()
        {
            using (var stream = typeof(ExpressionMapping).Assembly.GetManifestResourceStream("ModelInjector.expression-profiles.json"))
            {
                if (stream == null) throw new InvalidOperationException("Expression profile is missing.");
                using (var reader = new StreamReader(stream))
                {
                    var value = JsonConvert.DeserializeObject<ExpressionMapping>(reader.ReadToEnd());
                    value.Validate();
                    return value;
                }
            }
        }

        public void Validate()
        {
            if (Models == null || Sources == null || NeutralMouth == null || NeutralMouth.Length != 3 ||
                !Finite(NeutralMouth[0]) || NeutralMouth[0] <= 0 || NeutralMouth.Any(x => !Finite(x)))
                throw new InvalidOperationException("Invalid expression profile.");
            foreach (var name in new[] { "Kafka", "Hikari", "Mutsuki" })
            {
                if (!Models.ContainsKey(name)) throw new InvalidOperationException("Missing expression model: " + name);
                foreach (var entry in Models[name])
                    if (string.IsNullOrEmpty(entry.Key) || entry.Value == null || entry.Value.Length == 0 || entry.Value.Any(x =>
                        x == null || string.IsNullOrEmpty(x.Mesh) || string.IsNullOrEmpty(x.Shape) || x.Count <= 0 ||
                        x.Index < -1 || x.Index >= x.Count || !Finite(x.Scale) || x.Scale <= 0 || x.Scale > 1))
                        throw new InvalidOperationException("Invalid expression target: " + name + "/" + entry.Key);
            }
            if (Sources.Any(x => x == null || (x.Part != "Face" && x.Part != "Brow") ||
                string.IsNullOrEmpty(x.Shape) || string.IsNullOrEmpty(x.Control) || !Finite(x.Scale) || x.Scale <= 0 || x.Scale > 1))
                throw new InvalidOperationException("Invalid native expression source.");
        }

        public static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        public static float Unit(float value) { return Finite(value) ? Math.Max(0, Math.Min(1, value)) : 0; }

        public static float Get(Dictionary<string, float> values, string name)
        { float value; return values.TryGetValue(name, out value) ? Unit(value) : 0; }

        public static void Max(Dictionary<string, float> values, string name, float value)
        { values[name] = Math.Max(Get(values, name), Unit(value)); }

        // Geometry is measured in the native mouth root's coordinates. Ratios
        // remain stable when the head turns or the character changes scale.
        public void Mouth(Dictionary<string, float> values, float width, float gap, float curvature, float paku)
        {
            if (!Finite(width) || !Finite(gap) || !Finite(curvature) || width < 1e-6f) return;
            float opening = Unit((gap / width - NeutralMouth[1]) / 1.35f);
            opening = Math.Max(opening, Unit(paku) * 0.75f);
            float narrow = Unit((NeutralMouth[0] - width) / (NeutralMouth[0] * 0.5f));
            float wide = Unit((width / NeutralMouth[0] - 1) / 0.6f);
            float curve = curvature / width - NeutralMouth[2];
            Max(values, "Smile", Unit(curve / 0.22f));
            Max(values, "Frown", Unit(-curve / 0.22f));
            values["O"] = opening * narrow;
            values["I"] = opening * wide;
            values["A"] = opening * (1 - Math.Max(narrow, wide));
            // Narrow closed lips approximate a pursed U without opening the jaw.
            values["U"] = narrow * (1 - opening) * 0.35f;
        }

        public static void Normalize(Dictionary<string, float> values)
        {
            float mouth = 0;
            foreach (string key in Vowels) mouth += Get(values, key);
            if (mouth > 1) foreach (string key in Vowels) values[key] = Get(values, key) / mouth;
            float closure = Math.Max(Get(values, "BlinkL"), Get(values, "BlinkR"));
            values["WideEye"] = Get(values, "WideEye") * (1 - closure);
            values["Squint"] = Get(values, "Squint") * (1 - closure);
            float smile = Get(values, "Smile"), frown = Get(values, "Frown");
            values["Smile"] = Math.Max(0, smile - frown);
            values["Frown"] = Math.Max(0, frown - smile);
        }

        static readonly string[] Vowels = { "A", "I", "U", "E", "O" };
    }
}

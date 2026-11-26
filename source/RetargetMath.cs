using System;
using System.Collections.Generic;
using System.Numerics;

namespace ModelInjector
{
    // Engine-independent calculations; the test executable compiles this exact file.
    public static class RetargetMath
    {
        const float Epsilon = 1e-10f;
        static readonly Vector3[] FallbackAxes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };

        public struct Calibration
        {
            public Quaternion SourceLocalFrame;
            public Quaternion TargetLocalFrame;
            public Quaternion SourceBindFrame;
        }

        public static bool Finite(float x) { return !float.IsNaN(x) && !float.IsInfinity(x); }
        public static bool Finite(Vector3 v) { return Finite(v.X) && Finite(v.Y) && Finite(v.Z); }
        public static bool Finite(Quaternion q) { return Finite(q.X) && Finite(q.Y) && Finite(q.Z) && Finite(q.W); }

        public static bool TryUnit(Vector3 v, out Vector3 unit)
        {
            unit = Vector3.Zero;
            if (!Finite(v) || v.LengthSquared() < Epsilon) return false;
            unit = Vector3.Normalize(v);
            return Finite(unit);
        }

        public static bool TryRotation(Quaternion q, out Quaternion unit)
        {
            unit = Quaternion.Identity;
            if (!Finite(q) || q.LengthSquared() < Epsilon) return false;
            unit = Quaternion.Normalize(q);
            return Finite(unit);
        }

        // +Y is the anatomical bone direction. +X is the projected guide.
        public static bool TryFrame(Vector3 direction, Vector3 guide, out Quaternion frame)
        {
            frame = Quaternion.Identity;
            Vector3 y, x, z;
            if (!TryUnit(direction, out y)) return false;
            if (!TryUnit(guide - y * Vector3.Dot(guide, y), out x)) return false;
            if (!TryUnit(Vector3.Cross(x, y), out z)) return false;
            x = Vector3.Normalize(Vector3.Cross(y, z));
            var matrix = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0,
                z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            return TryRotation(Quaternion.CreateFromRotationMatrix(matrix), out frame);
        }

        // Choose the same anatomical guide in BOTH rigs, using bind data only.
        public static bool TryGuides(Vector3 sourceDirection, Quaternion sourceBody,
            Vector3 targetDirection, Quaternion targetBody, out Vector3 sourceGuide, out Vector3 targetGuide)
        {
            sourceGuide = targetGuide = Vector3.Zero;
            Vector3 s, t;
            if (!TryUnit(sourceDirection, out s) || !TryUnit(targetDirection, out t)) return false;
            var axes = new[] { Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY };
            float best = -1;
            foreach (var axis in axes)
            {
                var sg = Vector3.Transform(axis, sourceBody);
                var tg = Vector3.Transform(axis, targetBody);
                float score = Math.Min(Vector3.Cross(s, sg).LengthSquared(), Vector3.Cross(t, tg).LengthSquared());
                if (score > best) { best = score; sourceGuide = sg; targetGuide = tg; }
            }
            return best > 1e-6f;
        }

        public static bool TryCalibrate(Quaternion sourceBindRotation, Vector3 sourceDirection, Vector3 sourceGuide,
            Quaternion targetBindRotation, Vector3 targetDirection, Vector3 targetGuide, out Calibration calibration)
        {
            calibration = default(Calibration);
            Quaternion sr, tr, sf, tf;
            if (!TryRotation(sourceBindRotation, out sr) || !TryRotation(targetBindRotation, out tr) ||
                !TryFrame(sourceDirection, sourceGuide, out sf) || !TryFrame(targetDirection, targetGuide, out tf)) return false;
            calibration.SourceLocalFrame = Quaternion.Normalize(Quaternion.Inverse(sr) * sf);
            calibration.TargetLocalFrame = Quaternion.Normalize(Quaternion.Inverse(tr) * tf);
            calibration.SourceBindFrame = sf;
            return true;
        }

        // A 180-degree swing uses the transported anatomical frame, never a world-up guess.
        public static bool TrySwing(Vector3 from, Vector3 to, Vector3 preferredAxis, out Quaternion swing)
        {
            swing = Quaternion.Identity;
            Vector3 a, b;
            if (!TryUnit(from, out a) || !TryUnit(to, out b)) return false;
            float d = Math.Max(-1, Math.Min(1, Vector3.Dot(a, b)));
            if (d > 0.999999f) return true;
            if (d < -0.999999f)
            {
                Vector3 axis;
                if (!TryUnit(preferredAxis - a * Vector3.Dot(a, preferredAxis), out axis)) return false;
                swing = Quaternion.CreateFromAxisAngle(axis, (float)Math.PI);
                return true;
            }
            var c = Vector3.Cross(a, b);
            return TryRotation(new Quaternion(c, 1 + d), out swing);
        }

        public static bool TrySolve(Calibration calibration, Quaternion sourceWorldRotation,
            Quaternion sourceRootRotation, Vector3? liveDirection, bool transferTwist,
            Quaternion previous, bool hasPrevious, out Quaternion targetWorldRotation)
        {
            targetWorldRotation = previous;
            Quaternion source, root;
            if (!TryRotation(sourceWorldRotation, out source) || !TryRotation(sourceRootRotation, out root)) return false;
            Quaternion fullFrame = Quaternion.Normalize(source * calibration.SourceLocalFrame);
            Vector3 direction = liveDirection ?? Vector3.Transform(Vector3.UnitY, fullFrame);
            Vector3 unit;
            if (!TryUnit(direction, out unit)) return false;
            Quaternion basis = transferTwist ? fullFrame : Quaternion.Normalize(root * calibration.SourceBindFrame);
            Quaternion swing;
            if (!TrySwing(Vector3.Transform(Vector3.UnitY, basis), unit,
                Vector3.Transform(Vector3.UnitX, basis), out swing)) return false;
            Quaternion result;
            if (!TryRotation(swing * basis * Quaternion.Inverse(calibration.TargetLocalFrame), out result)) return false;
            // q and -q represent the same rotation. Keep their representation continuous.
            if (hasPrevious && Quaternion.Dot(previous, result) < 0)
                result = new Quaternion(-result.X, -result.Y, -result.Z, -result.W);
            targetWorldRotation = result;
            return true;
        }

        public static float AngleDegrees(Quaternion a, Quaternion b)
        {
            Quaternion x, y;
            if (!TryRotation(a, out x) || !TryRotation(b, out y)) return float.PositiveInfinity;
            float d = Math.Min(1, Math.Abs(Quaternion.Dot(x, y)));
            return (float)(2 * Math.Acos(d) * 180 / Math.PI);
        }

        public static float DirectionError(Quaternion rotation, Quaternion localFrame, Vector3 desired)
        {
            Vector3 d;
            if (!TryUnit(desired, out d)) return float.PositiveInfinity;
            var actual = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rotation * localFrame));
            return (float)(Math.Acos(Math.Max(-1, Math.Min(1, Vector3.Dot(actual, d)))) * 180 / Math.PI);
        }

        public static bool TryDecompose(Matrix4x4 matrix, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            position = scale = Vector3.Zero; rotation = Quaternion.Identity;
            if (!Matrix4x4.Decompose(matrix, out scale, out rotation, out position) ||
                !Finite(position) || !Finite(scale) || scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0 ||
                !TryRotation(rotation, out rotation)) return false;
            // A sheared or reflected rig needs explicit support rather than an approximate rotation.
            var rebuilt = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
            return Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, matrix), Vector3.TransformNormal(Vector3.UnitX, rebuilt)) < Math.Max(1e-5f, scale.X * 0.002f) &&
                Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, matrix), Vector3.TransformNormal(Vector3.UnitY, rebuilt)) < Math.Max(1e-5f, scale.Y * 0.002f) &&
                Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, matrix), Vector3.TransformNormal(Vector3.UnitZ, rebuilt)) < Math.Max(1e-5f, scale.Z * 0.002f);
        }

        public static bool TryScale(IList<Vector3> sourceSegments, IList<Vector3> targetSegments, out float scale)
        {
            scale = 1;
            if (sourceSegments == null || targetSegments == null || sourceSegments.Count == 0 || sourceSegments.Count != targetSegments.Count) return false;
            double source = 0, target = 0;
            for (int i = 0; i < sourceSegments.Count; i++)
            {
                if (!Finite(sourceSegments[i]) || !Finite(targetSegments[i]) ||
                    sourceSegments[i].LengthSquared() < Epsilon || targetSegments[i].LengthSquared() < Epsilon) return false;
                source += sourceSegments[i].Length(); target += targetSegments[i].Length();
            }
            scale = (float)(source / target);
            return Finite(scale) && scale >= 0.01f && scale <= 100;
        }

        // Solve an arm endpoint while preserving its two authored segment lengths.
        // elbowGuide selects the bend plane from the already-retargeted pose.
        public static bool TrySolveTwoBone(Vector3 shoulder, Vector3 requestedHand, Vector3 elbowGuide,
            float upperLength, float lowerLength, out Vector3 elbow, out Vector3 hand, out bool exact)
        {
            elbow = hand = Vector3.Zero;
            exact = false;
            if (!Finite(shoulder) || !Finite(requestedHand) || !Finite(elbowGuide) ||
                !Finite(upperLength) || !Finite(lowerLength) || upperLength <= 1e-5f || lowerLength <= 1e-5f)
                return false;

            Vector3 direction;
            float requestedDistance = Vector3.Distance(shoulder, requestedHand);
            if (!TryUnit(requestedHand - shoulder, out direction) || !Finite(requestedDistance)) return false;

            float minimum = Math.Abs(upperLength - lowerLength) + 1e-5f;
            float maximum = upperLength + lowerLength - 1e-5f;
            if (maximum <= minimum) return false;
            float distance = Math.Max(minimum, Math.Min(maximum, requestedDistance));
            exact = Math.Abs(distance - requestedDistance) <= Math.Max(1e-5f, maximum * 1e-4f);

            Vector3 pole;
            if (!TryUnit(elbowGuide - direction * Vector3.Dot(elbowGuide, direction), out pole))
            {
                Vector3 best = Vector3.Zero;
                float bestLength = 0;
                foreach (var axis in FallbackAxes)
                {
                    var candidate = axis - direction * Vector3.Dot(axis, direction);
                    if (candidate.LengthSquared() > bestLength) { best = candidate; bestLength = candidate.LengthSquared(); }
                }
                if (!TryUnit(best, out pole)) return false;
            }

            float along = (upperLength * upperLength - lowerLength * lowerLength + distance * distance) / (2 * distance);
            float heightSquared = upperLength * upperLength - along * along;
            if (!Finite(along) || !Finite(heightSquared) || heightSquared < -1e-5f) return false;
            float height = (float)Math.Sqrt(Math.Max(0, heightSquared));
            elbow = shoulder + direction * along + pole * height;
            hand = shoulder + direction * distance;
            return Finite(elbow) && Finite(hand);
        }

        public static float HeadContactWeight(float relativeDistance)
        {
            if (!Finite(relativeDistance) || relativeDistance < 0 || relativeDistance >= 0.24f) return 0;
            float t = Math.Max(0, Math.Min(1, (relativeDistance - 0.08f) / 0.16f));
            float smooth = t * t * (3 - 2 * t);
            return 1 - smooth;
        }

        // Correct only meaningful hand-endpoint drift; small differences from
        // retargeted rotations stay untouched to avoid adding IK to every pose.
        public static float EndpointCorrectionWeight(float relativeError)
        {
            if (!Finite(relativeError) || relativeError <= 0.035f) return 0;
            float t = Math.Max(0, Math.Min(1, (relativeError - 0.035f) / 0.11f));
            return 0.85f * t * t * (3 - 2 * t);
        }
    }

    public sealed class LoadGeneration
    {
        int value;
        public int Next() { return ++value; }
        public bool IsCurrent(int generation) { return generation == value; }
    }
}

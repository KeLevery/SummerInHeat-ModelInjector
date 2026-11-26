using System;
using System.Numerics;

namespace ModelInjector
{
    internal static class HandRig
    {
        public const int SegmentCount = 30;
        static readonly string[] Digits = { "Thumb", "Index", "Middle", "Ring", "Pinky" };
        static readonly string[] Segments = { "proximal", "intermediate", "distal" };

        public static string Wrist(int side) { return side == 0 ? "mixamorig:LeftHand" : "mixamorig:RightHand"; }
        public static string Semantic(int side, int digit, int segment) { return Wrist(side) + Digits[digit] + (segment + 1); }
        public static string Native(int side, int digit, int segment) { return Bip("bip01", side, digit, segment); }

        public static string Imported(ModelKind model, int side, int digit, int segment)
        {
            string tag = side == 0 ? "L" : "R";
            string digitName = Digits[digit].ToLowerInvariant();
            switch (model)
            {
                case ModelKind.Hikari: return (digit == 4 ? "little" : digitName) + "_" + Segments[segment] + "." + tag;
                case ModelKind.Mutsuki: return digitName + "_0" + (segment + 1) + "_" + tag;
                case ModelKind.Kafka: return Bip("Bip001", side, digit, segment);
                case ModelKind.Soldier: return Semantic(side, digit, segment);
                default: throw new ArgumentOutOfRangeException(nameof(model));
            }
        }

        static string Bip(string prefix, int side, int digit, int segment)
        {
            return prefix + (side == 0 ? " L Finger" : " R Finger") + digit + (segment == 0 ? "" : segment.ToString());
        }

        public static bool UnweightedSoldierTip(ModelKind model, int side, int digit, int segment)
        {
            return model == ModelKind.Soldier && segment == 2 && (digit == 4 || (side == 0 && digit == 0));
        }

        public struct JointRotation
        {
            public Quaternion SourceRest, TargetRest, SourceToTarget;
        }

        public static bool TryCalibrate(Quaternion sourceParent, Quaternion sourceBone, Vector3 sourceDirection, Vector3 sourcePalmNormal,
            Quaternion targetParent, Quaternion targetBone, Vector3 targetDirection, Vector3 targetPalmNormal, out JointRotation joint)
        {
            joint = default(JointRotation);
            RetargetMath.Calibration frames;
            if (!RetargetMath.TryCalibrate(sourceBone, sourceDirection, sourcePalmNormal,
                targetBone, targetDirection, targetPalmNormal, out frames)) return false;
            joint.SourceRest = Quaternion.Normalize(Quaternion.Inverse(sourceParent) * sourceBone);
            joint.TargetRest = Quaternion.Normalize(Quaternion.Inverse(targetParent) * targetBone);
            joint.SourceToTarget = Quaternion.Normalize(frames.TargetLocalFrame * Quaternion.Inverse(frames.SourceLocalFrame));
            return RetargetMath.Finite(joint.SourceRest) && RetargetMath.Finite(joint.TargetRest);
        }

        public static Quaternion Apply(JointRotation joint, Quaternion sourceLocal)
        {
            var delta = Quaternion.Inverse(joint.SourceRest) * sourceLocal;
            var map = joint.SourceToTarget;
            return Quaternion.Normalize(joint.TargetRest * map * delta * Quaternion.Inverse(map));
        }
    }
}

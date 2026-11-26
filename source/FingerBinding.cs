using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using UnityEngine;
using NQuaternion = System.Numerics.Quaternion;
using NVector = System.Numerics.Vector3;

namespace ModelInjector
{
    public sealed partial class InjectorPluginV14
    {
        sealed class FingerPair
        {
            public Transform Source, Target;
            public HandRig.JointRotation Calibration;
            public Quaternion First, Last;
            public bool Sampled, Moved;
        }

        readonly List<FingerPair> fingerPairs = new List<FingerPair>();
        readonly Dictionary<string, Transform> importedFingers = new Dictionary<string, Transform>(StringComparer.Ordinal);
        readonly Dictionary<string, BindPose> importedFingerBind = new Dictionary<string, BindPose>(StringComparer.Ordinal);

        static Transform UniqueChild(Transform parent, string name)
        {
            Transform result = null;
            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                if (child.name != name) continue;
                if (result) throw new InvalidOperationException("Duplicate finger bone " + name);
                result = child;
            }
            return result;
        }

        void PrepareImportedFingers(Transform root)
        {
            importedFingers.Clear(); importedFingerBind.Clear();
            try
            {
                for (int side = 0; side < 2; side++)
                    for (int digit = 0; digit < 5; digit++)
                    {
                        Transform parent = modelBones[HandRig.Wrist(side)];
                        for (int segment = 0; segment < 3; segment++)
                        {
                            string name = HandRig.Imported(selectedModel, side, digit, segment);
                            parent = UniqueChild(parent, name);
                            if (!parent)
                            {
                                // TriLib can omit a leaf with no vertex weights. The preceding joints still drive this finger.
                                if (HandRig.UnweightedSoldierTip(selectedModel, side, digit, segment)) break;
                                throw new InvalidOperationException("Missing imported finger bone " + name);
                            }
                            importedFingers.Add(HandRig.Semantic(side, digit, segment), parent);
                        }
                    }
                var weighted = ReadBindPoses(root, importedFingers, modelMeshes, null);
                for (int side = 0; side < 2; side++)
                    for (int digit = 0; digit < 5; digit++)
                        for (int segment = 0; segment < 3; segment++)
                        {
                            string key = HandRig.Semantic(side, digit, segment);
                            Transform bone;
                            if (!importedFingers.TryGetValue(key, out bone)) continue;
                            BindPose bind;
                            if (!weighted.TryGetValue(key, out bind))
                            {
                                NVector position, scale; NQuaternion rotation;
                                if (!HandRig.UnweightedSoldierTip(selectedModel, side, digit, segment) ||
                                    !RetargetMath.TryDecompose(N(root.worldToLocalMatrix * bone.localToWorldMatrix), out position, out rotation, out scale))
                                    throw new InvalidOperationException("No authored finger bind matrix for " + key);
                                bind = new BindPose { Position = position, Rotation = rotation, Scale = scale, Origin = "unweighted Soldier leaf rest pose" };
                            }
                            importedFingerBind.Add(key, bind);
                        }
            }
            catch (Exception error)
            {
                importedFingers.Clear(); importedFingerBind.Clear();
                Log("FINGERS import unavailable; body binding retained: " + error.Message);
            }
        }

        void BindFingers(Dictionary<string, BindPose> sourceBody)
        {
            fingerPairs.Clear();
            if (importedFingers.Count == 0) return;
            try
            {
                var source = SourceRigReference.LoadVerified(Paths.GameRootPath).Fingers.ToDictionary(x => x.Model, StringComparer.Ordinal);
                var sourcePoses = new Dictionary<string, BindPose>(sourceBody, StringComparer.Ordinal);
                var targetPoses = new Dictionary<string, BindPose>(modelBind, StringComparer.Ordinal);
                foreach (var record in source.Values)
                    sourcePoses.Add(record.Model, new BindPose {
                        Position = new NVector(record.Position[0], record.Position[1], record.Position[2]),
                        Rotation = new NQuaternion(record.Rotation[0], record.Rotation[1], record.Rotation[2], record.Rotation[3])
                    });
                foreach (var item in importedFingerBind) targetPoses.Add(item.Key, item.Value);
                for (int side = 0; side < 2; side++)
                {
                    string wrist = HandRig.Wrist(side);
                    NVector sourceNormal = PalmNormal(sourcePoses, side), targetNormal = PalmNormal(targetPoses, side);
                    for (int digit = 0; digit < 5; digit++)
                    {
                        Transform parent = rig.Bones[RigDefinition.Joints.Single(x => x.Model == wrist).Game];
                        string parentKey = wrist;
                        for (int segment = 0; segment < 3; segment++)
                        {
                            string key = HandRig.Semantic(side, digit, segment);
                            Transform target;
                            if (!importedFingers.TryGetValue(key, out target)) break;
                            var record = source[key];
                            var native = UniqueChild(parent, HandRig.Native(side, digit, segment));
                            if (!native || record.Game != native.name || RelativePath(native, rig.PoseRoot) != record.Path)
                                throw new InvalidOperationException("Authored finger path mismatch for " + key);
                            string next = segment < 2 ? HandRig.Semantic(side, digit, segment + 1) : null;
                            NVector sd = FingerDirection(sourcePoses, parentKey, key, next);
                            NVector td = FingerDirection(targetPoses, parentKey, key, next);
                            HandRig.JointRotation calibration;
                            if (!HandRig.TryCalibrate(sourcePoses[parentKey].Rotation, sourcePoses[key].Rotation, sd, sourceNormal,
                                targetPoses[parentKey].Rotation, targetPoses[key].Rotation, td, targetNormal, out calibration))
                                throw new InvalidOperationException("Cannot calibrate " + key);
                            fingerPairs.Add(new FingerPair { Source = native, Target = target, Calibration = calibration });
                            parent = native; parentKey = key;
                        }
                    }
                }
                Log("FINGERS BIND " + fingerPairs.Count + "/" + HandRig.SegmentCount + " model=" + profile.Name + " (authored rest, parent-local)");
            }
            catch (Exception error)
            {
                fingerPairs.Clear();
                Log("FINGERS bind unavailable; body binding retained: " + error.Message);
            }
        }

        static NVector PalmNormal(Dictionary<string, BindPose> poses, int side)
        {
            var middle = poses[HandRig.Semantic(side, 2, 0)].Position - poses[HandRig.Wrist(side)].Position;
            var across = poses[HandRig.Semantic(side, 1, 0)].Position - poses[HandRig.Semantic(side, 4, 0)].Position;
            NVector alongUnit, acrossUnit, normal;
            if (!RetargetMath.TryUnit(middle, out alongUnit) || !RetargetMath.TryUnit(across, out acrossUnit) ||
                !RetargetMath.TryUnit(NVector.Cross(alongUnit, acrossUnit), out normal))
                throw new InvalidOperationException("Degenerate authored palm: " + HandRig.Wrist(side));
            return normal;
        }

        static NVector FingerDirection(Dictionary<string, BindPose> poses, string parent, string joint, string next)
        {
            return next != null && poses.ContainsKey(next) ? poses[next].Position - poses[joint].Position : poses[joint].Position - poses[parent].Position;
        }

        bool FingerPoseChanged()
        {
            foreach (var pair in fingerPairs)
                if (pair.Source && pair.Target && (!pair.Sampled || Mathf.Abs(Quaternion.Dot(pair.Source.localRotation, pair.Last)) < 0.9999999f)) return true;
            return false;
        }

        void ApplyFingerPose()
        {
            foreach (var pair in fingerPairs)
            {
                if (!pair.Source || !pair.Target) continue;
                var source = pair.Source.localRotation;
                var solved = HandRig.Apply(pair.Calibration, N(source));
                if (!RetargetMath.Finite(solved)) continue;
                pair.Target.localRotation = U(solved);
                if (!pair.Sampled) { pair.First = source; pair.Sampled = true; }
                else if (!pair.Moved && Mathf.Abs(Quaternion.Dot(source, pair.First)) < 0.99999f) pair.Moved = true;
                pair.Last = source;
            }
        }
    }
}

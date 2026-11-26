using System;
using System.Collections.Generic;
using System.Numerics;

namespace ModelInjector
{
    // Engine-independent body proportion fitting, limb IK helpers, and skirt/coat
    // capsule collision math. Compiled into both the Unity plugin and offline tests.
    public static class BodyFitMath
    {
        public const float MinLiveSegmentRatio = 0.65f;
        public const float MaxLiveSegmentRatio = 1.45f;
        public const float MinFitRatio = 0.85f;
        public const float MaxFitRatio = 1.18f;
        public const float MinNeckRatio = 0.90f;
        public const float MaxNeckRatio = 1.12f;
        public const float MinClavicleRatio = 0.80f;
        public const float MaxClavicleRatio = 1.25f;
        public const float MinHandScale = 0.80f;
        public const float MaxHandScale = 1.05f;

        public static bool IsTorsoJoint(string modelJoint)
        {
            return modelJoint == "mixamorig:Hips" ||
                modelJoint == "mixamorig:Spine" ||
                modelJoint == "mixamorig:Spine1" ||
                modelJoint == "mixamorig:Spine2" ||
                modelJoint == "mixamorig:Neck" ||
                modelJoint == "mixamorig:Head";
        }

        // Identifies male partner anatomy, foreplay hands/toys, and room/background meshes
        // that the game parents inside CH_Prefub_A (or skins to its interaction dummy bones).
        // Returning true prevents hiding or OverrideEye-suppressing those renderers while
        // keeping all native female body, face, eye, hair, and clothing meshes hidden.
        public static bool ShouldPreserveNativeRenderer(string objectName, string fullPath)
        {
            if (IsPreservedSegment(objectName)) return true;
            if (string.IsNullOrEmpty(fullPath)) return false;
            int start = 0;
            while (start < fullPath.Length)
            {
                int slash = fullPath.IndexOf('/', start);
                string segment = slash < 0 ? fullPath.Substring(start) : fullPath.Substring(start, slash - start);
                if (IsPreservedSegment(segment)) return true;
                if (slash < 0) break;
                start = slash + 1;
            }
            return false;
        }

        static bool IsPreservedSegment(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return false;
            if (segment.StartsWith("PC_penis", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith("Zng_", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith("HS01_penis", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith("HS01_ferapeni", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith("HS_rotor", StringComparison.OrdinalIgnoreCase))
                return true;
            if (segment.Length >= 3 &&
                (segment[0] == 'P' || segment[0] == 'p') &&
                (segment[1] == 'C' || segment[1] == 'c') &&
                (segment[2] == '0' || segment[2] == '1'))
                return true;
            if (segment.Length >= 3 &&
                (segment[0] == 'B' || segment[0] == 'b') &&
                (segment[1] == 'G' || segment[1] == 'g') &&
                char.IsDigit(segment[2]))
                return true;
            if (segment.IndexOf("_penis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                segment.IndexOf("_peni", StringComparison.OrdinalIgnoreCase) >= 0 ||
                segment.IndexOf("_tama", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        public struct RigMetrics
        {
            public float TorsoSpan;
            public float HipWidth;
            public float ShoulderWidth;
            public float LeftClavicle;
            public float RightClavicle;
            public float LeftThigh;
            public float RightThigh;
            public float LeftCalf;
            public float RightCalf;
            public float LeftUpperArm;
            public float RightUpperArm;
            public float LeftForearm;
            public float RightForearm;
            public float LeftPalm;
            public float RightPalm;

            public float LegLength
            {
                get { return 0.5f * ((LeftThigh + LeftCalf) + (RightThigh + RightCalf)); }
            }

            public float FullStature
            {
                get { return TorsoSpan + LegLength; }
            }

            public bool IsValid
            {
                get
                {
                    return Positive(TorsoSpan) && Positive(HipWidth) && Positive(ShoulderWidth) &&
                        Positive(LeftClavicle) && Positive(RightClavicle) &&
                        Positive(LeftThigh) && Positive(RightThigh) &&
                        Positive(LeftCalf) && Positive(RightCalf) &&
                        Positive(LeftUpperArm) && Positive(RightUpperArm) &&
                        Positive(LeftForearm) && Positive(RightForearm);
                }
            }
        }

        public struct ProportionPlan
        {
            public float RootScale;
            public float LiveHeightRatio;
            public float TorsoScale;
            public float NeckScale;
            public float HipWidthScale;
            public float ShoulderWidthScale;
            public float LeftClavicleScale;
            public float RightClavicleScale;
            public float LeftThighScale;
            public float RightThighScale;
            public float LeftCalfScale;
            public float RightCalfScale;
            public float LeftUpperArmScale;
            public float RightUpperArmScale;
            public float LeftForearmScale;
            public float RightForearmScale;
            public float LeftHandScale;
            public float RightHandScale;
        }

        public struct Capsule
        {
            public Vector3 A;
            public Vector3 B;
            public float Radius;

            public Capsule(Vector3 a, Vector3 b, float radius)
            {
                A = a;
                B = b;
                Radius = radius;
            }
        }

        static bool Positive(float value)
        {
            return RetargetMath.Finite(value) && value > 1e-5f;
        }

        static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public static Vector3 ThighMidpoint(Vector3 leftThigh, Vector3 rightThigh)
        {
            return 0.5f * (leftThigh + rightThigh);
        }

        public static bool TryFromBindPositions(IDictionary<string, Vector3> positions, out RigMetrics metrics)
        {
            metrics = default(RigMetrics);
            if (positions == null) return false;
            Vector3 head, leftUpLeg, rightUpLeg, leftLeg, rightLeg, leftFoot, rightFoot;
            Vector3 leftShoulder, rightShoulder, leftArm, rightArm, leftForeArm, rightForeArm, leftHand, rightHand;
            if (!positions.TryGetValue("mixamorig:Head", out head) ||
                !positions.TryGetValue("mixamorig:LeftUpLeg", out leftUpLeg) ||
                !positions.TryGetValue("mixamorig:RightUpLeg", out rightUpLeg) ||
                !positions.TryGetValue("mixamorig:LeftLeg", out leftLeg) ||
                !positions.TryGetValue("mixamorig:RightLeg", out rightLeg) ||
                !positions.TryGetValue("mixamorig:LeftFoot", out leftFoot) ||
                !positions.TryGetValue("mixamorig:RightFoot", out rightFoot) ||
                !positions.TryGetValue("mixamorig:LeftShoulder", out leftShoulder) ||
                !positions.TryGetValue("mixamorig:RightShoulder", out rightShoulder) ||
                !positions.TryGetValue("mixamorig:LeftArm", out leftArm) ||
                !positions.TryGetValue("mixamorig:RightArm", out rightArm) ||
                !positions.TryGetValue("mixamorig:LeftForeArm", out leftForeArm) ||
                !positions.TryGetValue("mixamorig:RightForeArm", out rightForeArm) ||
                !positions.TryGetValue("mixamorig:LeftHand", out leftHand) ||
                !positions.TryGetValue("mixamorig:RightHand", out rightHand))
                return false;

            Vector3 thighMid = ThighMidpoint(leftUpLeg, rightUpLeg);
            Vector3 leftMid1, rightMid1;
            float leftPalm = positions.TryGetValue("mixamorig:LeftHandMiddle1", out leftMid1)
                ? Vector3.Distance(leftHand, leftMid1) : 0f;
            float rightPalm = positions.TryGetValue("mixamorig:RightHandMiddle1", out rightMid1)
                ? Vector3.Distance(rightHand, rightMid1) : 0f;
            metrics = new RigMetrics
            {
                TorsoSpan = Vector3.Distance(thighMid, head),
                HipWidth = Vector3.Distance(leftUpLeg, rightUpLeg),
                ShoulderWidth = Vector3.Distance(leftArm, rightArm),
                LeftClavicle = Vector3.Distance(leftShoulder, leftArm),
                RightClavicle = Vector3.Distance(rightShoulder, rightArm),
                LeftThigh = Vector3.Distance(leftUpLeg, leftLeg),
                RightThigh = Vector3.Distance(rightUpLeg, rightLeg),
                LeftCalf = Vector3.Distance(leftLeg, leftFoot),
                RightCalf = Vector3.Distance(rightLeg, rightFoot),
                LeftUpperArm = Vector3.Distance(leftArm, leftForeArm),
                RightUpperArm = Vector3.Distance(rightArm, rightForeArm),
                LeftForearm = Vector3.Distance(leftForeArm, leftHand),
                RightForearm = Vector3.Distance(rightForeArm, rightHand),
                LeftPalm = leftPalm,
                RightPalm = rightPalm
            };
            return metrics.IsValid;
        }

        // Combines pose-invariant direct parent-child live bone measurements with
        // the static authored baseline. Any invalid/out-of-range live reading falls
        // back to the static baseline scaled by the healthy body ratio.
        public static bool TryCombineLiveMetrics(RigMetrics staticRef, float liveSpineChainRatio,
            float liveHipWidth, float liveShoulderWidth,
            float liveLeftClavicle, float liveRightClavicle,
            float liveLeftThigh, float liveRightThigh,
            float liveLeftCalf, float liveRightCalf,
            float liveLeftUpperArm, float liveRightUpperArm,
            float liveLeftForearm, float liveRightForearm,
            out RigMetrics live)
        {
            return TryCombineLiveMetrics(staticRef, liveSpineChainRatio,
                liveHipWidth, liveShoulderWidth,
                liveLeftClavicle, liveRightClavicle,
                liveLeftThigh, liveRightThigh,
                liveLeftCalf, liveRightCalf,
                liveLeftUpperArm, liveRightUpperArm,
                liveLeftForearm, liveRightForearm,
                0f, 0f, out live);
        }

        public static bool TryCombineLiveMetrics(RigMetrics staticRef, float liveSpineChainRatio,
            float liveHipWidth, float liveShoulderWidth,
            float liveLeftClavicle, float liveRightClavicle,
            float liveLeftThigh, float liveRightThigh,
            float liveLeftCalf, float liveRightCalf,
            float liveLeftUpperArm, float liveRightUpperArm,
            float liveLeftForearm, float liveRightForearm,
            float liveLeftPalm, float liveRightPalm,
            out RigMetrics live)
        {
            live = staticRef;
            if (!staticRef.IsValid) return false;

            float spineRatio = ValidRatio(liveSpineChainRatio, 1f);
            float lt = ValidSegment(liveLeftThigh, staticRef.LeftThigh, spineRatio);
            float rt = ValidSegment(liveRightThigh, staticRef.RightThigh, spineRatio);
            float lc = ValidSegment(liveLeftCalf, staticRef.LeftCalf, spineRatio);
            float rc = ValidSegment(liveRightCalf, staticRef.RightCalf, spineRatio);
            float legRatio = (lt + rt + lc + rc) /
                (staticRef.LeftThigh + staticRef.RightThigh + staticRef.LeftCalf + staticRef.RightCalf);
            float bodyFallback = Positive(legRatio) ? 0.5f * (spineRatio + legRatio) : spineRatio;

            live = new RigMetrics
            {
                TorsoSpan = staticRef.TorsoSpan * spineRatio,
                HipWidth = ValidSegment(liveHipWidth, staticRef.HipWidth, bodyFallback),
                ShoulderWidth = ValidSegment(liveShoulderWidth, staticRef.ShoulderWidth, bodyFallback),
                LeftClavicle = ValidSegment(liveLeftClavicle, staticRef.LeftClavicle, bodyFallback),
                RightClavicle = ValidSegment(liveRightClavicle, staticRef.RightClavicle, bodyFallback),
                LeftThigh = lt,
                RightThigh = rt,
                LeftCalf = lc,
                RightCalf = rc,
                LeftUpperArm = ValidSegment(liveLeftUpperArm, staticRef.LeftUpperArm, bodyFallback),
                RightUpperArm = ValidSegment(liveRightUpperArm, staticRef.RightUpperArm, bodyFallback),
                LeftForearm = ValidSegment(liveLeftForearm, staticRef.LeftForearm, bodyFallback),
                RightForearm = ValidSegment(liveRightForearm, staticRef.RightForearm, bodyFallback),
                LeftPalm = Positive(staticRef.LeftPalm) ? ValidSegment(liveLeftPalm, staticRef.LeftPalm, bodyFallback) : 0f,
                RightPalm = Positive(staticRef.RightPalm) ? ValidSegment(liveRightPalm, staticRef.RightPalm, bodyFallback) : 0f
            };
            return live.IsValid;
        }

        static float ValidRatio(float ratio, float fallback)
        {
            if (!RetargetMath.Finite(ratio) || ratio < MinLiveSegmentRatio || ratio > MaxLiveSegmentRatio)
                return fallback;
            return ratio;
        }

        static float ValidSegment(float liveValue, float referenceValue, float fallbackRatio)
        {
            if (!Positive(liveValue) || !Positive(referenceValue))
                return referenceValue * fallbackRatio;
            float ratio = liveValue / referenceValue;
            if (ratio < MinLiveSegmentRatio || ratio > MaxLiveSegmentRatio)
                return referenceValue * fallbackRatio;
            return liveValue;
        }

        public static bool TryBuildPlan(RigMetrics sourceRef, RigMetrics sourceLive, RigMetrics modelBind,
            bool enableSegmentFit, out ProportionPlan plan)
        {
            plan = default(ProportionPlan);
            if (!sourceRef.IsValid || !sourceLive.IsValid || !modelBind.IsValid) return false;

            float rootScale = sourceLive.FullStature / modelBind.FullStature;
            if (!Positive(rootScale) || rootScale < 0.01f || rootScale > 100f) return false;
            float liveHeightRatio = sourceLive.FullStature / sourceRef.FullStature;

            if (!enableSegmentFit)
            {
                plan = new ProportionPlan
                {
                    RootScale = rootScale,
                    LiveHeightRatio = liveHeightRatio,
                    TorsoScale = 1f,
                    NeckScale = 1f,
                    HipWidthScale = 1f,
                    ShoulderWidthScale = 1f,
                    LeftClavicleScale = 1f,
                    RightClavicleScale = 1f,
                    LeftThighScale = 1f,
                    RightThighScale = 1f,
                    LeftCalfScale = 1f,
                    RightCalfScale = 1f,
                    LeftUpperArmScale = 1f,
                    RightUpperArmScale = 1f,
                    LeftForearmScale = 1f,
                    RightForearmScale = 1f,
                    LeftHandScale = 1f,
                    RightHandScale = 1f
                };
                return true;
            }

            float torsoScale = FitRatio(sourceLive.TorsoSpan, modelBind.TorsoSpan * rootScale, MinFitRatio, MaxFitRatio);
            float neckScale = Clamp(torsoScale, MinNeckRatio, MaxNeckRatio);
            float hipWidthScale = FitRatio(sourceLive.HipWidth, modelBind.HipWidth * rootScale, MinFitRatio, MaxFitRatio);
            float shoulderWidthScale = FitRatio(sourceLive.ShoulderWidth, modelBind.ShoulderWidth * rootScale, MinFitRatio, MaxFitRatio);

            float shoulderHalfDelta = 0.5f * (shoulderWidthScale - 1f) * (modelBind.ShoulderWidth * rootScale);
            float leftClavicleScale = Clamp(1f + shoulderHalfDelta / (modelBind.LeftClavicle * rootScale), MinClavicleRatio, MaxClavicleRatio);
            float rightClavicleScale = Clamp(1f + shoulderHalfDelta / (modelBind.RightClavicle * rootScale), MinClavicleRatio, MaxClavicleRatio);

            plan = new ProportionPlan
            {
                RootScale = rootScale,
                LiveHeightRatio = liveHeightRatio,
                TorsoScale = torsoScale,
                NeckScale = neckScale,
                HipWidthScale = hipWidthScale,
                ShoulderWidthScale = shoulderWidthScale,
                LeftClavicleScale = leftClavicleScale,
                RightClavicleScale = rightClavicleScale,
                LeftThighScale = FitRatio(sourceLive.LeftThigh, modelBind.LeftThigh * rootScale, MinFitRatio, MaxFitRatio),
                RightThighScale = FitRatio(sourceLive.RightThigh, modelBind.RightThigh * rootScale, MinFitRatio, MaxFitRatio),
                LeftCalfScale = FitRatio(sourceLive.LeftCalf, modelBind.LeftCalf * rootScale, MinFitRatio, MaxFitRatio),
                RightCalfScale = FitRatio(sourceLive.RightCalf, modelBind.RightCalf * rootScale, MinFitRatio, MaxFitRatio),
                LeftUpperArmScale = FitRatio(sourceLive.LeftUpperArm, modelBind.LeftUpperArm * rootScale, MinFitRatio, MaxFitRatio),
                RightUpperArmScale = FitRatio(sourceLive.RightUpperArm, modelBind.RightUpperArm * rootScale, MinFitRatio, MaxFitRatio),
                LeftForearmScale = FitRatio(sourceLive.LeftForearm, modelBind.LeftForearm * rootScale, MinFitRatio, MaxFitRatio),
                RightForearmScale = FitRatio(sourceLive.RightForearm, modelBind.RightForearm * rootScale, MinFitRatio, MaxFitRatio),
                LeftHandScale = FitRatio(sourceLive.LeftPalm, modelBind.LeftPalm * rootScale, MinHandScale, MaxHandScale),
                RightHandScale = FitRatio(sourceLive.RightPalm, modelBind.RightPalm * rootScale, MinHandScale, MaxHandScale)
            };
            return true;
        }

        static float FitRatio(float desired, float current, float min, float max)
        {
            if (!Positive(desired) || !Positive(current)) return 1f;
            return Clamp(desired / current, min, max);
        }

        public static bool PlanChanged(ProportionPlan a, ProportionPlan b, float tolerance)
        {
            return Math.Abs(a.RootScale - b.RootScale) > tolerance ||
                Math.Abs(a.TorsoScale - b.TorsoScale) > tolerance ||
                Math.Abs(a.HipWidthScale - b.HipWidthScale) > tolerance ||
                Math.Abs(a.ShoulderWidthScale - b.ShoulderWidthScale) > tolerance ||
                Math.Abs(a.LeftThighScale - b.LeftThighScale) > tolerance ||
                Math.Abs(a.RightThighScale - b.RightThighScale) > tolerance ||
                Math.Abs(a.LeftCalfScale - b.LeftCalfScale) > tolerance ||
                Math.Abs(a.RightCalfScale - b.RightCalfScale) > tolerance ||
                Math.Abs(a.LeftUpperArmScale - b.LeftUpperArmScale) > tolerance ||
                Math.Abs(a.RightUpperArmScale - b.RightUpperArmScale) > tolerance ||
                Math.Abs(a.LeftForearmScale - b.LeftForearmScale) > tolerance ||
                Math.Abs(a.RightForearmScale - b.RightForearmScale) > tolerance ||
                Math.Abs(a.LeftHandScale - b.LeftHandScale) > tolerance ||
                Math.Abs(a.RightHandScale - b.RightHandScale) > tolerance;
        }

        // Shifts an unmapped sibling helper bone (such as twist, sleeve, breast, or
        // knee-fix helpers) linearly along its parent's scaled primary segment.
        public static Vector3 ProjectHelperOffset(Vector3 helperInitialLocal, Vector3 segmentInitialLocal, float segmentRatio)
        {
            float lenSq = segmentInitialLocal.LengthSquared();
            if (lenSq < 1e-10f || !RetargetMath.Finite(segmentRatio)) return helperInitialLocal;
            float t = Vector3.Dot(helperInitialLocal, segmentInitialLocal) / lenSq;
            if (t <= 1e-4f || t > 1.15f) return helperInitialLocal;
            float factor = Clamp(t, 0f, 1f);
            return helperInitialLocal + segmentInitialLocal * (factor * (segmentRatio - 1f));
        }

        // Shifts a pelvis child laterally relative to the thigh midpoint without altering
        // its vertical/sagittal offset.
        public static Vector3 ProjectLateralOffset(Vector3 childInitialLocal, Vector3 midpointLocal,
            Vector3 halfSpanLocal, float widthRatio)
        {
            float lenSq = halfSpanLocal.LengthSquared();
            if (lenSq < 1e-10f || !RetargetMath.Finite(widthRatio)) return childInitialLocal;
            Vector3 relative = childInitialLocal - midpointLocal;
            float t = Vector3.Dot(relative, halfSpanLocal) / lenSq;
            if (Math.Abs(t) <= 0.15f || Math.Abs(t) > 1.35f) return childInitialLocal;
            float clamped = Clamp(t, -1f, 1f);
            return childInitialLocal + halfSpanLocal * (clamped * (widthRatio - 1f));
        }

        // Axis-independent head-relative wrist target. Because ModelHead is already
        // rotationally retargeted to GameHead's anatomical orientation and RootScale
        // matches stature, world-space head-to-hand offset avoids mixing incompatible
        // bone-local axes (bip01 Head vs VRM/FBX Head).
        public static Vector3 ComputeHeadRelativeContact(Vector3 modelHead, Vector3 gameHead, Vector3 gameHand)
        {
            return modelHead + (gameHand - gameHead);
        }

        // Smoothstep limb endpoint weight with configurable deadzone and max authority.
        public static float LimbCorrectionWeight(float relativeError, float deadZone, float rampSpan, float maxWeight)
        {
            if (!RetargetMath.Finite(relativeError) || !RetargetMath.Finite(deadZone) ||
                !RetargetMath.Finite(rampSpan) || !RetargetMath.Finite(maxWeight) ||
                rampSpan <= 1e-6f || maxWeight <= 0f || relativeError <= deadZone)
                return 0f;
            float t = Clamp((relativeError - deadZone) / rampSpan, 0f, 1f);
            return maxWeight * t * t * (3f - 2f * t);
        }

        // Selects a flip-free two-bone bend pole from the live native joint first,
        // falling back to the already-retargeted model bend and finally a safe axis.
        public static Vector3 SelectPoleGuide(Vector3 root, Vector3 targetEnd,
            Vector3 gameRoot, Vector3 gameMid, Vector3 gameEnd,
            Vector3 modelMid, Vector3 fallbackAxis)
        {
            Vector3 targetDir;
            if (!RetargetMath.TryUnit(targetEnd - root, out targetDir)) return fallbackAxis;

            Vector3 gameDir;
            float gameSpan = Vector3.Distance(gameRoot, gameEnd);
            if (gameSpan > 1e-5f && RetargetMath.TryUnit(gameEnd - gameRoot, out gameDir))
            {
                Vector3 gameOffset = (gameMid - gameRoot) - gameDir * Vector3.Dot(gameMid - gameRoot, gameDir);
                float minBend = Math.Max(1e-4f, gameSpan * 0.015f);
                if (gameOffset.Length() > minBend)
                {
                    Vector3 projected = gameOffset - targetDir * Vector3.Dot(gameOffset, targetDir);
                    if (projected.LengthSquared() > 1e-8f) return projected;
                }
            }

            Vector3 modelOffset = (modelMid - root) - targetDir * Vector3.Dot(modelMid - root, targetDir);
            if (modelOffset.LengthSquared() > 1e-8f) return modelOffset;
            return fallbackAxis;
        }

        public static Vector3 ClosestPointOnSegment(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float lenSq = ab.LengthSquared();
            if (lenSq < 1e-10f) return a;
            float t = Clamp(Vector3.Dot(point - a, ab) / lenSq, 0f, 1f);
            return a + ab * t;
        }

        public static float DistanceToSegment(Vector3 point, Vector3 a, Vector3 b)
        {
            return Vector3.Distance(point, ClosestPointOnSegment(point, a, b));
        }

        // Aligns the imported pelvis hip-socket axis (LeftUpLeg - RightUpLeg) onto the
        // native hip-socket axis so leg roots stay pinned when native bip01 Spine rotates
        // independently of bip01 Pelvisxx.
        public static bool TryAlignHipSocketLine(Vector3 modelHipSpan, Vector3 gameHipSpan,
            float deadZoneDeg, float maxAngleDeg, out Quaternion swing, out float appliedDeg)
        {
            swing = Quaternion.Identity;
            appliedDeg = 0f;
            if (!RetargetMath.Finite(modelHipSpan) || !RetargetMath.Finite(gameHipSpan) ||
                modelHipSpan.Length() < 0.03f || gameHipSpan.Length() < 0.03f ||
                !RetargetMath.Finite(deadZoneDeg) || !RetargetMath.Finite(maxAngleDeg) || maxAngleDeg <= 0f)
                return false;

            Quaternion full;
            if (!RetargetMath.TrySwing(modelHipSpan, gameHipSpan, Vector3.UnitY, out full)) return false;
            float angle = RetargetMath.AngleDegrees(Quaternion.Identity, full);
            if (!RetargetMath.Finite(angle) || angle <= deadZoneDeg) return false;

            float targetAngle = Math.Min(angle, maxAngleDeg);
            float ratio = targetAngle / angle;
            swing = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, full, ratio));
            appliedDeg = targetAngle;
            return RetargetMath.Finite(swing);
        }

        // Computes a bounded corrective swing aligning the model's shoulder midpoint arc
        // onto the native shoulder midpoint around the shared ThighMid anchor.
        public static bool TryComputeSpineArcCorrection(Vector3 anchor, Vector3 currentShoulderMid,
            Vector3 desiredShoulderMid, float deadZoneDeg, float maxAngleDeg,
            out Quaternion correction, out float appliedAngleDeg)
        {
            correction = Quaternion.Identity;
            appliedAngleDeg = 0f;
            if (!RetargetMath.Finite(anchor) || !RetargetMath.Finite(currentShoulderMid) ||
                !RetargetMath.Finite(desiredShoulderMid) || !RetargetMath.Finite(deadZoneDeg) ||
                !RetargetMath.Finite(maxAngleDeg) || maxAngleDeg <= 0f)
                return false;

            Vector3 cur = currentShoulderMid - anchor;
            Vector3 des = desiredShoulderMid - anchor;
            if (cur.Length() < 0.05f || des.Length() < 0.05f) return false;

            Quaternion full;
            if (!RetargetMath.TrySwing(cur, des, Vector3.UnitX, out full)) return false;

            float angle = RetargetMath.AngleDegrees(Quaternion.Identity, full);
            if (!RetargetMath.Finite(angle) || angle <= deadZoneDeg) return false;

            float targetAngle = Math.Min(angle - deadZoneDeg, maxAngleDeg);
            if (targetAngle <= 1e-3f) return false;
            float ratio = targetAngle / angle;
            correction = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, full, ratio));
            appliedAngleDeg = targetAngle;
            return RetargetMath.Finite(correction);
        }

        // Drapes a hanging cloth ribbon toward gravityDir while preventing it from
        // sinking backward into the character's own body (bounded by outwardHint).
        public static bool TryDrapeRibbon(Vector3 origin, Vector3 tip, Vector3 gravityDir,
            Vector3 outwardHint, float weight, float deadZoneDeg, float maxAngleDeg,
            out Quaternion deltaRotation, out Vector3 drapedTip)
        {
            deltaRotation = Quaternion.Identity;
            drapedTip = tip;
            if (!RetargetMath.Finite(origin) || !RetargetMath.Finite(tip) ||
                !RetargetMath.Finite(gravityDir) || !RetargetMath.Finite(weight) ||
                !RetargetMath.Finite(deadZoneDeg) || !RetargetMath.Finite(maxAngleDeg) ||
                weight <= 0f || maxAngleDeg <= 0f)
                return false;

            Vector3 restSegment = tip - origin;
            Vector3 restDir, grav;
            if (!RetargetMath.TryUnit(restSegment, out restDir) || !RetargetMath.TryUnit(gravityDir, out grav))
                return false;

            Vector3 outward;
            if (RetargetMath.TryUnit(outwardHint, out outward))
            {
                float intoBody = Vector3.Dot(grav, outward);
                if (intoBody < 0f)
                {
                    grav -= outward * intoBody;
                    if (!RetargetMath.TryUnit(grav, out grav)) return false;
                }
            }
            else
            {
                outward = Vector3.UnitZ;
            }

            Quaternion fullSwing;
            if (!RetargetMath.TrySwing(restDir, grav, outward, out fullSwing)) return false;
            float angle = RetargetMath.AngleDegrees(Quaternion.Identity, fullSwing);
            if (!RetargetMath.Finite(angle) || angle <= deadZoneDeg) return false;

            float effective = Math.Min((angle - deadZoneDeg) * Clamp(weight, 0f, 1f), maxAngleDeg);
            if (effective <= 1e-3f) return false;
            float t = effective / angle;
            deltaRotation = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, fullSwing, t));
            drapedTip = origin + Vector3.Transform(restSegment, deltaRotation);
            return RetargetMath.Finite(deltaRotation) && RetargetMath.Finite(drapedTip);
        }

        // Pushes a skirt or coat-tail bone segment cleanly outside leg capsules while
        // preserving bone length, avoiding inward/under-thigh trapping, and bounding swing angle.
        public static bool TryPushSegmentOutOfCapsules(Vector3 origin, Vector3 tip, Vector3 outwardHint,
            IList<Capsule> capsules, float radiusScale, float maxAngleDeg,
            out Quaternion deltaRotation, out Vector3 pushedTip)
        {
            deltaRotation = Quaternion.Identity;
            pushedTip = tip;
            if (capsules == null || capsules.Count == 0 || !RetargetMath.Finite(origin) ||
                !RetargetMath.Finite(tip) || !RetargetMath.Finite(radiusScale) || radiusScale <= 0f)
                return false;

            Vector3 restSegment = tip - origin;
            float length = restSegment.Length();
            if (!Positive(length)) return false;

            Vector3 outward;
            if (!RetargetMath.TryUnit(outwardHint, out outward)) outward = Vector3.UnitZ;

            Vector3 currentTip = tip;
            bool moved = false;

            for (int iter = 0; iter < 3; iter++)
            {
                Vector3 midpoint = 0.5f * (origin + currentTip);
                Vector3 totalPush = Vector3.Zero;
                float maxDepth = 0f;

                for (int i = 0; i < capsules.Count; i++)
                {
                    Capsule c = capsules[i];
                    float r = c.Radius * radiusScale;
                    if (!Positive(r)) continue;

                    Vector3 originSide = origin - ClosestPointOnSegment(origin, c.A, c.B);
                    Vector3 originSideUnit;
                    Vector3 safeDir = RetargetMath.TryUnit(originSide, out originSideUnit)
                        ? outward + originSideUnit * 0.6f
                        : outward;
                    if (!RetargetMath.TryUnit(safeDir, out safeDir)) safeDir = outward;

                    AccumulatePush(currentTip, c.A, c.B, r, safeDir, 1.0f, ref totalPush, ref maxDepth);
                    AccumulatePush(midpoint, c.A, c.B, r, safeDir, 0.7f, ref totalPush, ref maxDepth);
                }

                if (maxDepth <= 1e-4f) break;
                Vector3 pushDir;
                if (!RetargetMath.TryUnit(totalPush, out pushDir))
                    pushDir = outward;

                Vector3 candidate = currentTip + pushDir * (maxDepth + 0.002f);
                Vector3 desiredDir;
                if (!RetargetMath.TryUnit(candidate - origin, out desiredDir))
                    break;

                currentTip = origin + desiredDir * length;
                moved = true;
            }

            if (!moved) return false;

            Quaternion swing;
            if (!RetargetMath.TrySwing(restSegment, currentTip - origin, outward, out swing))
                return false;

            float angle = RetargetMath.AngleDegrees(Quaternion.Identity, swing);
            if (!RetargetMath.Finite(angle) || angle <= 1e-3f) return false;
            if (angle > maxAngleDeg && maxAngleDeg > 0f)
            {
                float ratio = maxAngleDeg / angle;
                swing = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, swing, ratio));
            }

            deltaRotation = swing;
            pushedTip = origin + Vector3.Transform(restSegment, swing);
            return RetargetMath.Finite(deltaRotation) && RetargetMath.Finite(pushedTip);
        }

        static void AccumulatePush(Vector3 sample, Vector3 a, Vector3 b, float radius,
            Vector3 safeDir, float weight, ref Vector3 totalPush, ref float maxDepth)
        {
            Vector3 closest = ClosestPointOnSegment(sample, a, b);
            Vector3 diff = sample - closest;
            float dist = diff.Length();
            if (dist >= radius - 1e-5f) return;

            Vector3 normal;
            float escapeDepth;
            if (dist > 1e-4f)
            {
                Vector3 geoNormal = diff / dist;
                float align = Vector3.Dot(geoNormal, safeDir);
                if (align < 0.25f)
                {
                    // Sample crossed behind or underneath the limb axis (e.g., sitting thigh rising
                    // above a hanging skirt hem). Lift out along the waist-side/outward safe direction
                    // so the fabric drapes over the thigh instead of getting trapped underneath.
                    normal = safeDir;
                    escapeDepth = Math.Max(radius - dist, radius - Vector3.Dot(diff, safeDir));
                }
                else
                {
                    Vector3 blended = geoNormal + safeDir * 0.25f;
                    normal = blended.LengthSquared() > 1e-6f ? Vector3.Normalize(blended) : safeDir;
                    escapeDepth = radius - dist;
                }
            }
            else
            {
                normal = safeDir;
                escapeDepth = radius;
            }

            totalPush += normal * (escapeDepth * weight);
            if (escapeDepth > maxDepth) maxDepth = escapeDepth;
        }
    }
}

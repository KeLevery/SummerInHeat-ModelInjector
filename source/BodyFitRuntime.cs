using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using UnityEngine;
using NVector = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;

namespace ModelInjector
{
    public sealed partial class InjectorPluginV14
    {
        sealed class AdaptedBone
        {
            public Transform Bone;
            public Vector3 InitialLocalPosition;
            public Vector3 TargetLocalPosition;
            public Vector3 InitialLocalScale;
            public Vector3 TargetLocalScale;
        }

        sealed class SegmentHelper
        {
            public AdaptedBone Bone;
            public Vector3 SegmentAxisLocal;
        }

        sealed class SegmentChain
        {
            public string Kind; // Torso, Neck, LeftClavicle, RightClavicle, LeftUpperArm, RightUpperArm, LeftForearm, RightForearm, LeftThigh, RightThigh, LeftCalf, RightCalf
            public List<SegmentLink> Links = new List<SegmentLink>();
        }

        sealed class SegmentLink
        {
            public Transform Parent;
            public AdaptedBone Child;
            public List<SegmentHelper> Helpers = new List<SegmentHelper>();
        }

        sealed class PelvisFit
        {
            public Transform Hips;
            public AdaptedBone LeftUpLeg;
            public AdaptedBone RightUpLeg;
            public AdaptedBone Spine;
            public Vector3 ThighMidLocal;
            public Vector3 HalfSpanLocal;
            public List<AdaptedBone> LateralHelpers = new List<AdaptedBone>();
        }

        sealed class LimbContact
        {
            public bool IsArm;
            public Pair Root, Mid, End;
            public Transform GameMidPivot;
            public Transform GameHead, ModelHead;
            public float UpperLength, LowerLength;
            public Vector3 FallbackPoleHipsLocal;
        }

        enum ClothKind { Skirt, Ribbon, Cuff }

        sealed class ClothBone
        {
            public Transform Bone;
            public Transform OutwardFrame;
            public Quaternion RestLocalRotation;
            public Vector3 LocalTipOffset;
            public Vector3 OutwardHintLocal;
            public float SelfRadiusScale;
            public float DrapeWeight;
            public float MaxAngleDeg;
        }

        sealed class ClothChain
        {
            public string RootName;
            public ClothKind Kind;
            public bool RequiresKafkaCoat;
            public List<ClothBone> Bones = new List<ClothBone>();
        }

        sealed class PartnerRig
        {
            public string Name;
            public Transform Root;
            public Transform Pelvis, Spine2;
            public Transform LeftThigh, RightThigh;
            public Transform LeftKnee, RightKnee;
            public Transform LeftFoot, RightFoot;
            public Transform LeftUpperArm, RightUpperArm;
            public Transform LeftForeArm, RightForeArm;
            public Transform LeftHand, RightHand;
        }

        readonly Dictionary<Transform, AdaptedBone> adaptedBones = new Dictionary<Transform, AdaptedBone>();
        readonly List<SegmentChain> segmentChains = new List<SegmentChain>();
        readonly List<LimbContact> limbContacts = new List<LimbContact>();
        readonly List<ClothChain> clothChains = new List<ClothChain>();
        readonly List<PartnerRig> partnerRigs = new List<PartnerRig>();
        readonly List<BodyFitMath.Capsule> runtimeSelfCapsules = new List<BodyFitMath.Capsule>(4);
        readonly List<BodyFitMath.Capsule> runtimePartnerCapsules = new List<BodyFitMath.Capsule>(16);
        readonly List<BodyFitMath.Capsule> activeClothCapsules = new List<BodyFitMath.Capsule>(20);

        PelvisFit pelvisFit;
        AdaptedBone leftHandAdapted, rightHandAdapted;
        BodyFitMath.RigMetrics modelBindMetrics, sourceRefMetrics, lastSourceLiveMetrics;
        BodyFitMath.ProportionPlan activeProportionPlan;
        bool proportionPlanApplied;
        bool enableBodyFit = true;
        bool enableSkirtAvoidance = true;
        float sourceRefSpineChain;
        Transform gameLeftUpLeg, gameRightUpLeg, modelLeftUpLeg, modelRightUpLeg;
        Transform gameHeadTransform, modelHeadTransform;
        Transform gameLeftArmTransform, gameRightArmTransform;
        Transform modelSpineTransform, modelSpine1Transform, modelSpine2Transform, modelNeckTransform;
        Transform modelLeftArmTransform, modelRightArmTransform, modelLeftHandTransform, modelRightHandTransform;
        Transform gameLeftKneePivot, gameRightKneePivot, gameNeck1Pivot;
        Transform gameLeftMiddle1, gameRightMiddle1;
        CustomDataInputCustomManager nativeBodyManager;
        SkinnedMeshRenderer kafkaCoatRenderer;

        int legEndpointCorrections, spineArcCorrections;
        int skirtPushBonesLastFrame, ribbonPushedLastFrame, cuffPushedLastFrame, partnerCapsuleCountLastFrame;
        float maxLegEndpointError, maxSpineArcDeg, maxHipAlignDeg;
        string lastPartnerSignature = "";

        void PrepareBodyFitAndSkirts(Transform root)
        {
            adaptedBones.Clear();
            segmentChains.Clear();
            clothChains.Clear();
            pelvisFit = null;
            leftHandAdapted = rightHandAdapted = null;
            kafkaCoatRenderer = null;

            modelLeftUpLeg = modelBones["mixamorig:LeftUpLeg"];
            modelRightUpLeg = modelBones["mixamorig:RightUpLeg"];
            modelHeadTransform = modelBones["mixamorig:Head"];
            modelSpineTransform = modelBones["mixamorig:Spine"];
            modelSpine1Transform = modelBones["mixamorig:Spine1"];
            modelSpine2Transform = modelBones["mixamorig:Spine2"];
            modelNeckTransform = modelBones["mixamorig:Neck"];
            modelLeftArmTransform = modelBones["mixamorig:LeftArm"];
            modelRightArmTransform = modelBones["mixamorig:RightArm"];
            modelLeftHandTransform = modelBones["mixamorig:LeftHand"];
            modelRightHandTransform = modelBones["mixamorig:RightHand"];

            var bindPos = new Dictionary<string, NVector>(StringComparer.Ordinal);
            foreach (var item in modelBind)
                bindPos.Add(item.Key, N(root.TransformVector(U(item.Value.Position))));
            BindPose leftMid, rightMid;
            if (importedFingerBind.TryGetValue("mixamorig:LeftHandMiddle1", out leftMid))
                bindPos["mixamorig:LeftHandMiddle1"] = N(root.TransformVector(U(leftMid.Position)));
            if (importedFingerBind.TryGetValue("mixamorig:RightHandMiddle1", out rightMid))
                bindPos["mixamorig:RightHandMiddle1"] = N(root.TransformVector(U(rightMid.Position)));

            if (!BodyFitMath.TryFromBindPositions(bindPos, out modelBindMetrics))
                throw new InvalidOperationException("Degenerate imported bind metrics for " + profile.Name);

            var clothRootSet = new HashSet<Transform>();
            PrepareClothChains(root, clothRootSet);
            BuildBodyFitStructure(clothRootSet);

            if (profile.IsKafka && !string.IsNullOrEmpty(profile.CoatMesh))
                kafkaCoatRenderer = modelMeshes.FirstOrDefault(x => x && x.name == profile.CoatMesh);
        }

        AdaptedBone RegisterAdaptedBone(Transform bone)
        {
            AdaptedBone existing;
            if (adaptedBones.TryGetValue(bone, out existing)) return existing;
            var created = new AdaptedBone
            {
                Bone = bone,
                InitialLocalPosition = bone.localPosition,
                TargetLocalPosition = bone.localPosition,
                InitialLocalScale = bone.localScale,
                TargetLocalScale = bone.localScale
            };
            adaptedBones.Add(bone, created);
            return created;
        }

        void BuildBodyFitStructure(HashSet<Transform> clothRootSet)
        {
            var mappedSet = new HashSet<Transform>(modelBones.Values);
            Transform hips = modelBones["mixamorig:Hips"];
            Transform spine = modelBones["mixamorig:Spine"];
            Transform leftUpLeg = modelBones["mixamorig:LeftUpLeg"];
            Transform rightUpLeg = modelBones["mixamorig:RightUpLeg"];

            if (leftUpLeg.parent == hips && rightUpLeg.parent == hips)
            {
                pelvisFit = new PelvisFit
                {
                    Hips = hips,
                    LeftUpLeg = RegisterAdaptedBone(leftUpLeg),
                    RightUpLeg = RegisterAdaptedBone(rightUpLeg),
                    Spine = spine.parent == hips ? RegisterAdaptedBone(spine) : null,
                    ThighMidLocal = 0.5f * (leftUpLeg.localPosition + rightUpLeg.localPosition),
                    HalfSpanLocal = 0.5f * (leftUpLeg.localPosition - rightUpLeg.localPosition)
                };
                float hipHalfLen = pelvisFit.HalfSpanLocal.magnitude;
                Vector3 spineAxis = spine.parent == hips ? (spine.localPosition - pelvisFit.ThighMidLocal) : Vector3.up;
                Vector3 upDir = spineAxis.sqrMagnitude > 1e-8f ? spineAxis.normalized : Vector3.up;
                for (int i = 0; i < hips.childCount; i++)
                {
                    Transform child = hips.GetChild(i);
                    if (mappedSet.Contains(child) || clothRootSet.Contains(child)) continue;
                    // Only shift anatomical pelvis flesh/skinning helpers sitting near the hip socket level
                    // (e.g., Kafka Skn_L/R_Pelvis_*). Leave tails, waist ribbons, and skirt roots untouched.
                    Vector3 rel = child.localPosition - pelvisFit.ThighMidLocal;
                    float vertical = Math.Abs(Vector3.Dot(rel, upDir));
                    float lateral = hipHalfLen > 1e-5f ? Math.Abs(Vector3.Dot(rel, pelvisFit.HalfSpanLocal) / (hipHalfLen * hipHalfLen)) : 0f;
                    if (lateral > 0.15f && lateral <= 1.25f && vertical <= Math.Max(0.12f, hipHalfLen * 1.4f))
                        pelvisFit.LateralHelpers.Add(RegisterAdaptedBone(child));
                }
            }

            var projectedMappedShoulders = new HashSet<Transform>
            {
                modelBones["mixamorig:LeftShoulder"],
                modelBones["mixamorig:RightShoulder"]
            };

            AddSegmentChain("Torso", modelBones["mixamorig:Spine"], modelBones["mixamorig:Spine1"], mappedSet, null, clothRootSet);
            AddSegmentChain("Torso", modelBones["mixamorig:Spine1"], modelBones["mixamorig:Spine2"], mappedSet, null, clothRootSet);
            AddSegmentChain("Torso", modelBones["mixamorig:Spine2"], modelBones["mixamorig:Neck"], mappedSet, projectedMappedShoulders, clothRootSet);
            AddSegmentChain("Neck", modelBones["mixamorig:Neck"], modelBones["mixamorig:Head"], mappedSet, null, clothRootSet);

            AddSegmentChain("LeftClavicle", modelBones["mixamorig:LeftShoulder"], modelBones["mixamorig:LeftArm"], mappedSet, null, clothRootSet);
            AddSegmentChain("RightClavicle", modelBones["mixamorig:RightShoulder"], modelBones["mixamorig:RightArm"], mappedSet, null, clothRootSet);
            AddSegmentChain("LeftUpperArm", modelBones["mixamorig:LeftArm"], modelBones["mixamorig:LeftForeArm"], mappedSet, null, clothRootSet);
            AddSegmentChain("RightUpperArm", modelBones["mixamorig:RightArm"], modelBones["mixamorig:RightForeArm"], mappedSet, null, clothRootSet);
            AddSegmentChain("LeftForearm", modelBones["mixamorig:LeftForeArm"], modelBones["mixamorig:LeftHand"], mappedSet, null, clothRootSet);
            AddSegmentChain("RightForearm", modelBones["mixamorig:RightForeArm"], modelBones["mixamorig:RightHand"], mappedSet, null, clothRootSet);

            AddSegmentChain("LeftThigh", modelBones["mixamorig:LeftUpLeg"], modelBones["mixamorig:LeftLeg"], mappedSet, null, clothRootSet);
            AddSegmentChain("RightThigh", modelBones["mixamorig:RightUpLeg"], modelBones["mixamorig:RightLeg"], mappedSet, null, clothRootSet);
            AddSegmentChain("LeftCalf", modelBones["mixamorig:LeftLeg"], modelBones["mixamorig:LeftFoot"], mappedSet, null, clothRootSet);
            AddSegmentChain("RightCalf", modelBones["mixamorig:RightLeg"], modelBones["mixamorig:RightFoot"], mappedSet, null, clothRootSet);

            leftHandAdapted = RegisterAdaptedBone(modelBones["mixamorig:LeftHand"]);
            rightHandAdapted = RegisterAdaptedBone(modelBones["mixamorig:RightHand"]);
        }

        void AddSegmentChain(string kind, Transform startParent, Transform endChild,
            HashSet<Transform> mappedSet, HashSet<Transform> allowedMappedHelpers, HashSet<Transform> clothRootSet)
        {
            if (!startParent || !endChild || startParent == endChild) return;
            var path = new List<Transform>();
            for (Transform cur = endChild; cur && cur != startParent; cur = cur.parent)
            {
                path.Add(cur);
                if (path.Count > 8) return;
            }
            if (path.Count == 0 || path[path.Count - 1].parent != startParent) return;
            path.Reverse();

            SegmentChain chain = segmentChains.FirstOrDefault(x => x.Kind == kind);
            if (chain == null)
            {
                chain = new SegmentChain { Kind = kind };
                segmentChains.Add(chain);
            }

            Transform headBone = modelBones["mixamorig:Head"];
            foreach (Transform node in path)
            {
                Transform parent = node.parent;
                var link = new SegmentLink
                {
                    Parent = parent,
                    Child = RegisterAdaptedBone(node)
                };
                Vector3 segWorld = parent.TransformVector(node.localPosition);
                for (int i = 0; i < parent.childCount; i++)
                {
                    Transform sibling = parent.GetChild(i);
                    if (sibling == node || sibling == headBone || clothRootSet.Contains(sibling)) continue;
                    bool isMapped = mappedSet.Contains(sibling);
                    if (isMapped && (allowedMappedHelpers == null || !allowedMappedHelpers.Contains(sibling))) continue;

                    // Zero-offset twist carrier (e.g. Kafka Skn_L/R_ForeArm_Twist01 -> Twist02/Twist03):
                    // inspect direct children strictly collinear with the limb segment axis so wrist cuffs
                    // translate seamlessly with forearm scaling without touching off-axis coat sleeves.
                    if (!isMapped && sibling.localPosition.sqrMagnitude < 1e-6f && sibling.childCount > 0)
                    {
                        Vector3 segInSibling = sibling.InverseTransformVector(segWorld);
                        float segLenSq = segInSibling.sqrMagnitude;
                        if (segLenSq > 1e-8f)
                        {
                            float segLen = Mathf.Sqrt(segLenSq);
                            for (int j = 0; j < sibling.childCount; j++)
                            {
                                Transform grand = sibling.GetChild(j);
                                if (grand == headBone || mappedSet.Contains(grand) || clothRootSet.Contains(grand)) continue;
                                float t = Vector3.Dot(grand.localPosition, segInSibling) / segLenSq;
                                if (t <= 1e-4f || t > 1.05f) continue;
                                Vector3 perp = grand.localPosition - segInSibling * t;
                                if (perp.magnitude / segLen < 0.05f)
                                {
                                    link.Helpers.Add(new SegmentHelper
                                    {
                                        Bone = RegisterAdaptedBone(grand),
                                        SegmentAxisLocal = segInSibling
                                    });
                                }
                            }
                        }
                        continue;
                    }

                    // Verify sibling actually projects forward along this bone segment.
                    NVector proj = BodyFitMath.ProjectHelperOffset(N(sibling.localPosition), N(node.localPosition), 1.1f);
                    if (NVector.DistanceSquared(proj, N(sibling.localPosition)) > 1e-10f)
                    {
                        link.Helpers.Add(new SegmentHelper
                        {
                            Bone = RegisterAdaptedBone(sibling),
                            SegmentAxisLocal = node.localPosition
                        });
                    }
                }
                chain.Links.Add(link);
            }
        }

        void PrepareClothChains(Transform root, HashSet<Transform> clothRootSet)
        {
            Transform hips = modelBones["mixamorig:Hips"];
            Transform spine = modelBones["mixamorig:Spine"];
            Transform neck = modelBones["mixamorig:Neck"];
            Transform lForeArm = modelBones["mixamorig:LeftForeArm"];
            Transform rForeArm = modelBones["mixamorig:RightForeArm"];
            Transform lHand = modelBones["mixamorig:LeftHand"];
            Transform rHand = modelBones["mixamorig:RightHand"];
            Transform lThigh = modelBones["mixamorig:LeftUpLeg"];
            Transform rThigh = modelBones["mixamorig:RightUpLeg"];
            Transform lKnee = modelBones["mixamorig:LeftLeg"];
            Transform rKnee = modelBones["mixamorig:RightLeg"];
            Transform lFoot = modelBones["mixamorig:LeftFoot"];
            Transform rFoot = modelBones["mixamorig:RightFoot"];

            Vector3 thighMidWorld = 0.5f * (lThigh.position + rThigh.position);
            Vector3 upWorld = (modelBones["mixamorig:Head"].position - thighMidWorld).normalized;
            float hipWidth = Vector3.Distance(lThigh.position, rThigh.position);
            float thighRadius = hipWidth * 0.48f;
            float calfRadius = hipWidth * 0.33f;

            var bindCapsules = new List<BodyFitMath.Capsule>
            {
                new BodyFitMath.Capsule(N(lThigh.position), N(lKnee.position), thighRadius),
                new BodyFitMath.Capsule(N(rThigh.position), N(rKnee.position), thighRadius),
                new BodyFitMath.Capsule(N(lKnee.position), N(lFoot.position), calfRadius),
                new BodyFitMath.Capsule(N(rKnee.position), N(rFoot.position), calfRadius)
            };

            var byName = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (!byName.ContainsKey(t.name)) byName.Add(t.name, t);

            int skirtCount = 0, ribbonCount = 0, cuffCount = 0;
            skirtCount += AddClothGroup(profile.SkirtChainRoots, ClothKind.Skirt, byName, clothRootSet, bindCapsules,
                hips, spine, neck, lForeArm, rForeArm, lHand, rHand, thighMidWorld, upWorld);
            ribbonCount += AddClothGroup(profile.RibbonChainRoots, ClothKind.Ribbon, byName, clothRootSet, bindCapsules,
                hips, spine, neck, lForeArm, rForeArm, lHand, rHand, thighMidWorld, upWorld);
            cuffCount += AddClothGroup(profile.CuffChainRoots, ClothKind.Cuff, byName, clothRootSet, bindCapsules,
                hips, spine, neck, lForeArm, rForeArm, lHand, rHand, thighMidWorld, upWorld);

            if (clothChains.Count > 0)
                Log("CLOTH AVOIDANCE ready model=" + profile.Name + " chains=" + clothChains.Count +
                    " skirtBones=" + skirtCount + " ribbonBones=" + ribbonCount + " cuffBones=" + cuffCount);
        }

        int AddClothGroup(string[] rootNames, ClothKind kind, Dictionary<string, Transform> byName,
            HashSet<Transform> clothRootSet, List<BodyFitMath.Capsule> bindCapsules,
            Transform hips, Transform spine, Transform neck,
            Transform lForeArm, Transform rForeArm, Transform lHand, Transform rHand,
            Vector3 thighMidWorld, Vector3 upWorld)
        {
            if (rootNames == null || rootNames.Length == 0) return 0;
            int addedBones = 0;
            foreach (string rootName in rootNames)
            {
                Transform start;
                if (!byName.TryGetValue(rootName, out start) || !start) continue;
                clothRootSet.Add(start);
                var chain = new ClothChain
                {
                    RootName = rootName,
                    Kind = kind,
                    RequiresKafkaCoat = profile.IsKafka && rootName.IndexOf("Coat", StringComparison.OrdinalIgnoreCase) >= 0
                };

                var rawChain = new List<Transform>();
                string stem = ChainStem(rootName);
                Transform cur = start;
                while (cur && rawChain.Count < 10)
                {
                    rawChain.Add(cur);
                    cur = FindNextChainChild(cur, stem);
                }

                bool onLeftArm = start.IsChildOf(lForeArm);
                bool onRightArm = start.IsChildOf(rForeArm);

                for (int i = 0; i < rawChain.Count; i++)
                {
                    Transform bone = rawChain[i];
                    Vector3 tipWorld;
                    if (i + 1 < rawChain.Count)
                    {
                        tipWorld = rawChain[i + 1].position;
                    }
                    else if (i > 0)
                    {
                        Vector3 prevDelta = bone.position - rawChain[i - 1].position;
                        tipWorld = bone.position + prevDelta * 0.65f;
                    }
                    else
                    {
                        tipWorld = bone.position - upWorld * 0.05f;
                    }

                    Vector3 localTip = bone.InverseTransformPoint(tipWorld);
                    if (localTip.sqrMagnitude < 1e-8f) continue;

                    Vector3 midWorld = 0.5f * (bone.position + tipWorld);
                    Transform outwardFrame;
                    Vector3 outwardWorld;
                    if (kind == ClothKind.Skirt)
                    {
                        outwardFrame = hips;
                        Vector3 radial = midWorld - thighMidWorld;
                        radial -= upWorld * Vector3.Dot(radial, upWorld);
                        if (radial.sqrMagnitude < 1e-6f) radial = bone.position - thighMidWorld;
                        outwardWorld = radial.sqrMagnitude > 1e-6f ? radial.normalized : Vector3.forward;
                    }
                    else
                    {
                        outwardFrame = bone.parent ? bone.parent : hips;
                        if (onLeftArm || onRightArm)
                        {
                            Transform fA = onLeftArm ? lForeArm : rForeArm;
                            Transform hA = onLeftArm ? lHand : rHand;
                            Vector3 closest = U(BodyFitMath.ClosestPointOnSegment(N(midWorld), N(fA.position), N(hA.position)));
                            Vector3 radial = midWorld - closest;
                            Vector3 forearmDir = (hA.position - fA.position).normalized;
                            Vector3 dir = radial.sqrMagnitude > 1e-6f ? radial.normalized : upWorld;
                            if (kind == ClothKind.Cuff)
                                dir = (dir - forearmDir * 0.35f).normalized;
                            outwardWorld = dir;
                        }
                        else
                        {
                            Vector3 closest = U(BodyFitMath.ClosestPointOnSegment(N(midWorld), N(spine.position), N(neck.position)));
                            Vector3 radial = midWorld - closest;
                            radial -= upWorld * Vector3.Dot(radial, upWorld);
                            outwardWorld = radial.sqrMagnitude > 1e-6f ? radial.normalized : Vector3.forward;
                        }
                    }

                    Vector3 outwardLocal = outwardFrame.InverseTransformDirection(outwardWorld);
                    if (outwardLocal.sqrMagnitude < 1e-6f) outwardLocal = Vector3.forward;
                    else outwardLocal.Normalize();

                    float minNormDist = float.PositiveInfinity;
                    foreach (var c in bindCapsules)
                    {
                        float dTip = BodyFitMath.DistanceToSegment(N(tipWorld), c.A, c.B) / c.Radius;
                        float dMid = BodyFitMath.DistanceToSegment(N(midWorld), c.A, c.B) / c.Radius;
                        minNormDist = Math.Min(minNormDist, Math.Min(dTip, dMid));
                    }
                    float selfRadiusScale = Mathf.Clamp(minNormDist * 0.92f, 0.35f, 1.0f);

                    float maxDeg = kind == ClothKind.Cuff ? 40f
                        : kind == ClothKind.Ribbon ? 55f
                        : (i == 0 ? 75f : 55f);

                    chain.Bones.Add(new ClothBone
                    {
                        Bone = bone,
                        OutwardFrame = outwardFrame,
                        RestLocalRotation = bone.localRotation,
                        LocalTipOffset = localTip,
                        OutwardHintLocal = outwardLocal,
                        SelfRadiusScale = selfRadiusScale,
                        DrapeWeight = kind == ClothKind.Ribbon ? (i == 0 ? 0.70f : 0.85f) : 0f,
                        MaxAngleDeg = maxDeg
                    });
                    addedBones++;
                }
                if (chain.Bones.Count > 0) clothChains.Add(chain);
            }
            return addedBones;
        }

        static string ChainStem(string rootName)
        {
            if (rootName.EndsWith("_01", StringComparison.Ordinal))
                return rootName.Substring(0, rootName.Length - 2);
            return rootName + ".";
        }

        static Transform FindNextChainChild(Transform parent, string stem)
        {
            Transform matched = null;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child.name.StartsWith(stem, StringComparison.Ordinal))
                {
                    if (matched != null) return null;
                    matched = child;
                }
            }
            if (matched != null) return matched;
            return parent.childCount == 1 ? parent.GetChild(0) : null;
        }

        void InitializeBodyFitForRig(Rig source, Dictionary<string, BindPose> sourceBind,
            Dictionary<string, Transform> sourceByModelName, Dictionary<string, Pair> pairsByModel)
        {
            gameLeftUpLeg = sourceByModelName["mixamorig:LeftUpLeg"];
            gameRightUpLeg = sourceByModelName["mixamorig:RightUpLeg"];
            gameHeadTransform = sourceByModelName["mixamorig:Head"];
            gameLeftArmTransform = sourceByModelName["mixamorig:LeftArm"];
            gameRightArmTransform = sourceByModelName["mixamorig:RightArm"];

            // On native bip01, bip01 L/R Foot are direct children of bip01 L/R Calfxx (knee pivot),
            // which are direct children of bip01 L/R Thigh, and FinalIK drives Calfxx directly.
            // Use Calfxx for pose-invariant leg measurement AND live thigh/calf direction tracking.
            Transform lf = sourceByModelName["mixamorig:LeftFoot"];
            Transform rf = sourceByModelName["mixamorig:RightFoot"];
            gameLeftKneePivot = lf && lf.parent && lf.parent.parent == gameLeftUpLeg ? lf.parent : sourceByModelName["mixamorig:LeftLeg"];
            gameRightKneePivot = rf && rf.parent && rf.parent.parent == gameRightUpLeg ? rf.parent : sourceByModelName["mixamorig:RightLeg"];
            if (gameLeftKneePivot)
            {
                pairsByModel["mixamorig:LeftUpLeg"].GameTip = gameLeftKneePivot;
                pairsByModel["mixamorig:LeftLeg"].GameOrigin = gameLeftKneePivot;
            }
            if (gameRightKneePivot)
            {
                pairsByModel["mixamorig:RightUpLeg"].GameTip = gameRightKneePivot;
                pairsByModel["mixamorig:RightLeg"].GameOrigin = gameRightKneePivot;
            }

            Transform neck = sourceByModelName["mixamorig:Neck"];
            gameNeck1Pivot = gameHeadTransform && gameHeadTransform.parent && gameHeadTransform.parent.parent == neck
                ? gameHeadTransform.parent : null;

            gameLeftMiddle1 = UniqueChild(source.Bones["bip01 L Hand"], HandRig.Native(0, 2, 0));
            gameRightMiddle1 = UniqueChild(source.Bones["bip01 R Hand"], HandRig.Native(1, 2, 0));

            var foundManagers = source.Root.GetComponentsInChildren<CustomDataInputCustomManager>(true);
            nativeBodyManager = foundManagers.Length == 1 ? foundManagers[0] : null;

            var refPos = new Dictionary<string, NVector>(StringComparer.Ordinal);
            foreach (var item in sourceBind)
                refPos.Add(item.Key, N(source.PoseRoot.TransformVector(U(item.Value.Position))));

            var referenceDoc = SourceRigReference.LoadVerified(Paths.GameRootPath);
            if (referenceDoc != null && referenceDoc.Fingers != null)
            {
                foreach (var finger in referenceDoc.Fingers)
                {
                    if (finger.Model == "mixamorig:LeftHandMiddle1" || finger.Model == "mixamorig:RightHandMiddle1")
                    {
                        var p = new NVector(finger.Position[0], finger.Position[1], finger.Position[2]);
                        refPos[finger.Model] = N(source.PoseRoot.TransformVector(U(p)));
                    }
                }
            }

            if (!BodyFitMath.TryFromBindPositions(refPos, out sourceRefMetrics))
                throw new InvalidOperationException("Degenerate native bind metrics.");

            sourceRefSpineChain =
                NVector.Distance(refPos["mixamorig:Hips"], refPos["mixamorig:Spine"]) +
                NVector.Distance(refPos["mixamorig:Spine"], refPos["mixamorig:Spine1"]) +
                NVector.Distance(refPos["mixamorig:Spine1"], refPos["mixamorig:Spine2"]) +
                NVector.Distance(refPos["mixamorig:Spine2"], refPos["mixamorig:Neck"]) +
                NVector.Distance(refPos["mixamorig:Neck"], refPos["mixamorig:Head"]);

            // Build unified arm and leg two-bone IK contacts for ALL models.
            // Derive anatomical forward directly from authored foot->toe bind vectors in
            // hips-local bind space so knee/elbow fallback poles never depend on coordinate
            // handedness or stale live bone rotations during rebinds.
            limbContacts.Clear();
            NVector forwardHipsLocalN = BindForwardHipsLocal();
            Vector3 forwardHipsLocal = U(forwardHipsLocalN);
            Vector3 backwardHipsLocal = -forwardHipsLocal;

            foreach (string side in new[] { "Left", "Right" })
            {
                limbContacts.Add(new LimbContact
                {
                    IsArm = true,
                    Root = pairsByModel["mixamorig:" + side + "Arm"],
                    Mid = pairsByModel["mixamorig:" + side + "ForeArm"],
                    End = pairsByModel["mixamorig:" + side + "Hand"],
                    GameMidPivot = pairsByModel["mixamorig:" + side + "ForeArm"].Game,
                    GameHead = gameHeadTransform,
                    ModelHead = modelHeadTransform,
                    FallbackPoleHipsLocal = backwardHipsLocal
                });
                limbContacts.Add(new LimbContact
                {
                    IsArm = false,
                    Root = pairsByModel["mixamorig:" + side + "UpLeg"],
                    Mid = pairsByModel["mixamorig:" + side + "Leg"],
                    End = pairsByModel["mixamorig:" + side + "Foot"],
                    GameMidPivot = side == "Left" ? gameLeftKneePivot : gameRightKneePivot,
                    GameHead = gameHeadTransform,
                    ModelHead = modelHeadTransform,
                    FallbackPoleHipsLocal = forwardHipsLocal
                });
            }

            proportionPlanApplied = false;
            legEndpointCorrections = spineArcCorrections = 0;
            skirtPushBonesLastFrame = ribbonPushedLastFrame = cuffPushedLastFrame = partnerCapsuleCountLastFrame = 0;
            maxLegEndpointError = maxSpineArcDeg = maxHipAlignDeg = 0f;
            UpdateLiveBodyFit(source, true);
        }

        NVector BindForwardHipsLocal()
        {
            NVector up = modelBind["mixamorig:Head"].Position - BodyFitMath.ThighMidpoint(
                modelBind["mixamorig:LeftUpLeg"].Position, modelBind["mixamorig:RightUpLeg"].Position);
            NVector footForward = 0.5f * (
                (modelBind["mixamorig:LeftToeBase"].Position - modelBind["mixamorig:LeftFoot"].Position) +
                (modelBind["mixamorig:RightToeBase"].Position - modelBind["mixamorig:RightFoot"].Position));
            NVector upUnit, fwdUnit;
            if (RetargetMath.TryUnit(up, out upUnit))
                footForward -= upUnit * NVector.Dot(footForward, upUnit);
            if (!RetargetMath.TryUnit(footForward, out fwdUnit))
                fwdUnit = NVector.UnitZ;
            NQuaternion hipsBindRot = NQuaternion.Normalize(modelBind["mixamorig:Hips"].Rotation);
            NVector local = NVector.Transform(fwdUnit, NQuaternion.Inverse(hipsBindRot));
            NVector localUnit;
            return RetargetMath.TryUnit(local, out localUnit) ? localUnit : NVector.UnitZ;
        }

        bool SampleLiveSourceMetrics(Rig source, out BodyFitMath.RigMetrics live)
        {
            Transform hips = source.Bones["bip01 Pelvisxx"];
            Transform spine = source.Bones["bip01 Spine"];
            Transform spine1 = source.Bones["bip01 Spine1"];
            Transform spine2 = source.Bones["bip01 Spine2xx"];
            Transform neck = source.Bones["bip01 Neck"];
            Transform head = source.Bones["bip01 Head"];

            Transform lClav = source.Bones["bip01 L Clavicle"];
            Transform rClav = source.Bones["bip01 R Clavicle"];
            Transform lArm = source.Bones["bip01 L UpperArm"];
            Transform rArm = source.Bones["bip01 R UpperArm"];
            Transform lFore = source.Bones["bip01 L Forearm"];
            Transform rFore = source.Bones["bip01 R Forearm"];
            Transform lHand = source.Bones["bip01 L Hand"];
            Transform rHand = source.Bones["bip01 R Hand"];

            Transform lThigh = source.Bones["bip01 L Thigh"];
            Transform rThigh = source.Bones["bip01 R Thigh"];
            Transform lKnee = gameLeftKneePivot ? gameLeftKneePivot : source.Bones["bip01 L Calf"];
            Transform rKnee = gameRightKneePivot ? gameRightKneePivot : source.Bones["bip01 R Calf"];
            Transform lFoot = source.Bones["bip01 L Foot"];
            Transform rFoot = source.Bones["bip01 R Foot"];

            float neckLen = gameNeck1Pivot
                ? Vector3.Distance(neck.position, gameNeck1Pivot.position) + Vector3.Distance(gameNeck1Pivot.position, head.position)
                : Vector3.Distance(neck.position, head.position);

            float liveSpineChain =
                Vector3.Distance(hips.position, spine.position) +
                Vector3.Distance(spine.position, spine1.position) +
                Vector3.Distance(spine1.position, spine2.position) +
                Vector3.Distance(spine2.position, neck.position) +
                neckLen;
            float spineRatio = sourceRefSpineChain > 1e-5f ? liveSpineChain / sourceRefSpineChain : 1f;

            float lClavLen = Vector3.Distance(lClav.position, lArm.position);
            float rClavLen = Vector3.Distance(rClav.position, rArm.position);
            // Pose-invariant shoulder span along the collinear clavicle chain.
            float liveShoulderSpan = Vector3.Distance(lClav.position, rClav.position) + lClavLen + rClavLen;

            float liveLeftPalm = gameLeftMiddle1 ? Vector3.Distance(lHand.position, gameLeftMiddle1.position) : 0f;
            float liveRightPalm = gameRightMiddle1 ? Vector3.Distance(rHand.position, gameRightMiddle1.position) : 0f;

            return BodyFitMath.TryCombineLiveMetrics(
                sourceRefMetrics,
                spineRatio,
                Vector3.Distance(lThigh.position, rThigh.position),
                liveShoulderSpan,
                lClavLen, rClavLen,
                Vector3.Distance(lThigh.position, lKnee.position),
                Vector3.Distance(rThigh.position, rKnee.position),
                Vector3.Distance(lKnee.position, lFoot.position),
                Vector3.Distance(rKnee.position, rFoot.position),
                Vector3.Distance(lArm.position, lFore.position),
                Vector3.Distance(rArm.position, rFore.position),
                Vector3.Distance(lFore.position, lHand.position),
                Vector3.Distance(rFore.position, rHand.position),
                liveLeftPalm,
                liveRightPalm,
                out live);
        }

        void UpdateLiveBodyFit(Rig source, bool force)
        {
            if (source == null || !ownedRoot) return;
            BodyFitMath.RigMetrics live;
            if (!SampleLiveSourceMetrics(source, out live)) return;
            lastSourceLiveMetrics = live;

            BodyFitMath.ProportionPlan plan;
            if (!BodyFitMath.TryBuildPlan(sourceRefMetrics, live, modelBindMetrics, enableBodyFit, out plan)) return;
            if (!force && proportionPlanApplied && !BodyFitMath.PlanChanged(activeProportionPlan, plan, 2e-4f)) return;

            ApplyProportionPlan(plan);
        }

        void ApplyProportionPlan(BodyFitMath.ProportionPlan plan)
        {
            activeProportionPlan = plan;
            proportionPlanApplied = true;
            scale = plan.RootScale;
            statureScale = plan.RootScale;
            ownedRoot.transform.localScale = baseScale * plan.RootScale;

            // Reset every adapted bone to its authored initial local position & scale first so
            // changes are always deterministic and never accumulate.
            foreach (var entry in adaptedBones.Values)
            {
                entry.TargetLocalPosition = entry.InitialLocalPosition;
                entry.TargetLocalScale = entry.InitialLocalScale;
                entry.Bone.localPosition = entry.InitialLocalPosition;
                entry.Bone.localScale = entry.InitialLocalScale;
            }

            if (pelvisFit != null)
            {
                pelvisFit.LeftUpLeg.TargetLocalPosition = pelvisFit.ThighMidLocal + pelvisFit.HalfSpanLocal * plan.HipWidthScale;
                pelvisFit.RightUpLeg.TargetLocalPosition = pelvisFit.ThighMidLocal - pelvisFit.HalfSpanLocal * plan.HipWidthScale;
                pelvisFit.LeftUpLeg.Bone.localPosition = pelvisFit.LeftUpLeg.TargetLocalPosition;
                pelvisFit.RightUpLeg.Bone.localPosition = pelvisFit.RightUpLeg.TargetLocalPosition;

                if (pelvisFit.Spine != null)
                {
                    Vector3 spineAboveThighs = pelvisFit.Spine.InitialLocalPosition - pelvisFit.ThighMidLocal;
                    pelvisFit.Spine.TargetLocalPosition = pelvisFit.ThighMidLocal + spineAboveThighs * plan.TorsoScale;
                    pelvisFit.Spine.Bone.localPosition = pelvisFit.Spine.TargetLocalPosition;
                }

                NVector mid = N(pelvisFit.ThighMidLocal);
                NVector half = N(pelvisFit.HalfSpanLocal);
                foreach (var helper in pelvisFit.LateralHelpers)
                {
                    helper.TargetLocalPosition = U(BodyFitMath.ProjectLateralOffset(N(helper.InitialLocalPosition), mid, half, plan.HipWidthScale));
                    helper.Bone.localPosition = helper.TargetLocalPosition;
                }
            }

            foreach (var chain in segmentChains)
            {
                float ratio = PlanRatioForKind(plan, chain.Kind);
                foreach (var link in chain.Links)
                {
                    link.Child.TargetLocalPosition = link.Child.InitialLocalPosition * ratio;
                    link.Child.Bone.localPosition = link.Child.TargetLocalPosition;
                    foreach (var helper in link.Helpers)
                    {
                        helper.Bone.TargetLocalPosition = U(BodyFitMath.ProjectHelperOffset(
                            N(helper.Bone.InitialLocalPosition), N(helper.SegmentAxisLocal), ratio));
                        helper.Bone.Bone.localPosition = helper.Bone.TargetLocalPosition;
                    }
                }
            }

            // Strictly uniform scale on terminal Hand joints (never Head) so oversized anime
            // palms match native interaction clearance without introducing shear.
            if (leftHandAdapted != null)
            {
                leftHandAdapted.TargetLocalScale = leftHandAdapted.InitialLocalScale * plan.LeftHandScale;
                leftHandAdapted.Bone.localScale = leftHandAdapted.TargetLocalScale;
            }
            if (rightHandAdapted != null)
            {
                rightHandAdapted.TargetLocalScale = rightHandAdapted.InitialLocalScale * plan.RightHandScale;
                rightHandAdapted.Bone.localScale = rightHandAdapted.TargetLocalScale;
            }

            // Refresh exact world limb lengths after root scale and bone position updates.
            foreach (var limb in limbContacts)
            {
                limb.UpperLength = Vector3.Distance(limb.Root.Model.position, limb.Mid.Model.position);
                limb.LowerLength = Vector3.Distance(limb.Mid.Model.position, limb.End.Model.position);
            }
        }

        static float PlanRatioForKind(BodyFitMath.ProportionPlan plan, string kind)
        {
            switch (kind)
            {
                case "Torso": return plan.TorsoScale;
                case "Neck": return plan.NeckScale;
                case "LeftClavicle": return plan.LeftClavicleScale;
                case "RightClavicle": return plan.RightClavicleScale;
                case "LeftUpperArm": return plan.LeftUpperArmScale;
                case "RightUpperArm": return plan.RightUpperArmScale;
                case "LeftForearm": return plan.LeftForearmScale;
                case "RightForearm": return plan.RightForearmScale;
                case "LeftThigh": return plan.LeftThighScale;
                case "RightThigh": return plan.RightThighScale;
                case "LeftCalf": return plan.LeftCalfScale;
                case "RightCalf": return plan.RightCalfScale;
                default: return 1f;
            }
        }

        void ResetBodyFitAndSkirts()
        {
            foreach (var entry in adaptedBones.Values)
            {
                if (!entry.Bone) continue;
                entry.Bone.localPosition = entry.InitialLocalPosition;
                entry.Bone.localScale = entry.InitialLocalScale;
                entry.TargetLocalPosition = entry.InitialLocalPosition;
                entry.TargetLocalScale = entry.InitialLocalScale;
            }
            ResetSkirtChains();
            proportionPlanApplied = false;
        }

        void ResetSkirtChains()
        {
            foreach (var chain in clothChains)
                foreach (var item in chain.Bones)
                    if (item.Bone) item.Bone.localRotation = item.RestLocalRotation;
            skirtPushBonesLastFrame = ribbonPushedLastFrame = cuffPushedLastFrame = 0;
        }

        void VerifyAdaptedBoneInvariant(Pair pair)
        {
            AdaptedBone adapted;
            bool hasAdapted = adaptedBones.TryGetValue(pair.Model, out adapted);
            Vector3 expectedScale = hasAdapted ? adapted.TargetLocalScale : pair.InitialLocalScale;
            if ((pair.Model.localScale - expectedScale).sqrMagnitude > 1e-10f)
                throw new InvalidOperationException("Model bone scale changed: " + pair.Definition.Model);
            Vector3 expectedPos = hasAdapted ? adapted.TargetLocalPosition : pair.InitialLocalPosition;
            if ((pair.Model.localPosition - expectedPos).sqrMagnitude > 1e-8f)
                throw new InvalidOperationException("Model bone translation drifted unexpectedly: " + pair.Definition.Model);
        }

        void AlignPelvisAnchor()
        {
            // Align both the hip-socket axis (LeftUpLeg - RightUpLeg) and midpoint (ThighMid).
            // On native bip01, L/R Thigh are children of bip01 Spine rather than bip01 Pelvisxx,
            // so independent Spine-vs-Pelvis rotation shifts native hip sockets off modelHips.
            if (gameLeftUpLeg && gameRightUpLeg && modelLeftUpLeg && modelRightUpLeg)
            {
                if (modelHips && modelSpineTransform)
                {
                    NQuaternion hipSwing;
                    float deg;
                    if (BodyFitMath.TryAlignHipSocketLine(
                        N(modelLeftUpLeg.position - modelRightUpLeg.position),
                        N(gameLeftUpLeg.position - gameRightUpLeg.position),
                        0.2f, 35f, out hipSwing, out deg))
                    {
                        Quaternion spineRot = modelSpineTransform.rotation;
                        Quaternion lThighRot = modelLeftUpLeg.rotation;
                        Quaternion rThighRot = modelRightUpLeg.rotation;
                        modelHips.rotation = U(hipSwing) * modelHips.rotation;
                        modelSpineTransform.rotation = spineRot;
                        modelLeftUpLeg.rotation = lThighRot;
                        modelRightUpLeg.rotation = rThighRot;
                        if (deg > maxHipAlignDeg) maxHipAlignDeg = deg;
                    }
                }
                Vector3 gameAnchor = 0.5f * (gameLeftUpLeg.position + gameRightUpLeg.position);
                Vector3 modelAnchor = 0.5f * (modelLeftUpLeg.position + modelRightUpLeg.position);
                ownedRoot.transform.position += gameAnchor - modelAnchor;
                hipError = Vector3.Distance(gameAnchor, 0.5f * (modelLeftUpLeg.position + modelRightUpLeg.position));
            }
            else
            {
                ownedRoot.transform.position += gameHips.position - modelHips.position;
                hipError = Vector3.Distance(gameHips.position, modelHips.position);
            }
        }

        void ApplySpineArcAlignment()
        {
            if (!enableBodyFit || !modelSpineTransform || !modelSpine1Transform || !modelSpine2Transform ||
                !modelNeckTransform || !modelHeadTransform || !modelLeftArmTransform || !modelRightArmTransform ||
                !modelLeftHandTransform || !modelRightHandTransform || !gameLeftArmTransform || !gameRightArmTransform ||
                !modelLeftUpLeg || !modelRightUpLeg)
                return;

            Vector3 anchor = 0.5f * (modelLeftUpLeg.position + modelRightUpLeg.position);
            Vector3 currentShoulderMid = 0.5f * (modelLeftArmTransform.position + modelRightArmTransform.position);
            Vector3 desiredShoulderMid = 0.5f * (gameLeftArmTransform.position + gameRightArmTransform.position);

            NQuaternion corrN;
            float appliedDeg;
            if (!BodyFitMath.TryComputeSpineArcCorrection(N(anchor), N(currentShoulderMid), N(desiredShoulderMid),
                0.5f, 12f, out corrN, out appliedDeg))
                return;

            Quaternion neckRot = modelNeckTransform.rotation;
            Quaternion headRot = modelHeadTransform.rotation;
            Quaternion leftHandRot = modelLeftHandTransform.rotation;
            Quaternion rightHandRot = modelRightHandTransform.rotation;

            Quaternion corr = U(corrN);
            modelSpineTransform.rotation = Quaternion.Slerp(Quaternion.identity, corr, 0.50f) * modelSpineTransform.rotation;
            modelSpine1Transform.rotation = Quaternion.Slerp(Quaternion.identity, corr, 0.35f) * modelSpine1Transform.rotation;
            modelSpine2Transform.rotation = Quaternion.Slerp(Quaternion.identity, corr, 0.15f) * modelSpine2Transform.rotation;

            modelNeckTransform.rotation = neckRot;
            modelHeadTransform.rotation = headRot;
            modelLeftHandTransform.rotation = leftHandRot;
            modelRightHandTransform.rotation = rightHandRot;

            spineArcCorrections++;
            if (appliedDeg > maxSpineArcDeg) maxSpineArcDeg = appliedDeg;
        }

        void ApplyLimbEndpointCorrection()
        {
            float sourceHeight = lastSourceLiveMetrics.TorsoSpan > 1e-5f
                ? lastSourceLiveMetrics.TorsoSpan
                : Vector3.Distance(gameHips.position, gameHeadTransform.position);
            if (sourceHeight <= 1e-5f) return;

            foreach (var limb in limbContacts)
            {
                if (!limb.IsArm && !enableBodyFit) continue;
                if (limb.UpperLength <= 1e-5f || limb.LowerLength <= 1e-5f) continue;

                Vector3 destination = limb.End.Game.position;
                float headWeight = 0f;
                if (limb.IsArm && limb.GameHead && limb.ModelHead)
                {
                    float relativeDistance = Vector3.Distance(limb.End.Game.position, limb.GameHead.position) / sourceHeight;
                    headWeight = RetargetMath.HeadContactWeight(relativeDistance);
                    if (headWeight > 0f)
                    {
                        Vector3 contact = U(BodyFitMath.ComputeHeadRelativeContact(
                            N(limb.ModelHead.position), N(limb.GameHead.position), N(limb.End.Game.position)));
                        destination = Vector3.Lerp(destination, contact, headWeight);
                    }
                }

                float relativeError = Vector3.Distance(limb.End.Model.position, destination) / sourceHeight;
                float endpointWeight = BodyFitMath.LimbCorrectionWeight(relativeError, 0.006f, 0.024f, 1.0f);
                float weight = Math.Max(headWeight, endpointWeight);
                if (weight <= 0f) continue;

                Vector3 requested = Vector3.Lerp(limb.End.Model.position, destination, weight);
                Vector3 rootPos = limb.Root.Model.position;
                Vector3 fallbackPoleWorld = modelHips.TransformDirection(limb.FallbackPoleHipsLocal);
                Transform gameMid = limb.GameMidPivot ? limb.GameMidPivot : limb.Mid.Game;
                NVector poleGuide = BodyFitMath.SelectPoleGuide(
                    N(rootPos), N(requested),
                    N(limb.Root.Game.position), N(gameMid.position), N(limb.End.Game.position),
                    N(limb.Mid.Model.position), N(fallbackPoleWorld));

                NVector solvedMid, reachableEnd;
                bool exact;
                if (!RetargetMath.TrySolveTwoBone(N(rootPos), N(requested), poleGuide,
                    limb.UpperLength, limb.LowerLength, out solvedMid, out reachableEnd, out exact))
                    continue;

                Quaternion endRotation = limb.End.Model.rotation;
                Vector3 currentUpper = limb.Mid.Model.position - rootPos;
                Vector3 desiredUpper = U(solvedMid) - rootPos;
                if (currentUpper.sqrMagnitude <= 1e-10f || desiredUpper.sqrMagnitude <= 1e-10f) continue;
                limb.Root.Model.rotation = Quaternion.FromToRotation(currentUpper, desiredUpper) * limb.Root.Model.rotation;

                Vector3 currentLower = limb.End.Model.position - limb.Mid.Model.position;
                Vector3 desiredLower = U(reachableEnd) - limb.Mid.Model.position;
                if (currentLower.sqrMagnitude <= 1e-10f || desiredLower.sqrMagnitude <= 1e-10f) continue;
                limb.Mid.Model.rotation = Quaternion.FromToRotation(currentLower, desiredLower) * limb.Mid.Model.rotation;
                limb.End.Model.rotation = endRotation;

                float residual = Vector3.Distance(limb.End.Model.position, destination) / sourceHeight;
                if (limb.IsArm)
                {
                    maxArmEndpointError = Math.Max(maxArmEndpointError, residual);
                    armEndpointCorrections++;
                    if (headWeight > 0f)
                    {
                        maxHeadContactEndpointError = Math.Max(maxHeadContactEndpointError,
                            Vector3.Distance(limb.End.Model.position, U(reachableEnd)));
                        headContactFrames++;
                        if (!exact) clampedHeadContactFrames++;
                    }
                }
                else
                {
                    maxLegEndpointError = Math.Max(maxLegEndpointError, residual);
                    legEndpointCorrections++;
                }
            }
        }

        void DiscoverPartnerRigs()
        {
            partnerRigs.Clear();
            CustomDataInputCustomManager_PC[] pcs;
            try { pcs = UnityEngine.Object.FindObjectsOfType<CustomDataInputCustomManager_PC>(); }
            catch { return; }

            var seenRoots = new HashSet<Transform>();
            foreach (var pc in pcs)
            {
                if (!pc || !pc.gameObject.activeInHierarchy || !pc.gameObject.scene.IsValid() || !pc.gameObject.scene.isLoaded)
                    continue;
                Transform root = pc.transform;
                if ((rig != null && (root == rig.Root || root.IsChildOf(rig.Root))) ||
                    (ownedRoot && root.IsChildOf(ownedRoot.transform)) ||
                    !seenRoots.Add(root))
                    continue;

                var pr = ExtractPartnerRig(pc.name, root);
                if (pr != null) partnerRigs.Add(pr);
            }

            string signature = string.Join(",", partnerRigs.Select(x => x.Name).ToArray());
            if (signature != lastPartnerSignature)
            {
                lastPartnerSignature = signature;
                Log("PARTNER RIGS active=" + partnerRigs.Count + (signature.Length > 0 ? " [" + signature + "]" : ""));
            }
        }

        static PartnerRig ExtractPartnerRig(string name, Transform root)
        {
            Transform pelvis = null, spine2 = null;
            Transform lThigh = null, rThigh = null, lCalf = null, rCalf = null, lFoot = null, rFoot = null;
            Transform lUpperArm = null, rUpperArm = null, lForeArm = null, rForeArm = null, lHand = null, rHand = null;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(false))
            {
                string low = t.name.ToLowerInvariant();
                if (low.Contains("twist") || low.Contains("del") || low.Contains("coll") || low.Contains("dummy") ||
                    low.Contains("hs0") || low.Contains("hs_") || low.Contains("bp_") || low.Contains("rcv") ||
                    low.Contains("peni") || low.Contains("tama") || low.Contains("cam") || low.Contains("moza") ||
                    low.Contains("finger"))
                    continue;
                if (!pelvis && low.Contains("pelvis")) pelvis = t;
                else if (!spine2 && (low.Contains("spine2") || low.Contains("chest"))) spine2 = t;
                else if (!lThigh && (low.Contains("l thigh") || low.Contains("thigh_l") || low.Contains("upper_leg.l"))) lThigh = t;
                else if (!rThigh && (low.Contains("r thigh") || low.Contains("thigh_r") || low.Contains("upper_leg.r"))) rThigh = t;
                else if (!lCalf && (low.Contains("l calf") || low.Contains("calf_l") || low.Contains("lower_leg.l"))) lCalf = t;
                else if (!rCalf && (low.Contains("r calf") || low.Contains("calf_r") || low.Contains("lower_leg.r"))) rCalf = t;
                else if (!lFoot && !low.Contains("toe") && (low.Contains("l foot") || low.Contains("foot_l") || low.Contains("foot.l"))) lFoot = t;
                else if (!rFoot && !low.Contains("toe") && (low.Contains("r foot") || low.Contains("foot_r") || low.Contains("foot.r"))) rFoot = t;
                else if (!lUpperArm && (low.Contains("l upperarm") || low.Contains("upperarm_l") || low.Contains("upper_arm.l"))) lUpperArm = t;
                else if (!rUpperArm && (low.Contains("r upperarm") || low.Contains("upperarm_r") || low.Contains("upper_arm.r"))) rUpperArm = t;
                else if (!lForeArm && (low.Contains("l forearm") || low.Contains("forearm_l") || low.Contains("lower_arm.l"))) lForeArm = t;
                else if (!rForeArm && (low.Contains("r forearm") || low.Contains("forearm_r") || low.Contains("lower_arm.r"))) rForeArm = t;
                else if (!lHand && (low.Contains("l hand") || low.Contains("hand_l") || low.Contains("hand.l"))) lHand = t;
                else if (!rHand && (low.Contains("r hand") || low.Contains("hand_r") || low.Contains("hand.r"))) rHand = t;
            }

            if (lFoot && lFoot.parent && lFoot.parent != lThigh && lFoot.parent.parent == lThigh) lCalf = lFoot.parent;
            if (rFoot && rFoot.parent && rFoot.parent != rThigh && rFoot.parent.parent == rThigh) rCalf = rFoot.parent;
            if (!lThigh || !rThigh || !lCalf || !rCalf) return null;

            return new PartnerRig
            {
                Name = name,
                Root = root,
                Pelvis = pelvis,
                Spine2 = spine2,
                LeftThigh = lThigh,
                RightThigh = rThigh,
                LeftKnee = lCalf,
                RightKnee = rCalf,
                LeftFoot = lFoot,
                RightFoot = rFoot,
                LeftUpperArm = lUpperArm,
                RightUpperArm = rUpperArm,
                LeftForeArm = lForeArm,
                RightForeArm = rForeArm,
                LeftHand = lHand,
                RightHand = rHand
            };
        }

        void BuildPartnerCapsules()
        {
            runtimePartnerCapsules.Clear();
            foreach (var pr in partnerRigs)
            {
                if (!pr.Root || !pr.Root.gameObject.activeInHierarchy ||
                    !pr.LeftThigh || !pr.RightThigh || !pr.LeftKnee || !pr.RightKnee ||
                    !pr.LeftThigh.gameObject.activeInHierarchy)
                    continue;
                float hipWidth = Vector3.Distance(pr.LeftThigh.position, pr.RightThigh.position);
                if (hipWidth < 0.05f || hipWidth > 0.60f) continue;

                float thighR = hipWidth * 0.52f;
                float calfR = hipWidth * 0.36f;
                float armR = hipWidth * 0.28f;
                float forearmR = hipWidth * 0.24f;
                runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.LeftThigh.position), N(pr.LeftKnee.position), thighR));
                runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.RightThigh.position), N(pr.RightKnee.position), thighR));
                if (pr.LeftFoot && pr.LeftFoot.gameObject.activeInHierarchy)
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.LeftKnee.position), N(pr.LeftFoot.position), calfR));
                if (pr.RightFoot && pr.RightFoot.gameObject.activeInHierarchy)
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.RightKnee.position), N(pr.RightFoot.position), calfR));
                if (pr.Pelvis && pr.Spine2 && pr.Pelvis.gameObject.activeInHierarchy && pr.Spine2.gameObject.activeInHierarchy)
                {
                    Vector3 abdomenStart = Vector3.Lerp(pr.Pelvis.position, pr.Spine2.position, 0.25f);
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(abdomenStart), N(pr.Spine2.position), hipWidth * 0.55f));
                }
                if (pr.LeftUpperArm && pr.LeftForeArm && pr.LeftUpperArm.gameObject.activeInHierarchy)
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.LeftUpperArm.position), N(pr.LeftForeArm.position), armR));
                if (pr.LeftForeArm && pr.LeftHand && pr.LeftForeArm.gameObject.activeInHierarchy)
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.LeftForeArm.position), N(pr.LeftHand.position), forearmR));
                if (pr.RightUpperArm && pr.RightForeArm && pr.RightUpperArm.gameObject.activeInHierarchy)
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.RightUpperArm.position), N(pr.RightForeArm.position), armR));
                if (pr.RightForeArm && pr.RightHand && pr.RightForeArm.gameObject.activeInHierarchy)
                    runtimePartnerCapsules.Add(new BodyFitMath.Capsule(N(pr.RightForeArm.position), N(pr.RightHand.position), forearmR));
            }
            partnerCapsuleCountLastFrame = runtimePartnerCapsules.Count;
        }

        void ApplySkirtAvoidance()
        {
            if (clothChains.Count == 0) return;
            if (!enableSkirtAvoidance)
            {
                if (skirtPushBonesLastFrame > 0 || ribbonPushedLastFrame > 0 || cuffPushedLastFrame > 0)
                    ResetSkirtChains();
                return;
            }

            Transform lThigh = modelBones["mixamorig:LeftUpLeg"];
            Transform rThigh = modelBones["mixamorig:RightUpLeg"];
            Transform lKnee = modelBones["mixamorig:LeftLeg"];
            Transform rKnee = modelBones["mixamorig:RightLeg"];
            Transform lFoot = modelBones["mixamorig:LeftFoot"];
            Transform rFoot = modelBones["mixamorig:RightFoot"];
            if (!lThigh || !rThigh || !lKnee || !rKnee || !lFoot || !rFoot) return;

            float hipWidth = Vector3.Distance(lThigh.position, rThigh.position);
            if (hipWidth <= 1e-5f) return;
            float thighRadius = hipWidth * 0.48f;
            float calfRadius = hipWidth * 0.33f;

            runtimeSelfCapsules.Clear();
            runtimeSelfCapsules.Add(new BodyFitMath.Capsule(N(lThigh.position), N(lKnee.position), thighRadius));
            runtimeSelfCapsules.Add(new BodyFitMath.Capsule(N(rThigh.position), N(rKnee.position), thighRadius));
            runtimeSelfCapsules.Add(new BodyFitMath.Capsule(N(lKnee.position), N(lFoot.position), calfRadius));
            runtimeSelfCapsules.Add(new BodyFitMath.Capsule(N(rKnee.position), N(rFoot.position), calfRadius));

            BuildPartnerCapsules();

            int skirtPushed = 0, ribbonActive = 0, cuffPushed = 0;
            bool kafkaCoatActive = !kafkaCoatRenderer || kafkaCoatRenderer.enabled;
            NVector gravityN = new NVector(0f, -1f, 0f);

            foreach (var chain in clothChains)
            {
                bool skip = chain.RequiresKafkaCoat && !kafkaCoatActive;
                foreach (var item in chain.Bones)
                {
                    if (!item.Bone || !item.OutwardFrame) continue;
                    item.Bone.localRotation = item.RestLocalRotation;
                    if (skip) continue;

                    Vector3 origin = item.Bone.position;
                    Vector3 tip = item.Bone.TransformPoint(item.LocalTipOffset);
                    Vector3 outward = item.OutwardFrame.TransformDirection(item.OutwardHintLocal);
                    bool moved = false;

                    if (chain.Kind == ClothKind.Ribbon)
                    {
                        NQuaternion drapeDelta;
                        NVector drapedTip;
                        if (BodyFitMath.TryDrapeRibbon(N(origin), N(tip), gravityN, N(outward),
                            item.DrapeWeight, 12f, 45f, out drapeDelta, out drapedTip))
                        {
                            item.Bone.rotation = U(drapeDelta) * item.Bone.rotation;
                            tip = item.Bone.TransformPoint(item.LocalTipOffset);
                            moved = true;
                        }
                    }

                    activeClothCapsules.Clear();
                    if (chain.Kind != ClothKind.Cuff)
                    {
                        for (int i = 0; i < runtimeSelfCapsules.Count; i++)
                        {
                            var c = runtimeSelfCapsules[i];
                            activeClothCapsules.Add(new BodyFitMath.Capsule(c.A, c.B, c.Radius * item.SelfRadiusScale));
                        }
                    }
                    for (int i = 0; i < runtimePartnerCapsules.Count; i++)
                        activeClothCapsules.Add(runtimePartnerCapsules[i]);

                    if (activeClothCapsules.Count > 0)
                    {
                        NQuaternion pushDelta;
                        NVector pushedTip;
                        if (BodyFitMath.TryPushSegmentOutOfCapsules(N(origin), N(tip), N(outward),
                            activeClothCapsules, 1.0f, item.MaxAngleDeg, out pushDelta, out pushedTip))
                        {
                            item.Bone.rotation = U(pushDelta) * item.Bone.rotation;
                            moved = true;
                        }
                    }

                    if (moved)
                    {
                        if (chain.Kind == ClothKind.Skirt) skirtPushed++;
                        else if (chain.Kind == ClothKind.Ribbon) ribbonActive++;
                        else cuffPushed++;
                    }
                }
            }
            skirtPushBonesLastFrame = skirtPushed;
            ribbonPushedLastFrame = ribbonActive;
            cuffPushedLastFrame = cuffPushed;
        }

        void DumpBodyFitDiagnostics()
        {
            string bodyHeightStr = nativeBodyManager ? nativeBodyManager.BodyHeight.ToString("F3") : "n/a";
            Log("BODY FIT enabled=" + enableBodyFit + " clothAvoidance=" + enableSkirtAvoidance +
                " nativeBodyHeight=" + bodyHeightStr +
                " liveHeightRatio=" + activeProportionPlan.LiveHeightRatio.ToString("F4") +
                " rootScale=" + activeProportionPlan.RootScale.ToString("F4") +
                " torso=" + activeProportionPlan.TorsoScale.ToString("F3") +
                " neck=" + activeProportionPlan.NeckScale.ToString("F3") +
                " hipW=" + activeProportionPlan.HipWidthScale.ToString("F3") +
                " shW=" + activeProportionPlan.ShoulderWidthScale.ToString("F3") +
                " armL=" + activeProportionPlan.LeftUpperArmScale.ToString("F3") + "/" + activeProportionPlan.LeftForearmScale.ToString("F3") +
                " legL=" + activeProportionPlan.LeftThighScale.ToString("F3") + "/" + activeProportionPlan.LeftCalfScale.ToString("F3") +
                " hand=" + activeProportionPlan.LeftHandScale.ToString("F3") + "/" + activeProportionPlan.RightHandScale.ToString("F3"));
            Log("LIMB IK armCorrections=" + armEndpointCorrections + " armResMax=" + maxArmEndpointError.ToString("F5") +
                " legCorrections=" + legEndpointCorrections + " legResMax=" + maxLegEndpointError.ToString("F5") +
                " spineArcCorrections=" + spineArcCorrections + " spineArcMaxDeg=" + maxSpineArcDeg.ToString("F2") +
                " hipAlignMaxDeg=" + maxHipAlignDeg.ToString("F2") +
                " clothChains=" + clothChains.Count + " skirtPushed=" + skirtPushBonesLastFrame +
                " ribbonActive=" + ribbonPushedLastFrame + " cuffPushed=" + cuffPushedLastFrame +
                " partnerRigs=" + partnerRigs.Count + " partnerCapsules=" + partnerCapsuleCountLastFrame);
            if (nativeBodyManager)
            {
                Log("NATIVE SLIDERS height=" + nativeBodyManager.BodyHeight.ToString("F3") +
                    " sleGla=" + nativeBodyManager.BodySleGla.ToString("F3") +
                    " upper=" + nativeBodyManager.BodyUpper.ToString("F3") +
                    " arm=" + nativeBodyManager.BodyArm.ToString("F3") +
                    " hip=" + nativeBodyManager.BodyHip.ToString("F3") +
                    " leg=" + nativeBodyManager.BodyLeg.ToString("F3") +
                    " breast=" + nativeBodyManager.BreastSize.ToString("F3"));
            }
            if (rig != null && modelHeadTransform && gameHeadTransform)
            {
                Transform gPelvis = rig.Bones["bip01 Pelvisxx"];
                Transform gSpine = rig.Bones["bip01 Spine"];
                Transform gLThigh = rig.Bones["bip01 L Thigh"];
                Transform gRThigh = rig.Bones["bip01 R Thigh"];
                Transform gLCalf = rig.Bones["bip01 L Calf"];
                Transform gRCalf = rig.Bones["bip01 R Calf"];
                Transform gLKnee = gameLeftKneePivot ? gameLeftKneePivot : gLCalf;
                Transform gRKnee = gameRightKneePivot ? gameRightKneePivot : gRCalf;

                Log("NATIVE SCALES pelvis=" + gPelvis.lossyScale + " spine=" + gSpine.lossyScale +
                    " lThigh=" + gLThigh.lossyScale + " lCalfxx=" + gLKnee.lossyScale +
                    " lArm=" + rig.Bones["bip01 L UpperArm"].lossyScale + " head=" + gameHeadTransform.lossyScale);

                float pelvisErr = Vector3.Distance(modelHips.position, gPelvis.position);
                float lThighErr = Vector3.Distance(modelLeftUpLeg.position, gLThigh.position);
                float rThighErr = Vector3.Distance(modelRightUpLeg.position, gRThigh.position);
                float lKneeErr = Vector3.Distance(modelBones["mixamorig:LeftLeg"].position, gLKnee.position);
                float rKneeErr = Vector3.Distance(modelBones["mixamorig:RightLeg"].position, gRKnee.position);
                float calfOffL = Vector3.Distance(gLCalf.position, gLKnee.position);
                float calfOffR = Vector3.Distance(gRCalf.position, gRKnee.position);
                float headErr = Vector3.Distance(modelHeadTransform.position, gameHeadTransform.position);
                float shMidErr = modelLeftArmTransform && modelRightArmTransform && gameLeftArmTransform && gameRightArmTransform
                    ? Vector3.Distance(
                        0.5f * (modelLeftArmTransform.position + modelRightArmTransform.position),
                        0.5f * (gameLeftArmTransform.position + gameRightArmTransform.position))
                    : 0f;
                float lHandErr = Vector3.Distance(modelBones["mixamorig:LeftHand"].position, rig.Bones["bip01 L Hand"].position);
                float rHandErr = Vector3.Distance(modelBones["mixamorig:RightHand"].position, rig.Bones["bip01 R Hand"].position);
                float lFootErr = Vector3.Distance(modelBones["mixamorig:LeftFoot"].position, rig.Bones["bip01 L Foot"].position);
                float rFootErr = Vector3.Distance(modelBones["mixamorig:RightFoot"].position, rig.Bones["bip01 R Foot"].position);
                Log("LIVE RESIDUALS(m) pelvis=" + pelvisErr.ToString("F4") + " thighMid=" + hipError.ToString("F4") +
                    " thighL=" + lThighErr.ToString("F4") + " thighR=" + rThighErr.ToString("F4") +
                    " kneeL=" + lKneeErr.ToString("F4") + " kneeR=" + rKneeErr.ToString("F4") +
                    " footL=" + lFootErr.ToString("F4") + " footR=" + rFootErr.ToString("F4") +
                    " shMid=" + shMidErr.ToString("F4") + " head=" + headErr.ToString("F4") +
                    " handL=" + lHandErr.ToString("F4") + " handR=" + rHandErr.ToString("F4") +
                    " calfVsCalfxx=" + calfOffL.ToString("F4") + "/" + calfOffR.ToString("F4") +
                    " headLocalScale=" + modelHeadTransform.localScale);

                DumpLiveMeshSurfaceCompare(gLThigh, gLKnee, gRThigh, gRKnee);
            }
        }

        void DumpLiveMeshSurfaceCompare(Transform gLThigh, Transform gLKnee, Transform gRThigh, Transform gRKnee)
        {
            try
            {
                var nativeVerts = new List<Vector3>(8192);
                var modelVerts = new List<Vector3>(8192);
                var tmp = new Mesh();
                try
                {
                    foreach (var smr in rig.Root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        if (!smr || !smr.sharedMesh || !smr.gameObject.activeInHierarchy) continue;
                        if (!smr.name.StartsWith("BD", StringComparison.Ordinal)) continue;
                        bool origEnabled;
                        if (rendererStates.TryGetValue(smr, out origEnabled) && !origEnabled) continue;
                        smr.BakeMesh(tmp, true);
                        Vector3[] verts = tmp.vertices;
                        Vector3 pos = smr.transform.position;
                        Quaternion rot = smr.transform.rotation;
                        for (int i = 0; i < verts.Length; i++)
                            nativeVerts.Add(pos + rot * verts[i]);
                    }
                    foreach (var smr in modelMeshes)
                    {
                        if (!smr || !smr.sharedMesh || !smr.enabled || !smr.gameObject.activeInHierarchy) continue;
                        if (profile.IsKafka && smr.name == profile.CoatMesh) continue;
                        smr.BakeMesh(tmp, true);
                        Vector3[] verts = tmp.vertices;
                        Vector3 pos = smr.transform.position;
                        Quaternion rot = smr.transform.rotation;
                        for (int i = 0; i < verts.Length; i++)
                            modelVerts.Add(pos + rot * verts[i]);
                    }
                }
                finally
                {
                    UnityEngine.Object.Destroy(tmp);
                }

                if (nativeVerts.Count == 0 || modelVerts.Count == 0)
                {
                    Log("MESH COMPARE skipped nativeVerts=" + nativeVerts.Count + " modelVerts=" + modelVerts.Count);
                    return;
                }

                Log("MESH COMPARE LThigh native=" + DescribeThighSlab(nativeVerts, gLThigh.position, gLKnee.position) +
                    " | model=" + DescribeThighSlab(modelVerts, gLThigh.position, gLKnee.position));
                Log("MESH COMPARE RThigh native=" + DescribeThighSlab(nativeVerts, gRThigh.position, gRKnee.position) +
                    " | model=" + DescribeThighSlab(modelVerts, gRThigh.position, gRKnee.position));

                if (partnerRigs.Count > 0)
                {
                    var pr = partnerRigs[0];
                    var parts = new List<string>();
                    if (pr.LeftHand) parts.Add("pcHandL=" + NearestDistPair(pr.LeftHand.position, nativeVerts, modelVerts));
                    if (pr.RightHand) parts.Add("pcHandR=" + NearestDistPair(pr.RightHand.position, nativeVerts, modelVerts));
                    if (pr.LeftForeArm && pr.LeftHand)
                        parts.Add("pcForeL=" + NearestDistPair(0.5f * (pr.LeftForeArm.position + pr.LeftHand.position), nativeVerts, modelVerts));
                    if (pr.Spine2) parts.Add("pcChest=" + NearestDistPair(pr.Spine2.position, nativeVerts, modelVerts));
                    if (parts.Count > 0)
                        Log("PARTNER CLEARANCE(m, native/model) " + string.Join(" ", parts.ToArray()));
                }
            }
            catch (Exception ex)
            {
                Log("MESH COMPARE error: " + ex.Message);
            }
        }

        static string DescribeThighSlab(List<Vector3> verts, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float len = ab.magnitude;
            if (len < 1e-4f) return "deg";
            Vector3 axis = ab / len;
            float sumR = 0f, maxR = 0f;
            int count = 0;
            Vector3 avgOffset = Vector3.zero;
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 rel = verts[i] - a;
                float t = Vector3.Dot(rel, axis) / len;
                if (t < 0.20f || t > 0.80f) continue;
                Vector3 radial = rel - axis * (t * len);
                float r = radial.magnitude;
                if (r > 0.16f) continue; // ignore unrelated arms/other leg
                sumR += r;
                if (r > maxR) maxR = r;
                avgOffset += radial;
                count++;
            }
            if (count == 0) return "empty";
            float avgR = sumR / count;
            float centerDrift = (avgOffset / count).magnitude;
            return "avgR=" + (avgR * 100f).ToString("F2") + "cm/maxR=" + (maxR * 100f).ToString("F2") +
                "cm/drift=" + (centerDrift * 100f).ToString("F2") + "cm(n=" + count + ")";
        }

        static string NearestDistPair(Vector3 point, List<Vector3> nativeVerts, List<Vector3> modelVerts)
        {
            float nMin = float.PositiveInfinity, mMin = float.PositiveInfinity;
            for (int i = 0; i < nativeVerts.Count; i++)
            {
                float d2 = (nativeVerts[i] - point).sqrMagnitude;
                if (d2 < nMin) nMin = d2;
            }
            for (int i = 0; i < modelVerts.Count; i++)
            {
                float d2 = (modelVerts[i] - point).sqrMagnitude;
                if (d2 < mMin) mMin = d2;
            }
            return Mathf.Sqrt(nMin).ToString("F3") + "/" + Mathf.Sqrt(mMin).ToString("F3");
        }
    }
}

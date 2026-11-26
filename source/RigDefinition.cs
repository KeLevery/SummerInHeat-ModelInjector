namespace ModelInjector
{
    public static class RigDefinition
    {
        // Source identifiers are copied verbatim from the installed V14 mapping.
        // Parent/Tip are semantic links; they need not be direct Transform parents.
        public sealed class Joint
        {
            public readonly string Model, Game, Parent, Tip;
            public Joint(string model, string game, string parent, string tip)
            { Model = model; Game = game; Parent = parent; Tip = tip; }
        }

        public static readonly Joint[] Joints =
        {
            new Joint("mixamorig:Hips", "bip01 Pelvisxx", null, "mixamorig:Spine"),
            new Joint("mixamorig:Spine", "bip01 Spine", "mixamorig:Hips", "mixamorig:Spine1"),
            new Joint("mixamorig:Spine1", "bip01 Spine1", "mixamorig:Spine", "mixamorig:Spine2"),
            new Joint("mixamorig:Spine2", "bip01 Spine2xx", "mixamorig:Spine1", "mixamorig:Neck"),
            new Joint("mixamorig:Neck", "bip01 Neck", "mixamorig:Spine2", "mixamorig:Head"),
            new Joint("mixamorig:Head", "bip01 Head", "mixamorig:Neck", null),
            new Joint("mixamorig:LeftShoulder", "bip01 L Clavicle", "mixamorig:Spine2", "mixamorig:LeftArm"),
            new Joint("mixamorig:LeftArm", "bip01 L UpperArm", "mixamorig:LeftShoulder", "mixamorig:LeftForeArm"),
            new Joint("mixamorig:LeftForeArm", "bip01 L Forearm", "mixamorig:LeftArm", "mixamorig:LeftHand"),
            new Joint("mixamorig:LeftHand", "bip01 L Hand", "mixamorig:LeftForeArm", null),
            new Joint("mixamorig:RightShoulder", "bip01 R Clavicle", "mixamorig:Spine2", "mixamorig:RightArm"),
            new Joint("mixamorig:RightArm", "bip01 R UpperArm", "mixamorig:RightShoulder", "mixamorig:RightForeArm"),
            new Joint("mixamorig:RightForeArm", "bip01 R Forearm", "mixamorig:RightArm", "mixamorig:RightHand"),
            new Joint("mixamorig:RightHand", "bip01 R Hand", "mixamorig:RightForeArm", null),
            new Joint("mixamorig:LeftUpLeg", "bip01 L Thigh", "mixamorig:Hips", "mixamorig:LeftLeg"),
            new Joint("mixamorig:LeftLeg", "bip01 L Calf", "mixamorig:LeftUpLeg", "mixamorig:LeftFoot"),
            new Joint("mixamorig:LeftFoot", "bip01 L Foot", "mixamorig:LeftLeg", "mixamorig:LeftToeBase"),
            new Joint("mixamorig:LeftToeBase", "bip01 L Toe0", "mixamorig:LeftFoot", null),
            new Joint("mixamorig:RightUpLeg", "bip01 R Thigh", "mixamorig:Hips", "mixamorig:RightLeg"),
            new Joint("mixamorig:RightLeg", "bip01 R Calf", "mixamorig:RightUpLeg", "mixamorig:RightFoot"),
            new Joint("mixamorig:RightFoot", "bip01 R Foot", "mixamorig:RightLeg", "mixamorig:RightToeBase"),
            new Joint("mixamorig:RightToeBase", "bip01 R Toe0", "mixamorig:RightFoot", null)
        };
    }
}

# 14.4.3 sizing, contact, and exposure follow-up

The supplied screenshot shows two failures in 14.4.2: the imported character is visibly washed out, and an arm passes into the face. The earlier proximity IK was too broad: a head-to-hip-normalized threshold of 0.8 caught ordinary gestures, and matching the wrist point alone did not guarantee clear limb placement against different head geometry.

14.4.3 makes three bounded changes:

- Uses the authored hip-to-head bind height for the imported root's uniform scale. The previous scale averaged torso/leg chains, which can leave the model's head height visibly wrong.
- Restricts the wrist IK to close head contact (normalized hand/head distance below 0.24), with a smooth falloff. Ordinary face and torso gestures return to rotation retargeting. Near-head IK retains the imported arm lengths and reports when its target is out of reach.
- Adds F9 diagnostics for imported shader, material color, emission, render queue, and shader keywords. The VRM profiles declare `KHR_materials_unlit`; their material colors should be checked in the actual shipped TriLib before changing the user's lighting or tinting the model speculatively.

These changes do not establish that all arm, leg, or torso motions are collision-free. Different segment proportions can still cause penetration outside the narrow head-contact correction. Review real poses and material diagnostics in game before tuning further.

## Verification

Offline IK and profile checks cover endpoint reach, segment lengths, pole direction, unreachable targets, degenerate inputs, and proximity falloff. They cannot reproduce the screenshot or prove game-scene exposure. Runtime visual confirmation remains pending for 14.4.3.

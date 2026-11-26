# 14.4.4 exposure and limb-fit follow-up

**Runtime follow-up:** 14.4.4 bound Mutsuki 22/22, but all 20 material swaps logged `MUTSUKI UNLIT unavailable` and retained the original lit shaders. 14.4.5 replaced only the exposure approach. See [the maintenance record](../maintenance.md) for the working fix and verification.

The supplied runtime log confirms Mutsuki's GLB materials declare `KHR_materials_unlit`, while TriLib imports them as lit `Standard` and `TriLib/StandardAlpha` materials with no emission. 14.4.4 maps opaque, cutout, and alpha-blended imported materials to Unity unlit shaders while retaining their texture, tint, UV transform, cutoff, and render queue semantics. Runtime visual confirmation is still required because camera exposure and bloom remain scene-level effects.

The authored bind data shows meaningful limb proportion differences after uniform stature fitting: the Mutsuki forearm-to-hand segment is about 78% of the game reference before global fit, while the upper arm is about 98%; shoulder-to-upper-arm is about 143%. This explains why matching total character height alone cannot align every wrist in every pose. 14.4.4 adds a small-error dead zone and smooth, bounded two-bone wrist correction when the imported wrist visibly departs from the game's wrist path. Close head contact continues to use the head-local path. Diagnostics report correction counts and maximum normalized residual.

This is endpoint retargeting, not mesh collision detection. It can improve hand placement but cannot guarantee that elbows, thighs, clothing, or torso surfaces never intersect in every animation. The screenshot pose and additional extreme poses still need a fresh in-game review after deployment.

## Verification

- Build: PASS, 0 warnings and 0 errors.
- Retarget tests: PASS, 5493 assertions, including wrist-correction falloff and existing head-contact IK checks.
- Expression tests: PASS, 5391 assertions.
- Expression asset validation: PASS, 3009 assertions; imported GLB data buffers remain unchanged.
- Deployment script isolation tests: PASS, 29 assertions. No live deployment was performed while the game process was running.
- Unity runtime test: PENDING. On the next game launch, bind Mutsuki, inspect `MUTSUKI UNLIT` material entries and the supplied pose, then capture an F9 dump and several `SYNC` records.

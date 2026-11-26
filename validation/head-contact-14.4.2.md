# 14.4.2 head-contact retargeting

The current retargeter scales the imported rig from body/leg chains and copies joint rotations. It does not constrain the wrist endpoint. Mutsuki's imported forearm is shorter than the game's authored forearm, so rotational retargeting alone can leave the wrist away from the head during a close-contact gesture.

14.4.2 adds a weighted near-head correction. It maps the source wrist into the imported head's local frame and solves the imported upper-arm/forearm chain while retaining its authored segment lengths and current elbow bend plane. The correction fades out as the source hand moves away from the head; the rest of the pose keeps the existing rotation retarget.

## Offline verification

- Release plugin build: 0 warnings, 0 errors.
- Retarget/profile checks: 5,479 assertions, including reachable targets, both segment lengths, elbow-plane preservation, unreachable-target clamping, and degenerate input rejection.
- Expression checks: 529 assertions.
- Expression asset checks: 3,009 assertions; geometry and morph data remain unchanged.
- Deployment/rollback checks: 29 assertions, including refusal while the game is running and preservation of the installed DLL.

## Runtime status

Not verified in game. `SummerInHeat` was running during this change, so the guarded installer correctly refused any live replacement. The built package is ready; close the game before running `Deploy.ps1`, then validate an actual hair-patting interaction in the fresh process. Existing game files and the active plugin were left untouched.

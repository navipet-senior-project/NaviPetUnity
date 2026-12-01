# Spec: Indoor AR floor detection and cached multi-floor route

Status: draft for review. Decisions come from the 2026-11-30 design session and are final unless this file is changed first.

## Objective

NaviPet indoor AR guides a user to a room in VEC (floors 1–5). Two problems on device:

1. **Wrong floor.** VEC floors look alike, so MultiSet often localizes to the wrong floor. The floor-height hint only reaches the first request, only floors 1–3, and only when Flutter's 20 s barometer hold succeeds, which in practice it rarely does.
2. **Route cut off between floors.** The route only reaches the nearest stairs or elevator on the current floor. Nothing is drawn on the stairs or on the target floor until a relocalization succeeds, and relocalization needs network, which drops in stairwells and elevators.

We are building:

- **On-device floor fusion in Unity.** It ranks three sources: a room sign read by OCR first, then barometer change since the last anchor, then MultiSet pose height. There is no floor prompt.
- **A floor hint on every MultiSet request**, for floors 1–5, plus a position and radius hint when the sign is a known room.
- **A whole route planned once at launch, offline**, covering hallway, stairs or elevator, and hallway, kept in memory. The stairs are drawn as a sloped purple ribbon.

User: someone walking VEC with the NaviPet app, often between floors, often with no Wi-Fi in stairwells and elevators.

### User stories

- When I open indoor AR, I go straight into the camera. No floor question, no "hold still".
- When I glance at any room sign, the HUD says which floor I'm on. I never see OCR UI.
- When I walk from floor 3 to floor 5 by stairs, the purple path stays on screen from the hallway, up the stairs and onto floor 5, with no relocalization while ARKit is tracking.
- When I take the elevator, the path leads to it. On exit, the floor 5 path appears as soon as one hinted relocalization locks.
- When the network or tracking drops, I see a plain instruction ("Go up to Floor 5 · follow stairs"). The path comes back without a recompute when the pose returns.

## Tech stack

- Unity `6000.3.26f1`, AR Foundation (ARKit / ARCore), C# (`IndoorAr` assemblies).
- MultiSet SDK `com.multiset.sdk` 1.15.2, pinned commit `64e760fd`. Hint fields set by reflection on `SingleFrameLocalizationManager`: `hintFloorHeight` (used today), `hintPosition`, `hintRadius` (default 25 m), `hintMapCodes`.
- OCR: Android ML Kit (`IndoorRoomMlKitOcr`) and iOS Vision. A frame is read every 0.3 s.
- Barometer: iOS Core Motion via `Assets/Plugins/iOS/IndoorArPressure.mm`, and the Android Input System `PressureSensor` (`IndoorArPressure.cs`).
- Flutter host (`NaviPetFlutter`) launches Unity via `IndoorArChannel`.

No new dependencies.

## Commands

Unity (from `NaviPetUnity/`):

```
UNITY=/Applications/Unity/Hub/Editor/6000.3.26f1/Unity.app/Contents/MacOS/Unity

# EditMode tests
$UNITY -batchmode -nographics -projectPath . -runTests -testPlatform EditMode \
  -testResults Logs/editmode-results.xml -logFile Logs/editmode.log

# HUD / route captures for PR before-after (with graphics, no -quit)
NAVIPET_HUD_SHOTS=/abs/out/dir $UNITY -batchmode -projectPath . \
  -executeMethod IndoorAr.Editor.IndoorHudCapture.Capture -logFile Logs/capture.log

# Walk grid export (after editing stair waypoints)
Menu: Indoor AR → IndoorWalkGridExport  (writes Assets/IndoorAr/Resources/IndoorWalkGrid.json)

# iOS export: see docs/ios-export.md
# Android AAR
tools/build-indoor-ar-aar.sh /path/to/NaviPetFlutter/android/unity-ar
```

Flutter (from `NaviPetFlutter/`):

```
dart format --output=none --set-exit-if-changed .
flutter analyze
flutter test
```

## Project structure

```
NaviPetUnity/Assets/IndoorAr/Scripts/          runtime (pure C# where possible so EditMode can drive it)
  IndoorFloorBarometer.cs                      settle window, storey offset (change: 20 s → 10 s, trend)
  IndoorArSession.cs                           state machine, HintFloor (change: every request, floors 1–5)
  IndoorArRunner.cs                            wiring: OCR → fusion → hints → route → HUD
  MultiSetLocalizer.cs                         ApplyHint (change: + hintPosition / hintRadius)
  IndoorSignTracker.cs, IndoorRoomIdentityMatcher.cs   OCR read confirmation and matching
  IndoorWalkGrid.cs, IndoorRoutePath.cs        grid routing and ribbon (change: stair segments, slope)
  LiveDoorHud.cs, IndoorHud.cs                 HUD composition (change: floor label/banner, no "Sign detected")
  IndoorFloorFusion.cs                         NEW, pure C#: trust order, provisional floor, sign validity
  IndoorSignFloor.cs                           NEW, pure C#: 3-digit number → floor, frame conflict rule
  IndoorStairsLeg.cs                           NEW, pure C#: stairs connector — pick nearest stairwell A/B, load
                                               per-flight waypoints, build the sloped ribbon points, stays drawn
                                               while tracked (no relocalization)
  IndoorElevatorLeg.cs                         NEW, pure C#: elevator connector — path ends at VECelev{n}A/B door,
                                               no path inside, wait for one hinted relocalization on the new
                                               floor, then hand over the cached exit leg; step-free uses only this
NaviPetUnity/Assets/IndoorAr/Editor/
  IndoorWalkGridExport.cs                      + stair waypoint export to IndoorStairs.json (separate file)
  IndoorHudCapture.cs                          + real-route captures (3→5 stairs, 3→5 elevator)
NaviPetUnity/Assets/IndoorAr/Resources/IndoorWalkGrid.json   bundled per-floor grid (unchanged format)
NaviPetUnity/Assets/IndoorAr/Resources/IndoorStairs.json     NEW bundled stair flight waypoints
NaviPetUnity/Assets/IndoorAr/Tests/EditMode/   one *Tests.cs per runtime file
NaviPetUnity/docs/floor-evidence-contract.md   update: host no longer sends floor or pressure
NaviPetFlutter/lib/screens/indoor_ar_launch_screen.dart      remove floor prompt and pressure hold
NaviPetFlutter/lib/data/indoor_ar_contract.dart              remove startFloor / pressureSinceStart
NaviPetFlutter/lib/data/ar_floor_pressure_source.dart        delete
NaviPetFlutter/ios/Runner/IndoorPressureStream.swift          delete
NaviPetFlutter/android/.../IndoorPressureStream.kt           delete
NaviPetFlutter/lib/screens/floor_pressure_screen.dart, lib/data/floor_pressure.dart   keep (debug recorder)
```

## Behaviour

### Floor fusion

Trust order, highest first. A lower source never overrides a higher one.

| Rank | Source | Valid while |
|---|---|---|
| 1 | Confirmed room sign | Until the barometer shows a settled change ≥ 0.30 hPa since the read, or 20 min. After that the floor is sign floor + `TryStoreyOffset` |
| 2 | Barometer storey offset from the last anchor (sign or provisional fix) | Settled, anchor ≤ 20 min old |
| 3 | MultiSet pose height (`CurrentFloor(cameraY, floorHeights)`) | While tracked |

- **First fix.** For up to 5 s the HUD says "Look around at room signs". If a sign is confirmed in that time, the first MultiSet request is hinted. Otherwise the request goes unhinted, its floor is **provisional**, and the barometer anchors to it. The next sign confirms the floor, or corrects it and triggers a hinted relocalization.
- **Conflict.** A MultiSet pose on a floor contradicted by a higher-ranked source is rejected and retried with the hint.
- **Mid-travel.** When the barometer is unsettled and no sign is fresh, the request is sent unhinted.

### OCR → floor

- A number from 101 to 599 gives floor evidence only with a case-insensitive `VEC` or `ROOM` label on its OCR line or the line directly above. The directory matcher uses the same label rule. Examples are `VEC512`, `VEC 512`, `vec-512`, `VEC\n512` and `ROOM\n120`.
- The first digit gives the floor. Ignore unlabeled numbers, including extensions and phone numbers, and numbers with letter suffixes. The occupancy guard also ignores labels embedded in wrapped occupancy notices. If the labeled rooms in a frame point to different floors, ignore the frame.
- A floor is confirmed after 2 matching reads within 4 s (existing `IndoorSignTracker` rule).
- A directory room (`vec_floors12345.json`) is preferred when it matches. Rooms missing from the directory still give the floor.
- No OCR UI. The "Sign detected" title and copy are removed.

### MultiSet hints (every request: first and every relocalization)

| Case | `hintFloorHeight` | `hintPosition` | `hintRadius` |
|---|---|---|---|
| Directory room confirmed | Band for that floor | Sign position in map frame | 15 m |
| Non-directory room, or barometer-derived floor | Band for that floor | — | — |
| Barometer unsettled and no fresh sign | — | — | — |

Floors 1–5. The band uses `MultiSetHint(floorY)` (−0.3 m / +3.3 m).

### Barometer

- The settle window drops from 20 s to 10 s. Other constants are unchanged.
- The HUD shows "↑ Changing floors" / "↓ Changing floors" while pressure is trending.

### Route

- **Launch.** Plan every leg once, offline, and cache it in memory: start floor hallway → stairs or elevator → target floor hallway → door. Draw only the current floor's leg (stairs count as part of the leg being climbed). The HUD shows "Next: …".
- **Stairs and elevator are separate code** (`IndoorStairsLeg.cs`, `IndoorElevatorLeg.cs`), each with its own tests. The route planner picks one and hands that leg to it.
- **Stairs.** Hand-placed 3D waypoints per flight per stairwell (A/B, next to `VECstairsF{n}A/B`), exported into `IndoorStairs.json`. They're drawn as a sloped purple ribbon, flat on landings. Use the nearest stairwell. The stairs pin stays visible as a landmark but is not a target.
- **Elevator.** The path ends at the elevator, with no path inside. On the new floor, the cached leg appears after one hinted relocalization. Step-free requests use the elevator only.
- **No pose (tracking lost or no network).** Show an instruction card. When the pose returns, show the cached path immediately with no recompute. Relocalize only on ARKit tracking loss (existing rule).

### Failure and HUD

- Localization failure stays in AR: "Couldn't find your position · point at a room sign". It retries automatically. Only **Exit** returns to Flutter. The Flutter floor re-prompt path is removed.
- HUD:
  - a persistent "Floor N" label
  - a 2 s "You're on Floor N" banner only when the floor changes
  - while tracked, the label follows camera height and lower-ranked rules

## Code style

Match the existing `IndoorAr` code: pure C# logic classes with no `MonoBehaviour` so EditMode tests can drive them, constants carrying a one-line *why*, early returns, no new abstractions.

```csharp
/// <summary>Seconds of steady pressure before a level is trusted. Shortened from 20 s for live floor changes.</summary>
public const float SettleWindowS = 10f;

public static bool TryFloor(string number, out int floor)
{
    floor = 0;
    if (number is not { Length: 3 } || !int.TryParse(number, out var n) || n < 101 || n > 599) return false;
    floor = n / 100;
    return true;
}
```

- Namespace `IndoorAr`, PascalCase types, `_camelCase` private fields, `S`/`M`/`Hpa` unit suffixes on constants.
- Diagnostics go through `IndoorArDiagnostics` / `[IndoorAr]` log lines. OCR reads log status, room ID, floor, label type and timing. Keep raw OCR text out of logs.
- Commits use conventional style, e.g. `feat(IndoorAr): …`.

## Testing strategy

- **EditMode (NUnit)** in `Assets/IndoorAr/Tests/EditMode/`, one test file per new runtime class:
  - `IndoorFloorFusionTests`: trust order, provisional → confirmed / corrected, sign expiry on 0.30 hPa or 20 min, rejection of a contradicted MultiSet pose.
  - `IndoorSignFloorTests` / `IndoorRoomIdentityMatcherTests`: 101–599 floor parsing, same-line and wrapped room labels, occupancy notices and unlabeled numbers ignored, conflicting floors ignored, directory matching.
  - `IndoorArSessionTests` / `MultiSetLocalizerTests`: the hint built for each case in the hint table, on the first request and on relocalizations, floors 1–5.
  - `IndoorFloorBarometerTests`: 10 s settle, the existing contract vectors adapted, trend direction.
  - `IndoorStairsLegTests`: nearest stairwell pick, waypoints load from `IndoorStairs.json`, ribbon follows waypoint y (sloped, flat landings), up and down.
  - `IndoorElevatorLegTests`: path ends at the elevator door, no inside path, exit leg shown only after a relocalization on the new floor, step-free uses only the elevator.
  - `IndoorRoutePathTests` / `IndoorWalkGridTests`: multi-leg route 3 → 5 and 5 → 3, cached route reused after pose loss.
  - The existing suites stay green.
- **Visual check (required for every Unity PR touching route or HUD):**
  - Extend `IndoorHudCapture` to render the real VEC route over the walk grid for four fixed scenarios:
    - floor 3 → VEC523 (floor 5) via stairs
    - floor 3 → VEC523 via elevator
    - floor 5 → VEC331 (floor 3) via stairs
    - floor 5 → VEC331 via elevator
  - Each scenario gets a top-down view per floor, plus a side or 3/4 view showing the sloped stair ribbon.
  - Render on `main` (**before**) and on the branch (**after**).
  - Embed both in the PR description. These images are review aids, not tests.
- **Device check (manual, before calling the feature done):**
  - Walk 3 → 5 and aim at 10 signs.
  - The floor label is right within 3 s for at least 9 of them, with **zero wrong floors**.
  - The route stays drawn up the stairs while ARKit tracks.
  - The elevator exit shows the floor 5 leg after one relocalization.
- **Flutter:** format, analyze and tests pass. Contract tests are updated for the removed fields.
- **Known gap:** the raw barometer recordings are not on either phone or in git. The 10 s window is checked against synthetic vectors only until a new Wave D recorder walk (3 → 5 → 3) is committed.

## Work order (one PR each)

1. **Unity: floor fusion and hints.** `IndoorFloorFusion`, hints on every request for floors 1–5, position and radius hint, 10 s settle, provisional first fix, pose rejection. Reads `startFloor` as optional so the old Flutter keeps working.
2. **Unity: OCR wiring.** `IndoorSignFloor`, multi-number frames, the sign feeds fusion and re-anchors the barometer, OCR UI removed.
3. **Unity: HUD.** Floor label and banner, changing-floors trend, sign window prompt, in-AR failure retry. Before/after captures.
4. **Unity: stairs.** `IndoorStairsLeg`, waypoint authoring and export to `IndoorStairs.json`, sloped ribbon. Before/after captures.
5. **Unity: elevator.** `IndoorElevatorLeg`, path to the door, exit leg after one hinted relocalization. Before/after captures.
6. **Unity: cached multi-floor route.** Plan once, per-leg drawing via the stairs or elevator leg, "Next:", instruction card, redraw on pose return. Before/after captures.
7. **Flutter: cleanup.** Remove the floor prompt and pressure hold, the contract fields, the pressure streams and the re-prompt. Keep the recorder. Update `docs/indoor-ar-floor-evidence.md` and the Unity `docs/floor-evidence-contract.md`.

Each Unity PR also needs a new iOS / Android export before the device check.

## Boundaries

- **Always:** run the EditMode tests before each commit. Keep logic in pure C# with tests. Attach before/after route captures to route and HUD PRs. Link the matching section of this spec in each PR. Branch per PR, never commit to `main`.
- **Ask first:** changing barometer constants other than the settle window, upgrading the MultiSet SDK, adding a dependency or package, editing the shipped scene beyond the runner's serialized fields, changing CI.
- **Never:** commit, print or request `MultiSetConfig.asset` or any token. Log raw OCR text. Add a backend or websocket for floor data. Bring back a floor prompt. Edit `Library/PackageCache`.

## Success criteria

- [ ] Every MultiSet request on floors 1–5 carries the hint the table defines (EditMode).
- [ ] A contradicted MultiSet floor is rejected and retried hinted (EditMode).
- [ ] Device walk 3 → 5: ≥ 9/10 signs give the right floor within 3 s, with 0 wrong floors.
- [ ] Indoor AR opens with no floor prompt and no pressure hold.
- [ ] The stair ribbon is visible and sloped in the captures and on device, with no relocalization while tracked.
- [ ] Elevator exit shows the cached target-floor leg after one hinted relocalization.
- [ ] The instruction card shows when there's no pose. The cached path returns without a recompute.
- [ ] Unity EditMode and Flutter test suites pass. Each Unity route or HUD PR has before/after images.

## Resolved questions

1. Stair waypoints: the agent places them from the scan mesh alone. Verification is the side-view capture plus the device walk.
2. Capture targets: VEC523 for up (3 → 5) and VEC331 for down (5 → 3), via both stairs and elevator.
3. OCR room rule: number needs a `VEC` or `ROOM` label on its line or the line above.
4. Barometer trend threshold 0.15 hPa approved (2026-11-30).

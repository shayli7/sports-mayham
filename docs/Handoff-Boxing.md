# Handoff: Boxing

For whoever picks up the boxing game next (a person or a Claude session). Read this, then `docs/Plan.md` (overall plan)
and `CLAUDE.md` (working rules: work on `main`, keep explanations short).

## Status in one paragraph
Boxing is a **first playable version**. A player stands in front of a phone or webcam; MediaPipe tracks their upper body; a robot
mirrors them in a ring and fights an AI robot (3 rounds). It has been run by the owner on a **PC webcam in the Unity Editor**
(feedback so far: slowed-down punches, swipes counting as punches, every hit counting as a dodge, chopped-off hit text, low tracking
FPS from dim light; all of those were fixed). It has **not** been tested on a phone. Nothing here has been run by Claude: code was
compile-checked against hand-written stand-ins for the Unity and MediaPipe APIs, and the pure maths was tested separately.
Treat every number below as a first guess to tune.

## Low guards (newest)
Guards now have a height (`GuardHeight` High/Low). **Player**: a hand counts as a *low guard* when it is in the zone under the high zone (from 0.25 down to 1.2 shoulder widths below the shoulders, 0.65 either side of the shoulder center; hands hanging at the sides are outside it), slow, held 0.1 s (`DefenseDetector.LeftLowGuard`, `GuardedWithin(hand, s, height)`, debug view draws the zone in orange). A hand is high or low, never both.
**Opponent attacks** now go to the head or the body (`BoxingOpponent.PendingHeight`; body attacks wind up and strike at belly height). It aims where you are open: body 70% against a high guard, 15% against a low guard, 40% when open. The warning says "HEAD SHOT: BLOCK HIGH" or "BODY SHOT: BLOCK LOW".
**Blocking** only counts if the guard height matches the attack; the wrong height is a hit with 80% damage (`Wrong Guard Damage`).
**Opponent guard** (`BoxingOpponent.CurrentGuard`): when it guards it picks a height, matching where you have been punching with `Guard Read Chance` (easy 40%, normal 55%, hard 70%), otherwise a coin flip. A guard at the right height blocks straights and uppercuts (hooks get 40% through); the wrong height takes 80% damage.

## Judges
`BoxingJudges` (static) + `BoxingMatch.Scorecards`. After every round three judges score it with the professional **10-point must system**: round winner 10, loser 9; a knockdown costs the loser one more point (10-8); two knockdowns, or one knockdown in a round the winner clearly dominated, 10-7 (the lowest); a clearly dominant round without a knockdown is 10-8; a round with no action is 10-10.
Each judge rates the round from stats of that round only (damage, punches landed, counters, aggression, defense, knockdowns) with different weights (judge 1 favors damage, judge 3 accuracy and defense) and a small personal error (+-6%, seeded by round), so close rounds can split. Not scored: rounds ended by a knockout.
Shown after each round (during the break and the next countdown) and in the results. After round 3 the winner is whoever most judges' totals favor, named like a real decision: unanimous (3-0), split (2-1), majority (2-0, or 2-0 with one even); one judge for a boxer and two even is a majority draw. This replaces the old points formula. Weights and thresholds are constants at the top of `BoxingJudges.cs`.

## Knockdowns and knockouts (newest)
Not compiled or run in Unity yet; all numbers are Inspector fields on `Boxing Match` ("Knockdowns and knockouts") and are first guesses. Regenerate the scene (adds `Knockdown Recovery`).
Three ways to end a fight by knockout, for either boxer (`BoxingMatch.Ending`):
1. **TKO**: 3 knockdowns of the same boxer within one round (counts reset at each round).
2. **KO from one heavy hit**: a hit that brings health to 0 with damage >= 14 (player punches, after quality/stamina/counter multipliers) or >= 12.5 (opponent, so only Hard-mode hits can). No count, the match ends (slow motion).
3. **Count-out**: not getting up after a knockdown.

**Player down** (`KnockdownRecovery`, `BoxingMatch.AddRecovery`): 10 s to get up. The camera drops to the canvas (`SportCamera.FallTarget`), the picture turns blurry and doubled (a low-resolution second camera drawn twice, offset) and the edges go red (heartbeat pulse).
After 0.6 s two glowing circles appear around where the gloves are and drift around; both gloves inside = full progress speed, one = half. Needs `Recovery Base Seconds` (3 s) of both gloves inside, plus 1.5 s per "level", max 8 s.
Level = sum over the player's knockdowns of 0.6^(rounds ago): this knockdown counts 1, one from the previous round 0.6, two rounds ago 0.36. So more knockdowns = harder (smaller, faster circles, more time needed), and each round break eases it. Time out = KO. Getting up gives 45 health.
**Opponent down**: the referee counts 6 s (shown as 1 to 10). Chance it can't get up = 0% for its 1st knockdown of the match, 10% for the 2nd, +10% each. On **Hard only**, each break between rounds lowers the chance by 10 points. The roll is logged (`[Knockdown]`).
Bugs fixed later: the opponent kept attacking after the player went down (it overwrote the match's stop order right after reporting its hit; now it changes state first), and the face check no longer pauses the game during the knockdown count (the paused game froze with no count and no ending). A throwing `Knockdown` listener can't stop the count any more.
Get-up fixes: circles are bigger and move slower (radius 14%..8.5% of screen height, gloves count inside up to 1.2x the radius), each glove has a crisp marker on top of the blurry picture, and `BoxingMatch` adds `KnockdownRecovery` at runtime if an older scene lacks it (the log says so).
**Screen cues** (`BoxingHud`): red pulsing screen edges below 35% health (stronger and faster toward 0), and a gray veil while stamina is below the tired threshold (full strength at empty; `Gray Max Alpha`).
Heavy punches (damage >= 9) feel heavier (`BoxingFeel`): longer freeze, bigger shake, layered thud, harder head snap; a one-hit KO triggers slow motion.
"Split" screen is interpreted as double vision (two offset copies of the picture); say if a different effect was meant.

## Latest changes: stamina, block durability, wind-up stun
Three mechanics were added after the first playable. **Not compiled or run in Unity yet**; the numbers are guesses. Regenerate the scene (**Create Boxing Scene**) to get the new `Windup Detector`.

| Mechanic | Files | Rules |
|---|---|---|
| Punch stamina | `Sports/Boxing/PunchStamina` (plain class, owned by `BoxingMatch`) | Each punch costs 16% of the meter after a pause, up to 22% when thrown right after the previous one (gap <= 0.35 s; >= 1.5 s = cheapest). At or below 50% damage is -20%; at 0 punches deal no damage. Recovery starts 1.5 s after the last punch and speeds up with rest. Refilled each round. HUD bar under the health bar. |
| Block durability | `Sports/Boxing/BlockDurability` (one per hand), `BlockResolver.HandInPath` | Perfect block stops 90%, partial 70% (was 95% / 50%). Each hand's block has 40 durability and each absorbed attack takes 1.5x its damage from it (`Block Drain Multiplier`), then breaks: stun 0.5 s. Below half durability the block is 25% less effective. Recovers like stamina; a broken block works again at 25%. Refilled each round. HUD bars L/R BLOCK. |
| Wind-up stun | `Gestures/WindupDetector`, `BoxingMatch`, `BoxingOpponent` | Player: an unblocked, undodged opponent hit while a hand is winding (pulling back or speeding up) stuns 1.25 s. Opponent: a punch landing during its wind-up stuns it 1.25 s (state Staggered, counters x1.5). |

Shared **stun**: `BoxingMatch.StunPlayer(seconds)` (longest stun wins; no punching, blocking or dodging; "STUNNED!" banner). Details of each mechanic are in "The mechanics in detail".
Renamed Inspector fields on `Boxing Match`: `Clean Block Leak` / `Partial Block Leak` became `Perfect Block Reduction` / `Partial Block Reduction`, so regenerate the scene or re-enter values.
`BlockResolver.IsCleanBlock` is now unused. Open questions: do the stamina costs stop spamming without making punching feel bad; do hand raises or arm swings falsely count as winding (use `Log Changes` on `Windup Detector`).

## Run it
1. `git pull`, open the project in Unity 6 (6000.0.78f1), URP, Android build target.
2. Menu **Sports Mayhem → Create Boxing Scene** (creates `Assets/Scenes/Boxing.unity` and the prefabs it needs; scenes are generated, not committed).
3. Press Play. Calibrate (first time: get in position, then a T-pose; later recalibrations only ask you to get back in position), pick a difficulty, fight.
4. Useful menu items: **Create Tracking Test Scene**, **Clear Saved Calibration**, **Rebuild Default Prefabs**, **Open Pose Recordings Folder**.
5. The MediaPipe package is loaded from a local `.tgz` (see `Packages/manifest.json`); the repo does not contain its native libraries.

## How a match plays
- Third-person camera behind the player's robot (see-through body, solid gloves), opponent robot in front, ring around.
- 3 rounds x 60 s, 6 s break (+20 health each). Health 100 each. Health 0 = knockdown (see "Knockdowns and knockouts"). After round 3: the judges decide (see "Judges").
- Player moves: punches (jab/cross = straight, hooks, uppercuts, head or body), **guard** (both hands up at the face), **dodge** (step aside or duck).
- The opponent **telegraphs** every attack (wind-up with a glowing glove and a "!" for 0.6 to 1.1 s), then strikes, then stays open for a **counter** (x1.5 damage). Hitting during the wind-up interrupts it (x1.2) and stuns it 1.25 s.
- Several clean hits in a row stagger the opponent; it guards more when punched repeatedly.

## Architecture (data flows one way)
```
Camera -> MediaPipePoseSource -> PoseTracker (One-Euro smoothing) -> PoseFrame (meters, shoulder-centered)
       -> PlayerAvatarDriver (moves the character)        -> PunchDetector / DefenseDetector (gestures)
       -> BoxingMatch (rules)  <-  BoxingOpponent (AI), BlockResolver, PunchContact
       -> BoxingHud / BoxingFeel / SportCamera (presentation)
```
Gameplay never reads the camera; it only reads `PoseTracker.Current`. A recorded session can replace the camera (`PlaybackPoseSource`).

Key files (`Assets/Scripts/`):

| Area | Files |
|---|---|
| Tracking | `Tracking/MediaPipePoseSource` (camera, pose model, face model, pipelined read-back), `PoseTracker`, `PoseFilter`, `PoseFrame`, `PoseRecorder`, `PlaybackPoseSource`, `PoseDebugView` |
| Calibration | `Calibration/CalibrationController` (flow + pause), `BodyChecks`, `PlayerCalibration`, `LightMeter`, `PlayerPresence`, `PresenceRules` |
| Gestures | `Gestures/PunchDetector`, `DefenseDetector`, `WindupDetector` |
| Character | `Avatar/CharacterRig` (prefab contract), `PlayerAvatarDriver` (tracking -> character, IK in `TwoBoneIK`) |
| Boxing | `Sports/Boxing/BoxingMatch`, `BoxingOpponent`, `PunchContact`, `BlockResolver`, `BlockDebugView`, `BoxingHud`, `BoxingFeel` |
| Shared | `Core/SportCamera`, `Difficulty`, `ProceduralAudio` (all sounds are generated in code) |
| Editor | `Editor/TrackingSceneBuilder` (scene menus), `PrefabLibrary` (default prefabs), `DefaultModelImport` |

## The mechanics in detail
**Stamina** (`PunchStamina`): see "Latest changes" above; tune it in `Boxing Match` -> Stamina.

**Punches** (`PunchDetector`). A hand movement is a punch candidate when the wrist (relative to its shoulder) exceeds 1.4 m/s moving away
from the shoulder, and ends below 0.7 m/s. Speed is the larger of the 3D speed and the on-screen speed (depth from one camera is unreliable).
It is accepted only if it also looks like a punch: **straight** = elbow opens 20 degrees or the hand moves 20% of arm length away; **hook / uppercut** =
elbow stays between 55 and 130 degrees, hand moving inward / upward; outward sweeps (> 0.12 m) are rejected, and so are downward chops (> 0.15 m) unless the arm also extends forward (elbow opening, extension, or `Min Reach For Straight`), so body shots are not chops.
**Punch quality** (0..1, `Punch.quality`, logged as `quality`): how punch-like an accepted movement was. Shape (straights: elbow opening / extension / reach past their thresholds; hooks and uppercuts: elbow stays bent)
times straightness (net travel / distance moved: <= 0.4 is a wave, >= 0.8 is clean). Quality maps to `Min Quality` (0.25) .. 1 and scales damage, so a swipe that slips through hits for about a quarter.
Sloppy punches also cost up to 2x stamina (`Sloppy Cost Multiplier`) and make the opponent guard more (+0.08 extra guard chance per hit below quality 0.6). Reach towards the camera alone no longer passes a punch; it needs some elbow opening or extension too.
Rejected movements are logged with the reason (`[Punch] ... not a punch (...)`).

**Force and damage.** Newton's second law: velocity = rate of change of the wrist's position relative to the shoulder; acceleration = (top speed - speed
just before the punch) / time to reach it, capped at 200 m/s^2; **force = 3 kg x acceleration**. Power = `1 - e^(-force / 120 N)` (diminishing returns).
Damage = lerp(2, 12, power) x type multiplier (hook 1.15, uppercut 1.3), then counter / interrupt multipliers. Forces come out far below real punches
(about 40 to 500 N), because 15 to 30 FPS smooths the acceleration; only the ordering matters.

**Contact** (`PunchContact`, opponent hitboxes). A punch only lands if the punching glove was inside the opponent's head or body hitbox during the punch
(glove history of about 1 s). The hitboxes extend 0.9 m towards the player because straight punches look short on camera. The hitbox the glove was in last decides head or body. Otherwise: **MISS**.

**Defense** (`DefenseDetector`). A hand is "up" when any of its points (wrist, index, pinky, thumb) is in a zone around the face (on screen, in shoulder widths: 0.75 either side of
the nose, 0.6 above it, down to 0.25 below the shoulder line) and not moving faster than 1.4 m/s; held 0.1 s to count; remembered 0.3 s if the camera loses it (hands over the face hide the wrist).
**Dodge** = quick move away from the player's *usual stance* (a baseline that follows the player with a 2 s time constant): 0.6 shoulder widths sideways or 0.45 down, exit at 60%, +0.25 s grace.
It is measured against the baseline, not against the calibration position, because the fixed reference made every hit count as a dodge.

**Block resolution** (`BlockResolver`, `BoxingMatch`). When an opponent attack lands:

| Situation | Result |
|---|---|
| Dodging (now or in the last 0.25 s) | no damage |
| Guarding (last 0.3 s) **and** a guarding glove was in the attack's path (glove hitbox 0.3 x 0.3 x 0.7 m, deeper along the punch) | perfect block: stops 90%, the opponent's glove bounces back |
| Guarding, but no glove in the path | partial block: stops 70% |
| Otherwise (or stunned) | hit: full damage |

**Block durability** (`BlockDurability`, one per hand, owned by `BoxingMatch`). Each block absorbs 40 damage (the attack's full strength) before it breaks. Past half durability the block is 25% less effective.
A broken block stops working and the player is **stunned 0.5 s** (no punching, blocking or dodging; `BoxingMatch.StunPlayer`). Durability climbs back after 1.5 s without absorbing a hit, faster the longer the rest; a broken block works again at 25%.
Refilled each round. With both hands guarding, the glove in the path takes the hit, then the sturdier block.

The opponent's attack path is one function (`BoxingOpponent.StrikePointLocal`) shared by the animation and the block check.

**Wind-up stun** (`WindupDetector`, `BoxingMatch`). A hand is "winding" when, relative to its shoulder, it pulls back (> 0.6 m/s toward the shoulder or backward) or speeds up (> 8 m/s^2 at >= 0.5 m/s);
it keeps winding through the swing and 0.2 s after (max 0.9 s). A guarding hand never winds. If an opponent attack lands as an unblocked, undodged **hit** while a hand is winding (0.1 s tracking-lag grace),
the player is stunned **1.25 s** (same stun as a broken block: no punching, blocking or dodging). The opponent is stunned the same 1.25 s (`Interrupt Stun`, state Staggered, so counters x1.5) when a punch hits during its wind-up.
Guess-level thresholds: raising the guard or arm swings can look like a pull-back, so tune with `Log Changes` on `Windup Detector`.

**Opponent AI** (`BoxingOpponent`). States: Idle, Guarding, WindUp, Striking, Recovering, Staggered, KnockedDown. Attacks: left hook, right hook, straight. Tunings:

| | wind-up | think time | attack chance | recover | damage |
|---|---|---|---|---|---|
| Easy | 1.1 s | 1.6 to 2.6 s | 45% | 1.0 s | 7 |
| Normal | 0.9 s | 1.2 to 2.2 s | 60% | 0.8 s | 10 |
| Hard | 0.6 s | 0.8 to 1.6 s | 70% | 0.6 s | 13 |

**Feel** (`BoxingFeel`). Hit-stop (`Time.timeScale` 0.05 for 0.04 to 0.09 s), camera shake, red damage flash, generated sounds. No phone vibration on purpose (the phone is on a stand; shaking it disturbs tracking).

## Tuning cheat sheet (all Inspector fields)
| Want to change | Where |
|---|---|
| What counts as a punch (speeds, elbow angles, force constants) | `Punch Detector` on the `Boxing` object |
| Opponent hitbox size / reach, damage range, punch-type multipliers | `Opponent` -> `Boxing Opponent` |
| Guard zone, hold time, dodge distances, stance follow time | `Defense Detector` |
| Glove block hitbox size | `Block Resolver` |
| Rounds, round length, health, knockdowns, block reduction percentages, stun time, block durability, stamina, grace windows | `Boxing Match` |
| Smoothing (lag vs jitter) | `Pose Tracker` (`Min Cutoff`, `Beta`) |
| Tracking speed (Lite model, resolution, frames in flight) | `Media Pipe Pose Source` |

## Debug tools
- **Hitboxes** button (bottom right): red glove hitboxes (green = would block, yellow = guarding but not in the path), the attack path, the opponent's head and body boxes (flash green on a hit), and the guard zone drawn on the camera view with a live "move from stance" readout.
- Console logs: `[Punch] ...` (force maths, accepted and rejected), `[Defense] ...` (why each opponent attack was dodged / blocked / hit).
- Top-left counter (`PerformanceHud`): render FPS, tracking FPS, the pipeline breakdown (camera -> sent -> results) and a one-line diagnosis.
- Record a session with the **REC** button and replay it in the Editor (`Pose Tracker` mode Playback) to tune without standing up.

## Known issues and gaps
1. **Straight punches toward the camera are weak.** A single camera cannot judge depth, so an arm pointing at the lens looks short. A depth corrector (using the calibrated arm length) was tried and removed at the owner's request; the owner mentioned working on a different approach on a separate branch. Until then, straights are recognised mostly from on-screen movement and elbow opening.
2. **Not tested on a phone**, only a PC webcam. Phone thresholds (speed, guard zone) will probably differ. GPU delegate on Android is untested.
3. All thresholds are first guesses; use the logs above and recorded sessions to tune.
4. A held side step stops counting as a dodge after about 2 s (the baseline catches up). That is intended, but check it feels right.
5. The hit boxes are generous (0.9 m reach), so the arm-shape rules, not the hitboxes, filter out swipes. If short jabs feel too easy, shrink `Hitbox Reach Towards Player`.
6. Player stamina exists (`PunchStamina`: drains faster the quicker you punch, -20% damage below half, 0 damage at empty, recovers after 1.5 s of rest); the AI has none and only varies attack type and timing.
7. UI is IMGUI (placeholder quality). Sounds are generated placeholders. Replace both when art/audio exists.
8. Face check (forgiving): the game stops 4 s after the face really leaves the picture (face check grace 1.5 s, edge margin 0.5%, nose distance 2.2 face widths), and the player only has to recalibrate if they were away 5 s or more; shorter absences just resume (see "Shared systems").

## Shared systems (same in the table tennis game)
- **Calibration** (`CalibrationController`): first time = get in position + T-pose (measures arm lengths); afterwards only "get back in position". Saved per device (`PlayerCalibration`, PlayerPrefs). Menu **Clear Saved Calibration** forces the full version.
- **Light meter** (`LightMeter`): estimates light quality from picture brightness and camera speed (webcams slow to 10 to 15 FPS in dim light); calibration waits for good light. A real lux value can be plugged in later via `AmbientLuxProvider` (phone sensor).
- **Face check** (`PlayerPresence`): MediaPipe's face detector (`blaze_face_short_range.bytes`, assigned on the `Tracking` object) confirms the player's face is in the picture; if not, the game stops (`Time.timeScale = 0`) and the player gets back in position, then play continues.
- **Pause**: tracking loss freezes the game via `Time.timeScale`; everything gameplay-related uses scaled time.
- **Characters** are prefabs with a `CharacterRig` (torso, head, gloves, optional arms). Swap a model by assigning another prefab to `Character Prefab`; see `docs/Characters.md`. The default robots and ring come from `Blender/build_models.py` (FBX in `Assets/Models`).

## Working notes
- Every new script needs a `.meta` file next to it (Unity creates them; when writing files outside Unity, add one with a fresh GUID) or the project shows uncommitted changes.
- Keep gameplay out of the tracking layer and vice versa; gameplay reads `PoseTracker.Current` only.
- Move `Difficulty`, `SportCamera`, audio and similar shared things in `Core/`, not in a sport's folder.
- Suggested next steps: phone test (build, check tracking FPS and latency with the counter), record sessions of jabs/crosses/hooks/guards/dodges and tune from the logs, decide on the depth approach, then online 1v1 (send pose frames and intents, never video).

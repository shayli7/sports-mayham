# Handoff: Table Tennis

For whoever picks up table tennis next (a person or a Claude session). Read this, then `docs/Plan.md` (overall plan) and
`CLAUDE.md` (working rules: work on `main`, keep explanations short). Boxing has its own file: `docs/Handoff-Boxing.md`
(it also describes the tracking pipeline, calibration, light meter and face check, which both games share).

## Status in one paragraph
Table tennis is a **first playable version, written but not yet reported back from a test run**. A player stands in front of a phone or
webcam; their robot (seen from behind) holds a paddle in one hand and a ball in the other; they serve by tossing the ball and hitting it,
and rally against an AI robot to 11. Claude has not run it in Unity: the code was compile-checked against hand-written stand-ins for the
Unity and MediaPipe APIs, and the **ball physics and shot solver were run for real** (see "What was verified"). Expect a tuning pass once
someone plays it. The riskiest part is the **toss** (it needs the free hand to be tracked well).

## Run it
1. `git pull`, open the project in Unity 6 (6000.0.78f1), URP, Android build target.
2. Menu **Sports Mayhem -> Create Table Tennis Scene**. It creates `Assets/Scenes/TableTennis.unity` and any missing prefabs (scenes are generated, not committed).
3. Press Play, calibrate, pick a difficulty. Other menu items: **Clear Saved Calibration**, **Rebuild Default Prefabs**.
4. Left-handed play: tick/untick **Right Handed** on `Player Paddle` (the player object). There is no settings menu yet.

## How a match plays
- First to **11** with a lead of 2 (rally scoring). Each player serves **2** points in a row, then the serve changes; at 10-10 it changes every point. The player serves first.
- **Serving (player): toss and hit.** The ball sits in the free hand. Hold that hand still for 0.4 s (the HUD says when it is "ready"), lift it quickly to toss, then swing the paddle at the falling ball.
  If no toss happens for 6 s a **Toss for me** button appears. A tossed ball that drops below 0.5 m is given back to the hand (no penalty). The robot serves automatically.
- **Returning: assisted swing.** After the robot's ball bounces on your side, swing the paddle through it as it comes level with you. A swing counts as a hit when, in the hitting zone,
  the paddle was swung fast enough and passed near the ball (see below). Swing **direction** aims the ball left/right, **speed** sets power and depth, **tilt** (up/down) gives top/backspin.
- **Reach:** lean or sway to reach wide balls (the character follows the player's body, like dodging in boxing).
- **Rules** (`TableTennisMatch`): you lose the point if you do not return a ball that bounced once on your side, let it bounce twice on your side, hit the net, or hit it so it does not
  land on the other half (out, or short on your own half). **Serves are lenient:** they only have to land on the other half (no bounce on your own half first).
- **Helpers:** a yellow disc on the table where the incoming ball will bounce, then a green ring in the air where it will reach you (as wide as the paddle's reach).

## Architecture
```
Camera -> pose tracking (shared) -> PlayerAvatarDriver (character follows the player)
   PlayerPaddle (paddle in one glove, ball in the other) -> PlayerStrike (toss + swing detection, glove/paddle history)
   TableTennisMatch (rules, scoring) <-> PingPongBall (own physics) <-> ShotSolver / BallPhysics (pure maths)
   TableTennisOpponent (AI)   TableTennisHud / TableTennisFeel / BounceMarker / SportCamera (presentation)
```

Files (`Assets/Scripts/Sports/TableTennis/`):

| File | Job |
|---|---|
| `TableSpec.cs` | `Side` (Player at -Z, Opponent at +Z), `TableSpec` (table numbers for the physics). Pure maths. |
| `BallPhysics.cs` | `Step` (gravity with spin, table / net / floor bounces), `PredictBounceOnHalf`, `PredictCrossing`. Pure maths. |
| `ShotSolver.cs` | Launch velocity that lands a shot on a target and clears the net. Pure maths. |
| `MotionHistory.cs` | Last second of a point's positions: peak speed (lag-filtered), average velocity, nearest pass. Pure maths. |
| `TableTennisTable.cs` | Table size component (on the table prefab). |
| `PingPongBall.cs` | The ball: held or flying, moved by our physics (not Unity's), events for bounces / net / floor. |
| `PlayerPaddle.cs` | Puts the paddle prefab in the chosen glove; the other glove is the free (toss) hand. |
| `PlayerStrike.cs` | Reads the toss and the swing; decides whether a swing hits the ball. |
| `TableTennisOpponent.cs` | The AI. Reports its shots through the `Struck` event; the match launches the ball. |
| `TableTennisMatch.cs` | Phases, serving rotation, all point-ending rules, the player's shot building, stats. |
| `TableTennisHud.cs`, `TableTennisFeel.cs`, `BounceMarker.cs` | UI (IMGUI), sounds + small camera shake, landing marker. |

Shared files used here: `Core/SportCamera`, `Core/Difficulty`, `Core/ProceduralAudio`, `Avatar/PlayerAvatarDriver`, `CharacterRig`, `Calibration/*`, `Tracking/*`, `Editor/TrackingSceneBuilder`, `Editor/PrefabLibrary`.

## The mechanics in detail
**Coordinates.** Table centered at the origin, top at y = 0.76, length along Z (2.74 m), width along X (1.525 m), net at z = 0 (0.1525 m high). Player root at (0, 1.25, -2.25), opponent at (0, 1.25, 2.25) turned 180 degrees.
Camera at (0, 2.3, -4.4), pitched 17 degrees, FOV 58, following 60% of the character's sway.

**Ball physics** (`BallPhysics`). Constant gravity integrated exactly, in 1/240 s steps. Spin (-1 backspin .. +1 topspin) changes gravity by 12% and the forward speed kept at a bounce. Table bounce restitution 0.88, friction 0.93;
floor 0.55. The net stops a ball that crosses it low enough. The ball radius is 0.035 m (bigger than real, for visibility).

**Shot solving** (`ShotSolver`). Given a hit point, a target on the table and a flight time, it computes the exact launch velocity; if the arc would not clear the net (+5 cm), it lengthens the flight time (a higher arc) until it does.
Returns are therefore forgiving: the swing only chooses aim, power, spin and how much random error is added.

**Hit detection** (`PlayerStrike.TryStrike`). Called every frame by the match. A swing hits the ball when all of these hold:
- the ball is in the zone: 0.95 m in front of to 0.15 m behind the player, height 0.7 to 1.9 m, and has come level with the paddle (or is about to pass the player). For serves: the ball is falling and within 0.6 m of the paddle's depth.
- the paddle's peak speed in the last 0.25 s is at least 1.5 m/s (speed is lag-filtered over 0.05 s, so tracking jitter does not count as a swing);
- the paddle passed within 0.5 m of the ball in the last 0.12 s, **measured across and up/down only** (depth from one camera is unreliable);
- 0.4 s since the last hit.
Quality = 0.45 x nearness + 0.35 x speed score (best between 3.5 and 7 m/s, worse when slower or wilder) + 0.2 x timing. Labels: PERFECT >= 0.8, GOOD >= 0.55, WEAK >= 0.3, else MIS-HIT.
Aim = swing sideways speed / 2 m/s (clamped), power = swing speed 1.5 to 5 m/s, spin = swing vertical speed / 2 m/s. Random landing error shrinks from 0.45 m (poor hit) to 0.03 m (perfect hit), so poor hits can go out or into the net.
Flight time per shot: lerp(0.95 s, 0.55 s, power) x `Ball Speed Scale` (x1.15 for poor hits).

**Toss** (`PlayerStrike.UpdateToss`). Armed after the free hand moves slower than 0.5 m/s for 0.4 s. A toss starts when the hand rises faster than 1.0 m/s; the ball is released when the hand slows to 60% of its peak (or after 0.35 s)
with an upward speed of 0.9 x the hand's peak, kept between 2.0 and 3.4 m/s, and a little sideways speed from the hand.

**Opponent AI** (`TableTennisOpponent`). Slides sideways to where it predicts the ball will arrive (re-guessing every `reactionInterval`, with some error), moves its paddle hand there, and when the ball comes level decides: it returns it if the paddle is within `reach`
and a random roll beats `success` (reduced for fast balls); otherwise it swings and misses. Returns aim away from the player's position with random placement; serves automatically after `serveDelay`.

| | move | hand | reach | success | flight | min depth | placement noise | reaction | prediction error | serve delay |
|---|---|---|---|---|---|---|---|---|---|---|
| Easy | 1.0 m/s | 2.5 m/s | 0.34 | 75% | 0.8 to 1.0 s | 0.45 | 0.30 | 0.30 s | 0.30 | 1.8 s |
| Normal | 1.8 | 3.5 | 0.42 | 88% | 0.7 to 0.9 | 0.40 | 0.18 | 0.18 | 0.12 | 1.3 |
| Hard | 3.0 | 5.0 | 0.50 | 95% | 0.55 to 0.75 | 0.30 | 0.07 | 0.08 | 0.03 | 1.0 |

The flight and minimum-depth values were chosen from a simulation: slow, short shots are lobbed over the net and bounce too high to hit (see below).

## What was verified (and how)
Run for real in a small .NET harness against a working `Vector3` stand-in (the maths files do not depend on Unity):
- 8,000 random shots (different hit points, targets, flight times, spins, both directions): all cleared the net and landed within 3 cm of the target.
- Prediction (`PredictBounceOnHalf`) equals the simulation exactly; the net stops low balls and lets balls pass the post.
- Motion history: steady 3 m/s measures 3.00; a 3 m/s burst is found; 1 cm of per-frame jitter reads 0.20 m/s instead of 0.60.
- 300 automated rallies of 40 hits (a bot returning every ball): no net or out errors.
- Playability: with the first opponent settings 59% of returns came up above 1.7 m (out of reach) on Easy. After the change: about 8% on Easy, about 0% on Normal and Hard. Time the ball spends in the hitting zone: 0.2 to 0.7 s.
**Not verified:** anything involving Unity itself (rendering, the avatar's arm mapping, IMGUI layout, the AI's arm animation, sounds), real swings and tosses from the camera, and the feel of the timing.

## Tuning cheat sheet (Inspector fields)
| Want to change | Where |
|---|---|
| Swing speed thresholds, reach, hitting zone, toss thresholds | `Player` -> `Player Strike` |
| Ball speed (flight times), aim error, serving rules, scoring, points to win | `Table Tennis` -> `Table Tennis Match` |
| AI strength | `Opponent` -> `Table Tennis Opponent` (three tunings) |
| Which hand holds the paddle, paddle blade and ball positions | `Player` -> `Player Paddle` |
| Ball size | `PingPongBall` prefab -> `Radius` (also scale the sphere) |
| Smoothing / tracking speed | `Pose Tracker`, `Media Pipe Pose Source` (shared) |
If the game feels too hard: raise `Ball Speed Scale` (slower ball), lower `Min Swing Speed`, raise `Reach`. Every hit logs `[Table tennis] <label> quality ... (swing ... m/s, aim ..., power ..., spin ...)`: use those lines to tune.

## Known issues and gaps
1. **The toss is the weakest link.** It depends on the free hand being tracked cleanly, and a toss is a short, small movement. The "Toss for me" button (after 6 s) is the safety net. Alternatives if it is bad: auto-serve, or a bigger tolerance (`Toss Start Speed`, `Ready Seconds`).
2. **Hit timing is assisted, not physical.** A hit triggers on the first frame the conditions hold once the ball is level with the paddle. The paddle and ball can visually be a few tens of centimeters apart because depth is ignored. Check this looks acceptable; shrink `Reach` for more realism.
3. **Serves are lenient** (no bounce on the server's own half). Easy to add a two-bounce serve in `ShotSolver` if wanted.
4. **Table, ball, paddles and the marker are Unity primitives** (made by `PrefabLibrary`). The robots and the boxing ring are Blender models (`Blender/build_models.py`); the table tennis props still need real models. Replace prefabs without touching code (see `docs/Characters.md`).
5. **Opponent arm animation is simple** (IK to a paddle target plus a swing offset). Slide speed, reach and swing timing need visual tuning.
6. **Left-handed mode** is only the `Right Handed` checkbox.
7. IMGUI HUD and generated sounds are placeholders. No settings menu, no pause menu (pause is tracking-loss only).
8. Difficulty affects the AI only; the player's shot speed is one global value.
9. The camera view has not been checked for the ball being hidden behind the player's character when it comes close.

## Shared systems
Same as boxing (see `docs/Handoff-Boxing.md`, "Shared systems"): calibration (T-pose only the first time), light meter, face check, tracking-loss pause, `PerformanceHud` diagnostics, pose recording / playback, prefab-based characters.
The match uses scaled time, so the pause (`Time.timeScale = 0`) freezes the ball too; hand and paddle histories use unscaled time.

## Working notes
- Keep the pure maths files (`TableSpec`, `BallPhysics`, `ShotSolver`, `MotionHistory`) free of `MonoBehaviour` so they stay testable outside Unity.
- Every new script needs a `.meta` file (see the boxing handoff).
- Suggested next steps: play it in the Editor and read the `[Table tennis]` logs; test the toss with a real free hand; phone test; replace primitives with models; then online 1v1 (the shot description `ShotSolver.Shot` and hit events are small enough to send).

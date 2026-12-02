# Characters and models

Every visible model in the game is a prefab:

| Folder | Contents |
|---|---|
| `Assets/Prefabs/Characters` | `PlayerRobot`, `OpponentRobot` |
| `Assets/Prefabs/Environment` | `BoxingRing`, `TableTennisTable`, `Floor` |
| `Assets/Prefabs/Props` | `PingPongBall`, `PaddlePlayer`, `PaddleOpponent`, `BounceMarker` |
| `Assets/Materials/Characters`, `Environment`, `Props`, `Effects` | Their materials (`Effects/AvatarGhost` = see-through player) |
| `Assets/Models/Characters`, `Environment` | Put your own imported models (FBX) here |

These are created by **Sports Mayhem → Create … Scene** (only what's missing), or recreated with
**Sports Mayhem → Rebuild Default Prefabs**. Commit them like any other asset.

Movement lives in separate scripts, not in the models:
- **Player:** the `Player` object's **Player Avatar Driver** moves the model to follow the camera tracking.
- **Opponent:** the `Opponent` object's **Boxing Opponent** runs the AI and animates the model.

## Switching to your own model
1. Select `Player` (or `Opponent`) in the scene.
2. Drag your prefab into **Character Prefab**.

To switch back, drag `PlayerRobot` (or `OpponentRobot`) into that field again.

## Making a character prefab
The easiest start is to duplicate `PlayerRobot` (Ctrl+D) and replace the shapes inside it with your meshes.
Or build one from scratch:

1. Import your model into `Assets/Models/Characters`.
2. Create an empty root object. Its origin = **midpoint between the shoulders**. Face **+Z**, +Y up, meters.
3. Inside it, arrange the parts:
   ```
   MyCharacter            <- add the Character Rig component here
     Torso                <- leans/twists; pivot between the shoulders
       Head               <- turns; pivot at the base of the neck
     Left Glove           <- pivot at fist center, knuckles +Z
     Right Glove
     Left Upper Arm       <- optional: empty object, arm mesh inside, 1 unit long along +Y
     Left Forearm
     Right Upper Arm
     Right Forearm
   ```
   Gloves and arm objects must be **direct children of the root**. The game positions them every frame.
4. Add **Character Rig** to the root and drag each part into its slot. Set **Shoulder Width**, **Upper Arm Length**
   and **Forearm Length** to your model's sizes. Selecting the root shows the shoulders and arm reach as yellow gizmos.
5. Drag the root into `Assets/Prefabs/Characters` to make it a prefab, then assign it as above.

If a part is missing or wrongly placed, the Console says what's wrong when you press Play.

## Limits
- Characters are made of separate parts that the game moves. A single skinned, rigged mesh (e.g. from Mixamo)
  needs a different driver based on Unity's Animator. Ask for it when you have such a model.
- The opponent's gloves glow red before it attacks; this works with any glove model.

# Using your own character models

The player's robot and the boxing opponent are built from simple shapes. You can replace any part
with your own 3D model using a **Character Skin**. Tracking, arm movement and gameplay don't change.

## 1. Make or get the models
Model each part as its own object, for example in Blender, or take parts from a bought model:

| Part | Pivot (origin) | Notes |
|---|---|---|
| Head | Base of the neck | Face points **+Z** |
| Torso | Midpoint between the shoulders | Shoulders about 0.5 m apart; the body hangs below the pivot |
| Left glove (and optional right glove) | Center of the fist | Knuckles point **+Z**. With no right glove, the left one is mirrored |
| Upper arm, forearm | The joint the limb starts from (shoulder or elbow) | Exactly **1 unit long along +Y**; the game stretches it to the arm's length |

General rules:
- **Axes:** +Y up, +Z the way the character faces.
- **Units:** meters. A head is about 0.3 m.
- **Rigging:** none needed. Parts are separate pieces that the game moves.

**Blender export:** File → Export → FBX, with *Apply Transform* ticked and Forward = **-Z Forward**, Up = **Y Up**. Then check in Unity that the face points along the blue (Z) arrow.

## 2. Import into Unity
1. Drag the `.fbx` files into `Assets/Models/` (create the folder if needed).
2. Drag each model into the scene once, check its size and direction, adjust if needed, then drag it into
   `Assets/Models/Prefabs/` to make a **prefab**.
   - To fix the pivot or direction without re-exporting: put the model inside an empty GameObject, move or rotate
     the model inside it, and make the empty object the prefab.

## 3. Create the skin
1. Project window → right-click → **Create → Sports Mayhem → Character Skin**.
2. Drag your prefabs into its slots. Empty slots keep the built-in robot part.
3. Use **Part Scale** to make all parts bigger or smaller.

## 4. Use it
- **Player:** select **Player Robot** in the scene → *Robot Avatar* → **Skin**.
- **Opponent:** select **Opponent** → *Boxing Opponent* → **Skin** (uses head, torso and gloves).

Press Play. If something points the wrong way, fix the prefab's rotation (step 2).

## Notes
- **See-through body:** in boxing, the player's body is drawn see-through so it doesn't block the opponent.
  Change it with *Robot Avatar* → **Body Opacity** (1 = solid). Gloves stay solid.
- **Colors:** the opponent's gloves glow red before it attacks, which works on any glove model.
- **Fully rigged characters:** a single skinned humanoid mesh (Mixamo and similar) isn't supported yet. It needs
  an Animator-based version of the avatar. Ask for it when you have a rigged model ready.

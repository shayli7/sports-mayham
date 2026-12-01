using System;
using SportsMayhem.Calibration;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Avatar
{
    /// <summary>
    /// Placeholder player avatar: a floating robot built from primitives at runtime.
    /// Arms follow the player's arms (two-bone IK, scaled to the robot's size), the head turns with the
    /// player's head, and the body leans, sways and ducks with the player.
    ///
    /// The robot faces +z (away from a camera placed behind it), so the player sees it from behind,
    /// and the player's right hand moves the robot's right hand on the right side of the screen.
    /// Place this object where the robot's shoulder midpoint should be.
    /// </summary>
    public sealed class RobotAvatar : MonoBehaviour
    {
        [Serializable]
        public class Look
        {
            public Color body = new Color(0.85f, 0.86f, 0.9f);
            public Color accent = new Color(1f, 0.55f, 0.1f);
            public Color visor = new Color(0.1f, 0.9f, 1f);
            public Color leftGlove = new Color(0.25f, 0.55f, 1f);
            public Color rightGlove = new Color(1f, 0.3f, 0.3f);
        }

        [SerializeField] private PoseTracker tracker;
        [SerializeField] private Look look = new Look();
        [Tooltip("Optional 3D models replacing the placeholder shapes (Create > Sports Mayhem > Character Skin).")]
        [SerializeField] private CharacterSkin skin;

        [Header("See-through (third-person view)")]
        [Tooltip("A transparent URP material (the scene builder creates Assets/Materials/AvatarGhost). Needed for opacity below 1.")]
        [SerializeField] private Material ghostMaterial;
        [Tooltip("1 = solid. Lower values let you see through the body, like Wii Sports Boxing.")]
        [Range(0.05f, 1f)] [SerializeField] private float bodyOpacity = 1f;
        [Tooltip("Keep the gloves solid even when the body is see-through.")]
        [SerializeField] private bool solidGloves = true;

        [Header("Proportions (meters)")]
        [SerializeField] private float shoulderWidth = 0.5f;
        [SerializeField] private float upperArmLength = 0.3f;
        [SerializeField] private float forearmLength = 0.3f;
        [Tooltip("Show upper arms and forearms. Off = floating gloves only.")]
        [SerializeField] private bool showArms = true;
        [Tooltip("Show torso and head. Turn off for a first-person view (only arms and gloves).")]
        [SerializeField] private bool showBody = true;

        [Header("Body movement")]
        [Tooltip("How much the robot follows the player stepping sideways / ducking. 0 = stays in place.")]
        [Range(0f, 2f)] [SerializeField] private float bodyMotionScale = 1f;
        [SerializeField] private float maxSideStep = 0.7f;
        [SerializeField] private float maxDuck = 0.5f;
        [Tooltip("Degrees. Limits how far the torso can lean or twist.")]
        [SerializeField] private float maxTorsoAngle = 35f;

        [Header("Responsiveness")]
        [Tooltip("Higher = snappier. Used for the head and body; hands follow tracking directly.")]
        [SerializeField] private float followSpeed = 30f;
        [Tooltip("Seconds to hold a hand where it was when tracking briefly loses it (fast punches blur).")]
        [SerializeField] private float lostHandHoldTime = 0.4f;
        [Range(0f, 1f)] [SerializeField] private float minVisibility = 0.4f;

        private Transform _rig;      // moves with side steps / ducking
        private Transform _torso;    // leans / twists
        private Transform _head;
        private Transform _leftGlove, _rightGlove;
        private Transform _leftUpper, _leftFore, _rightUpper, _rightFore;

        private Vector3 _leftHand, _rightHand, _leftElbow, _rightElbow;
        private Quaternion _torsoRotation = Quaternion.identity;
        private Quaternion _headRotation = Quaternion.identity;
        private Vector3 _bodyOffset;
        private float _estimatedPlayerArm = 0.54f;
        private float _leftLostTime, _rightLostTime;

        /// <summary>Current side-step / duck offset of the robot (meters, local space). Used by cameras.</summary>
        public Vector3 BodyOffset => _bodyOffset;

        private void Awake()
        {
            Build();
            ApplyOpacity();
            _torso.gameObject.SetActive(showBody);
            _leftHand = GuardPosition(-1f);
            _rightHand = GuardPosition(+1f);
        }

        // ---------- Building the robot ----------

        private void Build()
        {
            _rig = new GameObject("Rig").transform;
            _rig.SetParent(transform, false);

            _torso = new GameObject("Torso").transform;
            _torso.SetParent(_rig, false);

            var scale = skin != null ? skin.partScale : 1f;

            if (skin != null && skin.torso != null)
            {
                CharacterSkin.Spawn(skin.torso, _torso, "Torso Model", scale);
            }
            else
            {
                // Chunky body hanging below the shoulders, with a hover ring instead of legs.
                Part(PrimitiveType.Cube, "Chest", _torso, new Vector3(0f, -0.25f, 0f), new Vector3(shoulderWidth * 0.95f, 0.5f, 0.32f), look.body);
                Part(PrimitiveType.Cube, "Belly Plate", _torso, new Vector3(0f, -0.3f, 0.165f), new Vector3(shoulderWidth * 0.5f, 0.25f, 0.02f), look.accent);
                Part(PrimitiveType.Cylinder, "Waist", _torso, new Vector3(0f, -0.58f, 0f), new Vector3(0.3f, 0.08f, 0.3f), look.accent);
                Part(PrimitiveType.Cylinder, "Hover Ring", _torso, new Vector3(0f, -0.72f, 0f), new Vector3(0.42f, 0.02f, 0.42f), look.visor);
                Part(PrimitiveType.Sphere, "Left Shoulder", _torso, new Vector3(-shoulderWidth * 0.5f, 0f, 0f), Vector3.one * 0.15f, look.accent);
                Part(PrimitiveType.Sphere, "Right Shoulder", _torso, new Vector3(shoulderWidth * 0.5f, 0f, 0f), Vector3.one * 0.15f, look.accent);
                Part(PrimitiveType.Cylinder, "Neck", _torso, new Vector3(0f, 0.06f, 0f), new Vector3(0.1f, 0.05f, 0.1f), look.accent);
            }

            // Head pivot sits at the base of the neck.
            _head = new GameObject("Head").transform;
            _head.SetParent(_torso, false);
            _head.localPosition = new Vector3(0f, 0.12f, 0f);
            if (skin != null && skin.head != null)
            {
                CharacterSkin.Spawn(skin.head, _head, "Head Model", scale);
            }
            else
            {
                // Visor and antenna make the facing direction readable.
                Part(PrimitiveType.Cube, "Skull", _head, new Vector3(0f, 0.16f, 0f), new Vector3(0.3f, 0.28f, 0.28f), look.body);
                Part(PrimitiveType.Cube, "Visor", _head, new Vector3(0f, 0.18f, 0.14f), new Vector3(0.24f, 0.08f, 0.02f), look.visor);
                Part(PrimitiveType.Cylinder, "Antenna", _head, new Vector3(0f, 0.36f, -0.05f), new Vector3(0.02f, 0.07f, 0.02f), look.accent);
                Part(PrimitiveType.Sphere, "Antenna Tip", _head, new Vector3(0f, 0.44f, -0.05f), Vector3.one * 0.05f, look.visor);
            }

            // Arms live directly under the rig (not the torso) because IK places them in rig space.
            _leftUpper = Limb("Left Upper Arm", skin != null ? skin.upperArm : null, 0.08f, scale, false);
            _leftFore = Limb("Left Forearm", skin != null ? skin.forearm : null, 0.07f, scale, false);
            _rightUpper = Limb("Right Upper Arm", skin != null ? skin.upperArm : null, 0.08f, scale, true);
            _rightFore = Limb("Right Forearm", skin != null ? skin.forearm : null, 0.07f, scale, true);

            _leftGlove = Glove("Left Glove", look.leftGlove, skin != null ? skin.leftGlove : null, false, scale);
            var rightModel = skin != null ? (skin.rightGlove != null ? skin.rightGlove : skin.leftGlove) : null;
            var mirrorRight = skin != null && skin.rightGlove == null && skin.leftGlove != null;
            _rightGlove = Glove("Right Glove", look.rightGlove, rightModel, mirrorRight, scale);
        }

        /// <summary>
        /// A limb is an empty "container" placed at its start joint, pointing along the limb and scaled
        /// to its length on Y; the visible model inside is 1 unit long along +Y.
        /// </summary>
        private Transform Limb(string limbName, GameObject model, float thickness, float scale, bool mirror)
        {
            var container = new GameObject(limbName).transform;
            container.SetParent(_rig, false);
            if (model != null)
            {
                var t = CharacterSkin.Spawn(model, container, limbName + " Model", 1f, mirror);
                t.localScale = new Vector3(t.localScale.x * scale, t.localScale.y, t.localScale.z * scale);
            }
            else
            {
                Part(PrimitiveType.Capsule, limbName + " Shape", container, new Vector3(0f, 0.5f, 0f), new Vector3(thickness, 0.5f, thickness), look.body);
            }
            return container;
        }

        private Transform Glove(string gloveName, Color color, GameObject model, bool mirror, float scale)
        {
            var glove = new GameObject(gloveName).transform;
            glove.SetParent(_rig, false);
            if (model != null)
            {
                CharacterSkin.Spawn(model, glove, gloveName + " Model", scale, mirror);
            }
            else
            {
                Part(PrimitiveType.Sphere, "Fist", glove, Vector3.zero, new Vector3(0.17f, 0.15f, 0.2f), color);
                Part(PrimitiveType.Cylinder, "Cuff", glove, new Vector3(0f, 0f, -0.1f), new Vector3(0.13f, 0.03f, 0.13f), look.body, Quaternion.Euler(90f, 0f, 0f));
            }
            return glove;
        }

        /// <summary>Swaps every material for a see-through copy of <see cref="ghostMaterial"/>, keeping colors and textures.</summary>
        private void ApplyOpacity()
        {
            if (bodyOpacity >= 0.999f) return;
            if (ghostMaterial == null)
            {
                Debug.LogWarning($"[{nameof(RobotAvatar)}] Body Opacity needs a Ghost Material (a transparent URP material).", this);
                return;
            }

            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (solidGloves && (renderer.transform.IsChildOf(_leftGlove) || renderer.transform.IsChildOf(_rightGlove))) continue;

                var materials = renderer.materials;
                for (var i = 0; i < materials.Length; i++)
                {
                    var original = materials[i];
                    var ghost = new Material(ghostMaterial);
                    var color = original.HasProperty("_BaseColor") ? original.GetColor("_BaseColor") : original.color;
                    color.a *= bodyOpacity;
                    ghost.color = color;
                    if (original.HasProperty("_BaseMap") && ghost.HasProperty("_BaseMap")) ghost.SetTexture("_BaseMap", original.GetTexture("_BaseMap"));
                    materials[i] = ghost;
                }
                renderer.materials = materials;
            }
        }

        private static Transform Part(PrimitiveType type, string partName, Transform parent, Vector3 localPosition, Vector3 localScale, Color color)
            => Part(type, partName, parent, localPosition, localScale, color, Quaternion.identity);

        private static Transform Part(PrimitiveType type, string partName, Transform parent, Vector3 localPosition, Vector3 localScale, Color color, Quaternion localRotation)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            Destroy(go.GetComponent<Collider>());
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            t.localRotation = localRotation;
            t.localScale = localScale;
            go.GetComponent<Renderer>().material.color = color;
            return t;
        }

        // ---------- Following the player ----------

        private void LateUpdate()
        {
            var dt = Time.unscaledDeltaTime; // keep mirroring the player while the game is paused
            var blend = 1f - Mathf.Exp(-followSpeed * dt);
            var pose = tracker != null ? tracker.Current : null;
            var hasPose = pose != null && pose.hasPose;

            // Body: side steps / ducking (from the screen position) and lean / twist (from the shoulder line).
            var targetOffset = hasPose ? ComputeBodyOffset(pose) : Vector3.zero;
            _bodyOffset = Vector3.Lerp(_bodyOffset, targetOffset, blend * 0.5f);
            _rig.localPosition = _bodyOffset;

            var targetTorso = hasPose ? TorsoRotation(pose) : Quaternion.identity;
            _torsoRotation = Quaternion.Slerp(_torsoRotation, targetTorso, blend);
            _torso.localRotation = _torsoRotation;

            var targetHead = hasPose ? HeadRotation(pose) : _torsoRotation;
            _headRotation = Quaternion.Slerp(_headRotation, targetHead, blend);
            _head.rotation = transform.rotation * _headRotation; // head turns relative to the world, not the lean

            // Arms.
            var calibration = PlayerCalibration.Current;
            UpdateArmEstimate(pose, hasPose);
            var playerArm = calibration.isCalibrated ? calibration.ArmLength : _estimatedPlayerArm;
            var robotArm = upperArmLength + forearmLength;
            var scale = robotArm / Mathf.Max(playerArm, 0.2f);

            UpdateArm(pose, hasPose, -1f, PoseJoint.LeftShoulder, PoseJoint.LeftElbow, PoseJoint.LeftWrist, PoseJoint.LeftIndex,
                scale, blend, ref _leftHand, ref _leftElbow, ref _leftLostTime, _leftUpper, _leftFore, _leftGlove);
            UpdateArm(pose, hasPose, +1f, PoseJoint.RightShoulder, PoseJoint.RightElbow, PoseJoint.RightWrist, PoseJoint.RightIndex,
                scale, blend, ref _rightHand, ref _rightElbow, ref _rightLostTime, _rightUpper, _rightFore, _rightGlove);
        }

        private Vector3 ComputeBodyOffset(PoseFrame pose)
        {
            if (!BodyChecks.TryGetBodyShift(pose, tracker.ImageAspect, out var shift)) return _bodyOffset;
            var side = shift.x * shoulderWidth * bodyMotionScale;
            var up = shift.y * shoulderWidth * bodyMotionScale;

            return new Vector3(Mathf.Clamp(side, -maxSideStep, maxSideStep), Mathf.Clamp(up, -maxDuck, 0.15f), 0f);
        }

        private Quaternion TorsoRotation(PoseFrame pose)
        {
            var right = pose[PoseJoint.RightShoulder] - pose[PoseJoint.LeftShoulder];
            if (right.sqrMagnitude < 1e-6f) return _torsoRotation;
            right.Normalize();

            var forward = Vector3.Cross(right, Vector3.up);
            if (forward.sqrMagnitude < 1e-6f) return _torsoRotation;
            var up = Vector3.Cross(forward, right);
            var rotation = Quaternion.LookRotation(forward, up);
            return Quaternion.RotateTowards(Quaternion.identity, rotation, maxTorsoAngle);
        }

        private Quaternion HeadRotation(PoseFrame pose)
        {
            if (!pose.IsVisible(PoseJoint.Nose, minVisibility)) return _headRotation;

            var earsVisible = pose.IsVisible(PoseJoint.LeftEar, minVisibility) && pose.IsVisible(PoseJoint.RightEar, minVisibility);
            var back = earsVisible ? (pose[PoseJoint.LeftEar] + pose[PoseJoint.RightEar]) * 0.5f : Vector3.zero;

            var forward = pose[PoseJoint.Nose] - back;
            var up = earsVisible ? back : Vector3.up; // from the shoulder midpoint (origin) up to the ears
            if (forward.sqrMagnitude < 1e-6f || up.sqrMagnitude < 1e-6f) return _headRotation;

            var rotation = Quaternion.LookRotation(forward.normalized, up.normalized);
            return Quaternion.RotateTowards(Quaternion.identity, rotation, 60f);
        }

        /// <summary>Without calibration, estimate the player's arm length from recent frames.</summary>
        private void UpdateArmEstimate(PoseFrame pose, bool hasPose)
        {
            if (!hasPose) return;
            EstimateFrom(pose, PoseJoint.LeftShoulder, PoseJoint.LeftElbow, PoseJoint.LeftWrist);
            EstimateFrom(pose, PoseJoint.RightShoulder, PoseJoint.RightElbow, PoseJoint.RightWrist);
        }

        private void EstimateFrom(PoseFrame pose, PoseJoint s, PoseJoint e, PoseJoint w)
        {
            if (!pose.IsVisible(s, 0.7f) || !pose.IsVisible(e, 0.7f) || !pose.IsVisible(w, 0.7f)) return;
            var length = Vector3.Distance(pose[s], pose[e]) + Vector3.Distance(pose[e], pose[w]);
            if (length > 0.3f && length < 0.9f) _estimatedPlayerArm = Mathf.Lerp(_estimatedPlayerArm, length, 0.02f);
        }

        private void UpdateArm(PoseFrame pose, bool hasPose, float side,
            PoseJoint shoulderJoint, PoseJoint elbowJoint, PoseJoint wristJoint, PoseJoint indexJoint,
            float scale, float blend, ref Vector3 hand, ref Vector3 elbowHint, ref float lostTime,
            Transform upperArm, Transform forearm, Transform glove)
        {
            var shoulder = _torsoRotation * new Vector3(side * shoulderWidth * 0.5f, 0f, 0f);

            if (hasPose && pose.IsVisible(wristJoint, minVisibility) && pose.IsVisible(shoulderJoint, minVisibility))
            {
                // The player's hand relative to their shoulder, scaled to the robot's arm length.
                // No extra blending here: the pose is already smoothed, more would only add lag.
                lostTime = 0f;
                var playerShoulder = pose[shoulderJoint];
                hand = shoulder + (pose[wristJoint] - playerShoulder) * scale;
                elbowHint = pose.IsVisible(elbowJoint, minVisibility)
                    ? shoulder + (pose[elbowJoint] - playerShoulder) * scale
                    : shoulder + new Vector3(side * 0.2f, -0.3f, -0.1f);
            }
            else
            {
                // Hand lost (often motion blur mid-punch): hold it briefly, then drift back to a boxing guard.
                lostTime += Time.unscaledDeltaTime;
                if (lostTime > lostHandHoldTime)
                {
                    var slow = blend * 0.25f;
                    hand = Vector3.Lerp(hand, GuardPosition(side), slow);
                    elbowHint = Vector3.Lerp(elbowHint, shoulder + new Vector3(side * 0.15f, -0.3f, 0f), slow);
                }
            }

            // Bias the bend slightly down and outwards so elbows never flip inside the body.
            var pole = elbowHint + new Vector3(side * 0.05f, -0.05f, 0f);
            var elbow = TwoBoneIK.Solve(shoulder, hand, upperArmLength, forearmLength, pole, out var reached);

            glove.localPosition = reached;
            var forearmDirection = reached - elbow;
            if (hasPose && pose.IsVisible(indexJoint, minVisibility) && pose.IsVisible(wristJoint, minVisibility))
            {
                var knuckles = pose[indexJoint] - pose[wristJoint];
                if (knuckles.sqrMagnitude > 1e-6f) forearmDirection = Vector3.Lerp(forearmDirection.normalized, knuckles.normalized, 0.5f);
            }
            if (forearmDirection.sqrMagnitude > 1e-6f)
            {
                glove.localRotation = Quaternion.LookRotation(forearmDirection.normalized, _torsoRotation * Vector3.up);
            }

            upperArm.gameObject.SetActive(showArms);
            forearm.gameObject.SetActive(showArms);
            if (showArms)
            {
                PlaceLimb(upperArm, shoulder, elbow);
                PlaceLimb(forearm, elbow, reached);
            }
        }

        private Vector3 GuardPosition(float side) => new Vector3(side * 0.16f, 0.12f, 0.3f);

        /// <summary>Points a limb container from one joint to the next and stretches it to fit.</summary>
        private static void PlaceLimb(Transform limb, Vector3 from, Vector3 to)
        {
            var direction = to - from;
            var length = direction.magnitude;
            if (length < 1e-4f) return;
            limb.localPosition = from;
            limb.localRotation = Quaternion.FromToRotation(Vector3.up, direction / length);
            limb.localScale = new Vector3(1f, length, 1f);
        }
    }
}

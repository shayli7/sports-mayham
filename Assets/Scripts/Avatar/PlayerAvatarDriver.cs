using SportsMayhem.Calibration;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Avatar
{
    /// <summary>
    /// Moves a character model (any prefab with a <see cref="CharacterRig"/>) to follow the tracked player:
    /// arms via two-bone IK scaled to the model's arm length, head turns, torso leans / twists, and the
    /// body sways and ducks with the player.
    ///
    /// To change the player's look, swap <see cref="characterPrefab"/> (or place a CharacterRig model as a child).
    /// The character faces +Z, so a camera behind it shows a mirror-like view: the player's right hand
    /// moves the character's right hand on the right side of the screen.
    /// </summary>
    public sealed class PlayerAvatarDriver : MonoBehaviour
    {
        [SerializeField] private PoseTracker tracker;

        [Tooltip("The character model. Used when this object has no CharacterRig child already.")]
        [SerializeField] private CharacterRig characterPrefab;

        [Tooltip("Show torso and head. Turn off for a first-person view (only arms and gloves).")]
        [SerializeField] private bool showBody = true;
        [Tooltip("Show the arm models. Off = floating gloves only.")]
        [SerializeField] private bool showArms = true;

        [Header("See-through (third-person view)")]
        [Tooltip("A transparent URP material (Assets/Materials/Effects/AvatarGhost). Needed for opacity below 1.")]
        [SerializeField] private Material ghostMaterial;
        [Tooltip("1 = solid. Lower values let you see through the body, like Wii Sports Boxing.")]
        [Range(0.05f, 1f)] [SerializeField] private float bodyOpacity = 1f;
        [Tooltip("Keep the gloves solid even when the body is see-through.")]
        [SerializeField] private bool solidGloves = true;

        [Header("Body movement")]
        [Tooltip("How much the character follows the player stepping sideways / ducking. 0 = stays in place.")]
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

        public CharacterRig Character { get; private set; }

        /// <summary>Current side-step / duck offset of the character (meters, local space). Used by cameras.</summary>
        public Vector3 BodyOffset => _bodyOffset;

        private Vector3 _leftHand, _rightHand, _leftElbow, _rightElbow;
        private Vector3 _leftBend, _rightBend; // last elbow bend directions (see TwoBoneIK.StableBend)
        private Quaternion _torsoRotation = Quaternion.identity;
        private Quaternion _headRotation = Quaternion.identity;
        private Vector3 _bodyOffset;
        private float _estimatedPlayerArm = 0.54f;
        private float _leftLostTime, _rightLostTime;
        private Renderer[] _leftGloveRenderers, _rightGloveRenderers;
        private Color[] _leftGloveColors, _rightGloveColors;
        private float _leftHighlight, _rightHighlight;
        private static readonly Color HighlightColor = new Color(0.55f, 1f, 1f);

        private void Awake()
        {
            Character = GetComponentInChildren<CharacterRig>();
            if (Character == null && characterPrefab != null) Character = Instantiate(characterPrefab, transform, false);

            var problem = Character == null ? "No character: assign Character Prefab" : Character.FindProblem();
            if (problem != null)
            {
                Debug.LogError($"[{nameof(PlayerAvatarDriver)}] {problem}.", this);
                enabled = false;
                return;
            }

            Character.transform.localPosition = Vector3.zero;
            Character.transform.localRotation = Quaternion.identity;
            ApplyOpacity();
            Character.torso.gameObject.SetActive(showBody);
            foreach (var limb in new[] { Character.leftUpperArm, Character.leftForearm, Character.rightUpperArm, Character.rightForearm })
            {
                if (limb != null) limb.gameObject.SetActive(showArms);
            }

            _leftHand = GuardPosition(-1f);
            _rightHand = GuardPosition(+1f);

            _leftGloveRenderers = Character.leftGlove.GetComponentsInChildren<Renderer>();
            _rightGloveRenderers = Character.rightGlove.GetComponentsInChildren<Renderer>();
            _leftGloveColors = BaseColors(_leftGloveRenderers);
            _rightGloveColors = BaseColors(_rightGloveRenderers);
        }

        /// <summary>Lights up the gloves (e.g. while the game sees the player guarding). Call every frame.</summary>
        public void SetGloveHighlight(bool left, bool right)
        {
            if (Character == null || _leftGloveRenderers == null) return;
            var step = Time.unscaledDeltaTime * 8f;
            _leftHighlight = Mathf.MoveTowards(_leftHighlight, left ? 1f : 0f, step);
            _rightHighlight = Mathf.MoveTowards(_rightHighlight, right ? 1f : 0f, step);
            Tint(_leftGloveRenderers, _leftGloveColors, _leftHighlight);
            Tint(_rightGloveRenderers, _rightGloveColors, _rightHighlight);
        }

        private static Color[] BaseColors(Renderer[] renderers)
        {
            var colors = new Color[renderers.Length];
            for (var i = 0; i < renderers.Length; i++) colors[i] = renderers[i].material.color;
            return colors;
        }

        private static void Tint(Renderer[] renderers, Color[] baseColors, float amount)
        {
            for (var i = 0; i < renderers.Length; i++)
            {
                var color = Color.Lerp(baseColors[i], HighlightColor, amount * 0.7f);
                color.a = baseColors[i].a;
                renderers[i].material.color = color;
            }
        }

        /// <summary>Swaps every body material for a see-through copy of <see cref="ghostMaterial"/>, keeping colors and textures.</summary>
        private void ApplyOpacity()
        {
            if (bodyOpacity >= 0.999f) return;
            if (ghostMaterial == null)
            {
                Debug.LogWarning($"[{nameof(PlayerAvatarDriver)}] Body Opacity needs a Ghost Material (a transparent URP material).", this);
                return;
            }

            foreach (var renderer in Character.GetComponentsInChildren<Renderer>(true))
            {
                if (solidGloves && (renderer.transform.IsChildOf(Character.leftGlove) || renderer.transform.IsChildOf(Character.rightGlove))) continue;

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

        private void LateUpdate()
        {
            var dt = Time.unscaledDeltaTime; // keep mirroring the player while the game is paused
            var blend = 1f - Mathf.Exp(-followSpeed * dt);
            var pose = tracker != null ? tracker.Current : null;
            var hasPose = pose != null && pose.hasPose;
            var rig = Character;

            // Body: side steps / ducking (from the screen position) and lean / twist (from the shoulder line).
            var targetOffset = hasPose ? ComputeBodyOffset(pose) : Vector3.zero;
            _bodyOffset = Vector3.Lerp(_bodyOffset, targetOffset, blend * 0.5f);
            rig.transform.localPosition = _bodyOffset;

            var targetTorso = hasPose ? TorsoRotation(pose) : Quaternion.identity;
            _torsoRotation = Quaternion.Slerp(_torsoRotation, targetTorso, blend);
            rig.torso.localRotation = _torsoRotation;

            var targetHead = hasPose ? HeadRotation(pose) : _torsoRotation;
            _headRotation = Quaternion.Slerp(_headRotation, targetHead, blend);
            rig.head.rotation = rig.transform.rotation * _headRotation; // head turns relative to the body, not the lean

            // Arms, scaled from the player's arm length to the model's.
            var calibration = PlayerCalibration.Current;
            UpdateArmEstimate(pose, hasPose);
            var playerArm = calibration.isCalibrated ? calibration.ArmLength : _estimatedPlayerArm;
            var scale = rig.ArmLength / Mathf.Max(playerArm, 0.2f);

            UpdateArm(pose, hasPose, -1f, PoseJoint.LeftShoulder, PoseJoint.LeftElbow, PoseJoint.LeftWrist, PoseJoint.LeftIndex,
                scale, blend, ref _leftHand, ref _leftElbow, ref _leftBend, ref _leftLostTime, rig.leftUpperArm, rig.leftForearm, rig.leftGlove);
            UpdateArm(pose, hasPose, +1f, PoseJoint.RightShoulder, PoseJoint.RightElbow, PoseJoint.RightWrist, PoseJoint.RightIndex,
                scale, blend, ref _rightHand, ref _rightElbow, ref _rightBend, ref _rightLostTime, rig.rightUpperArm, rig.rightForearm, rig.rightGlove);
        }

        private Vector3 ComputeBodyOffset(PoseFrame pose)
        {
            if (!BodyChecks.TryGetBodyShift(pose, tracker.ImageAspect, out var shift)) return _bodyOffset;
            var side = shift.x * Character.shoulderWidth * bodyMotionScale;
            var up = shift.y * Character.shoulderWidth * bodyMotionScale;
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
            float scale, float blend, ref Vector3 hand, ref Vector3 elbowHint, ref Vector3 bendDirection, ref float lostTime,
            Transform upperArm, Transform forearm, Transform glove)
        {
            var rig = Character;
            var shoulder = rig.ShoulderPosition(side, _torsoRotation);

            if (hasPose && pose.IsVisible(wristJoint, minVisibility) && pose.IsVisible(shoulderJoint, minVisibility))
            {
                // The player's hand relative to their shoulder, scaled to the model's arm length.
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

            // Which way the elbow bows: the tracked elbow when the arm is clearly bent, a natural one (down, a little outward
            // and back) when it is nearly straight, because there the tracked direction is noise. Smoothed so it can't flick.
            var natural = new Vector3(side * 0.3f, -1f, -0.15f);
            var pole = TwoBoneIK.StableBend(shoulder, hand, elbowHint, natural, rig.upperArmLength, ref bendDirection, Time.unscaledDeltaTime);
            var elbow = TwoBoneIK.Solve(shoulder, hand, rig.upperArmLength, rig.forearmLength, pole, out var reached);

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

            if (showArms)
            {
                rig.PlaceLimb(upperArm, shoulder, elbow);
                rig.PlaceLimb(forearm, elbow, reached);
            }
        }

        private Vector3 GuardPosition(float side) => new Vector3(side * 0.16f, 0.12f, 0.3f);
    }
}

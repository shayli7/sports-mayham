using SportsMayhem.Avatar;
using UnityEngine;

namespace SportsMayhem.Core
{
    /// <summary>
    /// Third-person sports camera (placed behind the player in the scene). Follows the character's side steps
    /// and ducks (so dodging or leaning visibly moves you) and adds shake. Put it on the Main Camera.
    /// </summary>
    public sealed class SportCamera : MonoBehaviour
    {
        [SerializeField] private PlayerAvatarDriver avatar;
        [Tooltip("How much of the avatar's side-step / duck the camera follows.")]
        [Range(0f, 1.5f)] [SerializeField] private float followBody = 1f;
        [SerializeField] private float maxShake = 0.25f;

        private Vector3 _basePosition;
        private Quaternion _baseRotation;
        private float _shake;
        private float _fall;

        private void Awake()
        {
            _basePosition = transform.position;
            _baseRotation = transform.rotation;
        }

        /// <summary>0..1: 1 = the camera has dropped to the canvas (the player was knocked down). Smoothed.</summary>
        public float FallTarget { get; set; }

        public void AddShake(float amount) => _shake = Mathf.Min(maxShake, _shake + amount);

        private void LateUpdate()
        {
            var dt = Time.unscaledDeltaTime;
            var body = avatar != null ? avatar.transform.rotation * avatar.BodyOffset * followBody : Vector3.zero;

            _shake = Mathf.MoveTowards(_shake, 0f, dt * 0.8f);
            var t = Time.unscaledTime * 40f;
            var shake = new Vector3(Mathf.PerlinNoise(t, 0f) - 0.5f, Mathf.PerlinNoise(0f, t) - 0.5f, 0f) * (_shake * 2f);

            // Knocked down: sink fast, then settle; look up and tilt a little (sways while dizzy).
            _fall = Mathf.MoveTowards(_fall, FallTarget, dt * (FallTarget > _fall ? 2.5f : 1.2f));
            var sway = Mathf.Sin(Time.unscaledTime * 1.7f) * _fall;
            var fallOffset = new Vector3(sway * 0.05f, -0.7f * _fall, 0.15f * _fall);

            transform.SetPositionAndRotation(_basePosition + body + _baseRotation * (shake + fallOffset),
                _baseRotation * Quaternion.Euler(shake.y * 20f - 14f * _fall, shake.x * 20f, -body.x * 6f + sway * 6f + 8f * _fall));
        }
    }
}

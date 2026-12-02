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

        private void Awake()
        {
            _basePosition = transform.position;
            _baseRotation = transform.rotation;
        }

        public void AddShake(float amount) => _shake = Mathf.Min(maxShake, _shake + amount);

        private void LateUpdate()
        {
            var dt = Time.unscaledDeltaTime;
            var body = avatar != null ? avatar.transform.rotation * avatar.BodyOffset * followBody : Vector3.zero;

            _shake = Mathf.MoveTowards(_shake, 0f, dt * 0.8f);
            var t = Time.unscaledTime * 40f;
            var shake = new Vector3(Mathf.PerlinNoise(t, 0f) - 0.5f, Mathf.PerlinNoise(0f, t) - 0.5f, 0f) * (_shake * 2f);

            transform.SetPositionAndRotation(_basePosition + body + _baseRotation * shake,
                _baseRotation * Quaternion.Euler(shake.y * 20f, shake.x * 20f, -body.x * 6f));
        }
    }
}

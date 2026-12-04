using SportsMayhem.Avatar;
using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// Puts a paddle in one of the player's gloves (the paddle hand) and tells the game which glove is the free hand
    /// that holds and tosses the ball. Put it on the same object as the Player Avatar Driver.
    /// </summary>
    public sealed class PlayerPaddle : MonoBehaviour
    {
        [SerializeField] private PlayerAvatarDriver player;
        [Tooltip("The paddle model (Assets/Prefabs/Props/PaddlePlayer).")]
        [SerializeField] private GameObject paddlePrefab;
        [Tooltip("Which hand holds the paddle. The other hand tosses the ball.")]
        [SerializeField] private bool rightHanded = true;
        [Tooltip("Where the middle of the paddle blade is, in the paddle's own space.")]
        [SerializeField] private Vector3 bladeCenter = new Vector3(0f, 0.17f, 0f);
        [Tooltip("Where a held ball sits, in the free glove's space.")]
        [SerializeField] private Vector3 ballOffset = new Vector3(0f, 0.09f, 0.04f);

        public bool IsReady { get; private set; }
        public Transform PaddleGlove { get; private set; }
        public Transform FreeGlove { get; private set; }
        public Transform Paddle { get; private set; }
        public Vector3 BallOffset => ballOffset;
        public bool RightHanded => rightHanded;
        public PlayerAvatarDriver Player => player;

        /// <summary>Middle of the paddle blade in the world: what has to meet the ball.</summary>
        public Vector3 BladePosition => Paddle != null ? Paddle.TransformPoint(bladeCenter) : Vector3.zero;

        private void Start()
        {
            if (player == null) player = GetComponent<PlayerAvatarDriver>();
            var rig = player != null ? player.Character : null;
            if (rig == null)
            {
                Debug.LogError($"[{nameof(PlayerPaddle)}] The player has no character yet.", this);
                enabled = false;
                return;
            }

            PaddleGlove = rightHanded ? rig.rightGlove : rig.leftGlove;
            FreeGlove = rightHanded ? rig.leftGlove : rig.rightGlove;

            if (paddlePrefab == null)
            {
                Debug.LogWarning($"[{nameof(PlayerPaddle)}] No paddle prefab assigned: the glove itself is the paddle.", this);
                Paddle = PaddleGlove;
            }
            else
            {
                var instance = Instantiate(paddlePrefab, PaddleGlove, false);
                instance.name = "Paddle";
                foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) Destroy(collider);
                Paddle = instance.transform;
            }
            IsReady = true;
        }
    }
}

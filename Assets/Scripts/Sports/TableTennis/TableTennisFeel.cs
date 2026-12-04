using SportsMayhem.Core;
using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>Sound and a little camera shake for table tennis, in reaction to ball and match events. All sounds are generated in code.</summary>
    public sealed class TableTennisFeel : MonoBehaviour
    {
        [SerializeField] private TableTennisMatch match;
        [SerializeField] private SportCamera sportCamera;
        [Range(0f, 1f)] [SerializeField] private float volume = 0.8f;
        [Tooltip("Camera shake when the player hits the ball.")]
        [SerializeField] private float hitShake = 0.015f;

        private AudioSource _audio;
        private AudioClip _paddle, _bounce, _net, _bell, _crowd;
        private PingPongBall _ball;

        private void Awake()
        {
            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;

            _paddle = ProceduralAudio.PaddleHit();
            _bounce = ProceduralAudio.TableBounce();
            _net = ProceduralAudio.NetTick();
            _bell = ProceduralAudio.Bell();
            _crowd = ProceduralAudio.Crowd();
        }

        private void OnEnable()
        {
            if (match == null) return;
            _ball = match.Ball;
            if (_ball != null)
            {
                _ball.TableBounced += OnTableBounce;
                _ball.NetHit += OnNet;
                _ball.FloorHit += OnFloor;
            }
            match.ShotPlayed += OnShot;
            match.PointWon += OnPoint;
            match.MatchStarted += OnMatchStarted;
            match.MatchEnded += OnMatchEnded;
        }

        private void OnDisable()
        {
            if (_ball != null)
            {
                _ball.TableBounced -= OnTableBounce;
                _ball.NetHit -= OnNet;
                _ball.FloorHit -= OnFloor;
            }
            if (match == null) return;
            match.ShotPlayed -= OnShot;
            match.PointWon -= OnPoint;
            match.MatchStarted -= OnMatchStarted;
            match.MatchEnded -= OnMatchEnded;
        }

        private void OnTableBounce(Side half, Vector3 position) => Play(_bounce, Mathf.Clamp01(_ball.Velocity.magnitude / 6f) * 0.5f + 0.3f);

        private void OnNet(Vector3 position) => Play(_net);

        private void OnFloor(Vector3 position) => Play(_bounce, 0.25f);

        private void OnShot(Side side, string label, Vector3 position)
        {
            Play(_paddle, side == Side.Player && label == "PERFECT!" ? 1f : 0.75f);
            if (side == Side.Player && sportCamera != null) sportCamera.AddShake(hitShake);
        }

        private void OnPoint(Side winner, TableTennisMatch.PointReason reason)
        {
            if (winner == Side.Player) Play(_crowd, 0.5f);
        }

        private void OnMatchStarted() => Play(_bell, 0.7f);

        private void OnMatchEnded() => Play(_crowd, 0.9f);

        private void Play(AudioClip clip, float scale = 1f)
        {
            if (clip != null) _audio.PlayOneShot(clip, volume * scale);
        }
    }
}

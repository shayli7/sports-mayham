using System.Collections;
using SportsMayhem.Avatar;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using SportsMayhem.Gestures;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// "Juice" for boxing: hit-stop, camera shake and sounds in reaction to match events.
    /// No phone vibration: the phone stands on a tripod, and shaking it would disturb tracking.
    /// </summary>
    public sealed class BoxingFeel : MonoBehaviour
    {
        [SerializeField] private BoxingMatch match;
        [SerializeField] private CalibrationController calibration;
        [SerializeField] private SportCamera boxingCamera;
        [Tooltip("Gloves light up while the game sees the player guarding.")]
        [SerializeField] private PlayerAvatarDriver player;

        [Header("Hit-stop (seconds the action freezes on a hit)")]
        [SerializeField] private float lightHitStop = 0.04f;
        [SerializeField] private float heavyHitStop = 0.09f;

        [Header("Heavy punches")]
        [Tooltip("A landed punch with at least this much damage feels heavy: longer freeze, bigger shake, double thud.")]
        [SerializeField] private float heavyDamage = 9f;
        [SerializeField] private float crushingHitStop = 0.15f;
        [SerializeField] private float crushingShake = 0.09f;
        [Tooltip("Slow motion (time scale and real seconds) when a single heavy hit knocks someone out.")]
        [SerializeField] private float koSlowMotionScale = 0.2f;
        [SerializeField] private float koSlowMotionSeconds = 1.6f;

        [Header("Shake")]
        [SerializeField] private float landedShake = 0.03f;
        [SerializeField] private float takenShake = 0.12f;

        [Range(0f, 1f)] [SerializeField] private float volume = 0.8f;

        /// <summary>0..1, fades out after the player takes a hit (the HUD draws a red flash with it).</summary>
        public float DamageFlash { get; private set; }

        private AudioSource _audio;
        private AudioClip _punch, _heavyPunch, _block, _whoosh, _bell, _crowd;
        private Coroutine _hitStop;
        private BoxingOpponent.State _lastOpponentState;

        private void Awake()
        {
            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;

            _punch = ProceduralAudio.Punch(0.6f);
            _heavyPunch = ProceduralAudio.Punch(1f);
            _block = ProceduralAudio.Block();
            _whoosh = ProceduralAudio.Whoosh();
            _bell = ProceduralAudio.Bell();
            _crowd = ProceduralAudio.Crowd();
        }

        private void OnEnable()
        {
            if (match == null) return;
            match.PlayerPunchResolved += OnPlayerPunch;
            match.OpponentAttackResolved += OnOpponentAttack;
            match.Knockdown += OnKnockdown;
            match.RoundStarted += OnBell;
            match.RoundEnded += OnBell;
            match.MatchEnded += OnMatchEnded;
        }

        private void OnDisable()
        {
            if (match == null) return;
            match.PlayerPunchResolved -= OnPlayerPunch;
            match.OpponentAttackResolved -= OnOpponentAttack;
            match.Knockdown -= OnKnockdown;
            match.RoundStarted -= OnBell;
            match.RoundEnded -= OnBell;
            match.MatchEnded -= OnMatchEnded;
        }

        private void Update()
        {
            DamageFlash = Mathf.MoveTowards(DamageFlash, 0f, Time.unscaledDeltaTime * 2.5f);

            // Whoosh when the opponent starts its strike.
            var state = match != null && match.Opponent != null ? match.Opponent.CurrentState : BoxingOpponent.State.Inactive;
            if (state == BoxingOpponent.State.Striking && _lastOpponentState != BoxingOpponent.State.Striking) Play(_whoosh, 0.7f);
            _lastOpponentState = state;

            var defense = match != null ? match.Defense : null;
            if (player != null && defense != null) player.SetGloveHighlight(defense.LeftGuard || defense.LeftLowGuard, defense.RightGuard || defense.RightLowGuard);
        }

        private void OnPlayerPunch(Punch punch, HitResult result)
        {
            switch (result.outcome)
            {
                case HitOutcome.Blocked:
                    Play(_block);
                    break;
                case HitOutcome.Hit:
                case HitOutcome.Counter:
                case HitOutcome.Interrupt:
                    var crushing = result.damage >= heavyDamage;
                    var heavy = crushing || result.outcome != HitOutcome.Hit || punch.power > 0.75f;
                    Play(heavy ? _heavyPunch : _punch, crushing ? 1.3f : 1f);
                    if (crushing)
                    {
                        Play(_heavyPunch, 0.8f); // layered thud
                        Play(_crowd, 0.35f);
                    }
                    HitStop(crushing ? crushingHitStop : heavy ? heavyHitStop : lightHitStop);
                    Shake(crushing ? crushingShake : landedShake * (heavy ? 1.6f : 1f));
                    break;
            }
        }

        private void OnOpponentAttack(OpponentAttack attack, BoxingMatch.DefenseOutcome outcome, float damage)
        {
            switch (outcome)
            {
                case BoxingMatch.DefenseOutcome.Blocked:
                    Play(_block);
                    Shake(takenShake * 0.2f);
                    break;
                case BoxingMatch.DefenseOutcome.PartialBlock:
                    Play(_block);
                    Play(_punch, 0.6f);
                    Shake(takenShake * 0.6f);
                    DamageFlash = 0.5f;
                    break;
                case BoxingMatch.DefenseOutcome.Hit:
                    Play(_heavyPunch);
                    Shake(takenShake);
                    HitStop(heavyHitStop);
                    DamageFlash = 1f;
                    break;
            }
        }

        private void OnKnockdown(bool opponentDown)
        {
            Play(_crowd);
            Shake(opponentDown ? takenShake * 0.6f : takenShake * 1.5f);
            if (!opponentDown) DamageFlash = 1f;
        }

        private void OnMatchEnded()
        {
            if (match.Ending == BoxingMatch.KnockoutType.None) return;
            Play(_crowd);
            if (match.Ending == BoxingMatch.KnockoutType.PowerKO)
            {
                Shake(crushingShake * 2f);
                HitStop(koSlowMotionSeconds, koSlowMotionScale);
            }
        }

        private void OnBell() => Play(_bell, 0.8f);

        private void Play(AudioClip clip, float scale = 1f)
        {
            if (clip != null) _audio.PlayOneShot(clip, volume * scale);
        }

        private void Shake(float amount)
        {
            if (boxingCamera != null) boxingCamera.AddShake(amount);
        }

        private void HitStop(float seconds, float timeScale = 0.05f)
        {
            if (seconds <= 0f || (calibration != null && calibration.IsPaused)) return;
            if (_hitStop != null) StopCoroutine(_hitStop);
            _hitStop = StartCoroutine(HitStopRoutine(seconds, timeScale));
        }

        private IEnumerator HitStopRoutine(float seconds, float timeScale)
        {
            Time.timeScale = timeScale;
            yield return new WaitForSecondsRealtime(seconds);
            // Don't undo a tracking-lost pause that started meanwhile.
            if (calibration == null || !calibration.IsPaused) Time.timeScale = 1f;
            _hitStop = null;
        }

        private void OnDestroy()
        {
            if (_hitStop != null && (calibration == null || !calibration.IsPaused)) Time.timeScale = 1f;
        }
    }
}

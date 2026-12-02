using System;
using SportsMayhem.Calibration;
using SportsMayhem.Core;
using UnityEngine;
using UnityEngine.SceneManagement;
using Random = UnityEngine.Random;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// Table tennis rules. First to 11 points with a lead of 2 (rally scoring); each player serves 2 points in a row, then
    /// the serve changes, and at 10-10 it changes every point.
    ///
    /// A point is lost by: not returning the ball after it bounced once on your side, letting it bounce twice on your side,
    /// hitting it into the net, or hitting it so it doesn't land on the other side of the table (out, or short on your own half).
    /// Serves are lenient: they only have to land on the other half (no bounce on your own half first).
    /// The match uses scaled time, so the tracking-lost pause (Time.timeScale = 0) also freezes the ball.
    /// </summary>
    public sealed class TableTennisMatch : MonoBehaviour
    {
        public enum Phase { WaitingForCalibration, ChoosingDifficulty, Countdown, Serving, Rally, PointOver, MatchOver }

        public enum PointReason { Missed, Net, Out, Short, DoubleBounce }

        [SerializeField] private CalibrationController calibration;
        [SerializeField] private TableTennisTable table;
        [SerializeField] private PingPongBall ball;
        [SerializeField] private PlayerPaddle paddle;
        [SerializeField] private PlayerStrike strike;
        [SerializeField] private TableTennisOpponent opponent;

        [Header("Rules")]
        [SerializeField] private int pointsToWin = 11;
        [Tooltip("The winner needs a lead of 2 points (deuce).")]
        [SerializeField] private bool winByTwo = true;
        [SerializeField] private int servesPerTurn = 2;
        [SerializeField] private Side firstServer = Side.Player;
        [SerializeField] private float countdownSeconds = 3f;
        [SerializeField] private float pointPauseSeconds = 1.8f;

        [Header("Player's shots")]
        [Tooltip("Seconds a hard shot takes to land.")]
        [SerializeField] private float fastFlightTime = 0.55f;
        [Tooltip("Seconds a soft shot takes to land.")]
        [SerializeField] private float slowFlightTime = 0.95f;
        [Tooltip("Multiplies every flight time of the player's shots. Above 1 = slower, easier game.")]
        [SerializeField] private float ballSpeedScale = 1f;
        [Tooltip("Meters of random error in where a weak hit lands (a perfect hit has almost none).")]
        [SerializeField] private float maxAimNoise = 0.45f;

        [Header("Serving")]
        [Tooltip("A tossed ball that falls below this height was missed and is given back to the hand.")]
        [SerializeField] private float tossResetHeight = 0.5f;
        [Tooltip("Seconds waiting for a serve before the 'Toss for me' button appears.")]
        [SerializeField] private float tossHelpAfterSeconds = 6f;

        public Phase CurrentPhase { get; private set; } = Phase.WaitingForCalibration;
        public Difficulty Difficulty { get; private set; } = Difficulty.Normal;
        public int PlayerScore { get; private set; }
        public int OpponentScore { get; private set; }
        public Side Server { get; private set; }
        public int RallyHits { get; private set; }
        public float PhaseTimeLeft { get; private set; }
        public float ServeWaitSeconds { get; private set; }
        public bool TossHelpAvailable => CurrentPhase == Phase.Serving && Server == Side.Player && ServeWaitSeconds >= tossHelpAfterSeconds;
        public bool PlayerWon => PlayerScore > OpponentScore;
        public Side Hitter { get; private set; }
        /// <summary>Times the ball touched the table on the receiver's side since the last hit.</summary>
        public int ReceiverBounces { get; private set; }
        public PingPongBall Ball => ball;
        public TableTennisStats Stats { get; } = new TableTennisStats();
        public int PointsToWin => pointsToWin;

        /// <summary>The player hit the ball: label ("PERFECT!", "GOOD", "WEAK", "MIS-HIT") and where.</summary>
        public event Action<Side, string, Vector3> ShotPlayed;
        public event Action<Side, PointReason> PointWon;
        public event Action<Side> ServeStarted;
        public event Action TossMissed;
        public event Action MatchStarted;
        public event Action MatchEnded;

        private float _timer;
        private float _sinceHit;

        private void OnEnable()
        {
            if (ball != null)
            {
                ball.TableBounced += OnTableBounce;
                ball.NetHit += OnNetHit;
                ball.FloorHit += OnFloorHit;
            }
            if (opponent != null) opponent.Struck += OnOpponentStruck;
        }

        private void OnDisable()
        {
            if (ball != null)
            {
                ball.TableBounced -= OnTableBounce;
                ball.NetHit -= OnNetHit;
                ball.FloorHit -= OnFloorHit;
            }
            if (opponent != null) opponent.Struck -= OnOpponentStruck;
        }

        // ---------- Flow ----------

        private void Update()
        {
            var dt = Time.deltaTime;
            switch (CurrentPhase)
            {
                case Phase.WaitingForCalibration:
                    if (calibration == null || calibration.CurrentState == CalibrationController.State.Playing)
                    {
                        CurrentPhase = Phase.ChoosingDifficulty;
                        ball.HoldAt(table.PointOnHalf(Side.Player, 0f, 0.6f) + Vector3.up * 0.3f);
                    }
                    break;

                case Phase.Countdown:
                    PhaseTimeLeft -= dt;
                    if (PhaseTimeLeft <= 0f) BeginPoint();
                    break;

                case Phase.Serving:
                    UpdateServing(dt);
                    break;

                case Phase.Rally:
                    UpdateRally(dt);
                    break;

                case Phase.PointOver:
                    PhaseTimeLeft -= dt;
                    if (PhaseTimeLeft <= 0f)
                    {
                        if (IsMatchOver)
                        {
                            CurrentPhase = Phase.MatchOver;
                            MatchEnded?.Invoke();
                        }
                        else
                        {
                            BeginPoint();
                        }
                    }
                    break;
            }
        }

        /// <summary>Called by the HUD's difficulty buttons.</summary>
        public void StartMatch(Difficulty difficulty)
        {
            Difficulty = difficulty;
            opponent.SetDifficulty(difficulty);
            PlayerScore = OpponentScore = 0;
            Stats.Reset();
            CurrentPhase = Phase.Countdown;
            PhaseTimeLeft = countdownSeconds;
            MatchStarted?.Invoke();
        }

        public void Rematch()
        {
            Time.timeScale = 1f;
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        private bool IsMatchOver
        {
            get
            {
                var lead = Mathf.Abs(PlayerScore - OpponentScore);
                return Mathf.Max(PlayerScore, OpponentScore) >= pointsToWin && lead >= (winByTwo ? 2 : 1);
            }
        }

        /// <summary>Who serves the point with this many points played so far.</summary>
        private Side ServerFor(int pointsPlayed)
        {
            var deuceStart = 2 * (pointsToWin - 1);
            Side Turn(int points) => (points / Mathf.Max(servesPerTurn, 1)) % 2 == 0 ? firstServer : firstServer.Other();

            if (pointsPlayed < deuceStart) return Turn(pointsPlayed);
            var atDeuce = Turn(deuceStart);
            return (pointsPlayed - deuceStart) % 2 == 0 ? atDeuce : atDeuce.Other();
        }

        private void BeginPoint()
        {
            Server = ServerFor(PlayerScore + OpponentScore);
            CurrentPhase = Phase.Serving;
            ServeWaitSeconds = 0f;
            RallyHits = 0;
            ReceiverBounces = 0;
            _sinceHit = 0f;

            opponent.SetRallyActive(false);
            opponent.CancelServe();
            if (Server == Side.Player)
            {
                ball.Hold(paddle.FreeGlove, paddle.BallOffset);
                strike.BeginToss();
            }
            else
            {
                strike.EndToss();
                opponent.BeginServe();
            }
            ServeStarted?.Invoke(Server);
        }

        private bool Paused => calibration != null && calibration.IsPaused;

        // ---------- Serving ----------

        private void UpdateServing(float dt)
        {
            if (Server != Side.Player || Paused) return;
            ServeWaitSeconds += dt;

            if (ball.CurrentState == PingPongBall.State.Held)
            {
                if (strike.UpdateToss(out var release)) ball.Release(release);
                return;
            }

            // The ball is in the air after the toss.
            if (strike.TryStrike(ball, true, out var hit))
            {
                strike.EndToss();
                PlayerHit(hit);
            }
            else if (ball.Position.y < tossResetHeight)
            {
                TossMissed?.Invoke();
                RestartToss();
            }
        }

        private void RestartToss()
        {
            ball.Hold(paddle.FreeGlove, paddle.BallOffset);
            strike.BeginToss();
            ServeWaitSeconds = 0f;
        }

        /// <summary>The "Toss for me" help button: lets go of the ball straight up.</summary>
        public void TossForMe()
        {
            if (CurrentPhase != Phase.Serving || Server != Side.Player || ball.CurrentState != PingPongBall.State.Held) return;
            ball.Release(new Vector3(0f, 2.6f, 0f));
            strike.EndToss();
        }

        // ---------- Hits ----------

        private void PlayerHit(PlayerStrike.Strike hit)
        {
            var noise = Mathf.Lerp(maxAimNoise, 0.03f, Mathf.Clamp01(hit.quality));
            var target = new Vector3(
                table.Center.x + hit.aimX * table.width * 0.5f * 0.8f + Random.Range(-noise, noise),
                0f,
                table.Center.z + Mathf.Lerp(0.3f, table.length * 0.5f * 0.85f, hit.power) + Random.Range(-noise, noise) * 0.6f);
            var flight = Mathf.Lerp(slowFlightTime, fastFlightTime, hit.power) * ballSpeedScale * (hit.quality < 0.3f ? 1.15f : 1f);

            var shot = ShotSolver.Solve(hit.position, target, flight, hit.spin, ball.Spec);
            var label = hit.quality >= 0.8f ? "PERFECT!" : hit.quality >= 0.55f ? "GOOD" : hit.quality >= 0.3f ? "WEAK" : "MIS-HIT";
            Stats.playerHits++;
            if (hit.quality >= 0.8f) Stats.perfectHits++;

            Launch(Side.Player, shot);
            ShotPlayed?.Invoke(Side.Player, label, hit.position);
            Debug.Log($"[Table tennis] {label} quality {hit.quality:F2} (swing {hit.swingSpeed:F1} m/s, aim {hit.aimX:F2}, power {hit.power:F2}, spin {hit.spin:F2})");
        }

        private void OnOpponentStruck(ShotSolver.Shot shot)
        {
            if (CurrentPhase != Phase.Serving && CurrentPhase != Phase.Rally) return;
            Launch(Side.Opponent, shot);
            ShotPlayed?.Invoke(Side.Opponent, null, ball.Position);
        }

        private void Launch(Side hitter, ShotSolver.Shot shot)
        {
            if (CurrentPhase == Phase.Serving)
            {
                CurrentPhase = Phase.Rally;
                opponent.SetRallyActive(true);
            }
            Hitter = hitter;
            ReceiverBounces = 0;
            RallyHits++;
            _sinceHit = 0f;
            ball.Launch(shot, hitter);
        }

        // ---------- Rally rules ----------

        private void UpdateRally(float dt)
        {
            if (Paused) return;
            _sinceHit += dt;
            var receiver = Hitter.Other();

            // The player's turn: the ball has bounced on their side, so they may hit it.
            if (Hitter == Side.Opponent && ReceiverBounces >= 1 && ball.CurrentState == PingPongBall.State.Flying &&
                strike.TryStrike(ball, false, out var hit))
            {
                PlayerHit(hit);
                return;
            }

            // Where is the ball relative to the receiver's end of the table?
            var along = (ball.Position.z - table.Center.z) * TableSpec.Direction(receiver);
            if (ReceiverBounces == 0 && along > table.length * 0.5f + 0.15f)
            {
                Award(receiver, PointReason.Out); // flew past the far end without touching the table
                return;
            }

            var receiverZ = receiver == Side.Player ? paddle.Player.transform.position.z : opponent.transform.position.z;
            var pastReceiver = (ball.Position.z - receiverZ) * TableSpec.Direction(receiver) > 0.45f;
            if (ReceiverBounces >= 1 && pastReceiver)
            {
                Award(Hitter, PointReason.Missed); // it got past the receiver
                return;
            }

            if (_sinceHit > 8f) Award(Hitter, PointReason.Missed); // safety: nothing should take this long
        }

        private void OnTableBounce(Side half, Vector3 position)
        {
            if (CurrentPhase != Phase.Rally) return;
            if (half == Hitter)
            {
                Award(Hitter.Other(), PointReason.Short); // landed on the hitter's own half
                return;
            }

            ReceiverBounces++;
            if (ReceiverBounces >= 2) Award(Hitter, PointReason.DoubleBounce);
        }

        private void OnNetHit(Vector3 position)
        {
            if (CurrentPhase == Phase.Rally) Award(Hitter.Other(), PointReason.Net);
        }

        private void OnFloorHit(Vector3 position)
        {
            if (CurrentPhase != Phase.Rally) return;
            Award(ReceiverBounces == 0 ? Hitter.Other() : Hitter, ReceiverBounces == 0 ? PointReason.Out : PointReason.Missed);
        }

        private void Award(Side winner, PointReason reason)
        {
            if (CurrentPhase != Phase.Rally) return;

            if (winner == Side.Player) PlayerScore++;
            else OpponentScore++;

            Stats.longestRally = Mathf.Max(Stats.longestRally, RallyHits);
            if (winner == Side.Opponent && reason != PointReason.Missed && reason != PointReason.DoubleBounce) Stats.playerErrors++;

            CurrentPhase = Phase.PointOver;
            PhaseTimeLeft = pointPauseSeconds;
            opponent.SetRallyActive(false);
            strike.EndToss();
            Debug.Log($"[Table tennis] Point to {winner} ({reason}) after {RallyHits} hits. Score {PlayerScore}:{OpponentScore}");
            PointWon?.Invoke(winner, reason);
        }
    }

    [Serializable]
    public sealed class TableTennisStats
    {
        public int playerHits, perfectHits, playerErrors, longestRally;

        public void Reset()
        {
            playerHits = perfectHits = playerErrors = longestRally = 0;
        }
    }
}

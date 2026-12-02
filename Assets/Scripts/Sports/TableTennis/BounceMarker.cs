using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// Helps the player read the incoming ball: a disc on the table where it will bounce on the player's side, and then a ring
    /// in the air where it will arrive in front of the player (the paddle has to meet it). Both come from predicting the ball's
    /// flight with the same physics as the real ball. The disc and ring are children set up in the prefab.
    /// </summary>
    public sealed class BounceMarker : MonoBehaviour
    {
        [SerializeField] private TableTennisMatch match;
        [SerializeField] private Transform player;

        [Tooltip("Disc on the table: where the ball will bounce.")]
        public Transform bounceDisc;
        [Tooltip("Ring in the air: where the ball will be when it reaches the player. Its size is the paddle's reach.")]
        public Transform hitRing;

        [Tooltip("Meters in front of the player where the ring is shown.")]
        [SerializeField] private float ringDistance = 0.4f;

        private void Update()
        {
            var ball = match != null ? match.Ball : null;
            var incoming = ball != null && match.CurrentPhase == TableTennisMatch.Phase.Rally &&
                           ball.CurrentState == PingPongBall.State.Flying && ball.HasBeenHit && ball.LastHitter == Side.Opponent;

            var spec = incoming ? ball.Spec : default;
            var showDisc = false;
            var showRing = false;

            if (incoming)
            {
                if (match.ReceiverBounces == 0 &&
                    BallPhysics.PredictBounceOnHalf(ball.Sim, spec, Side.Player, 2.5f, out var bounce, out _))
                {
                    bounceDisc.position = new Vector3(bounce.x, spec.surfaceY + 0.004f, bounce.z);
                    showDisc = true;
                }

                if (player != null && BallPhysics.PredictCrossing(ball.Sim, spec, player.position.z + ringDistance, 2.5f, out var arrival, out _))
                {
                    hitRing.position = arrival;
                    showRing = true;
                }
            }

            if (bounceDisc != null && bounceDisc.gameObject.activeSelf != showDisc) bounceDisc.gameObject.SetActive(showDisc);
            if (hitRing != null && hitRing.gameObject.activeSelf != showRing) hitRing.gameObject.SetActive(showRing);
        }
    }
}

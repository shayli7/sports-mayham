using System;
using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// The ball. It is moved by our own physics (see <see cref="BallPhysics"/>), not Unity's, so shots can be
    /// aimed exactly and predicted. It is either held (in a hand) or flying.
    /// </summary>
    public sealed class PingPongBall : MonoBehaviour
    {
        public enum State { Held, Flying }

        [SerializeField] private TableTennisTable table;
        [Tooltip("Meters. Bigger than a real ball (0.02) so it is easy to see.")]
        [SerializeField] private float radius = 0.035f;

        public State CurrentState { get; private set; } = State.Held;
        public Vector3 Position => transform.position;
        public Vector3 Velocity => _sim.velocity;
        public BallSim Sim => _sim;
        public float Radius => radius;
        public TableSpec Spec => table.GetSpec(radius);
        public TableTennisTable Table => table;

        /// <summary>Who hit it last. Only meaningful when <see cref="HasBeenHit"/>.</summary>
        public Side LastHitter { get; private set; }
        public bool HasBeenHit { get; private set; }

        /// <summary>How many times it has touched the table on each side since the last hit.</summary>
        public int BouncesOnHalf(Side side) => _bounces[(int)side];

        public event Action<Side, Vector3> TableBounced;
        public event Action<Vector3> NetHit;
        public event Action<Vector3> FloorHit;

        private BallSim _sim;
        private readonly int[] _bounces = new int[2];
        private Transform _anchor;
        private Vector3 _anchorOffset;
        private TrailRenderer _trail;

        private void Awake()
        {
            _trail = GetComponentInChildren<TrailRenderer>();
            _sim.position = transform.position;
        }

        /// <summary>Holds the ball in a hand (follows <paramref name="anchor"/>, offset in its local space).</summary>
        public void Hold(Transform anchor, Vector3 localOffset)
        {
            _anchor = anchor;
            _anchorOffset = localOffset;
            Reset();
            transform.position = anchor.TransformPoint(localOffset);
        }

        /// <summary>Holds the ball at a fixed point in the air.</summary>
        public void HoldAt(Vector3 worldPosition)
        {
            _anchor = null;
            Reset();
            transform.position = worldPosition;
        }

        private void Reset()
        {
            CurrentState = State.Held;
            HasBeenHit = false;
            _sim.velocity = Vector3.zero;
            _sim.spin = 0f;
            _bounces[0] = _bounces[1] = 0;
            if (_trail != null) _trail.Clear();
        }

        /// <summary>Lets go of a held ball (a toss). Nobody has hit it yet.</summary>
        public void Release(Vector3 velocity)
        {
            _anchor = null;
            _sim.position = transform.position;
            _sim.velocity = velocity;
            _sim.spin = 0f;
            CurrentState = State.Flying;
        }

        /// <summary>A player's shot: the ball leaves from where it is with the solved velocity.</summary>
        public void Launch(ShotSolver.Shot shot, Side hitter)
        {
            _anchor = null;
            _sim.position = transform.position;
            _sim.velocity = shot.velocity;
            _sim.spin = shot.spin;
            _bounces[0] = _bounces[1] = 0;
            LastHitter = hitter;
            HasBeenHit = true;
            CurrentState = State.Flying;
        }

        private void Update()
        {
            if (CurrentState == State.Held)
            {
                if (_anchor != null) transform.position = _anchor.TransformPoint(_anchorOffset);
                return;
            }
            if (table == null) return;

            var spec = table.GetSpec(radius);
            var remaining = Mathf.Min(Time.deltaTime, 0.05f);
            while (remaining > 1e-5f)
            {
                var dt = Mathf.Min(remaining, BallPhysics.SubStep);
                remaining -= dt;

                var e = BallPhysics.Step(ref _sim, spec, dt, out var at);
                switch (e)
                {
                    case BallEvent.TableBounce:
                        var half = spec.SideOf(at.z);
                        _bounces[(int)half]++;
                        TableBounced?.Invoke(half, at);
                        break;
                    case BallEvent.NetHit:
                        NetHit?.Invoke(at);
                        break;
                    case BallEvent.FloorBounce:
                        FloorHit?.Invoke(at);
                        break;
                }
            }
            transform.position = _sim.position;
        }
    }
}

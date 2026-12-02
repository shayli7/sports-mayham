using UnityEngine;

namespace SportsMayhem.TableTennis
{
    /// <summary>
    /// The last second or so of a point's positions (a paddle, a hand). Used to see how fast and in which direction
    /// something swung, and where it passed, so a swing that already happened a moment ago still counts.
    /// </summary>
    public sealed class MotionHistory
    {
        private const int Capacity = 128;
        private readonly float[] _times = new float[Capacity];
        private readonly Vector3[] _points = new Vector3[Capacity];
        private int _next, _count;

        public int Count => _count;
        public bool HasData => _count > 0;
        public Vector3 Latest => _count > 0 ? _points[(_next - 1 + Capacity) % Capacity] : Vector3.zero;
        public float LatestTime => _count > 0 ? _times[(_next - 1 + Capacity) % Capacity] : 0f;

        public void Clear()
        {
            _next = 0;
            _count = 0;
        }

        public void Add(float time, Vector3 point)
        {
            if (_count > 0 && time <= LatestTime) return; // time only moves forward
            _times[_next] = time;
            _points[_next] = point;
            _next = (_next + 1) % Capacity;
            _count = Mathf.Min(_count + 1, Capacity);
        }

        // k = 0 is the newest sample.
        private int Index(int k) => (_next - 1 - k + Capacity * 2) % Capacity;

        /// <summary>
        /// Fastest movement within the last <paramref name="window"/> seconds, and its velocity (m/s). Speed is measured over
        /// at least <paramref name="lag"/> seconds, so single-frame tracking jitter doesn't look like a fast swing.
        /// </summary>
        public float PeakSpeed(float window, out Vector3 velocity, float lag = 0.05f)
        {
            velocity = Vector3.zero;
            if (_count < 2) return 0f;

            var now = LatestTime;
            var best = 0f;
            var j = 1;
            for (var i = 0; i < _count; i++)
            {
                var ti = _times[Index(i)];
                if (now - ti > window) break;

                if (j <= i) j = i + 1;
                while (j < _count && ti - _times[Index(j)] < lag) j++;
                if (j >= _count) break;

                var dt = ti - _times[Index(j)];
                var v = (_points[Index(i)] - _points[Index(j)]) / dt;
                var speed = v.magnitude;
                if (speed > best)
                {
                    best = speed;
                    velocity = v;
                }
            }
            return best;
        }

        /// <summary>Average velocity over (about) the last <paramref name="window"/> seconds. Zero when there isn't enough data.</summary>
        public Vector3 Velocity(float window)
        {
            if (_count < 2) return Vector3.zero;
            var now = LatestTime;
            var oldest = 0;
            for (var i = 1; i < _count; i++)
            {
                if (now - _times[Index(i)] > window) break;
                oldest = i;
            }
            if (oldest == 0) oldest = 1;
            var dt = now - _times[Index(oldest)];
            return dt > 1e-4f ? (Latest - _points[Index(oldest)]) / dt : Vector3.zero;
        }

        /// <summary>Smallest distance in X and Y (ignoring depth) between <paramref name="target"/> and the path of the last <paramref name="window"/> seconds.</summary>
        public float MinDistanceXY(Vector3 target, float window)
        {
            var best = float.MaxValue;
            var now = LatestTime;
            for (var i = 0; i < _count; i++)
            {
                if (now - _times[Index(i)] > window) break;
                var p = _points[Index(i)];
                var dx = p.x - target.x;
                var dy = p.y - target.y;
                var d = Mathf.Sqrt(dx * dx + dy * dy);
                if (d < best) best = d;
            }
            return best;
        }
    }
}

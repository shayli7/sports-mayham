using System;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// Stamina for the player's swings (0..1). Every punch spends some; the faster punches come in a row, the more each one costs.
    /// Below the half point damage drops 20%; at 0 punches do no damage.
    /// After <see cref="recoveryDelay"/> seconds without punching it climbs back, faster the longer the player rests.
    /// Plain class (no scene wiring): <see cref="BoxingMatch"/> owns one and ticks it.
    /// </summary>
    [Serializable]
    public sealed class PunchStamina
    {
        [Tooltip("Stamina cost of a punch thrown after a long pause (fraction of the full meter).")]
        [Range(0f, 1f)] public float minCost = 0.35f;
        [Tooltip("Stamina cost of a punch thrown right after the previous one.")]
        [Range(0f, 1f)] public float maxCost = 0.45f;
        [Tooltip("Cost multiplier for the sloppiest punches (swipes): quality 0 costs this many times more, quality 1 costs normal.")]
        public float sloppyCostMultiplier = 2f;
        [Tooltip("Gap between punches (s) at or below which the cost is the maximum.")]
        public float fastInterval = 0.35f;
        [Tooltip("Gap between punches (s) at or above which the cost is the minimum.")]
        public float slowInterval = 1.5f;

        [Tooltip("Seconds without punching before stamina starts to climb.")]
        public float recoveryDelay = 1.7f;
        [Tooltip("Recovery speed (meter per second) when it starts.")]
        public float baseRecoveryRate = 0.08f;
        [Tooltip("Extra recovery speed per second of rest after the delay, so a long rest refills faster.")]
        public float recoveryAcceleration = 0.12f;
        public float maxRecoveryRate = 0.6f;

        [Tooltip("Damage is reduced below this stamina.")]
        [Range(0f, 1f)] public float tiredThreshold = 0.5f;
        [Tooltip("Damage multiplier below the threshold (0.8 = 20% less).")]
        [Range(0f, 1f)] public float tiredDamageMultiplier = 0.8f;

        private float _value = 1f;
        private float _lastPunchTime = float.NegativeInfinity;

        /// <summary>0 (empty) to 1 (full).</summary>
        public float Value => _value;
        public bool IsTired => _value <= tiredThreshold;
        public bool IsEmpty => _value <= 0f;

        /// <summary>Damage multiplier for a punch thrown now: 1, <see cref="tiredDamageMultiplier"/>, or 0 when empty.</summary>
        public float DamageMultiplier => IsEmpty ? 0f : IsTired ? tiredDamageMultiplier : 1f;

        public void Reset()
        {
            _value = 1f;
            _lastPunchTime = float.NegativeInfinity;
        }

        /// <summary>Call for every punch thrown (hit or miss). Spends stamina; the cost grows when punches come faster.</summary>
        public void SpendPunch(float time, float quality = 1f)
        {
            var gap = time - _lastPunchTime;
            var t = Mathf.InverseLerp(slowInterval, fastInterval, gap); // 0 = slow, 1 = fast
            var cost = Mathf.Lerp(minCost, maxCost, t) * Mathf.Lerp(sloppyCostMultiplier, 1f, Mathf.Clamp01(quality));
            _value = Mathf.Max(0f, _value - cost);
            _lastPunchTime = time;
        }

        /// <summary>Call every frame while fighting.</summary>
        public void Tick(float time, float dt)
        {
            var rest = time - _lastPunchTime - recoveryDelay;
            if (rest <= 0f || _value >= 1f) return;
            var rate = Mathf.Min(maxRecoveryRate, baseRecoveryRate + recoveryAcceleration * rest);
            _value = Mathf.Min(1f, _value + rate * dt);
        }
    }
}

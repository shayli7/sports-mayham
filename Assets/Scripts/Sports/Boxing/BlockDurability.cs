using System;
using UnityEngine;

namespace SportsMayhem.Boxing
{
    /// <summary>
    /// How much punishment one hand's block can take before it breaks. Each hand has its own.
    /// Absorbed attacks drain it; after <see cref="recoveryDelay"/> seconds without being hit it climbs back (faster the longer the rest).
    /// Past the half point the block is weaker (see <see cref="WornEffectiveness"/>). A broken block can't be used until it has recovered a bit.
    /// Plain class: <see cref="BoxingMatch"/> owns one per hand and ticks them.
    /// </summary>
    [Serializable]
    public sealed class BlockDurability
    {
        [Tooltip("Damage one hand's block can absorb before it breaks.")]
        public float maxDurability = 40f;
        [Tooltip("Below this fraction of durability the block is worn: weaker.")]
        [Range(0f, 1f)] public float wornThreshold = 0.5f;
        [Tooltip("Effectiveness of a worn block (0.75 = 25% less effective).")]
        [Range(0f, 1f)] public float wornEffectiveness = 0.75f;
        [Tooltip("Seconds without absorbing a hit before durability starts to climb.")]
        public float recoveryDelay = 1.5f;
        public float baseRecoveryRate = 3f;
        [Tooltip("Extra recovery (durability per second) for every second of rest after the delay.")]
        public float recoveryAcceleration = 4f;
        public float maxRecoveryRate = 25f;
        [Tooltip("A broken block works again once it has climbed back to this fraction.")]
        [Range(0f, 1f)] public float repairedFraction = 0.25f;

        private float _value = -1f;
        private float _lastHitTime = float.NegativeInfinity;

        /// <summary>0..1.</summary>
        public float Fraction { get { Init(); return _value / maxDurability; } }
        public bool IsBroken { get; private set; }
        public bool IsWorn => Fraction <= wornThreshold;
        /// <summary>1 for a fresh block, <see cref="wornEffectiveness"/> once worn.</summary>
        public float WornEffectiveness => IsWorn ? wornEffectiveness : 1f;

        private void Init()
        {
            if (_value < 0f) _value = maxDurability;
        }

        public void Reset()
        {
            _value = maxDurability;
            IsBroken = false;
            _lastHitTime = float.NegativeInfinity;
        }

        /// <summary>Takes <paramref name="amount"/> off the block. Returns true if this broke it.</summary>
        public bool Absorb(float amount, float time)
        {
            Init();
            _lastHitTime = time;
            _value = Mathf.Max(0f, _value - amount);
            if (_value > 0f) return false;
            IsBroken = true;
            return true;
        }

        public void Tick(float time, float dt)
        {
            Init();
            var rest = time - _lastHitTime - recoveryDelay;
            if (rest > 0f && _value < maxDurability)
            {
                var rate = Mathf.Min(maxRecoveryRate, baseRecoveryRate + recoveryAcceleration * rest);
                _value = Mathf.Min(maxDurability, _value + rate * dt);
            }
            if (IsBroken && _value >= repairedFraction * maxDurability) IsBroken = false;
        }
    }
}

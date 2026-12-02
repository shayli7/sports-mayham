using UnityEngine;

namespace SportsMayhem.Core
{
    /// <summary>
    /// Placeholder sound effects generated in code, so the prototype needs no audio files.
    /// Replace with real recordings later.
    /// </summary>
    public static class ProceduralAudio
    {
        private const int SampleRate = 44100;

        /// <summary>Deep body thump: falling sine plus a burst of noise.</summary>
        public static AudioClip Punch(float weight = 1f)
        {
            return Make("Punch", 0.22f, (t, n) =>
            {
                var frequency = Mathf.Lerp(110f, 45f, t / 0.22f) * Mathf.Lerp(1.2f, 0.8f, weight);
                var tone = Mathf.Sin(2f * Mathf.PI * frequency * t) * Mathf.Exp(-t * 18f);
                var noise = n * Mathf.Exp(-t * 60f) * 0.6f;
                return (tone + noise) * 0.9f;
            });
        }

        /// <summary>Short, bright knock for blocked punches.</summary>
        public static AudioClip Block()
        {
            return Make("Block", 0.12f, (t, n) =>
            {
                var tone = Mathf.Sin(2f * Mathf.PI * 520f * t) * 0.5f + Mathf.Sin(2f * Mathf.PI * 1310f * t) * 0.25f;
                return (tone + n * 0.5f) * Mathf.Exp(-t * 45f) * 0.7f;
            });
        }

        /// <summary>Rising air whoosh for an incoming attack.</summary>
        public static AudioClip Whoosh()
        {
            var previous = 0f;
            return Make("Whoosh", 0.25f, (t, n) =>
            {
                // One-pole low-pass on noise with a rising cutoff.
                var amount = Mathf.Lerp(0.05f, 0.35f, t / 0.25f);
                previous += (n - previous) * amount;
                var envelope = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 0.25f));
                return previous * envelope * 1.4f;
            });
        }

        /// <summary>Boxing ring bell.</summary>
        public static AudioClip Bell()
        {
            return Make("Bell", 1.4f, (t, n) =>
            {
                var tone = Mathf.Sin(2f * Mathf.PI * 830f * t) + 0.6f * Mathf.Sin(2f * Mathf.PI * 1245f * t) +
                           0.35f * Mathf.Sin(2f * Mathf.PI * 2210f * t);
                return tone * Mathf.Exp(-t * 3.2f) * 0.3f;
            });
        }

        /// <summary>Crowd roar for knockdowns: filtered noise that swells and fades.</summary>
        public static AudioClip Crowd()
        {
            var low = 0f;
            return Make("Crowd", 1.8f, (t, n) =>
            {
                low += (n - low) * 0.08f;
                var envelope = Mathf.Clamp01(t / 0.25f) * Mathf.Exp(-Mathf.Max(0f, t - 0.4f) * 2f);
                return low * envelope * 2.2f;
            });
        }

        /// <summary>Sharp "pok" of a ball leaving a paddle.</summary>
        public static AudioClip PaddleHit()
        {
            return Make("PaddleHit", 0.1f, (t, n) =>
            {
                var tone = Mathf.Sin(2f * Mathf.PI * 1150f * t) * 0.6f + Mathf.Sin(2f * Mathf.PI * 2300f * t) * 0.25f;
                return (tone * Mathf.Exp(-t * 60f) + n * Mathf.Exp(-t * 140f) * 0.5f) * 0.85f;
            });
        }

        /// <summary>Hollow "tock" of the ball landing on the table.</summary>
        public static AudioClip TableBounce()
        {
            return Make("TableBounce", 0.14f, (t, n) =>
            {
                var tone = Mathf.Sin(2f * Mathf.PI * 520f * t) * 0.7f + Mathf.Sin(2f * Mathf.PI * 1040f * t) * 0.3f;
                return (tone * Mathf.Exp(-t * 45f) + n * Mathf.Exp(-t * 120f) * 0.2f) * 0.8f;
            });
        }

        /// <summary>Light tick of the ball clipping the net.</summary>
        public static AudioClip NetTick()
        {
            return Make("NetTick", 0.09f, (t, n) => (Mathf.Sin(2f * Mathf.PI * 2600f * t) * 0.4f + n * 0.5f) * Mathf.Exp(-t * 90f) * 0.6f);
        }

        private delegate float Generator(float time, float noise);

        private static AudioClip Make(string clipName, float seconds, Generator generator)
        {
            var count = Mathf.CeilToInt(seconds * SampleRate);
            var data = new float[count];
            var random = new System.Random(clipName.GetHashCode());
            for (var i = 0; i < count; i++)
            {
                var noise = (float)(random.NextDouble() * 2.0 - 1.0);
                data[i] = Mathf.Clamp(generator(i / (float)SampleRate, noise), -1f, 1f);
            }

            var clip = AudioClip.Create(clipName, count, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}

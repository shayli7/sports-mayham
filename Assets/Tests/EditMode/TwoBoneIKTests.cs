using NUnit.Framework;
using SportsMayhem.Avatar;
using UnityEngine;

namespace SportsMayhem.Tests
{
    public class TwoBoneIKTests
    {
        private const float Upper = 0.3f;
        private static readonly Vector3 Natural = new Vector3(0.3f, -1f, -0.15f);

        [Test]
        public void NearlyStraightArm_IgnoresANoisyElbow_AndDoesNotFlick()
        {
            var random = new System.Random(3);
            var previous = Vector3.zero;
            var last = Vector3.zero;
            var target = new Vector3(0f, 0f, 0.58f); // almost fully stretched, pointing forward

            for (var i = 0; i < 200; i++)
            {
                // The tracked elbow sits within about 1 cm of the shoulder-hand line: pure noise.
                var noise = new Vector3(((float)random.NextDouble() - 0.5f) * 0.02f, ((float)random.NextDouble() - 0.5f) * 0.02f, 0.29f);
                var pole = TwoBoneIK.StableBend(Vector3.zero, target, noise, Natural, Upper, ref previous, 1f / 30f);
                var bend = pole.normalized;
                if (i > 0) Assert.Less(Vector3.Angle(last, bend), 5f, "The bend direction must not jump between frames.");
                Assert.Less(bend.y, 0f, "A nearly straight arm bows down.");
                last = bend;
            }
        }

        [Test]
        public void ClearlyBentArm_FollowsTheTrackedElbow()
        {
            var previous = Vector3.zero;
            var pole = Vector3.zero;
            var target = new Vector3(0f, 0f, 0.4f);
            var elbow = new Vector3(0.15f, 0f, 0.2f); // bows out to the side by half an upper arm

            for (var i = 0; i < 60; i++)
            {
                pole = TwoBoneIK.StableBend(Vector3.zero, target, elbow, Natural, Upper, ref previous, 1f / 30f);
            }

            Assert.Greater(Vector3.Dot(pole.normalized, Vector3.right), 0.95f);
        }

        [Test]
        public void StraightArm_StaysStraight_WhicheverWayItBends()
        {
            var previous = Vector3.zero;
            var target = new Vector3(0f, 0f, 0.7f); // out of reach: pulled in to 99.9% of the arm length
            var pole = TwoBoneIK.StableBend(Vector3.zero, target, Vector3.zero, Natural, Upper, ref previous, 1f / 30f);
            var elbow = TwoBoneIK.Solve(Vector3.zero, target, Upper, Upper, pole, out var hand);

            // The elbow stays within a couple of centimeters of the shoulder-hand line.
            var line = hand.normalized;
            var offLine = (elbow - Vector3.Dot(elbow, line) * line).magnitude;
            Assert.Less(offLine, 0.03f);
        }
    }
}

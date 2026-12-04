using NUnit.Framework;
using SportsMayhem.Calibration;
using SportsMayhem.Tracking;
using UnityEngine;

namespace SportsMayhem.Tests
{
    /// <summary>
    /// Synthetic checks for <see cref="ArmReach"/>. Screen coordinates use image-height units (aspect 1),
    /// shoulders 0.2 apart, arm bones 0.3 long when side-on (ratio 1.5 shoulder distances).
    /// </summary>
    public class ArmReachTests
    {
        private const float Aspect = 1f;
        private const float Bone = 0.3f;

        private static readonly Vector2 LeftShoulder = new Vector2(0.4f, 0.5f);
        private static readonly Vector2 RightShoulder = new Vector2(0.6f, 0.5f);

        private static PlayerCalibration Calibration() => new PlayerCalibration
        {
            isCalibrated = true,
            upperArmLength = Bone,
            forearmLength = Bone,
            upperArmScreenRatio = Bone / 0.2f,
            forearmScreenRatio = Bone / 0.2f,
        };

        /// <summary>A frame whose left elbow and wrist sit at the given on-screen offsets from the left shoulder.</summary>
        private static PoseFrame Frame(double time, Vector2 elbowOffset, Vector2 wristOffset)
        {
            var frame = new PoseFrame { time = time, hasPose = true };
            void Set(PoseJoint joint, Vector2 screen)
            {
                frame.screen[(int)joint] = screen;
                frame.visibility[(int)joint] = 1f;
            }

            Set(PoseJoint.LeftShoulder, LeftShoulder);
            Set(PoseJoint.RightShoulder, RightShoulder);
            Set(PoseJoint.LeftElbow, LeftShoulder + elbowOffset);
            Set(PoseJoint.LeftWrist, LeftShoulder + elbowOffset + wristOffset);
            Set(PoseJoint.RightElbow, RightShoulder + new Vector2(elbowOffset.x * -1f, elbowOffset.y));
            Set(PoseJoint.RightWrist, RightShoulder + new Vector2((elbowOffset.x + wristOffset.x) * -1f, elbowOffset.y + wristOffset.y));
            return frame;
        }

        [Test]
        public void SideOnArm_AddsNoDepth()
        {
            var frame = Frame(0, new Vector2(-Bone, 0f), new Vector2(-Bone, 0f));
            new ArmReach().Apply(frame, Aspect, Calibration(), new ArmReach.Settings());
            Assert.AreEqual(0f, frame.leftReach, 0.01f);
            Assert.AreEqual(0f, frame.position[(int)PoseJoint.LeftWrist].z, 0.01f);
        }

        [Test]
        public void BentGuardInThePlane_AddsNoDepth()
        {
            // Upper arm straight down, forearm straight up: wrist is near the shoulder on screen, but both bones are full length.
            var frame = Frame(0, new Vector2(0f, -Bone), new Vector2(0f, Bone));
            new ArmReach().Apply(frame, Aspect, Calibration(), new ArmReach.Settings());
            Assert.AreEqual(0f, frame.leftReach, 0.01f);
        }

        [Test]
        public void ArmPointingAtCamera_ReachesFullLength()
        {
            var frame = Frame(0, new Vector2(-0.01f, 0.005f), new Vector2(-0.01f, 0.005f));
            new ArmReach().Apply(frame, Aspect, Calibration(), new ArmReach.Settings());
            Assert.AreEqual(1f, frame.leftReach, 0.02f);
            Assert.AreEqual(2f * Bone, frame.position[(int)PoseJoint.LeftWrist].z, 0.02f);
        }

        [Test]
        public void NoisyLandmarks_OnASideOnArm_DoNotMakeDepthJitter()
        {
            var random = new System.Random(1);
            var reach = new ArmReach();
            var settings = new ArmReach.Settings();
            var calibration = Calibration();

            var maxReach = 0f;
            for (var i = 0; i < 300; i++)
            {
                // About 3% landmark noise on the on-screen bone length.
                float Noise() => 1f + ((float)random.NextDouble() - 0.5f) * 0.06f;
                var frame = Frame(i / 30.0, new Vector2(-Bone * Noise(), 0f), new Vector2(-Bone * Noise(), 0f));
                reach.Apply(frame, Aspect, calibration, settings);
                maxReach = Mathf.Max(maxReach, frame.leftReach);
            }

            Assert.Less(maxReach, 0.1f, "Noise on a side-on arm must stay inside the dead zone.");
        }

        [Test]
        public void ForwardFraction_IsContinuousAndMonotonic()
        {
            var settings = new ArmReach.Settings();
            var previous = 2f;
            for (var looks = 0f; looks <= 1.5f; looks += 0.01f)
            {
                var fraction = ArmReach.ForwardFraction(looks, 1f, settings);
                Assert.LessOrEqual(fraction, previous + 1e-4f);
                previous = fraction;
            }
            Assert.AreEqual(0f, ArmReach.ForwardFraction(1f, 1f, settings), 1e-4f);
            Assert.AreEqual(1f, ArmReach.ForwardFraction(0f, 1f, settings), 1e-4f);
        }
    }
}

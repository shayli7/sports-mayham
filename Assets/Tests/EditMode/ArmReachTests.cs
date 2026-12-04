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
                var fraction = ArmReach.ForwardFraction(looks, 1f, 0.2f, settings);
                Assert.LessOrEqual(fraction, previous + 1e-4f);
                previous = fraction;
            }
            Assert.AreEqual(0f, ArmReach.ForwardFraction(1f, 1f, 0.2f, settings), 1e-4f);
            Assert.AreEqual(1f, ArmReach.ForwardFraction(0f, 1f, 0.2f, settings), 1e-4f);
        }

        [Test]
        public void LargerMeasuredTowardsRatio_GivesMoreDepthForTheSameLook()
        {
            var settings = new ArmReach.Settings();
            // A bone looks 40% of its side-on length. For a person whose bones never look shorter than 0.35
            // that is nearly fully forward; for one whose bones can look as short as 0.1 it is only partly forward.
            var nearlyForward = ArmReach.ForwardFraction(0.4f, 1f, 0.35f, settings);
            var partlyForward = ArmReach.ForwardFraction(0.4f, 1f, 0.1f, settings);
            Assert.Greater(nearlyForward, partlyForward);
        }

        [Test]
        public void MissingTowardsRatio_FallsBackToTheDefault()
        {
            var settings = new ArmReach.Settings();
            Assert.AreEqual(ArmReach.ForwardFraction(0.3f, 1f, ArmReach.DefaultTowardsRatio, settings),
                ArmReach.ForwardFraction(0.3f, 1f, 0f, settings), 1e-5f);
        }

        [Test]
        public void MeasureForeshortening_ArmAtCamera_IsShortOnBothBones()
        {
            var frame = Frame(0, new Vector2(-0.02f, 0.01f), new Vector2(-0.02f, 0.01f));
            Assert.IsTrue(ArmReach.MeasureForeshortening(frame, Aspect, Calibration(), true, out var upper, out var fore));
            Assert.Less(upper, 0.6f);
            Assert.Less(fore, 0.6f);
        }

        [Test]
        public void MeasureForeshortening_SideOnAndBentGuard_AreFullLength()
        {
            var sideOn = Frame(0, new Vector2(-Bone, 0f), new Vector2(-Bone, 0f));
            Assert.IsTrue(ArmReach.MeasureForeshortening(sideOn, Aspect, Calibration(), true, out var upper, out var fore));
            Assert.AreEqual(1f, upper, 0.05f);
            Assert.AreEqual(1f, fore, 0.05f);

            var guard = Frame(0, new Vector2(0f, -Bone), new Vector2(0f, Bone));
            Assert.IsTrue(ArmReach.MeasureForeshortening(guard, Aspect, Calibration(), true, out upper, out fore));
            Assert.AreEqual(1f, upper, 0.05f);
            Assert.AreEqual(1f, fore, 0.05f);
        }

        [Test]
        public void AddedDepth_NeverMakesABoneLongerThanItReallyIs()
        {
            // The upper arm already uses 0.29 of its 0.3 m sideways, so only sqrt(0.3^2 - 0.29^2) = 0.077 m of depth is left,
            // even though the picture says the arm points straight at the camera.
            var frame = Frame(0, new Vector2(-0.01f, 0.005f), new Vector2(-0.01f, 0.005f));
            frame.position[(int)PoseJoint.LeftElbow] = new Vector3(0.29f, 0f, 0f);
            frame.position[(int)PoseJoint.LeftWrist] = new Vector3(0.29f, 0f, 0f);

            new ArmReach().Apply(frame, Aspect, Calibration(), new ArmReach.Settings());

            var elbow = frame.position[(int)PoseJoint.LeftElbow];
            Assert.LessOrEqual(elbow.magnitude, Bone + 1e-3f);
        }

        [Test]
        public void DepthLeft_IsWhatTheBoneLengthAllows()
        {
            Assert.AreEqual(0.3f, ArmReach.DepthLeft(Vector3.zero, 0.3f), 1e-5f);
            Assert.AreEqual(0f, ArmReach.DepthLeft(new Vector3(0.3f, 0f, 0f), 0.3f), 1e-5f);
            Assert.AreEqual(0f, ArmReach.DepthLeft(new Vector3(0.5f, 0.5f, 0f), 0.3f), 1e-5f); // longer than the bone: nothing left, no NaN
        }
    }
}

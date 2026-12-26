using System;
using LELEngine.Mathematics;
using static LELEngine.Animation.HumanBone;

namespace LELEngine.Animation
{
	/// <summary>In parent-before-child order. The arm and leg chains start at the shoulder and hip sockets.</summary>
	public enum HumanBone
	{
		Hips, Spine, Chest, Neck, Head,
		LeftUpperArm, LeftLowerArm, LeftHand, RightUpperArm, RightLowerArm, RightHand,
		LeftUpperLeg, LeftLowerLeg, LeftFoot, RightUpperLeg, RightLowerLeg, RightFoot
	}

	/// <summary>Lengths in model units. Torso is hips to shoulder line, HeadHeight from there to the head joint.</summary>
	[Serializable]
	public struct HumanoidProportions
	{
		public float UpperArm, LowerArm, UpperLeg, LowerLeg;
		public float HipWidth, ShoulderWidth, Torso, HeadHeight;

		public static HumanoidProportions Default => new HumanoidProportions
		{
			UpperArm = .33f, LowerArm = .32f, UpperLeg = .44f, LowerLeg = .44f,
			HipWidth = .20f, ShoulderWidth = .40f, Torso = .52f, HeadHeight = .18f
		};

		public readonly float StandingHeight => UpperLeg + LowerLeg + Torso + HeadHeight;

		internal readonly void Validate()
		{
			if (!(UpperArm > 0 && LowerArm > 0 && UpperLeg > 0 && LowerLeg > 0 &&
				HipWidth > 0 && ShoulderWidth > 0 && Torso > 0 && HeadHeight > 0 &&
				float.IsFinite(StandingHeight + UpperArm + LowerArm + HipWidth + ShoulderWidth)))
			{
				throw new ArgumentException("All humanoid dimensions must be finite and positive.");
			}
		}
	}

	/// <summary>
	///     Model-space targets (+X forward, +Y up, +Z anatomical right). Pole points select a bend plane.
	///     Head aims the torso. Hip and chest yaw are radians about the tilted spine.
	///     Terminal rotations are absolute in the same frame. A missing rotation means identity.
	/// </summary>
	[Serializable]
	public struct HumanoidGoals
	{
		public Vector3 Hips, Head, LeftFoot, RightFoot, LeftHand, RightHand;
		public Vector3 LeftKneePole, RightKneePole, LeftElbowPole, RightElbowPole;
		public float HipYaw, ChestYaw;
		public Quaternion HeadRotation, LeftFootRotation, RightFootRotation, LeftHandRotation, RightHandRotation;

		/// <summary>Blend targets before solving so the bones keep their lengths through the transition.</summary>
		public static HumanoidGoals Lerp(in HumanoidGoals a, in HumanoidGoals b, float t)
		{
			t = Math.Clamp(t, 0f, 1f);
			return new HumanoidGoals
			{
				Hips = Vector3.Lerp(a.Hips, b.Hips, t),
				Head = Vector3.Lerp(a.Head, b.Head, t),
				LeftFoot = Vector3.Lerp(a.LeftFoot, b.LeftFoot, t),
				RightFoot = Vector3.Lerp(a.RightFoot, b.RightFoot, t),
				LeftHand = Vector3.Lerp(a.LeftHand, b.LeftHand, t),
				RightHand = Vector3.Lerp(a.RightHand, b.RightHand, t),
				LeftKneePole = Vector3.Lerp(a.LeftKneePole, b.LeftKneePole, t),
				RightKneePole = Vector3.Lerp(a.RightKneePole, b.RightKneePole, t),
				LeftElbowPole = Vector3.Lerp(a.LeftElbowPole, b.LeftElbowPole, t),
				RightElbowPole = Vector3.Lerp(a.RightElbowPole, b.RightElbowPole, t),
				HipYaw = a.HipYaw + t * MathF.IEEERemainder(b.HipYaw - a.HipYaw, MathF.Tau),
				ChestYaw = a.ChestYaw + t * MathF.IEEERemainder(b.ChestYaw - a.ChestYaw, MathF.Tau),
				HeadRotation = Quaternion.Slerp(Unit(a.HeadRotation), Unit(b.HeadRotation), t),
				LeftFootRotation = Quaternion.Slerp(Unit(a.LeftFootRotation), Unit(b.LeftFootRotation), t),
				RightFootRotation = Quaternion.Slerp(Unit(a.RightFootRotation), Unit(b.RightFootRotation), t),
				LeftHandRotation = Quaternion.Slerp(Unit(a.LeftHandRotation), Unit(b.LeftHandRotation), t),
				RightHandRotation = Quaternion.Slerp(Unit(a.RightHandRotation), Unit(b.RightHandRotation), t)
			};
		}

		internal static Quaternion Unit(Quaternion value) =>
			value.LengthSquared > 1e-12f ? value.Normalized() : Quaternion.Identity;

		/// <summary>Convert animated points to a different character's scale and origin, prior to IK.</summary>
		public readonly HumanoidGoals Scaled(float scale, Vector3 offset = default)
		{
			var result = this;
			result.Hips = Hips * scale + offset;
			result.Head = Head * scale + offset;
			result.LeftFoot = LeftFoot * scale + offset;
			result.RightFoot = RightFoot * scale + offset;
			result.LeftHand = LeftHand * scale + offset;
			result.RightHand = RightHand * scale + offset;
			result.LeftKneePole = LeftKneePole * scale + offset;
			result.RightKneePole = RightKneePole * scale + offset;
			result.LeftElbowPole = LeftElbowPole * scale + offset;
			result.RightElbowPole = RightElbowPole * scale + offset;
			return result;
		}
	}

	/// <summary>
	///     Reusable model-space joint buffer. One per animated character, with no hierarchy lookup or allocation in Solve.
	///     A bone's +Y points to its child. At the ends of the chains the corresponding goal sets the frame.
	/// </summary>
	public sealed class HumanoidPose
	{
		internal const int Count = (int)RightFoot + 1;
		private readonly Vector3[] positions = new Vector3[Count];
		private readonly Quaternion[] rotations = new Quaternion[Count];

		public Vector3 this[HumanBone bone] => positions[(int)bone];
		public Quaternion Rotation(HumanBone bone) => rotations[(int)bone];

		public void Solve(in HumanoidGoals goals, in HumanoidProportions body)
		{
			SolveSpine(goals, body);
			Vector3 chest = this[Chest];
			Vector3 shoulder = Rotation(Chest) * Vector3.UnitZ * (.5f * body.ShoulderWidth);
			Vector3 hip = Rotation(Hips) * Vector3.UnitZ * (.5f * body.HipWidth);
			Limb(LeftUpperArm, chest - shoulder, goals.LeftHand, goals.LeftElbowPole,
				body.UpperArm, body.LowerArm, goals.LeftHandRotation, true);
			Limb(RightUpperArm, chest + shoulder, goals.RightHand, goals.RightElbowPole,
				body.UpperArm, body.LowerArm, goals.RightHandRotation, true);
			Limb(LeftUpperLeg, goals.Hips - hip, goals.LeftFoot, goals.LeftKneePole,
				body.UpperLeg, body.LowerLeg, goals.LeftFootRotation, false);
			Limb(RightUpperLeg, goals.Hips + hip, goals.RightFoot, goals.RightKneePole,
				body.UpperLeg, body.LowerLeg, goals.RightFootRotation, false);
		}

		internal void SolveSpine(in HumanoidGoals goals, in HumanoidProportions body)
		{
			body.Validate();
			Vector3 up = Direction(goals.Head - goals.Hips, Vector3.UnitY);
			Quaternion tilt = QuaternionHelper.FromTwoVectors(Vector3.UnitY, up);
			Quaternion pelvis = tilt * Quaternion.FromAxisAngle(Vector3.UnitY, goals.HipYaw);
			Quaternion shoulders = tilt * Quaternion.FromAxisAngle(Vector3.UnitY, goals.ChestYaw);
			Vector3 chest = goals.Hips + up * body.Torso;
			Set(Hips, goals.Hips, pelvis);
			Set(Spine, (goals.Hips + chest) * .5f, Quaternion.Slerp(pelvis, shoulders, .5f));
			Set(Chest, chest, shoulders);
			Set(Neck, chest + up * (body.HeadHeight * .5f), shoulders);
			Set(Head, chest + up * body.HeadHeight, HumanoidGoals.Unit(goals.HeadRotation));
		}

		private void Set(HumanBone id, Vector3 position, Quaternion rotation)
		{
			positions[(int)id] = position;
			rotations[(int)id] = rotation;
		}

		internal void Limb(HumanBone first, Vector3 root, Vector3 target, Vector3 pole,
			float upper, float lower, Quaternion endRotation, bool arm)
		{
			Vector3 offset = target - root;
			Vector3 axis = Direction(offset, arm ? Vector3.UnitX : -Vector3.UnitY);
			Vector3 side = BendNormal(axis, pole - root, arm);
			Vector3 bend = arm ? Vector3.Cross(axis, side) : Vector3.Cross(side, axis);

			// Project unreachable goals onto the two-link workspace. The elbow/knee lies on the
			// intersection of spheres centered at root and end, in the half-plane facing the pole.
			float reach = Math.Clamp(offset.Length, MathF.Abs(upper - lower), upper + lower);
			float along = reach == 0 ? 0 : .5f * (reach + (upper - lower) * (upper + lower) / reach);
			// A few ulps of cancellation in the square root can otherwise bend a fully extended chain.
			if (reach == upper + lower)
			{
				along = upper;
			}
			else if (reach > 0 && reach == MathF.Abs(upper - lower))
			{
				along = MathF.CopySign(upper, upper - lower);
			}

			float height = MathF.Sqrt(MathF.Max(0, upper * upper - along * along));
			Vector3 joint = root + along * axis + height * bend;
			Vector3 end = root + reach * axis;
			Set(first, root, QuaternionHelper.LookRotation(side, joint - root));
			Set(first + 1, joint, QuaternionHelper.LookRotation(side, end - joint));
			Set(first + 2, end, HumanoidGoals.Unit(endRotation));
		}

		// The plane stays defined through full extension. If the pole is on the reach line,
		// use a natural bend first, then a perpendicular axis for an exactly vertical arm.
		internal static Vector3 BendNormal(Vector3 axis, Vector3 pole, bool arm)
		{
			Vector3 normal = Vector3.Cross(axis, pole);
			if (normal.LengthSquared < 1e-10f)
			{
				normal = Vector3.Cross(axis, arm ? -Vector3.UnitY : Vector3.UnitX);
				if (normal.LengthSquared < 1e-10f)
				{
					normal = Vector3.Cross(axis, Vector3.UnitZ);
				}
			}

			return (arm ? -normal : normal).Normalized();
		}

		private static Vector3 Direction(Vector3 value, Vector3 fallback) =>
			value.LengthSquared > 1e-14f ? value.Normalized() : fallback;
	}
}

using System;
using System.Collections.Generic;
using LELEngine.Mathematics;
using static LELEngine.Animation.HumanBone;

namespace LELEngine.Animation
{
	/// <summary>
	///     Binds a model's standing rest pose to the canonical humanoid frame. A model may face any direction,
	///     have differently oriented bone axes and contain additional nodes between joints. Use uniform positive
	///     scale on the rig. Apply in LateUpdate after an Animator has sampled any source animation.
	/// </summary>
	public sealed class HumanoidRig
	{
		private readonly Transform[] bones = new Transform[HumanoidPose.Count];
		private readonly Quaternion[] bindOffsets = new Quaternion[HumanoidPose.Count];
		private readonly float[] lengths = new float[HumanoidPose.Count];
		private readonly HumanoidPose pose = new HumanoidPose();
		private readonly Quaternion basis;
		private readonly Vector3 pelvisOffset;

		public Transform Root { get; }
		/// <summary>Maps the +X-forward humanoid frame into Root's local axes in the bind pose.</summary>
		public Quaternion BindRotation => basis;
		public HumanoidProportions Body { get; }
		public Transform this[HumanBone bone] => bones[(int)bone];

		/// <summary>
		///     The root is a separate model transform above the hips. Missing overrides fall back to name matching.
		///     Spine and Neck are optional. A null override explicitly omits an optional bone.
		/// </summary>
		public HumanoidRig(Transform root, IReadOnlyDictionary<HumanBone, Transform> overrides = null)
		{
			ArgumentNullException.ThrowIfNull(root);
			Root = root;
			Bind(overrides);

			// The root transform carries placement, scale and heading, independent of the model's rest axes.
			Vector3 Local(HumanBone id) => Root.InverseTransformPoint(this[id].position);
			Vector3 hip = (Local(LeftUpperLeg) + Local(RightUpperLeg)) * .5f;
			Vector3 shoulder = (Local(LeftUpperArm) + Local(RightUpperArm)) * .5f;
			Vector3 lateral = Local(RightUpperArm) - Local(LeftUpperArm);
			Vector3 up = shoulder - hip;
			if (Vector3.Cross(lateral, up).LengthSquared < 1e-14f)
			{
				throw new ArgumentException("Cannot infer the rest basis from the shoulders and hips.");
			}

			basis = QuaternionHelper.LookRotation(lateral - up * (Vector3.Dot(lateral, up) / up.LengthSquared), up);
			pelvisOffset = basis.Inverted() * (Local(Hips) - hip);

			for (var id = Hips; id <= RightFoot; id++)
			{
				if (this[id] != null)
				{
					bindOffsets[(int)id] = (Root.rotation * basis).Inverted() * this[id].rotation;
				}
			}

			CalibrateLimb(LeftUpperArm, true);
			CalibrateLimb(RightUpperArm, true);
			CalibrateLimb(LeftUpperLeg, false);
			CalibrateLimb(RightUpperLeg, false);
			Body = new HumanoidProportions
			{
				UpperArm = MeanLength(LeftUpperArm, RightUpperArm),
				LowerArm = MeanLength(LeftLowerArm, RightLowerArm),
				UpperLeg = MeanLength(LeftUpperLeg, RightUpperLeg),
				LowerLeg = MeanLength(LeftLowerLeg, RightLowerLeg),
				HipWidth = (Local(RightUpperLeg) - Local(LeftUpperLeg)).Length,
				ShoulderWidth = lateral.Length,
				Torso = up.Length,
				HeadHeight = (Local(Head) - shoulder).Length
			};
			Body.Validate();
		}

		/// <summary>Extract targets from an animated hierarchy, including one driven by an Animator.</summary>
		public HumanoidGoals ReadGoals()
		{
			Vector3 hips = (Position(LeftUpperLeg) + Position(RightUpperLeg)) * .5f;
			Vector3 head = Position(Head);
			Quaternion untilt = (head - hips).LengthSquared > 1e-12f
				? QuaternionHelper.FromTwoVectors(Vector3.UnitY, head - hips).Inverted() : Quaternion.Identity;
			float Yaw(HumanBone id)
			{
				Vector3 right = untilt * (Rotation(id) * Vector3.UnitZ);
				return MathF.Atan2(right.X, right.Z);
			}

			return new HumanoidGoals
			{
				Hips = hips, Head = head,
				HipYaw = Yaw(Hips), ChestYaw = Yaw(Chest),
				LeftFoot = Position(LeftFoot), RightFoot = Position(RightFoot),
				LeftHand = Position(LeftHand), RightHand = Position(RightHand),
				LeftKneePole = Position(LeftLowerLeg), RightKneePole = Position(RightLowerLeg),
				LeftElbowPole = Position(LeftLowerArm), RightElbowPole = Position(RightLowerArm),
				HeadRotation = Rotation(Head),
				LeftFootRotation = Rotation(LeftFoot), RightFootRotation = Rotation(RightFoot),
				LeftHandRotation = Rotation(LeftHand), RightHandRotation = Rotation(RightHand)
			};
		}

		/// <summary>Copy animated goals at the target's scale, solving the limbs to their own measured lengths.</summary>
		public void RetargetFrom(HumanoidRig source, Vector3 offset = default)
		{
			ArgumentNullException.ThrowIfNull(source);
			Apply(source.ReadGoals().Scaled(Body.StandingHeight / source.Body.StandingHeight, offset));
		}

		/// <summary>Only the hips translate. All other joints keep the original model's local offsets and scale.</summary>
		public void Apply(in HumanoidGoals goals)
		{
			pose.SolveSpine(goals, Body);
			this[Hips].position = Root.TransformPoint(basis * (goals.Hips + pose.Rotation(Hips) * pelvisOffset));
			ApplyRotations(Hips, Head);
			// Read sockets after moving the torso, so clavicles, asymmetric limbs and offset pivots all work.
			ApplyLimb(LeftUpperArm, goals.LeftHand, goals.LeftElbowPole, goals.LeftHandRotation, true);
			ApplyLimb(RightUpperArm, goals.RightHand, goals.RightElbowPole, goals.RightHandRotation, true);
			ApplyLimb(LeftUpperLeg, goals.LeftFoot, goals.LeftKneePole, goals.LeftFootRotation, false);
			ApplyLimb(RightUpperLeg, goals.RightFoot, goals.RightKneePole, goals.RightFootRotation, false);
		}

		private void ApplyRotations(HumanBone first, HumanBone last)
		{
			Quaternion world = Root.rotation * basis;
			for (var id = first; id <= last; id++)
			{
				if (this[id] != null)
				{
					this[id].rotation = (world * pose.Rotation(id) * bindOffsets[(int)id]).Normalized();
				}
			}
		}

		private void ApplyLimb(HumanBone first, Vector3 target, Vector3 pole, Quaternion rotation, bool arm)
		{
			pose.Limb(first, Position(first), target, pole, lengths[(int)first], lengths[(int)first + 1], rotation, arm);
			ApplyRotations(first, first + 2);
		}

		private Vector3 Position(HumanBone id) => basis.Inverted() * Root.InverseTransformPoint(this[id].position);

		private Quaternion Rotation(HumanBone id) =>
			(Root.rotation * basis).Inverted() * this[id].rotation * bindOffsets[(int)id].Inverted();

		private float MeanLength(HumanBone left, HumanBone right) => .5f * (lengths[(int)left] + lengths[(int)right]);

		private void CalibrateLimb(HumanBone first, bool arm)
		{
			Vector3 root = Position(first), joint = Position(first + 1), end = Position(first + 2);
			Vector3 upper = joint - root, lower = end - joint;
			if (upper.LengthSquared < 1e-12f || lower.LengthSquared < 1e-12f || (end - root).LengthSquared < 1e-12f)
			{
				throw new ArgumentException($"Degenerate rest chain at {first}.");
			}

			Vector3 side = HumanoidPose.BendNormal((end - root).Normalized(), upper, arm);
			lengths[(int)first] = upper.Length;
			lengths[(int)first + 1] = lower.Length;
			bindOffsets[(int)first] = QuaternionHelper.LookRotation(side, upper).Inverted() * bindOffsets[(int)first];
			bindOffsets[(int)first + 1] = QuaternionHelper.LookRotation(side, lower).Inverted() * bindOffsets[(int)first + 1];
		}

		private void Bind(IReadOnlyDictionary<HumanBone, Transform> overrides)
		{
			var byName = new Dictionary<string, Transform>();
			void Visit(Transform node)
			{
				foreach (Transform child in node.Children)
				{
					string key = Key(child.gameObject.Name);
					if (!byName.TryAdd(key, child))
					{
						byName[key] = null; // Reject ambiguous matches unless explicitly overridden.
					}

					Visit(child);
				}
			}

			Visit(Root);
			var used = new HashSet<Transform>();
			for (var id = Hips; id <= RightFoot; id++)
			{
				Transform joint = null;
				if (overrides == null || !overrides.TryGetValue(id, out joint))
				{
					foreach (string name in Names[(int)id])
					{
						if (byName.TryGetValue(name, out joint))
						{
							break;
						}
					}
				}

				if (joint == null && (id == Spine || id == Neck))
				{
					continue;
				}

				Transform parent = id switch
				{
					Hips => Root,
					Spine or LeftUpperLeg or RightUpperLeg => this[Hips],
					Chest => this[Spine] ?? this[Hips],
					Neck or LeftUpperArm or RightUpperArm => this[Chest],
					Head => this[Neck] ?? this[Chest],
					_ => this[id - 1]
				};
				if (joint == null || !joint.IsChildOf(parent) || !used.Add(joint))
				{
					throw new ArgumentException($"Missing, ambiguous or misplaced {id} under {parent.gameObject.Name}. Supply an explicit bone map.");
				}

				bones[(int)id] = joint;
			}
		}

		private static string Key(string name)
		{
			name ??= "";
			int start = Math.Max(name.LastIndexOf(':'), name.LastIndexOf('|')) + 1;
			string key = name.Substring(start).Replace("_", "").Replace(".", "").Replace("-", "").Replace(" ", "").ToLowerInvariant();
			return key.StartsWith("mixamorig", StringComparison.Ordinal) ? key.Substring("mixamorig".Length) : key;
		}

		// Ordered like HumanBone, with the most specific match first.
		private static readonly string[][] Names =
		{
			new[] { "hips", "pelvis" },
			new[] { "spine", "spine01" },
			new[] { "chest", "spine2", "spine03", "spine1", "spine02" },
			new[] { "neck", "neck01" },
			new[] { "head" },
			new[] { "leftupperarm", "leftarm", "upperarml" },
			new[] { "leftlowerarm", "leftforearm", "lowerarml", "forearml" },
			new[] { "lefthand", "handl" },
			new[] { "rightupperarm", "rightarm", "upperarmr" },
			new[] { "rightlowerarm", "rightforearm", "lowerarmr", "forearmr" },
			new[] { "righthand", "handr" },
			new[] { "leftupperleg", "leftupleg", "thighl" },
			new[] { "leftlowerleg", "leftleg", "calfl", "shinl" },
			new[] { "leftfoot", "footl" },
			new[] { "rightupperleg", "rightupleg", "thighr" },
			new[] { "rightlowerleg", "rightleg", "calfr", "shinr" },
			new[] { "rightfoot", "footr" }
		};
	}
}

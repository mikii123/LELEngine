using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using LELEngine.Animation;
using LELEngine.Mathematics;
using static LELEngine.Animation.HumanBone;

namespace LELEngine.Benchmarks
{
	/// <summary>Exercises the public API without a graphics context or project assets.</summary>
	internal static class HumanoidBenchmark
	{
		private static readonly HumanoidGoals Guard = new HumanoidGoals
		{
			Hips = new(.01f, .81f, 0), Head = new(.08f, 1.52f, 0),
			LeftFoot = new(-.31f, .08f, -.1f), RightFoot = new(.31f, .08f, .1f),
			LeftHand = new(.33f, 1.13f, -.04f), RightHand = new(.53f, 1.31f, .02f),
			LeftKneePole = new(1, .4f, -.2f), RightKneePole = new(1, .4f, .2f),
			LeftElbowPole = new(.1f, .7f, -.3f), RightElbowPole = new(.1f, .7f, .3f),
			HipYaw = .3f, ChestYaw = .6f, HeadRotation = Quaternion.FromAxisAngle(Vector3.UnitZ, .1f),
			LeftHandRotation = Quaternion.FromAxisAngle(Vector3.UnitX, .7f)
		};

		public static void Run()
		{
			TestPose();
			TestHierarchy();
			TestSkin();
			Console.WriteLine("Passed IK, interpolation, hierarchy retargeting, model I/O and CPU skinning checks.");

			var pose = new HumanoidPose();
			var body = HumanoidProportions.Default;
			var goals = Guard;
			const int iterations = 100000;
			long start = Stopwatch.GetTimestamp();
			long before = GC.GetAllocatedBytesForCurrentThread();
			for (int i = 0; i < iterations; i++)
			{
				goals.ChestYaw = MathF.Sin(i * .01f);
				pose.Solve(goals, body);
			}

			long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
			Console.WriteLine($"{iterations} full body solves: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, {bytes} bytes allocated.");
		}

		private static void TestPose()
		{
			var body = HumanoidProportions.Default;
			var pose = new HumanoidPose();
			pose.Solve(Guard, body);
			Near(pose[LeftHand], Guard.LeftHand);
			Near(pose[RightHand], Guard.RightHand);
			Near(pose[LeftFoot], Guard.LeftFoot);
			Near(pose[RightFoot], Guard.RightFoot);
			Near(pose[RightUpperArm] - pose[LeftUpperArm], pose.Rotation(Chest) * Vector3.UnitZ * body.ShoulderWidth);
			Near(pose.Rotation(RightHand) * Vector3.UnitX, Vector3.UnitX);

			var a = Guard;
			var b = Guard;
			a.HipYaw = 3f;
			b.HipYaw = -3f;
			b.HeadRotation = default;
			var half = HumanoidGoals.Lerp(a, b, .5f);
			Near(half.HipYaw, MathF.PI);
			Near(half.HeadRotation * Vector3.UnitY, Quaternion.FromAxisAngle(Vector3.UnitZ, .05f) * Vector3.UnitY);

			// A fully folded chain, an unreachable goal, two collinear poles and a zero torso direction.
			a = default;
			a.LeftFoot = new(0, 0, -.1f);
			a.RightFoot = new(0, -7, .1f);
			a.RightKneePole = a.RightFoot;
			a.LeftHand = new(0, .52f, -.2f);
			a.RightHand = new(0, 10, .2f);
			a.RightElbowPole = a.RightHand;
			pose.Solve(a, body);
			Near(pose[RightFoot], new Vector3(0, -.88f, .1f));
			Near(pose[LeftFoot], a.LeftFoot);
			Near((pose[LeftHand] - pose[LeftUpperArm]).Length, .01f);
			for (int i = 0; i <= 1000; i++)
			{
				pose.Solve(HumanoidGoals.Lerp(a, Guard, i / 1000f), body);
				for (var bone = Hips; bone <= RightFoot; bone++)
				{
					Near(pose.Rotation(bone).Length, 1);
				}

				foreach (var first in (ReadOnlySpan<HumanBone>)[LeftUpperArm, RightUpperArm, LeftUpperLeg, RightUpperLeg])
				{
					bool arm = first == LeftUpperArm || first == RightUpperArm;
					Near(pose[first + 1] - pose[first], pose.Rotation(first) * Vector3.UnitY * (arm ? body.UpperArm : body.UpperLeg));
					Near(pose[first + 2] - pose[first + 1], pose.Rotation(first + 1) * Vector3.UnitY * (arm ? body.LowerArm : body.LowerLeg));
				}
			}

			Reject(() => pose.Solve(Guard, default));
		}

		private static void TestHierarchy()
		{
			var source = MakeRig(1, Quaternion.Identity, false);
			var target = MakeRig(1.25f, Quaternion.FromAxisAngle(Vector3.UnitY, 1.2f), true);
			Near(source.Body.StandingHeight, HumanoidProportions.Default.StandingHeight);
			Near(target.Body.StandingHeight, source.Body.StandingHeight * 1.25f);
			Vector3 elbowOffset = target[LeftLowerArm].localPosition;
			source.Apply(Guard);
			Near(source.ReadGoals().RightFoot, Guard.RightFoot);
			Near(source.ReadGoals().LeftFoot, Guard.LeftFoot);
			Near(source.ReadGoals().RightHand, Guard.RightHand);
			Near(source.ReadGoals().LeftHand, Guard.LeftHand);
			source.Root.localPosition = new Vector3(-2, .5f, 1);
			target.Root.localScale = new Vector3(1.35f);
			target.Root.localRotation = Quaternion.FromEulerAngles(.3f, -.2f, .5f);
			for (int i = 0; i < 64; i++)
			{
				target.RetargetFrom(source);
			}

			var adapted = target.ReadGoals();
			Near(adapted.Hips, Guard.Hips * 1.25f);
			Near(adapted.RightFoot, Guard.RightFoot * 1.25f);
			Near(adapted.LeftHand, Guard.LeftHand * 1.25f);
			Near(adapted.LeftHandRotation * Vector3.UnitY, Guard.LeftHandRotation * Vector3.UnitY);
			Near(target[LeftLowerArm].localPosition, elbowOffset);
			Reject(() => new HumanoidRig(new GameObject("incomplete", null).transform));
		}

		private static HumanoidRig MakeRig(float size, Quaternion facing, bool custom)
		{
			var model = new GameObject("model", null).transform;
			Transform Add(Transform parent, string name, float x, float y, float z)
			{
				var bone = new GameObject("mixamorig:" + name, null).transform;
				bone.SetParent(parent, false);
				bone.position = facing * new Vector3(x, y, z) * size;
				bone.localRotation = Quaternion.FromEulerAngles(.1f, .2f, -.3f);
				return bone;
			}

			var hips = Add(model, "Hips", 0, .96f, 0);
			var spine = custom ? hips : Add(hips, "Spine", 0, 1.22f, 0);
			var chest = Add(spine, "Spine2", 0, 1.48f, 0);
			Add(chest, "Head", 0, 1.66f, 0);
			var map = new Dictionary<HumanBone, Transform>();
			foreach (int side in new[] { -1, 1 })
			{
				string prefix = side < 0 ? "Left" : "Right";
				var upper = Add(chest, prefix + "Arm", 0, 1.48f, .2f * side);
				var lower = Add(upper, prefix + "ForeArm", 0, 1.48f, .53f * side);
				bool replace = custom && side == 1;
				var hand = Add(lower, replace ? "Grip" : prefix + "Hand", 0, 1.48f, .85f * side);
				if (replace)
				{
					map[RightHand] = hand;
				}

				var thigh = Add(hips, prefix + "UpLeg", 0, .96f, .1f * side);
				var calf = Add(thigh, prefix + "Leg", 0, .52f, .1f * side);
				Add(calf, prefix + "Foot", 0, .08f, .1f * side);
			}

			return new HumanoidRig(model, map);
		}

		private static void TestSkin()
		{
			var model = new GameObject("model", null);
			var first = new GameObject("first", null).transform;
			var second = new GameObject("second", null).transform;
			first.SetParent(model.transform, false);
			second.SetParent(model.transform, false);
			second.localPosition = Vector3.UnitX;
			var skin = model.AddComponent<SkinnedMeshRenderer>();
			Vertex V(Vector3 p) => new Vertex(p, Vector3.UnitZ, Vector2.Zero, Vector3.UnitX, Vector3.UnitY);
			var mesh = new Mesh("triangle", [V(Vector3.Zero), V(Vector3.UnitX), V(Vector3.UnitY)], [0, 1, 2]);
			skin.Bind(mesh, [first, second], [new(0, 0, 1), new(1, 1, 1), new(2, 0, 3), new(2, 1, 1)]);
			Reject(() => skin.Bind(mesh, [first], [new(0, 0, 1)]));
			Reject(() => skin.Bind(mesh, [first], [new(0, 2, 1)]));
			model.transform.localPosition = new Vector3(2, 3, 5);
			second.localPosition += Vector3.UnitY;
			second.localRotation = Quaternion.FromAxisAngle(Vector3.UnitY, .5f * MathF.PI);
			if (!skin.PrepareDraw(out var output, out _, out var min, out var max) || !output.IsDynamic)
			{
				throw new InvalidOperationException("No streamed geometry.");
			}

			Near(output.Vertices[0].position, Vector3.Zero);
			Near(output.Vertices[1].position, new Vector3(1, 1, 0));
			Near(output.Vertices[2].position, new Vector3(.25f, 1.25f, .25f));
			Near(output.Vertices[1].normal, Vector3.UnitX);
			Near(min, Vector3.Zero);
			Near(max, new Vector3(1, 1.25f, .25f));
			Near(mesh.Vertices[2].position, Vector3.UnitY);
			TestCache(mesh);
		}

		private static void TestCache(Mesh mesh)
		{
			var data = new ModelData();
			data.Meshes.Add(new ModelMeshData
			{
				Name = mesh.name, Vertices = mesh.Vertices, Indices = mesh.Indices, SubMeshes = [mesh.SubMeshes[0]]
			});
			ModelMeshData ReadBack(int version)
			{
				using var stream = new MemoryStream();
				ModelAssets.Write(stream, data, "check");
				Near(BitConverter.ToInt32(stream.GetBuffer(), 8), version);
				stream.Position = 0;
				var copy = ModelAssets.Read(stream, out var stamp);
				if (stamp != "check" || stream.Position != stream.Length)
				{
					throw new InvalidOperationException("Model cache round trip failed.");
				}

				return copy.Meshes[0];
			}

			Near(ReadBack(2).Skins.Length, 0);
			data.Meshes[0].Skins = [new ModelSkin
			{
				VertexCount = 3, Bones = ["Hips", "Spine"],
				InverseBind = [Matrix4.Identity, Matrix4.CreateTranslation(0, -.2f, 0)],
				Weights = [new(0, 0, 1), new(1, 1, 1), new(2, 0, .75f), new(2, 1, .25f)]
			}];
			var skin = ReadBack(3).Skins[0];
			Near(skin.InverseBind[1].Row3.Y, -.2f);
			if (skin.Bones[1] != "Spine" || skin.Weights[3] != new SkinWeight(2, 1, .25f))
			{
				throw new InvalidOperationException("Lost bone data.");
			}
		}

		private static void Reject(Action action)
		{
			try { action(); }
			catch (ArgumentException) { return; }
			throw new InvalidOperationException("Invalid input accepted.");
		}

		private static void Near(Vector3 actual, Vector3 expected)
		{
			if (!(Vector3.Distance(actual, expected) < .0001f))
			{
				throw new InvalidOperationException($"Expected {expected}, got {actual}.");
			}
		}

		private static void Near(float actual, float expected)
		{
			if (!(MathF.Abs(actual - expected) < .0001f))
			{
				throw new InvalidOperationException($"Expected {expected}, got {actual}.");
			}
		}
	}
}

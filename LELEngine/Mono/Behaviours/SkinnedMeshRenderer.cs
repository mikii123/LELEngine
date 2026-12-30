using System;
using LELEngine;
using LELEngine.Mathematics;
using LELEngine.Rendering;
using LELEngine.Shaders;

/// <summary>A vertex index, a bone index in the bound palette and its relative influence.</summary>
public readonly record struct SkinWeight(int Vertex, int Bone, float Weight);

/// <summary>
///     Runtime linear blend skinning for a weighted mesh in the model's local space. Bind once per instance.
///     One streamed draw and material, with the same lighting and shadow restrictions as other ICustomRenderers.
/// </summary>
[InspectorColor(InspectorColorKind.Rendering)]
public sealed class SkinnedMeshRenderer : Behaviour, ICustomRenderer
{
	[SerializeField] private Material material;
	public Material Material { get => material; set => material = value; }
	public Mesh Source { get; private set; }

	private Transform[] bones;
	private Matrix4[] bind, current, inverse;
	private SkinWeight[] weights;
	private Sample[] samples;
	private Mesh output;

	// The vertices in output were skinned with the matrices in current, inside skinnedMin / skinnedMax: a draw whose
	// bones have not moved since (another camera of the frame, a character at rest) keeps them.
	private bool skinned;
	private Vector3 skinnedMin, skinnedMax;

	private struct Sample
	{
		public Vector3 Position, Normal, Tangent, Bitangent;
	}

	/// <summary>
	///     Capture the current rest pose or supply mesh-to-bone bind matrices explicitly. Influences may be in
	///     any order. Each vertex needs a positive sum of weights. The source mesh and input arrays stay untouched.
	/// </summary>
	public void Bind(Mesh source, ReadOnlySpan<Transform> palette, ReadOnlySpan<SkinWeight> influences,
		ReadOnlySpan<Matrix4> inverseBind = default)
	{
		ArgumentNullException.ThrowIfNull(source);
		if (source.IsDynamic || source.Vertices.Length == 0 || palette.IsEmpty ||
			(!inverseBind.IsEmpty && inverseBind.Length != palette.Length))
		{
			throw new ArgumentException("Expected static source geometry, bones and one bind matrix per bone if supplied.");
		}

		var rest = new Matrix4[palette.Length];
		Matrix4 model = transform.LocalToWorld;
		for (int i = 0; i < palette.Length; i++)
		{
			if (!EngineObject.IsAlive(palette[i]))
			{
				throw new ArgumentException($"Missing bone at palette index {i}.");
			}

			rest[i] = inverseBind.IsEmpty ? model * palette[i].WorldToLocal : inverseBind[i];
		}

		int count = source.Vertices.Length;
		var totals = new float[count];
		foreach (var entry in influences)
		{
			if ((uint)entry.Vertex >= count || (uint)entry.Bone >= palette.Length || !(entry.Weight >= 0))
			{
				throw new ArgumentException($"Invalid skin weight {entry}.");
			}

			totals[entry.Vertex] += entry.Weight;
		}

		for (int i = 0; i < count; i++)
		{
			if (!(totals[i] > 0) || !float.IsFinite(totals[i]))
			{
				throw new ArgumentException($"Missing or invalid weights at vertex {i}.");
			}
		}

		weights = influences.ToArray();
		for (int i = 0; i < weights.Length; i++)
		{
			var entry = weights[i];
			weights[i] = entry with { Weight = entry.Weight / totals[entry.Vertex] };
		}

		Source = source;
		bones = palette.ToArray();
		bind = rest;
		current = new Matrix4[palette.Length];
		inverse = new Matrix4[palette.Length];
		samples = new Sample[count];
		skinned = false;
		output = Mesh.Dynamic(source.name + " (skinned)", new Vertex[count], source.Indices);
		output.SetDrawnCounts(count, source.Indices.Length);
	}

	public bool PrepareDraw(out Mesh mesh, out MaterialPropertyBlock block, out Vector3 boundsMin, out Vector3 boundsMax)
	{
		mesh = output;
		block = null;
		boundsMin = boundsMax = Vector3.Zero;
		if (output == null)
		{
			return false;
		}

		Matrix4 model = transform.LocalToWorld;
		if (model.Determinant == 0f)
		{
			return false;
		}

		Matrix4 toModel = model.Inverted();
		bool moved = !skinned;
		for (int i = 0; i < bones.Length; i++)
		{
			if (bones[i].IsDestroyed)
			{
				skinned = false;
				return false;
			}

			Matrix4 frame = bind[i] * bones[i].LocalToWorld * toModel;
			if (frame.Determinant == 0f)
			{
				skinned = false;
				return false;
			}

			moved |= frame != current[i];
			current[i] = frame;
		}

		if (!moved)
		{
			boundsMin = skinnedMin;
			boundsMax = skinnedMax;
			return true;
		}

		for (int i = 0; i < bones.Length; i++)
		{
			inverse[i] = current[i].Inverted();
		}

		Array.Clear(samples);
		foreach (var entry in weights)
		{
			ref readonly Vertex v = ref Source.Vertices[entry.Vertex];
			ref Sample sum = ref samples[entry.Vertex];
			ref readonly Matrix4 frame = ref current[entry.Bone];
			float weight = entry.Weight;
			sum.Position += Vector3.TransformPosition(v.position, frame) * weight;
			sum.Normal += Vector3.TransformNormalInverse(v.normal, inverse[entry.Bone]) * weight;
			sum.Tangent += Vector3.TransformVector(v.tangent, frame) * weight;
			sum.Bitangent += Vector3.TransformVector(v.bitangent, frame) * weight;
		}

		boundsMin = boundsMax = samples[0].Position;
		for (int i = 0; i < samples.Length; i++)
		{
			ref readonly Vertex v = ref Source.Vertices[i];
			ref readonly Sample sum = ref samples[i];
			boundsMin = Vector3.ComponentMin(boundsMin, sum.Position);
			boundsMax = Vector3.ComponentMax(boundsMax, sum.Position);
			Vector3 normal = sum.Normal.LengthSquared > 1e-12f ? sum.Normal.Normalized() : v.normal;
			Vector3 tangent = sum.Tangent - Vector3.Dot(normal, sum.Tangent) * normal;
			tangent = tangent.LengthSquared > 1e-12f ? tangent.Normalized() : Vector3.Zero;
			Vector3 bitangent = Vector3.Cross(normal, tangent);
			if (Vector3.Dot(bitangent, sum.Bitangent) < 0)
			{
				bitangent = -bitangent;
			}

			mesh.Vertices[i] = new Vertex(sum.Position, normal, v.texcoord, tangent, bitangent, v.color, v.texcoord2);
		}

		skinned = true;
		skinnedMin = boundsMin;
		skinnedMax = boundsMax;
		return true;
	}
}

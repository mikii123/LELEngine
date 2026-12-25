using System.Collections.Generic;
using LELEngine.Rendering.Passes;
using LELEngine.Shaders;

namespace LELEngine.Rendering.Impostors
{
	/// <summary>
	///     For the selected impostors of one lighting view, trace the meshes the bake represents. The visible
	///     surface still comes from the impostor's geometry prepass. Its proxy box must never enter the ray scene.
	/// </summary>
	internal sealed class ImpostorShadowCasters
	{
		// The renderer has already filtered both lists by layer, scene visibility and forceRenderingOff.
		private readonly HashSet<MeshRenderer> proxies = new HashSet<MeshRenderer>();
		private readonly HashSet<MeshRenderer> hidden = new HashSet<MeshRenderer>();
		private readonly HashSet<MeshRenderer> replaced = new HashSet<MeshRenderer>();

		internal readonly HashSet<MeshRenderer> Sources = new HashSet<MeshRenderer>();
		internal readonly List<MeshRenderer> Remaining = new List<MeshRenderer>();

		internal void Prepare(RenderContext context)
		{
			for (int i = 0; i < context.Renderers.Count; i++)
			{
				MeshRenderer renderer = context.Renderers[i];
				if (LODGroup.IsOutOfGI(renderer) && renderer.CastShadows && renderer.SubMeshCount == 1
					&& renderer.IsSubMeshShadowCaster(0) && ImpostorBaker.IsImpostor(renderer.GetMaterial(0)))
				{
					proxies.Add(renderer);
				}
			}

			if (proxies.Count == 0)
			{
				return;
			}

			for (int i = 0; i < context.GIRenderers.Count; i++)
			{
				MeshRenderer renderer = context.GIRenderers[i];
				if (LODGroup.IsHidden(renderer))
				{
					hidden.Add(renderer);
				}
			}

			// A bake covers the whole group. Only substitute a single selected impostor with its own
			// level 0, never an unrelated lower LOD, a culled group or a standalone billboard.
			long stamp = Material.NewStamp();
			IReadOnlyList<LODGroup> groups = LODGroup.ActiveGroups;
			for (int g = 0; g < groups.Count; g++)
			{
				LODGroup group = groups[g];
				if (group.CurrentLOD <= 0)
				{
					continue;
				}

				IReadOnlyList<MeshRenderer> level = group.RenderersAt(group.CurrentLOD);
				if (level == null || level.Count != 1 || !proxies.Contains(level[0]))
				{
					continue;
				}

				IReadOnlyList<MeshRenderer> first = group.RenderersAt(0);
				if (first == null || first.Count == 0)
				{
					continue;
				}

				// A non-casting part (e.g. cockpit glass) must not exclude the rest of the model.
				bool traced = false;
				for (int i = 0; i < first.Count; i++)
				{
					MeshRenderer source = first[i];
					if (hidden.Contains(source) && RayTracedShadowPass.Casts(source, stamp))
					{
						Sources.Add(source);
						traced = true;
					}
				}

				if (traced)
				{
					replaced.Add(level[0]);
				}
			}

			if (Sources.Count == 0)
			{
				return;
			}

			// Full maps still need every caster for their other readers. In the supplement to the ray mask
			// only the remaining custom casters draw, even when they share a GPU bucket with a replaced one.
			for (int i = 0; i < context.Renderers.Count; i++)
			{
				MeshRenderer renderer = context.Renderers[i];
				if (renderer.CastShadows && !replaced.Contains(renderer) && renderer.HasOwnShadowCastersIn(stamp))
				{
					Remaining.Add(renderer);
				}
			}

			context.ImpostorCasters = this;
		}

		internal void Clear()
		{
			proxies.Clear();
			hidden.Clear();
			replaced.Clear();
			Sources.Clear();
			Remaining.Clear();
		}
	}
}

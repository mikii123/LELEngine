using System;
using System.Collections.Generic;
using LELEngine.Shaders;

namespace LELEngine.Rendering
{
	/// <summary>What the directional lights' shadow maps hold in a frame (<see cref="DirectionalShadowMapReaders.Decide" />).</summary>
	internal enum DirectionalShadowMaps
	{
		/// <summary>Every caster: something of the frame reads the maps for what the rays trace too.</summary>
		All,

		/// <summary>Only the casters the rays do not see (transparent ones, particles, casters that draw their own shadow).</summary>
		Untraced,

		/// <summary>Not drawn: the traced shadows are all there is.</summary>
		None
	}

	/// <summary>
	///     Which of the directional lights' shadow maps a frame needs while their shadows on opaque surfaces are traced
	///     (<see cref="Lighting.RayTracedDirectionalShadows" /> with <see cref="RayTracingSettings.SkipUnneededShadowMaps" />):
	///     the surfaces of the lighting camera's view read the traced mask, transparent surfaces with a ray query variant
	///     trace their own rays (<see cref="Lighting.TransparentShadowRays" />), and both take on top what only the maps
	///     hold: the shadows of the casters the rays do not see. Every caster goes into the maps when something reads them
	///     for the opaque casters' shadows too: shadow-receiving clouds, lit particle outputs, transparent renderers
	///     whose program does not trace, opaque ones whose program reads only the maps (a game's own shaders), and the
	///     other cameras of the stack (their pixels are not in the mask). Without either the maps are not drawn. Decided
	///     every frame before the shadow pass draws (a reader that appears gets its maps in the frame it appears); the
	///     console says when the answer changes, and why.
	/// </summary>
	internal static class DirectionalShadowMapReaders
	{
		#region PrivateFields

		private static readonly List<Camera> stack = new List<Camera>();

		// What was last said per renderer (an editor's scene and game views decide each for its own frame).
		private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Renderer, Said> said = new System.Runtime.CompilerServices.ConditionalWeakTable<Renderer, Said>();

		private sealed class Said
		{
			public DirectionalShadowMaps Decision = DirectionalShadowMaps.All;
			public string Reason;
		}

		#endregion

		#region PublicMethods

		/// <summary>The maps the frame of <paramref name="context" /> (the lighting camera's) needs; <see cref="DirectionalShadowMaps.All" /> unless the shadows are traced and the project skips what nobody reads.</summary>
		public static DirectionalShadowMaps Decide(RenderContext context)
		{
			DirectionalShadowMaps decision;
			string reason;
			if (!Lighting.RayTracedDirectionalShadows || !Lighting.RayTracing.SkipUnneededShadowMaps || context.Settings == null || !context.Settings.DepthPrepass)
			{
				decision = DirectionalShadowMaps.All;
				reason = null;
			}
			else if ((reason = FullReader(context)) != null)
			{
				decision = DirectionalShadowMaps.All;
			}
			else if ((reason = UntracedCasters(context)) != null)
			{
				decision = DirectionalShadowMaps.Untraced;
			}
			else
			{
				decision = DirectionalShadowMaps.None;
			}

			Report(context.Renderer, decision, reason);
			return decision;
		}

		#endregion

		#region PrivateMethods

		// What of the frame reads the maps for the opaque casters' shadows (null: nothing).
		private static string FullReader(RenderContext context)
		{
			// A background of unlit or non-receiving geometry should not bring back every cascade.
			if (context.Background != null)
			{
				if (StackHasOthers(context.Camera, 2) || Receives(context.Background.Renderers) || Receives(context.Background.TransparentRenderers))
				{
					return "the background or other cameras of the stack";
				}
			}
			else if (!context.IsBaseCamera || (context.Camera != null && StackHasOthers(context.Camera)))
			{
				return "the other cameras of the stack";
			}

			// VolumetricRuntime gates sampling the scene's cascades on ReceiveShadows. A volume's
			// own self-shadowing and local lights do not need the directional shadow atlas.
			// Indexed loops: a foreach over these IReadOnlyLists would box an enumerator every frame.
			IReadOnlyList<Volumetrics.VolumetricObjectBase> volumes = Volumetrics.VolumetricRuntime.Objects;
			for (int i = 0; i < volumes.Count; i++)
			{
				if (volumes[i].ReceiveShadows)
				{
					return "clouds (volumetric objects)";
				}
			}

			IReadOnlyList<VFX.VfxInstance> instances = VFX.VfxRuntime.Instances;
			for (int i = 0; i < instances.Count; i++)
			{
				if (instances[i].ReadsShadowMaps)
				{
					return "lit particles";
				}
			}

			long stamp = Material.NewStamp();
			IReadOnlyList<MeshRenderer> transparent = context.TransparentRenderers;
			if (transparent != null)
			{
				for (int i = 0; i < transparent.Count; i++)
				{
					MeshRenderer renderer = transparent[i];
					if (renderer.ReceiveShadows && ReadsMapsOnly(renderer, true, stamp))
					{
						return "transparent surfaces whose shader does not trace";
					}

					if (renderer.ReceiveShadows && OverlayReadsMapsOnly(renderer))
					{
						return "overlays whose shader does not trace";
					}
				}
			}

			IReadOnlyList<MeshRenderer> opaque = context.Renderers;
			if (opaque != null)
			{
				for (int i = 0; i < opaque.Count; i++)
				{
					MeshRenderer renderer = opaque[i];
					if (renderer.ReceiveShadows && ReadsMapsOnly(renderer, false, stamp))
					{
						return "surfaces whose shader reads only the maps";
					}
				}
			}

			return null;
		}

		// The casters of the frame the rays do not see (null: none).
		private static string UntracedCasters(RenderContext context)
		{
			if (TransparentShadows.HasCasters(context))
			{
				return "transparent casters";
			}

			IReadOnlyList<VFX.VfxInstance> instances = VFX.VfxRuntime.Instances;
			for (int i = 0; i < instances.Count; i++)
			{
				if (instances[i].HasShadowCasters)
				{
					return "particle casters";
				}
			}

			if (context.ImpostorCasters != null)
			{
				return context.ImpostorCasters.Remaining.Count != 0 ? "casters that draw their own shadow" : null;
			}

			GpuScene gpu = context.Renderer?.GpuScene;
			if (gpu != null && gpu.Active)
			{
				return gpu.FirstOwnPassBucket < gpu.Buckets.Count || gpu.OwnPassParts.Count > 0 ? "casters that draw their own shadow" : null;
			}

			IReadOnlyList<MeshRenderer> opaque = context.Renderers;
			if (opaque != null)
			{
				for (int i = 0; i < opaque.Count; i++)
				{
					MeshRenderer renderer = opaque[i];
					if (!renderer.CastShadows)
					{
						continue;
					}

					for (int s = 0; s < renderer.SubMeshCount; s++)
					{
						Material material = renderer.GetMaterial(s);
						if (material != null && !material.IsTransparent && material.RenderState.CastShadows && material.RenderState.CustomShadowCaster)
						{
							return "casters that draw their own shadow";
						}
					}
				}
			}

			return null;
		}

		// A sub-mesh of the renderer draws with a program that reads the maps and not the traced shadows.
		private static bool ReadsMapsOnly(MeshRenderer renderer, bool transparent, long stamp)
		{
			for (int s = 0; s < renderer.SubMeshCount; s++)
			{
				Material material = renderer.GetMaterial(s);
				if (material == null)
				{
					continue;
				}

				Material.PassVariant variant = material.VariantIn(stamp);
				if (variant.IsTransparent == transparent && ProgramReadsMapsOnly(variant.Program, transparent))
				{
					return true;
				}
			}

			return false;
		}

		// An overlay of the renderer (MeshRenderer.AddOverlay) reads the maps and not the traced shadows: overlays draw in
		// the transparent pass, with the renderer's ReceiveShadows and the transparent ray query variant.
		private static bool OverlayReadsMapsOnly(MeshRenderer renderer)
		{
			for (int k = 0; k < renderer.OverlayCount; k++)
			{
				Material overlay = renderer.GetOverlay(k);
				if (overlay != null && ProgramReadsMapsOnly(overlay.Program, true))
				{
					return true;
				}
			}

			return false;
		}

		private static bool ProgramReadsMapsOnly(ShaderProgram program, bool transparent)
		{
			if (transparent && Lighting.TransparentShadowRays && program != null && program.RenderState.RayQueries)
			{
				// Its ray query variant traces this frame's shadows (Lighting.RayQueryProgram).
				program = program.GetRayQueryVariant() ?? program;
			}

			return program != null && program.ReadsShadowMapsOnly;
		}

		private static bool Receives(IReadOnlyList<MeshRenderer> meshes)
		{
			for (int i = 0; i < meshes.Count; i++)
			{
				if (meshes[i].ReceiveShadows)
				{
					return true;
				}
			}

			return false;
		}

		private static bool StackHasOthers(Camera camera, int expected = 1)
		{
			camera.GetRenderStack(stack);
			bool others = stack.Count > expected;
			stack.Clear();
			return others;
		}

		private static void Report(Renderer renderer, DirectionalShadowMaps decision, string reason)
		{
			if (renderer == null)
			{
				return;
			}

			Said last = said.GetValue(renderer, _ => new Said());
			if (decision == last.Decision && string.Equals(reason, last.Reason, StringComparison.Ordinal))
			{
				return;
			}

			last.Decision = decision;
			last.Reason = reason;
			if (!Lighting.RayTracedDirectionalShadows)
			{
				return;
			}

			string what = decision switch
			{
				DirectionalShadowMaps.All => reason != null ? "every caster (read by " + reason + ")" : "every caster",
				DirectionalShadowMaps.Untraced => "only what the rays do not see (" + reason + ")",
				_ => "not drawn (the traced shadows are all there is)"
			};
			Console.WriteLine("[RayTracing] Directional shadow maps: " + what);
		}

		#endregion
	}
}

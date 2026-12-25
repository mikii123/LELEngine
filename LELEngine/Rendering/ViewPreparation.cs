using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using LELEngine.Graphics;
using LELEngine.Shaders;
using LELEngine.Rendering.Passes;
using LELEngine.Volumetrics;

namespace LELEngine.Rendering
{
	/// <summary>
	///     Prepares the mesh and volume pipelines before a view first sees them. A loaded scene also
	///     supplies cached volumes and ray tracing meshes. Collect on the main thread, then call Step
	///     each frame. Dropping a request leaves submitted pipelines available to their programs.
	/// </summary>
	public sealed class ViewPreparation
	{
		private readonly Renderer renderer;
		private readonly bool overlay;
		private readonly HashSet<(Material, bool, bool)> seen = new();
		private readonly Queue<(Material material, bool instanced, bool streamed)> queue = new();
		private readonly HashSet<Task> pending = new();
		private readonly Queue<Action> remaining = new();
		private readonly Queue<VolumetricObjectBase> uploads = new();
		private readonly Queue<Mesh> rayMeshes = new();
		private readonly Queue<ShaderProgram> linking = new();
		private readonly TextureFormat[] sceneColors;
		private readonly TextureFormat sceneDepth;
		private bool prepareCoverage;
		private readonly HashSet<(ShaderProgram, bool)> opaquePrograms = new();

		/// <param name="renderer">The renderer that will draw the meshes.</param>
		/// <param name="overlay">For a secondary camera of a stack, which traces its own cones per fragment (not one without <see cref="Camera.OpaqueConeRays" />).</param>
		public ViewPreparation(Renderer renderer, bool overlay = false)
		{
			this.renderer = GraphicsDevice.CurrentApi == GraphicsApi.Vulkan && GraphicsThread.HasContext ? renderer : null;
			this.overlay = overlay;
			if (this.renderer != null)
			{
				sceneColors = new[] { RenderTexture.TextureFormatOf(renderer.SceneColor.Format) };
				sceneDepth = RenderTexture.TextureFormatOf(renderer.SceneDepth.Format);
			}
		}

		/// <summary>For a scene whose background read and asset preparation have completed, before activation.</summary>
		public void Add(Scene scene)
		{
			if (renderer == null)
			{
				return;
			}

			Add(scene.Renderers);
			bool shadows = Lighting.RayTracedLocalShadows || Lighting.RayTracedDirectionalShadows;
			bool gi = Lighting.SceneRayTracingActive;
			if (shadows || gi)
			{
				long stamp = Material.NewStamp();
				var seenMeshes = new HashSet<Mesh>();
				foreach (MeshRenderer mesh in scene.Renderers)
				{
					if (mesh.Mesh != null && mesh.Mesh.TriangleCount > 0 && !seenMeshes.Contains(mesh.Mesh)
						&& ((gi && mesh.ContributesToGI) || (shadows && RayTracedShadowPass.Casts(mesh, stamp))))
					{
						seenMeshes.Add(mesh.Mesh);
						rayMeshes.Enqueue(mesh.Mesh);
					}
				}
			}

			int presets = 0;
			foreach (VolumetricObjectBase volume in scene.FindObjectsOfType<VolumetricObjectBase>())
			{
				if (!scene.LifecycleStarted && volume.isActiveAndEnabled)
				{
					uploads.Enqueue(volume);
				}

				int preset = volume.HighQuality ? 2 : 1;
				VolumetricRuntime.QueuePreparation(this, volume, presets == 0, (presets & preset) == 0);
				presets |= preset;
			}
		}

		public void Add(IReadOnlyList<MeshRenderer> meshes)
		{
			if (renderer == null)
			{
				return;
			}

			prepareCoverage |= meshes.Count > 0;
			bool gpuDriven = renderer.Settings.GpuDriven && GpuScene.IsSupported;
			foreach (MeshRenderer mesh in meshes)
			{
				bool instanced = gpuDriven && !mesh.HasPropertyBlock;
				for (int i = 0; i < mesh.SubMeshCount; i++)
				{
					Enqueue(mesh.GetMaterial(i), instanced, false);
				}
			}
		}

		/// <summary>For a custom mesh draw in the same scene target.</summary>
		public void Add(Material material, bool streamed = false) => Enqueue(material, false, streamed);

		private void Enqueue(Material material, bool instanced, bool streamed)
		{
			if (renderer != null && material != null && seen.Add((material, instanced, streamed)))
			{
				queue.Enqueue((material, instanced, streamed));
			}
		}

		/// <summary>Submit more variants within a small main-thread budget. True once all submitted work has ended.</summary>
		public bool Step()
		{
			long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
			// A single slice batch per frame across all volumes. Let the next file make progress
			// even when the previous one is still being read.
			if (uploads.TryDequeue(out var volume) && volume.isActiveAndEnabled && !volume.Data.PrepareUpload())
			{
				uploads.Enqueue(volume);
			}

			// The active view builds pending bottom levels each frame. Share a small part of
			// its triangle budget with the incoming meshes. No instances enter the active scene.
			long triangles = Math.Max(1L, MeshAccelerationStructures.TrianglesPerFrame / 8);
			while (triangles > 0 && Stopwatch.GetTimestamp() < deadline && rayMeshes.TryDequeue(out Mesh mesh))
			{
				MeshAccelerationStructures.Get(mesh);
				triangles -= mesh.TriangleCount;
			}

			do
			{
				if (queue.TryDequeue(out var draw))
				{
					Prepare(draw.material, draw.instanced, draw.streamed);
				}
				else if (prepareCoverage)
				{
					prepareCoverage = false;
					renderer.GetPass<VoxelGIPass>()?.PrepareCoverage(this);
				}
				else if (remaining.TryDequeue(out Action start))
				{
					start();
				}
				else if (linking.TryPeek(out ShaderProgram program) && program.IsBuildReady)
				{
					linking.Dequeue().EnsureBuilt();
				}
				else
				{
					break;
				}
			}
			while (Stopwatch.GetTimestamp() < deadline);

			pending.RemoveWhere(static task => task.IsCompleted);
			return rayMeshes.Count == 0 && uploads.Count == 0 && queue.Count == 0 && !prepareCoverage && remaining.Count == 0 && linking.Count == 0 && pending.Count == 0;
		}

		// Native creation runs in parallel. Finishing a program (uniforms, binary cache) needs the
		// context, so collect results only when ready and within the same frame budget.
		internal void Defer(Action start) => remaining.Enqueue(start);

		internal void Track(ShaderProgram program)
		{
			if (!program.IsBuilt)
			{
				linking.Enqueue(program);
			}
		}

		internal void SubmitScene(ShaderProgram program, VertexInputLayout layout, RenderState state)
			=> Submit(program, layout, state, sceneColors, sceneDepth);

		internal void Submit(ShaderProgram program, VertexInputLayout layout, RenderState state, TextureFormat[] colors,
			TextureFormat depth = TextureFormat.None, int samples = 1)
		{
			if (program != null)
			{
				Task task = program.PreparePipeline(layout, state, colors, depth, samples);
				Track(program);
				if (!task.IsCompleted)
				{
					pending.Add(task);
				}
			}
		}

		private void Prepare(Material material, bool instanced, bool streamed)
		{
			ShaderProgram program = material.Program;
			bool transparent = material.IsTransparent;
			if (program == null)
			{
				return;
			}

			if (!transparent && instanced && program.SupportsInstancing)
			{
				program = program.StartInstancedVariant() ?? program.GetInstancedVariant() ?? program;
			}

			VertexInputLayout layout = streamed ? VertexLayout.Standard : VertexLayout.StandardWithInstanceIndex;
			if (!transparent)
			{
				if (!opaquePrograms.Add((program, streamed)))
				{
					return;
				}

				if (renderer.Settings.DepthPrepass && renderer.GetPass<GeometryPrepass>() is { Enabled: true } prepass)
				{
					Submit(prepass.PrepareProgram(material, program), layout, RenderState.Default, new[] { TextureFormat.RGBA16F, TextureFormat.RGBA16F }, sceneDepth);
				}

				if (renderer.GetPass<ShadowPass>() is { Enabled: true } shadows)
				{
					ShaderProgram shadow = program.RenderState.CustomShadowCaster ? program.GetPassVariant(ShaderPass.ShadowCaster)
						: program.IsInstancedVariant ? shadows.InstancedDepth : renderer.DepthOnlyProgram;
					RenderState depth = RenderState.Default;
					depth.ColorMask = ColorWriteMask.None;
					Submit(shadow, layout, depth, Array.Empty<TextureFormat>(), TextureFormat.Depth32F);
				}
			}

			bool coneRays = (overlay || transparent) && Lighting.MaterialConeRays && Lighting.VoxelRayTracingActive;
			if (program.RenderState.RayQueries && (coneRays || (transparent && Lighting.TransparentShadowRays)))
			{
				program = program.StartRayQueryVariant() ?? program;
			}

			RenderState state = RenderState.Default;
			ShaderRenderState shader = program.RenderState;
			if (transparent && shader.BlendEnabled)
			{
				if (shader.DrawsLowResolution)
				{
					renderer.GetPass<TransparentPass>()?.LowResolution.PrepareView(this);
					state.SetBlend(shader.SrcColor, shader.DstColor, BlendFactor.Zero, shader.DstColor == BlendFactor.One ? BlendFactor.One : BlendFactor.OneMinusSrcAlpha);
				}
				else
				{
					state.SetBlend(shader.SrcColor, shader.DstColor, shader.SrcAlpha, shader.DstAlpha);
				}
			}

			SubmitScene(program, layout, state);
		}
	}
}

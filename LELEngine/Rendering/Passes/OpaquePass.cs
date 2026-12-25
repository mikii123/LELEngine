using System.Collections.Generic;
using LELEngine.Shaders;
using LELEngine.Graphics;

namespace LELEngine.Rendering.Passes
{
	/// <summary>
	///     Forward shading of the opaque mesh renderers into the HDR scene target using their own material shaders.
	///     GPU-driven: one indirect call per opaque bucket (instanced shader variant + shared uniform state) with the
	///     camera culling of the GPU scene; renderers whose shader has no instanced variant draw one by one, those the
	///     camera's frustum sees (<see cref="RenderContext.Culling" />). Of the shader's render state only the cull mode
	///     applies here (transparent materials have their own pass).
	/// </summary>
	public sealed class OpaquePass : RenderPass
	{
		#region PublicFields

		public override string Name => "Opaque";

		public override RenderPassScope Scope => RenderPassScope.EveryCamera;

		#endregion

		#region PrivateFields

		private readonly List<RendererPart> parts = new List<RendererPart>();
		private static readonly List<ShaderProgram> programs = new List<ShaderProgram>();
		private static readonly List<ShaderProgram> partPrograms = new List<ShaderProgram>();

		#endregion

		#region PublicMethods

		public override void Execute(RenderContext context)
		{
			// A sky-only view has nothing to cull from the shared GPU tables.
			if (context.Renderers.Count == 0)
			{
				return;
			}

			GpuScene gpu = context.Renderer.GpuScene;
			if (context.RenderQueue != RenderQueue.PerObject && gpu.Active)
			{
				// The camera's culling is a dispatch: before the pass begins.
				gpu.EnsureCameraCulled(context.ViewProjection, context.CullingMask);
			}

			CommandList commands = Gfx.Commands;
			context.SceneTarget.Begin();
			commands.State.Culling = FaceCulling.Back;

			if (context.DepthPrepassDone)
			{
				// Depth already resolved: shade only the visible surface, no depth writes needed.
				commands.State.SetDepth(true, false, CompareFunction.LessEqual);
			}
			else
			{
				commands.State.SetDepth(true, true, CompareFunction.Less);
			}

			if (context.RenderQueue == RenderQueue.PerObject)
			{
				PerObject(context.Renderers, context.Culling);
			}
			else if (gpu.Active)
			{
				GpuDriven(gpu, context);
				// The tables hold every camera's renderers: this camera draws those on its layers.
				PerShader(gpu.PerObjectParts, context, context.CullingMask);
			}
			else
			{
				RendererPart.CollectOpaque(context.Renderers, parts);
				PerShader(parts, context, -1);
				parts.Clear();
			}

			commands.State.SetDepth(true, true, CompareFunction.Less);
			commands.State.Culling = FaceCulling.Back;
		}

		#endregion

		#region PrivateMethods

		private static void GpuDriven(GpuScene gpu, RenderContext context)
		{
			IReadOnlyList<OpaqueBucket> buckets = gpu.Buckets;
			for (int i = 0; i < buckets.Count; i++)
			{
				OpaqueBucket bucket = buckets[i];
				if (!bucket.OnLayers(context.CullingMask))
				{
					continue;
				}

				// The shader's ray query variant (its instanced one) while this view traces its voxel cones per fragment.
				ShaderProgram program = Lighting.RayQueryProgram(bucket.Program, false);
				program.Use();
				program.RenderState.ApplyCull();
				context.Camera.SetUniforms(program);
				Lighting.SetUniforms(program, bucket.ReceiveShadows, bucket.ReceiveGI);
				// A material with its own uniforms (textures, custom values) sets them; standard ones come from the table
				// (their declared textures get the neutral defaults).
				if (bucket.Material != null)
				{
					bucket.Material.SetUniforms(program);
				}
				else
				{
					Material.SetDefaultTextures(program);
				}
				gpu.DrawCameraBucket(i);
			}
		}

		private static void PerObject(IReadOnlyList<MeshRenderer> renderers, ViewCulling culling)
		{
			foreach (MeshRenderer renderer in renderers)
			{
				if (!culling.IsVisible(renderer))
				{
					continue;
				}

				// Activates the material shader of every opaque sub-mesh itself.
				renderer.Render();
			}
		}

		// Groups draws by program to minimise program switches. Camera and lighting uniforms are the same for
		// every object drawn with a program, so they are sent once per program and again only when an object's
		// ReceiveShadows / ReceiveGI flags differ from the previous object's or the previous object's material
		// overrode one of them (Material.OverridesSharedUniforms); each draw (one sub-mesh) then only sends its
		// model matrix and material uniforms. The programs are the materials' variants (Material.Program, looked up once
		// per part), in the order the parts first use them. Parts off the camera's layers or outside its view have none:
		// they draw nothing and bind nothing.
		private static void PerShader(IReadOnlyList<RendererPart> parts, RenderContext context, int layerMask)
		{
			Camera camera = context.Camera;
			ViewCulling culling = context.Culling;
			programs.Clear();
			partPrograms.Clear();
			foreach (RendererPart part in parts)
			{
				MeshRenderer owner = part.Renderer;
				ShaderProgram candidate = (layerMask & (1 << (owner.gameObject.layer & 31))) != 0 && culling.IsVisible(owner) ? Lighting.RayQueryProgram(part.Material?.Program, false) : null;
				partPrograms.Add(candidate);
				if (candidate != null && !programs.Contains(candidate))
				{
					programs.Add(candidate);
				}
			}

			foreach (ShaderProgram program in programs)
			{
				bool used = false;
				bool resend = true;
				bool receiveShadows = false;
				bool receiveGI = false;
				for (int i = 0; i < parts.Count; i++)
				{
					if (partPrograms[i] != program)
					{
						continue;
					}

					RendererPart part = parts[i];
					Material material = part.Material;
					MeshRenderer renderer = part.Renderer;
					if (!used)
					{
						program.Use();
						program.RenderState.ApplyCull();
						used = true;
					}

					if (resend || renderer.ReceiveShadows != receiveShadows || renderer.ReceiveGI != receiveGI)
					{
						camera.SetUniforms(program);
						Lighting.SetUniforms(program, renderer.ReceiveShadows, renderer.ReceiveGI);
						receiveShadows = renderer.ReceiveShadows;
						receiveGI = renderer.ReceiveGI;
						resend = false;
					}

					if (program == material.Program)
					{
						renderer.RenderSubMesh(part.SubMesh);
					}
					else
					{
						// The material's ray query variant: its values go to the program drawn.
						material.SetUniforms(program, renderer.PropertyBlock);
						renderer.RenderSubMeshWith(program, part.SubMesh);
					}

					if (material.OverridesSharedUniforms())
					{
						resend = true;
					}
				}
			}

			programs.Clear();
			partPrograms.Clear();
		}

		#endregion
	}
}

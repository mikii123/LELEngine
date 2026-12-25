using System;
using LELEngine.Graphics;
using LELEngine.Shaders;

namespace LELEngine.Rendering
{
	/// <summary>One HDR background per renderer. No display transform or UI until the entire stack is drawn.</summary>
	internal sealed class BackgroundBuffer
	{
		public Framebuffer Target { get; private set; }
		public Framebuffer Geometry => multisampled ?? Target;
		private Framebuffer multisampled;
		private Framebuffer intermediate;
		private ShaderProgram resolve;
		private ShaderProgram ResolveProgram => resolve ??= new ShaderProgram("Engine/ResolveMSAA.shader");

		internal static int SupportedSamples(int requested)
		{
			if (requested <= 1) return 1;
			// A device may support four samples without supporting two.
			for (int count = 64; count > 1; count >>= 1)
			{
				if (requested >= count && (Gfx.Capabilities.HdrSampleCounts & count) != 0)
				{
					return count;
				}
			}

			return 1;
		}

		internal void Prepare(ViewPreparation view, ICameraComposite composite, int samples)
		{
			if (samples > 1)
			{
				view.SubmitScene(ResolveProgram, VertexInputLayout.Empty, RenderState.Fullscreen);
			}

			ShaderProgram program = composite.Program;
			view.SubmitScene(program, VertexInputLayout.Empty, RenderState.Fullscreen);
			if (composite.IntermediatePass)
			{
				view.Submit(program, VertexInputLayout.Empty, RenderState.Fullscreen, new[] { TextureFormat.RGBA16F });
			}
		}

		public void EnsureSize(int width, int height, ICameraComposite composite, bool hasGeometry)
		{
			float scale = Math.Clamp(composite.RenderScale, 0.01f, 1f);
			width = Math.Max(1, (int)MathF.Round(width * scale));
			height = Math.Max(1, (int)MathF.Round(height * scale));
			if (Target == null)
			{
				Target = new Framebuffer(width, height);
				Target.AddColorAttachment(RenderTextureFormat.RGBA16F);
				Target.AddDepthAttachment(RenderTextureFormat.Depth32F);
			}
			else
			{
				Target.Resize(width, height);
			}

			int samples = hasGeometry ? SupportedSamples(composite.Samples) : 1;
			if (samples != (multisampled?.Samples ?? 1))
			{
				multisampled?.Delete();
				multisampled = null;
				if (samples > 1)
				{
					multisampled = new Framebuffer(width, height, samples);
					multisampled.AddColorAttachment(RenderTextureFormat.RGBA16F, false);
					multisampled.AddDepthAttachment(RenderTextureFormat.Depth32F);
				}
			}
			multisampled?.Resize(width, height);

			if (composite.IntermediatePass)
			{
				if (intermediate == null)
				{
					intermediate = new Framebuffer(width, height);
					intermediate.AddColorAttachment(RenderTextureFormat.RGBA16F);
				}
				else
				{
					intermediate.Resize(width, height);
				}
			}
			else if (intermediate != null)
			{
				intermediate.Delete();
				intermediate = null;
			}
		}

		// Resolve before transparents: fog, soft particles and refraction all need a single
		// depth and colour per pixel. The foreground camera still starts with clean depth.
		public void Resolve(RenderContext context)
		{
			context.SceneTarget = Target;
			Target.Begin(LoadOperation.DontCare, default, LoadOperation.DontCare);
			ref RenderState state = ref Gfx.Commands.State;
			state.SetDepth(true, true, CompareFunction.Always);
			state.Culling = FaceCulling.None;
			state.ColorMask = ColorWriteMask.All;
			state.Blend = false;
			ShaderProgram program = ResolveProgram;
			program.Use();
			program.SetTexture("colorMS", multisampled.ColorAttachments[0]);
			program.SetTexture("depthMS", multisampled.DepthAttachment);
			program.SetInt("sampleCount", multisampled.Samples);
			context.Fullscreen.Draw();
			state.SetDepth(true, true, CompareFunction.Less);
			state.Culling = FaceCulling.Back;
		}

		public void Composite(RenderContext foreground, ICameraComposite composite)
		{
			ShaderProgram program = composite.Program;
			CommandList commands = Gfx.Commands;
			commands.State.SetDepth(false, false);
			commands.State.Culling = FaceCulling.None;
			commands.State.ColorMask = ColorWriteMask.All;
			commands.State.Blend = false;
			RenderTexture source = Target.ColorAttachments[0];
			if (intermediate != null)
			{
				intermediate.Begin(LoadOperation.DontCare);
				program.Use();
				composite.SetUniforms(program, source, foreground, true);
				foreground.Fullscreen.Draw();
				source = intermediate.ColorAttachments[0];
			}

			// Every colour pixel is replaced. None of the background's depth reaches the G-buffer.
			foreground.SceneTarget.Begin(LoadOperation.DontCare, default, LoadOperation.Clear);
			program.Use();
			composite.SetUniforms(program, source, foreground, false);
			foreground.Fullscreen.Draw();
			commands.State.SetDepth(true, true, CompareFunction.Less);
			commands.State.Culling = FaceCulling.Back;
		}

		public void ReleaseTargets()
		{
			multisampled?.Delete();
			multisampled = null;
			Target?.Delete();
			Target = null;
			intermediate?.Delete();
			intermediate = null;
		}

		public void Dispose()
		{
			ReleaseTargets();
			resolve?.Delete();
		}
	}
}

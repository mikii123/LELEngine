using LELEngine.Shaders;

namespace LELEngine.Rendering
{
	/// <summary>
	/// Optional component on a background camera. Render its view into an isolated HDR target,
	/// then draw a full-screen triangle to initialise the next camera's colour. Without a component
	/// the views share a colour buffer and only depth is cleared between them.
	/// </summary>
	public interface ICameraComposite
	{
		/// <summary>Fraction of each output dimension before supersampling.</summary>
		float RenderScale { get; }

		/// <summary>Requested multisample coverage for opaque geometry. Does not change the shading resolution.</summary>
		int Samples => 1;

		/// <summary>Shader for the full-screen draw. Null draws directly at scene resolution.</summary>
		ShaderProgram Program { get; }

		/// <summary>Run the same program once at source resolution before the final draw.</summary>
		bool IntermediatePass { get; }

		/// <summary>
		/// Bind the source and shader parameters. The program and destination are already bound.
		/// For the optional intermediate pass the target is source-sized, otherwise it is the foreground scene.
		/// </summary>
		void SetUniforms(ShaderProgram program, RenderTexture source, RenderContext foreground, bool intermediate);
	}
}

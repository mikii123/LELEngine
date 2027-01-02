using System;
using System.Collections.Generic;
using LELEngine.Shaders;
using LELEngine.Mathematics;

namespace LELEngine.Rendering
{
	/// <summary>
	///     Per-camera data shared by the render passes: one per camera of the stack a frame renders, built by
	///     <see cref="Renderer" />. The frame and final passes get the lighting camera's.
	/// </summary>
	public sealed class RenderContext
	{
		#region PublicFields

		/// <summary>
		///     The context of the camera whose <see cref="Behaviour.PostRender" /> callbacks are running, null outside
		///     them: the scene's targets (<see cref="SceneTarget" />, <see cref="SceneColor" />, <see cref="SceneDepth" />)
		///     and the view that a script's own draws over the scene need.
		/// </summary>
		public static RenderContext Current { get; internal set; }

		public Renderer Renderer;
		public RenderSettings Settings;

		/// <summary>The frame's declared resources: the transient textures a pass declared in its setup (<see cref="RenderPass.Setup" />).</summary>
		public FrameGraph Frame;

		/// <summary>The camera's place in the frame's stack (its frame textures' names are its own).</summary>
		public int CameraIndex;

		public Camera Camera;

		/// <summary>The layers the camera draws (bit n = layer n): <see cref="Renderers" /> are filtered by it, the GPU culling tests it.</summary>
		public int CullingMask = -1;

		/// <summary>The camera lights the world: its view has the screen-space GI, the shadow maps and GI volumes follow it.</summary>
		public bool IsLightingCamera = true;

		/// <summary>The first camera of the stack: it cleared the image, the sky is drawn with it.</summary>
		public bool IsBaseCamera = true;

		/// <summary>The earlier view to composite under this camera, with its own colour and depth.</summary>
		internal RenderContext Background;
		public Matrix4 View;
		public Matrix4 Projection;
		public Matrix4 ViewProjection;
		public Vector3 CameraPosition;

		/// <summary>The camera's view direction (world, normalized).</summary>
		public Vector3 CameraForward;

		/// <summary>
		///     The camera's frustum culling: what a pass draws one by one it asks here first (<see cref="ViewCulling" />).
		///     Not for what the frame makes from the lighting camera's lists for other views: shadow maps cull with their
		///     own, the GI takes everything.
		/// </summary>
		public readonly ViewCulling Culling = new ViewCulling();

		/// <summary>
		///     The scene's size (<see cref="SceneTarget" />): the window's times <see cref="SuperSampling" /> along each axis.
		///     What every scene pass renders at.
		/// </summary>
		public int Width;
		public int Height;

		/// <summary>The window's (the output's) size: what the image is filtered down to and the UI draws at.</summary>
		public int OutputWidth;
		public int OutputHeight;

		/// <summary>
		///     Super sampling's scale along each axis (1: none). Passes of soft, costly light (the screen-space GI's probes
		///     and resolve, the clouds' march) divide their resolution by it: their cost stays the window's.
		/// </summary>
		public float SuperSampling = 1f;

		/// <summary>
		///     The camera's renderers (on its layers) with opaque sub-meshes: the depth prepass and opaque pass draw them;
		///     the lighting camera's are the world that casts shadows and makes up the GI.
		/// </summary>
		public IReadOnlyList<MeshRenderer> Renderers;

		/// <summary>
		///     What the GI's volumes and caches are made of (voxelization, surface cache, distance fields): the lighting
		///     camera's <see cref="Renderers" />, but level 0 of every <see cref="LODGroup" /> in place of the level drawn.
		///     The same list as <see cref="Renderers" /> without LOD groups and for the other cameras.
		/// </summary>
		public IReadOnlyList<MeshRenderer> GIRenderers;

		/// <summary>Selected impostors with real shadow geometry in this view, if any.</summary>
		internal Impostors.ImpostorShadowCasters ImpostorCasters;

		/// <summary>The camera's renderers with transparent sub-meshes (<see cref="MeshRenderer.HasTransparentParts" />), drawn by the transparent pass only.</summary>
		public IReadOnlyList<MeshRenderer> TransparentRenderers;

		public IReadOnlyList<Behaviour> Behaviours;
		public RenderQueue RenderQueue;

		/// <summary>The renderer's <see cref="Renderer.HiddenObjects" />: <see cref="Renderers" /> are filtered by it already.</summary>
		public Func<GameObject, bool> HiddenObjects;

		/// <summary>The renderer leaves the object out (<see cref="Renderer.HiddenObjects" />).</summary>
		public bool Hides(GameObject go)
		{
			return HiddenObjects != null && go != null && HiddenObjects(go);
		}

		/// <summary>
		///     The compute work of the pass that follows (dispatches, copies, uploads, acceleration structure builds) may run
		///     beside the graphics work around it, on the GPU's asynchronous compute queue when the renderer uses it this frame
		///     (<see cref="Renderer.AsyncCompute" />): for the part of a pass whose other parts draw, or whose inputs the
		///     passes just before it make. Draws and what reads depth textures stay on the graphics queue; the device orders
		///     every use after the other queue's, so the result is the same either way. Profiler sections split after it time
		///     the compute queue's work. Ends with <see cref="EndAsyncCompute" /> or the pass. True when the part runs there.
		/// </summary>
		public bool BeginAsyncCompute()
		{
			return Renderer != null && Renderer.BeginAsyncPart();
		}

		/// <summary>Ends the part begun by <see cref="BeginAsyncCompute" />: what follows is the graphics queue's (split a profiler section after it).</summary>
		public void EndAsyncCompute()
		{
			Renderer?.EndAsyncPart();
		}

		/// <summary>HDR color + depth the scene is rendered into before post-processing.</summary>
		public Framebuffer SceneTarget;
		public RenderTexture SceneColor => SceneTarget.ColorAttachments[0];
		public RenderTexture SceneDepth => SceneTarget.DepthAttachment;

		/// <summary>Destination of the post-processed image; null = the window's default framebuffer.</summary>
		public Framebuffer OutputTarget;

		/// <summary>Engine depth-only program (shadow pass, depth prepass).</summary>
		public ShaderProgram DepthOnlyProgram;

		/// <summary>Program of the transparent shadow casters: their transmittance and depth (<see cref="TransparentShadows" />).</summary>
		public ShaderProgram TransparentShadowProgram;
		public FullscreenQuad Fullscreen;

		/// <summary>Set by the geometry prepass so the opaque pass can switch to EQUAL depth testing.</summary>
		public bool DepthPrepassDone;

		/// <summary>World normal (xyz) + roughness (w) per pixel from the geometry prepass; null when it did not run.</summary>
		public RenderTexture NormalRoughness;

		/// <summary>
		///     World-space motion of each pixel's surface point since the previous frame (xyz = current - previous, w = 1
		///     where it moved) from the geometry prepass; null when it did not run. Camera motion is not in it.
		/// </summary>
		public RenderTexture Motion;

		/// <summary>The rendered base camera's component that draws the picture with characters (the final passes' context); null: none.</summary>
		internal AsciiRenderer Ascii;

		#endregion
	}
}

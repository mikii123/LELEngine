using System.Collections.Generic;
using LELEngine;
using LELEngine.Rendering;
using LELEngine.Shaders;
using LELEngine.Mathematics;

/// <summary>
///     How a camera takes part in rendering (as URP's camera stacking): a base camera clears the image and renders,
///     then the overlay cameras of its <see cref="Camera.Stack" /> render on top of it, one after another.
/// </summary>
public enum CameraRenderType
{
	Base,
	Overlay
}

/// <summary>
///     Perspective camera. It draws the objects on the layers of its <see cref="CullingMask" />. A base camera
///     clears the image and renders, then the overlay cameras of its <see cref="Stack" /> draw over it in order
///     (each with its own mask, clearing the depth first when <see cref="ClearDepth" /> is set). One camera of a
///     stack lights the world (<see cref="LightingCamera" />, the base camera by default): its view gets the
///     screen-space GI, the shadow cascades and the GI volume follow it, and its layers are the world that casts
///     shadows and contributes to the GI. The other cameras of the stack use the same shadow map and light their
///     objects from the GI volume (voxel cones, Lumen's radiance cache probes). Every camera of a stack is culled on
///     the GPU from the same instance tables, built once per frame.
///     <see cref="main" /> is the lighting camera of the main stack (also in edit mode); <see cref="current" /> is the
///     camera the renderer is drawing with right now (the editor's scene view camera is not part of any scene).
/// </summary>
[ExecuteAlways]
[InspectorColor(InspectorColorKind.Camera)]
public sealed class Camera : Behaviour
{
	#region PublicFields

	/// <summary>
	///     The camera that sees the world: the lighting camera of the first enabled base camera of the active scene
	///     (<see cref="SceneManager.MainCamera" />), so a background camera rendering first does not take its place.
	/// </summary>
	public static Camera main => SceneManager.MainCamera?.GetStackLightingCamera();

	/// <summary>Camera of the frame being rendered (set by the renderer).</summary>
	public static Camera current { get; internal set; }

	/// <summary>Base: clears the image and renders, then its <see cref="Stack" />. Overlay: renders only in a base camera's stack.</summary>
	public CameraRenderType RenderType = CameraRenderType.Base;

	/// <summary>Vertical field of view in degrees.</summary>
	public float FoV = 60f;

	public float NearClip = 0.1f;

	public float FarClip = 1000f;

	/// <summary>The layers this camera draws (renderers, visual effects).</summary>
	public LayerMask CullingMask = LayerMask.Everything;

	/// <summary>Optional first view, taking a subset of this camera's layers and the sky into its own target.</summary>
	[ShowIf(nameof(RenderType), CameraRenderType.Base)]
	[Tooltip("An Overlay camera for the sky and distant layers. Its mask selects layers from this camera, drawn only once. It uses this camera's field of view.")]
	public Camera BackgroundCamera;

	internal ICameraComposite Composite
	{
		get
		{
			ICameraComposite effect = GetComponent<ICameraComposite>();
			return effect is Behaviour { isActiveAndEnabled: true } && effect.Program != null ? effect : null;
		}
	}

	/// <summary>Overlay: clears the depth before drawing, so its objects draw over everything the cameras before it drew.</summary>
	[HideInInspector] public bool ClearDepth = true;

	/// <summary>Base: the overlay cameras drawn over this one, in order (disabled ones and base cameras are skipped).</summary>
	[HideInInspector] public List<Camera> Stack = new List<Camera>();

	/// <summary>
	///     Base: the camera of the stack that lights the world (null: this camera). Its view gets the screen-space GI,
	///     the shadow cascades and the GI volume follow it, and its layers cast the shadows and make up the GI.
	/// </summary>
	[HideInInspector] public Camera LightingCamera;

	/// <summary>
	///     Opaque surfaces this camera lights without the screen-space GI (an overlay's) trace their own voxel cones' rays
	///     where the settings say so (<see cref="LELEngine.RayTracingSettings.MaterialConeRays" />). Off: they are voxel cones
	///     there, drawn with the very programs and pipelines the lighting camera draws them with. For an overlay that takes
	///     over objects already on screen in the middle of play: its first frame has no pipeline of its own to wait for.
	/// </summary>
	[ShowIf(nameof(RenderType), CameraRenderType.Overlay)]
	[Tooltip("Use ray queries for this overlay's opaque material cones when enabled in the project.")]
	public bool OpaqueConeRays = true;

	/// <summary>Width / height of the view; set by the renderer every frame.</summary>
	[System.NonSerialized] public float Aspect = 4f / 3f;

	/// <summary>
	///     Draws into this texture instead of the screen (Unity's targetTexture): every frame the renderer renders the
	///     camera's layers (opaque, transparent, shadows; no GI, no sky) into it with its own clear color
	///     (<see cref="backgroundColor" />; alpha kept, so a clear alpha of 0 gives a transparent image), so the UI can
	///     show it (<c>style.backgroundImage = texture</c>, Background.FromRenderTexture). The camera takes no part in the
	///     screen's frame while set. Runtime only: made and sized by code (<see cref="RenderTexture" />).
	/// </summary>
	[System.NonSerialized] public LELEngine.Rendering.RenderTexture targetTexture;

	/// <summary>Keep the texture renderer while temporarily disabled. Clear on leaving the view to release its resources.</summary>
	[System.NonSerialized] public bool retainTargetRenderer;

	/// <summary>Clear color of <see cref="targetTexture" /> (alpha included); the screen's clear color comes from the scene.</summary>
	[System.NonSerialized] public Color4 backgroundColor = new Color4(0f, 0f, 0f, 0f);

	/// <summary>
	///     Super sampling of <see cref="targetTexture" /> (null: none): the camera's scene renders at the factor times the
	///     texture's pixels and is filtered down into it as the window's is (<see cref="LELEngine.Rendering.SuperSamplingSettings" />),
	///     its alpha kept. A texture sized to where it is shown gets the window's sharpness with anti-aliased edges.
	/// </summary>
	[System.NonSerialized] public LELEngine.Rendering.SuperSamplingSettings targetSuperSampling;

	public Matrix4 ViewMatrix { get; private set; } = Matrix4.Identity;
	public Matrix4 ProjectionMatrix { get; private set; } = Matrix4.Identity;
	public Matrix4 ViewProjectionMatrix { get; private set; } = Matrix4.Identity;

	#endregion

	#region PublicMethods

	/// <summary>
	///     Recomputes view and projection from the current transform. Called by the renderer once per frame.
	/// </summary>
	public void UpdateMatrices(float aspect) => UpdateMatrices(aspect, FoV);

	internal void UpdateMatrices(float aspect, float verticalFoV)
	{
		Aspect = aspect;
		ProjectionMatrix = Matrix4.CreatePerspectiveFieldOfView(verticalFoV * QuaternionHelper.Deg2Rad2, Aspect, NearClip, FarClip);
		ViewMatrix = Matrix4.LookAt(transform.position, transform.position + transform.forward, transform.up);
		ViewProjectionMatrix = ViewMatrix * ProjectionMatrix;
	}

	/// <summary>
	///     The cameras this camera renders, in order: optional background, itself, then the overlay cameras of its stack
	///     that render: enabled on an active object, overlay cameras, each once.
	/// </summary>
	public void GetRenderStack(List<Camera> cameras)
	{
		cameras.Clear();
		// Reducing the base mask to an unrelated set of layers also suppresses the background.
		if (RenderType == CameraRenderType.Base && RendersInStack(BackgroundCamera)
			&& BackgroundCamera.targetTexture == null && (CullingMask.value & BackgroundCamera.CullingMask.value) != 0)
		{
			cameras.Add(BackgroundCamera);
		}

		cameras.Add(this);
		if (RenderType != CameraRenderType.Base || Stack == null)
		{
			return;
		}

		foreach (Camera overlay in Stack)
		{
			if (overlay != BackgroundCamera && RendersInStack(overlay) && !cameras.Contains(overlay))
			{
				cameras.Add(overlay);
			}
		}
	}

	/// <summary>The camera of this base camera's stack that lights the world: <see cref="LightingCamera" /> when it renders in the stack, otherwise this camera.</summary>
	public Camera GetStackLightingCamera()
	{
		Camera chosen = LightingCamera;
		if (chosen == null || chosen == this || chosen == BackgroundCamera || RenderType != CameraRenderType.Base || Stack == null || !RendersInStack(chosen) || !Stack.Contains(chosen))
		{
			return this;
		}

		return chosen;
	}

	/// <summary>The camera draws as part of a stack: an overlay camera, enabled on an active object.</summary>
	public static bool RendersInStack(Camera camera)
	{
		return camera != null && !camera.dead && camera.isActiveAndEnabled && camera.RenderType == CameraRenderType.Overlay;
	}

	public void SetViewUniform(ShaderProgram shader)
	{
		shader.SetMatrix4("viewMatrix", ViewMatrix);
	}

	public void SetProjectionUniform(ShaderProgram shader)
	{
		shader.SetMatrix4("projectionMatrix", ProjectionMatrix);
	}

	public void SetUniforms(ShaderProgram shader)
	{
		shader.SetMatrix4("projectionMatrix", ProjectionMatrix);
		shader.SetMatrix4("viewMatrix", ViewMatrix);
	}

	#endregion
}

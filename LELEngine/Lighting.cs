using System;
using System.Reflection;
using LELEngine.Rendering;
using LELEngine.Shaders;
using LELEngine.Graphics;
using LELEngine.Mathematics;

namespace LELEngine
{
	/// <summary>
	///     Scene-wide lighting parameters and the uniforms every lit shader receives.
	/// </summary>
	public sealed class Lighting
	{
		#region PublicFields

		public static LightProperties Directional = new LightProperties("LDirectional.dirColor", "LDirectional.dirStrength", "LDirectional.dirDirection");
		public static LightProperties Ambient = new LightProperties("LAmbient.ambColor", "LAmbient.ambStrength");
		public static LightProperties Specular = new LightProperties("LSpecular.viewPos");

		/// <summary>
		///     Uniform every material receives with its lighting (vec4 lelTime, Unity's _Time): the game clock in seconds
		///     (<see cref="Time.timeD" />) / 20, x 1, x 2, x 3.
		/// </summary>
		public const string TimeName = "lelTime";

		/// <summary>Live settings of the active scene (see <see cref="SceneSettings.Activate" />).</summary>
		public static EnvironmentSettings Environment = new EnvironmentSettings();

		/// <summary>The active scene's shadow reach (see <see cref="SceneSettings.Activate" />).</summary>
		public static SceneShadowSettings SceneShadows = new SceneShadowSettings();

		/// <summary>The active scene's GI volume and strengths (see <see cref="SceneSettings.Activate" />).</summary>
		public static SceneGISettings SceneGI = new SceneGISettings();

		/// <summary>The shadow map: the project's quality settings with the active scene's reach.</summary>
		public static ShadowSettings Shadows => ProjectSettings.Current.Shadows;

		/// <summary>Shadows and reflections traced through the scene's triangles: the project's settings.</summary>
		public static RayTracingSettings RayTracing => ProjectSettings.Current.RayTracing;

		/// <summary>
		///     Local lights' shadows on opaque surfaces are traced this frame (<see cref="RayTracingSettings.LocalLightShadows" />
		///     on a device with ray queries): <see cref="Rendering.Passes.RayTracedShadowPass" />.
		/// </summary>
		public static bool RayTracedLocalShadows => RayTracing.LocalLightShadows && Shadows.Enabled && GraphicsCapabilities.RayQueries;

		/// <summary>
		///     The shadowed directional lights' shadows on opaque surfaces are traced this frame instead of read from the
		///     maps (<see cref="RayTracingSettings.DirectionalLightShadows" />, or on a discrete GPU
		///     <see cref="RayTracingSettings.DirectionalLightShadowsOnDiscreteGpus" />; shadows on, a device with ray queries).
		/// </summary>
		public static bool RayTracedDirectionalShadows => (RayTracing.DirectionalLightShadows || (RayTracing.DirectionalLightShadowsOnDiscreteGpus && DiscreteGpu)) && Shadows.Enabled && GraphicsCapabilities.RayQueries;

		/// <summary>The graphics device's GPU is a discrete one (<see cref="DeviceCapabilities.DiscreteGpu" />).</summary>
		private static bool DiscreteGpu => GraphicsDevice.Current != null && Gfx.Capabilities.DiscreteGpu;

		/// <summary>
		///     The materials' own voxel cones trace rays while voxel cone tracing's rays trace the triangles
		///     (<see cref="RayTracingSettings.MaterialConeRays" /> on this GPU): their ray query variants are drawn for it.
		/// </summary>
		public static bool MaterialConeRays => RayTracing.MaterialConeRays == RayTracingUse.Always || (RayTracing.MaterialConeRays == RayTracingUse.DiscreteGpus && DiscreteGpu);

		/// <summary>
		///     Glossy surfaces trace their reflections this frame (<see cref="RayTracingSettings.Reflections" /> with Lumen's
		///     rays on the triangles, <see cref="HardwareRayTracingActive" />): <see cref="Rendering.Passes.RayTracedReflectionPass" />.
		/// </summary>
		public static bool RayTracedReflections => RayTracing.Reflections && HardwareRayTracingActive;

		/// <summary>
		///     Transparent surfaces trace the shadows of the lights whose shadows are traced, per fragment
		///     (<see cref="RayTracingSettings.TransparentShadows" />, a device with ray queries; the shaders with
		///     <c>RayQueries On</c>, drawn with <see cref="RayQueryProgram" /> while this frame's shadows are traced). Not
		///     while voxel cone tracing's SDF modes read the distance field: a ray query variant's cones trace the triangles.
		/// </summary>
		public static bool TransparentShadowRays => RayTracing.TransparentShadows && GraphicsCapabilities.RayQueries && (RayTracedLocalShadows || RayTracedDirectionalShadows)
			&& !(GI.VoxelConeTracingActive && GI.TraceMode != GITraceMode.VoxelCones && !VoxelRayTracingActive);

		/// <summary>
		///     Lumen's surface cache traces its directional lights' shadows (<see cref="RayTracingSettings.SurfaceCacheShadows" />
		///     with Lumen's rays on the triangles, shadows on): the maps covering the GI volume hold only transparent casters.
		/// </summary>
		public static bool SurfaceCacheTracedShadows => RayTracing.SurfaceCacheShadows && HardwareRayTracingActive && Shadows.Enabled;

		/// <summary>
		///     What the directional lights' shadow maps hold this frame (<see cref="Rendering.Passes.ShadowPass" />): every
		///     caster, or while their shadows are traced only the casters the rays do not see (transparent ones, particles,
		///     casters that draw their own shadow), whose shadow the traced surfaces take on top of the rays'
		///     (<see cref="Rendering.DirectionalShadowMapReaders" />).
		/// </summary>
		public static bool DirectionalShadowMapsHoldRest { get; internal set; }

		/// <summary>
		///     The scene whose triangles voxel cone tracing's rays trace this frame (<see cref="VoxelRayTracingActive" />): set
		///     by the voxel GI pass for the materials that trace their own cones (<see cref="RayQueryProgram" />); null otherwise.
		/// </summary>
		public static Rendering.Lumen.LumenScene VoxelRayScene { get; internal set; }

		/// <summary>
		///     The traced shadows of this frame's lighting camera for the lit materials (Engine/RayTracedShadows.glsl):
		///     published by <see cref="Rendering.Passes.RayTracedShadowPass" />, bound by <see cref="SetShadowUniforms" />
		///     for draws of that view; a default (inactive) binding otherwise.
		/// </summary>
		public static RayShadowBinding RayShadows;

		/// <summary>Global illumination: the project's method and tunables with the active scene's volume and strengths.</summary>
		public static GlobalIlluminationSettings GI => ProjectSettings.Current.GI;

		/// <summary>
		///     The GI method that runs: the project's <see cref="GlobalIlluminationSettings.Mode" /> as it was when the GI
		///     first ran. It does not change while the game runs (a player, the editor's play mode): a later change of the
		///     setting is ignored with a warning. Only the editor changes it, in edit mode (<see cref="AllowGIMethodChange" />).
		///     Only this method's passes run and hold GPU resources; the other method's release theirs.
		/// </summary>
		public static GIMode GIMethod => giMethod ??= GI.Mode;

		/// <summary>
		///     Lumen's rays trace the scene's triangles with ray queries: the project asks for it
		///     (<see cref="GlobalIlluminationSettings.HardwareRayTracing" />) and the device has them
		///     (<see cref="GraphicsCapabilities.RayQueries" />); else they trace the distance fields. Taken when first asked,
		///     like <see cref="GIMethod" />, and as it fixed while the game runs (the editor changes it in edit mode). The
		///     console says which.
		/// </summary>
		public static bool HardwareRayTracing => hardwareRayTracing ??= DecideRayTracing();

		/// <summary>Lumen runs and its rays trace with ray queries (<see cref="HardwareRayTracing" />).</summary>
		public static bool HardwareRayTracingActive => GI.LumenActive && HardwareRayTracing;

		/// <summary>The defines of the GI's tracing programs: the ray query variant while <see cref="HardwareRayTracingActive" />.</summary>
		public static string[] RayTracingDefines => HardwareRayTracingActive ? rayQueryDefines : Array.Empty<string>();

		/// <summary>
		///     Voxel cone tracing runs in a mode that traces the scene's geometry (<see cref="GITraceMode.SdfDetail" />,
		///     <see cref="GITraceMode.SdfCones" />) with ray queries through its triangles (<see cref="HardwareRayTracing" />):
		///     the near field and the cones' visibility come from the scene's top level, and no distance field is built.
		/// </summary>
		public static bool VoxelRayTracingActive => GI.VoxelConeTracingActive && GI.TraceMode != GITraceMode.VoxelCones && HardwareRayTracing;

		/// <summary>The scene's top level is built: one of the GI methods traces its rays with ray queries.</summary>
		public static bool SceneRayTracingActive => HardwareRayTracingActive || VoxelRayTracingActive;

		/// <summary>
		///     Lumen's rays have what they trace this frame: the scene's triangles (<see cref="HardwareRayTracingActive" />)
		///     or the global distance field.
		/// </summary>
		public static bool LumenTracingReady => HardwareRayTracingActive || GI.GlobalSdf != null;

		/// <summary>
		///     Frames a request keeps the global distance field built (<see cref="RequestDistanceField" />) while the GI's rays
		///     trace the triangles: an effect that reads it now and then does not make and free it in turns.
		/// </summary>
		public const int DistanceFieldRequestFrames = 300;

		/// <summary>
		///     Something other than the GI's rays read the global distance field in the last
		///     <see cref="DistanceFieldRequestFrames" /> frames (<see cref="RequestDistanceField" />): it is built also while
		///     those rays trace the triangles (<see cref="GlobalIlluminationSettings.DistanceFieldActive" />).
		/// </summary>
		public static bool DistanceFieldRequested => distanceFieldRequestFrame >= 0 && Time.frameCount - distanceFieldRequestFrame <= DistanceFieldRequestFrames;

		/// <summary>
		///     Asks for the global distance field from now on (call it every frame it is read): effects that collide with it
		///     or conform to it, the distance field debug view. Without the GI's rays on the triangles it is built anyway (in
		///     a method that uses it); with them it is made on the next frame (the reader sees none until then) and freed
		///     <see cref="DistanceFieldRequestFrames" /> frames after the last request.
		/// </summary>
		public static void RequestDistanceField()
		{
			if (!DistanceFieldRequested && SceneRayTracingActive)
			{
				Console.WriteLine("[SDF] The global distance field is asked for while the GI's rays trace the triangles: built for its readers");
			}

			distanceFieldRequestFrame = Time.frameCount;
		}

		/// <summary>
		///     Set by the editor while in edit mode: a change of <see cref="GlobalIlluminationSettings.Mode" /> becomes
		///     <see cref="GIMethod" /> at the next frame. Off in play mode and in players.
		/// </summary>
		internal static bool AllowGIMethodChange;

		/// <summary>
		///     Raised by <see cref="BeginFrame" /> when what the GI uses changed (the method, the scene's GI switch, the
		///     distance field, the screen-space resolve, the ray queries): every renderer frees what is no longer used at
		///     once, also one that does not draw this frame (a hidden editor view).
		/// </summary>
		internal static event Action GIUsageChanged;

		/// <summary>
		///     The device lets a program sample the GI's sky cubemap (Engine/Sky.glsl). Which of the engine's own textures
		///     a lit program reads depends on how many textures the device lets a program sample
		///     (<see cref="GraphicsCapabilities.MaxSampledTextures" />, 16 at least): every device has room, beside 8 of a
		///     material, for the shadow map and its transmittance, the voxel radiance, the GI resolve's three buffers (or
		///     the radiance cache) and the distance field's two; each further one needs a higher limit: the sky (17), the
		///     radiance cache SH of opaque materials (18), the voxel radiance's directional mips (19 or 21), the grab pass
		///     and the scene depth (23), the GI's media volume (27).
		/// </summary>
		public static bool SkySamplerAvailable => GraphicsCapabilities.MaxSampledTextures >= 17;

		/// <summary>
		///     ... and the radiance cache SH of opaque materials lit from Lumen's probes (the cameras of a stack other than
		///     its lighting camera).
		/// </summary>
		public static bool OpaqueProbeSamplerAvailable => GraphicsCapabilities.MaxSampledTextures >= 18;

		/// <summary>
		///     ... and <paramref name="count" /> textures of the voxel radiance's directional mips
		///     (<see cref="GlobalIlluminationSettings.VoxelVolume" />): one for the anisotropic views, three for the SH
		///     gradients. Without them the voxel GI reads isotropic mips.
		/// </summary>
		public static bool VoxelDirectionalSamplersAvailable(int count)
		{
			return GraphicsCapabilities.MaxSampledTextures >= 18 + count;
		}

		/// <summary>
		///     ... and the four textures of the GI's media volume (<see cref="Media" />, Engine/GIMedia.glsl: the clouds'
		///     light, the directional lights' part of it, and its luminance seen from the + and from the - sides).
		/// </summary>
		public static bool MediaSamplersAvailable => GraphicsCapabilities.MaxSampledTextures >= 27;

		/// <summary>
		///     The view being drawn is its stack's lighting camera (<see cref="Camera.GetStackLightingCamera" />): the
		///     materials read the screen-space GI its view computed (the resolve buffers). The other cameras of a stack
		///     light from the GI volume: voxel cones per fragment, or Lumen's radiance cache probes. Set by the renderer
		///     for every camera it draws.
		/// </summary>
		public static bool ScreenGIView { get; internal set; } = true;

		/// <summary>The cascades of <see cref="ShadowMap" />, every shadowed directional light's. Written by the shadow pass every frame.</summary>
		public static readonly ShadowCascadeData ShadowCascades = new ShadowCascadeData();

		/// <summary>
		///     <see cref="ShadowCascades" /> as the shaders read them (Engine/Shadows.glsl): uploaded by the shadow pass,
		///     bound by <see cref="SetShadowUniforms" />.
		/// </summary>
		public static readonly ShadowUniforms CameraShadows = new ShadowUniforms();

		/// <summary>
		///     Depth texture of the directional lights' shadows (an atlas: a tile per cascade of every light that casts
		///     them), or null when shadows are off.
		/// </summary>
		public static RenderTexture ShadowMap;

		/// <summary>
		///     Transmittance of the transparent casters in the directional lights' map (see <see cref="Rendering.TransparentShadows" />),
		///     or null when the frame drew none.
		/// </summary>
		public static RenderTexture ShadowTransmittance;

		/// <summary>
		///     The Lumen radiance cache of the frame being rendered, for shaders that light from the GI volume
		///     (Engine/RadianceCache.glsl, Engine/VolumeProbes.glsl). Published by RadianceCachePass every frame; a
		///     default (invalid) binding while the cache is off.
		/// </summary>
		public static RadianceCacheBinding RadianceCache;

		/// <summary>
		///     What the volumetric objects put into the GI this frame (Engine/GIMedia.glsl): a coarse volume of the light
		///     their clouds scatter and of how much they hide. Published by VolumetricMediaPass every frame; a default
		///     (inactive) binding when no cloud contributes.
		/// </summary>
		public static MediaBinding Media;

		/// <summary>
		///     Clouds contribute to the GI this frame and the project asks for the accurate gather
		///     (<see cref="VolumeGIMode.Accurate" />): the screen-space resolve runs its GI_MEDIA variant, which reads
		///     <see cref="Media" /> along every cone.
		/// </summary>
		public static bool MediaAlongCones => Media.Active && GI.Enabled && GI.VolumesInGI == VolumeGIMode.Accurate;

		/// <summary>
		///     The scene has volumetric objects and the project asks for the accurate gather: the resolve starts its
		///     GI_MEDIA variant ahead, so the frame a cloud's light first arrives in compiles nothing.
		/// </summary>
		public static bool MediaAlongConesExpected => GI.Enabled && GI.VolumesInGI == VolumeGIMode.Accurate && Volumetrics.VolumetricRuntime.Objects.Count > 0 && MediaSamplersAvailable;

		#endregion

		#region PrivateFields

		private static GIMode? giMethod;
		private static bool giMethodWarned;
		private static bool? hardwareRayTracing;
		private static bool rayTracingWarned;
		private static long distanceFieldRequestFrame = -1;
		private static bool rayTracingReported;
		private static (int, float) rayTracingState;
		private static readonly string[] rayQueryDefines = { ShaderProgram.RayQueryDefine };
		private static (GIMode, bool, bool, bool, bool) giUsage;

		#endregion

		#region PublicMethods

		/// <summary>
		///     Per-frame sync before rendering: the directional lights that shine (<see cref="DirectionalLightBuffer" />;
		///     <see cref="Directional" /> carries the first one's colour, strength and direction for shaders written for
		///     one sun), the environment into the uniform carriers and the renderer's clear color / exposure /
		///     tonemapping, the GI method (<see cref="GIMethod" />) and the GI's sky.
		/// </summary>
		public static void BeginFrame(RenderSettings settings)
		{
			DirectionalLightBuffer.Update();
			DirectionalLight light = DirectionalLightBuffer.Main;
			if (light != null)
			{
				Directional.Color = light.Color;
				Directional.Strength = light.Strength;
				Directional.Direction = -light.Towards;
			}
			else
			{
				// No light shines: none is left over from an earlier frame. A main light that is on but dark keeps its
				// colour and direction in the carrier (strength 0), as it always did.
				DirectionalLight off = DirectionalLight.This;
				Directional.Strength = 0f;
				Directional.Color = off != null ? off.Color : Color4.Black;
				Directional.Direction = off != null ? -off.Towards : -Vector3.UnitY;
			}

			Environment.ApplyTo(settings);
			UpdateGIMethod();
			ReportRayTracing();
			(GIMode, bool, bool, bool, bool) usage = (GIMethod, GI.Enabled, GI.DistanceFieldActive, GI.VoxelConeTracingActive && GI.ScreenSpaceResolve, SceneRayTracingActive);
			if (usage != giUsage)
			{
				giUsage = usage;
				GIUsageChanged?.Invoke();
			}

			// The GI's sky (a resampled cubemap) exists only while the scene uses GI.
			if (GI.Enabled)
			{
				SkyEnvironment.Update(Environment.Skybox);
			}
			else
			{
				SkyEnvironment.Clear();
			}
		}

		/// <summary>
		///     The sky the GI shaders see (Engine/Sky.glsl): the constant sky color and, when the environment has a
		///     skybox material with a cubemap or panorama, that cubemap with its tint, exposure and rotation.
		/// </summary>
		public static void SetSkyUniforms(ShaderProgram program)
		{
			program.SetVector3("giSkyRadiance", GI.SkyRadiance);
			bool available = SkySamplerAvailable;
			bool enabled = SkyEnvironment.Enabled && available;
			program.SetInt("giSkyboxEnabled", enabled ? 1 : 0);
			if (!available)
			{
				return;
			}

			program.SetTexture("giSkybox", enabled ? SkyEnvironment.CubemapTexture : SkyEnvironment.BlackCubemapTexture);
			if (enabled)
			{
				program.SetVector4("giSkyboxTint", SkyEnvironment.TintExposure);
				program.SetVector2("giSkyboxRotation", SkyEnvironment.Rotation);
				program.SetVector2("giSkyboxTilt", SkyEnvironment.Tilt);
				program.SetFloat("giSkyboxLod", SkyEnvironment.Lod);
				program.SetFloat("giSkyboxFaceSize", SkyEnvironment.FaceSize);
			}
		}

		public static void SetUniforms(ShaderProgram program)
		{
			SetUniforms(program, true);
		}

		public static void SetUniforms(ShaderProgram program, bool receiveShadows)
		{
			SetUniforms(program, receiveShadows, true);
		}

		public static void SetUniforms(ShaderProgram program, bool receiveShadows, bool receiveGI)
		{
			Camera camera = Camera.current ?? Camera.main;
			Vector3 camPos = camera != null ? camera.transform.position : Vector3.Zero;
			// The first directional light for shaders written for one sun; the engine's own read the whole list
			// (Engine/DirectionalLights.glsl, a uniform block uploaded once a frame).
			Vector3 lightDir = Directional.Direction.LengthSquared > 1e-12f ? Directional.Direction : -Vector3.UnitY;

			// Legacy names used by older shaders (PBR / black hole)
			program.SetVector3("lightPosition", lightDir);
			program.SetVector3("CamPosition", camPos);
			program.SetColor("lightColor", Directional.Color);

			program.SetColor(Ambient.ColorName, Ambient.Color);
			program.SetFloat(Ambient.StrengthName, Ambient.Strength);

			program.SetFloat(Directional.StrengthName, Directional.Strength);
			program.SetVector3(Directional.DirName, lightDir);
			program.SetColor(Directional.ColorName, Directional.Color);

			program.SetFloat(Specular.StrengthName, Specular.Strength);
			program.SetFloat(Specular.ShineName, Specular.Shine);
			program.SetVector3(Specular.DirName, camPos);

			// Unity's _Time: the game clock (Time.timeD) / 20, x 1, x 2, x 3.
			float time = (float)Time.timeD;
			program.SetVector4(TimeName, new Vector4(time / 20f, time, time * 2f, time * 3f));

			SetShadowUniforms(program, receiveShadows);
			SetRayShadowUniforms(program, receiveShadows);
			SetGIUniforms(program, receiveGI);
			LightBuffer.EnsureBound();
			DirectionalLightBuffer.EnsureBound();
		}

		/// <summary>
		///     The program a material draws with in the view being drawn: the shader's ray query variant
		///     (<see cref="ShaderProgram.GetRayQueryVariant" />, shaders whose render state says <c>RayQueries On</c>) while
		///     what the draw lights per fragment traces rays: a transparent surface's shadows
		///     (<see cref="TransparentShadowRays" /> while this frame's are traced), or voxel cones traced per fragment while
		///     voxel cone tracing's rays trace the scene's triangles (<see cref="VoxelRayTracingActive" /> and
		///     <see cref="MaterialConeRays" />: transparent surfaces, the other cameras of a stack, no screen-space resolve;
		///     opaque ones not for a camera without <see cref="Camera.OpaqueConeRays" />). The program itself otherwise.
		///     (A variant drawn for its shadows traces its cones too.)
		/// </summary>
		public static ShaderProgram RayQueryProgram(ShaderProgram program, bool transparent)
		{
			if (program == null || !program.RenderState.RayQueries || !GraphicsCapabilities.RayQueries)
			{
				return program;
			}

			bool coneRays = MaterialConeRays && VoxelRayTracingActive && VoxelRayScene?.RayTracing?.TopLevel != null
				&& (transparent || (!(ScreenGIView && GI.ResolveActive && GI.ResolvedDiffuse != null) && (Camera.current?.OpaqueConeRays ?? true)));
			bool shadowRays = transparent && TransparentShadowRays && RayShadows.Valid && RayShadows.TopLevel != null;
			return coneRays || shadowRays ? program.GetRayQueryVariant() ?? program : program;
		}

		/// <summary>
		///     GI of an opaque material (Engine/VoxelConeTracing.glsl) for the view being drawn: the lighting camera reads
		///     its screen-space resolve (giResolveMode 1); the other cameras of a stack trace the voxel cones per fragment
		///     (0) or, with Lumen, read the radiance cache probes (2). Off when the GI is (no method produced anything).
		/// </summary>
		public static void SetGIUniforms(ShaderProgram program, bool receiveGI)
		{
			bool opaqueMaterial = program.HasUniform("giResolveMode");

			// What this view can read this frame: its screen-space resolve (the lighting camera), the voxel volume, or
			// the Lumen probes.
			bool resolve = ScreenGIView && GI.ResolveActive && GI.ResolvedDiffuse != null;
			bool voxels = GIMethod == GIMode.VoxelConeTracing && GI.VoxelTexture != null;
			bool probes = !resolve && GIMethod == GIMode.Lumen && RadianceCache.Valid && OpaqueProbeSamplerAvailable && opaqueMaterial;
			bool enabled = receiveGI && GI.Enabled && (resolve || voxels || probes);
			program.SetInt("giEnabled", enabled ? 1 : 0);
			if (!enabled)
			{
				return;
			}

			program.SetVector3("voxelGridMin", GI.GridMin);
			program.SetFloat("voxelGridSize", GI.GridSize);
			program.SetInt("voxelResolution", GI.Resolution);
			program.SetFloat("giDiffuseStrength", GI.DiffuseStrength);
			program.SetFloat("giSpecularStrength", GI.SpecularStrength);
			program.SetFloat("giOcclusionStrength", GI.OcclusionStrength);
			program.SetFloat("giConeMaxDistance", GI.ConeMaxDistance);
			SetVoxelRadianceUniforms(program, GI.VoxelVolume);

			SetSkyUniforms(program);
			// The clouds on the cones' way (the cones are traced with the voxel volume only).
			SetMediaUniforms(program, voxels);
			SetConeTraceUniforms(program, voxels && !resolve);
			program.SetInt("giResolveMode", resolve ? 1 : probes ? 2 : 0);
			if (resolve)
			{
				program.SetVector2("giResolveSize", new Vector2(GI.ResolveWidth, GI.ResolveHeight));
				program.SetVector2("giScreenSize", new Vector2(GI.ScreenWidth, GI.ScreenHeight));
				program.SetTexture("IndirectDiffuse", GI.ResolvedDiffuse);
				program.SetTexture("IndirectSpecular", GI.ResolvedSpecular);
				program.SetInt("giResolveNormals", GI.ResolvedNormals != null ? 1 : 0);
				program.SetTexture("GINormalRoughness", GI.ResolvedNormals);
			}
			else if (probes)
			{
				SetRadianceCacheUniforms(program);
				program.SetTexture("RadianceCacheSH", RadianceCache.SH);
			}
		}

		/// <summary>
		///     How a material's cones see the scene (giTraceMode, Engine/VoxelConeTracingCore.glsl): through the distance field
		///     when it is built, else voxel cones; a ray query variant (<see cref="RayQueryProgram" />) that traces its cones
		///     per fragment (<paramref name="perFragment" />) while voxel cone tracing's rays trace the scene's triangles traces
		///     them too, with the scene's objects and top level bound.
		/// </summary>
		private static void SetConeTraceUniforms(ShaderProgram program, bool perFragment)
		{
			Rendering.Lumen.LumenScene scene = VoxelRayScene;
			if (perFragment && program.TracesRays && VoxelRayTracingActive && scene?.RayTracing?.TopLevel != null)
			{
				SetVoxelRayTracingUniforms(program, scene, VoxelRayTraceMode);
				return;
			}

			bool sdf = GI.GlobalSdf != null;
			program.SetInt("giTraceMode", TraceModeUniform(sdf));
			program.SetFloat("giSdfDetailDistance", GI.SdfDetailDistance);
			if (sdf)
			{
				SetSdfUniforms(program);
			}
		}

		/// <summary>
		///     GI for surfaces that are not in the depth buffer (transparent materials, Engine/VolumeLighting.glsl): the
		///     screen-space resolve is never read; voxel cone tracing traces its cones per fragment, Lumen interpolates
		///     the radiance cache probes (irradiance from their spherical harmonics, reflections from their maps).
		///     Call after <see cref="SetUniforms(ShaderProgram, bool, bool)" /> with receiveGI false.
		/// </summary>
		public static void SetVolumeGIUniforms(ShaderProgram program, bool receiveGI)
		{
			bool voxels = GIMethod == GIMode.VoxelConeTracing && GI.VoxelTexture != null;
			bool probes = GIMethod == GIMode.Lumen && RadianceCache.Valid;
			bool enabled = receiveGI && GI.Enabled && (voxels || probes);
			program.SetInt("giEnabled", enabled ? 1 : 0);
			program.SetInt("giResolveMode", 0);
			program.SetInt("giVolumeMode", !enabled ? 0 : voxels ? 1 : 2);
			if (!enabled)
			{
				return;
			}

			program.SetFloat("giDiffuseStrength", GI.DiffuseStrength);
			program.SetFloat("giSpecularStrength", GI.SpecularStrength);
			program.SetFloat("giOcclusionStrength", GI.OcclusionStrength);
			SetSkyUniforms(program);
			SetMediaUniforms(program, voxels);
			if (voxels)
			{
				program.SetVector3("voxelGridMin", GI.GridMin);
				program.SetFloat("voxelGridSize", GI.GridSize);
				program.SetInt("voxelResolution", GI.Resolution);
				program.SetFloat("giConeMaxDistance", GI.ConeMaxDistance);
				SetVoxelRadianceUniforms(program, GI.VoxelVolume);
				SetConeTraceUniforms(program, true);
			}
			else
			{
				SetRadianceCacheUniforms(program);
				program.SetTexture("RadianceCacheSH", RadianceCache.SH);
			}
		}

		/// <summary>
		///     Gives a program a voxel radiance volume for Engine/VoxelRadiance.glsl: the voxels (and their isotropic mips)
		///     and the directional mips the volume has (the anisotropic views, or the three SH gradients). Samplers of data
		///     the volume does not have read the voxels (same sampler type) and go unused. Mode falls back to isotropic
		///     when the device lets a program sample too few textures.
		/// </summary>
		public static void SetVoxelRadianceUniforms(ShaderProgram program, VoxelVolumeTextures volume)
		{
			VoxelMipMode mode = EffectiveVoxelMips(volume);
			program.SetTexture("VoxelRadiance", volume.Radiance);
			program.SetInt("giVoxelMips", (int)mode);
			if (mode == VoxelMipMode.Anisotropic)
			{
				program.SetInt("giVoxelAnisoLevels", volume.AnisoLevels);
				program.SetTexture("VoxelRadianceAniso", volume.Aniso);
			}
			else
			{
				program.SetTexture("VoxelRadianceAniso", volume.Radiance);
			}

			if (mode == VoxelMipMode.SphericalHarmonics)
			{
				program.SetTexture("VoxelRadianceSHX", volume.SHX);
				program.SetTexture("VoxelRadianceSHY", volume.SHY);
				program.SetTexture("VoxelRadianceSHZ", volume.SHZ);
			}
			else
			{
				program.SetTexture("VoxelRadianceSHX", volume.Radiance);
				program.SetTexture("VoxelRadianceSHY", volume.Radiance);
				program.SetTexture("VoxelRadianceSHZ", volume.Radiance);
			}
		}

		/// <summary>The mip mode a volume is read with on this device (<see cref="VoxelDirectionalSamplersAvailable" />).</summary>
		public static VoxelMipMode EffectiveVoxelMips(VoxelVolumeTextures volume)
		{
			switch (volume.Mode)
			{
				case VoxelMipMode.Anisotropic:
					return volume.Aniso != null && VoxelDirectionalSamplersAvailable(1) ? VoxelMipMode.Anisotropic : VoxelMipMode.Isotropic;
				case VoxelMipMode.SphericalHarmonics:
					return volume.SHX != null && VoxelDirectionalSamplersAvailable(3) ? VoxelMipMode.SphericalHarmonics : VoxelMipMode.Isotropic;
				default:
					return VoxelMipMode.Isotropic;
			}
		}

		/// <summary>Binds the published radiance cache for Engine/RadianceCache.glsl (an unavailable cache sets rcNearDistance 0).</summary>
		public static void SetRadianceCacheUniforms(ShaderProgram program)
		{
			RadianceCacheBinding cache = RadianceCache;
			if (!cache.Valid)
			{
				program.SetFloat("rcNearDistance", 0f);
				return;
			}

			program.SetTexture("RadianceCacheAtlas", cache.Atlas);
			program.SetVector3("rcGridMin", cache.GridMin);
			program.SetFloat("rcProbeSpacing", cache.ProbeSpacing);
			program.SetInt("rcProbesPerAxis", cache.ProbesPerAxis);
			program.SetInt3("rcScroll", cache.Scroll.X, cache.Scroll.Y, cache.Scroll.Z);
			program.SetInt("rcProbesPerRow", cache.ProbesPerRow);
			program.SetInt("rcProbeResolution", cache.ProbeResolution);
			program.SetVector2("rcAtlasSize", cache.AtlasSize);
			program.SetFloat("rcNearDistance", GI.RadianceCacheNearDistance);
			program.SetInt("rcFarShortcut", GI.RadianceCacheFarShortcut ? 1 : 0);
		}

		/// <summary>
		///     The GI's media volume for Engine/GIMedia.glsl (every program that traces the GI's cones or rays includes
		///     it): given when clouds contribute this frame and <paramref name="enabled" />, else switched off (the
		///     samplers then read nothing).
		/// </summary>
		public static void SetMediaUniforms(ShaderProgram program, bool enabled = true)
		{
			if (!MediaSamplersAvailable)
			{
				program.SetInt("giMediaActive", 0);
				return;
			}

			MediaBinding media = Media;
			bool active = enabled && media.Active && GI.Enabled;
			program.SetInt("giMediaActive", active ? 1 : 0);
			program.SetTexture("giMedia", active ? media.Texture : null);
			program.SetTexture("giMediaSun", active ? media.SunTexture : null);
			program.SetTexture("giMediaFacePlus", active ? media.FacePlusTexture : null);
			program.SetTexture("giMediaFaceMinus", active ? media.FaceMinusTexture : null);
			if (!active)
			{
				return;
			}

			program.SetInt("giMediaSides", GI.VolumeMediaSides ? 1 : 0);
			program.SetVector3("giMediaMin", media.Min);
			program.SetVector3("giMediaInvSize", media.InvSize);
			program.SetVector3("giMediaUsed", media.Used);
			program.SetVector3("giMediaExtent", media.Extent);
			program.SetFloat("giMediaVoxel", media.Voxel);
			program.SetFloat("giMediaMaxLod", media.MaxLod);
		}

		/// <summary>
		///     The camera's shadow maps for Engine/Shadows.glsl: whether this draw receives them, the atlas and its
		///     transmittance. Where each light's cascades are in the atlas is <see cref="CameraShadows" />, a uniform
		///     buffer the shadow pass uploaded this frame: bound here, nothing of it is uploaded per program.
		/// </summary>
		public static void SetShadowUniforms(ShaderProgram program, bool receiveShadows)
		{
			// Bound whatever the draw receives: a program must never read an unbound block.
			CameraShadows.Bind();
			bool enabled = receiveShadows && Shadows.Enabled && ShadowMap != null && ShadowCascades.TileCount > 0;
			program.SetInt("shadowsEnabled", enabled ? 1 : 0);
			if (!enabled)
			{
				return;
			}

			program.SetTexture("ShadowMap", ShadowMap);
			TransparentShadows.SetUniforms(program, ShadowTransmittance);
		}

		/// <summary>
		///     The traced shadows for Engine/RayTracedShadows.glsl: given to draws of the lighting camera's view (whose pixels
		///     the mask holds, <see cref="ScreenGIView" />) that receive shadows, while this frame has them
		///     (<see cref="RayShadows" />); switched off for every other draw.
		/// </summary>
		public static void SetRayShadowUniforms(ShaderProgram program, bool receiveShadows)
		{
			RayShadowBinding shadows = RayShadows;
			if (!shadows.Valid && !RayShadowBinding.EverPublished)
			{
				// Never traced in this process: every program still has its switches at 0.
				return;
			}

			bool enabled = receiveShadows && ScreenGIView && shadows.Valid;
			program.SetInt("rayShadowLocal", enabled && shadows.LocalSlots > 0 ? 1 : 0);
			program.SetInt("rayShadowDirectional", enabled ? shadows.DirectionalLights : 0);
			program.SetInt("rayShadowMapRest", enabled && shadows.DirectionalLights != 0 && DirectionalShadowMapsHoldRest ? 1 : 0);
			if (enabled)
			{
				program.SetInt("rayShadowDirectionalLayer", shadows.DirectionalLayer);
				program.SetTexture("RayShadowMask", shadows.Mask);
			}

			// A ray query variant traces its fragments' shadows itself (Engine/RayTracedShadows.glsl, LEL_SHADOW_RAYS)
			// through the casters' top level.
			if (program.TracesRays)
			{
				bool trace = enabled && TransparentShadowRays && shadows.TopLevel != null;
				program.SetInt("rayShadowTrace", trace ? 1 : 0);
				if (trace)
				{
					program.SetFloat("rayShadowLength", Rendering.Passes.RayTracedShadowPass.DirectionalRayLength);
					Camera camera = Camera.current ?? Camera.main;
					program.SetVector3("rayShadowCamera", camera != null ? camera.transform.position : Vector3.Zero);
					Gfx.Commands.SetAccelerationStructure(Rendering.Passes.RayTracedShadowPass.SceneBinding, shadows.TopLevel);
				}
			}
		}

		/// <summary>
		///     World position to shadow map texture space for Engine/Shadows.glsl: xy inside tile <paramref name="tile" />
		///     of an atlas of <paramref name="columns" /> x <paramref name="rows" /> tiles (row by row from the bottom
		///     left), z the depth 0..1.
		/// </summary>
		public static Matrix4 ShadowTextureMatrix(Matrix4 lightView, Matrix4 lightProjection, int tile, int columns, int rows)
		{
			float sx = 1f / columns;
			float sy = 1f / rows;
			return ShadowTextureMatrix(lightView, lightProjection, new Vector4(tile % columns * sx, tile / columns * sy, (tile % columns + 1) * sx, (tile / columns + 1) * sy));
		}

		/// <summary>
		///     World position to shadow map texture space for Engine/Shadows.glsl: xy inside the rectangle
		///     <paramref name="rect" /> of the atlas (texture coordinates: min.xy, max.xy), z the depth 0..1.
		/// </summary>
		public static Matrix4 ShadowTextureMatrix(Matrix4 lightView, Matrix4 lightProjection, Vector4 rect)
		{
			float sx = rect.Z - rect.X;
			float sy = rect.W - rect.Y;
			Matrix4 clipToTexture = Matrix4.CreateScale(0.5f * sx, 0.5f * sy, 0.5f) * Matrix4.CreateTranslation(rect.X + 0.5f * sx, rect.Y + 0.5f * sy, 0.5f);
			return lightView * lightProjection * clipToTexture;
		}

		/// <summary>giTraceMode of Engine/VoxelConeTracingCore.glsl: 0 voxel cones, 1 SDF detail, 2 SDF cones (voxel cones without the field).</summary>
		public static int TraceModeUniform(bool sdfAvailable)
		{
			if (!sdfAvailable)
			{
				return 0;
			}

			switch (GI.TraceMode)
			{
				case GITraceMode.SdfDetail: return 1;
				case GITraceMode.SdfCones: return 2;
				default: return 0;
			}
		}

		/// <summary>
		///     What the ray query variants of voxel cone tracing's programs trace (<see cref="VoxelRayTracingActive" />,
		///     Engine/VoxelConeTracingCore.glsl): the trace mode (<paramref name="traceMode" />, giTraceMode), the GI volume
		///     the rays keep to and the band a cone's visibility counts surfaces within (the distance field's, which is not
		///     built), and the scene's objects with their top level.
		/// </summary>
		public static void SetVoxelRayTracingUniforms(ShaderProgram program, Rendering.Lumen.LumenScene scene, int traceMode)
		{
			program.SetInt("giTraceMode", traceMode);
			program.SetFloat("giSdfDetailDistance", GI.SdfDetailDistance);
			program.SetVector3("sdfGridMin", GI.GridMin);
			program.SetFloat("sdfGridSize", GI.GridSize);
			program.SetInt("sdfResolution", GI.SdfResolution);
			program.SetFloat("sdfMaxDistance", GI.SdfBandVoxels * GI.SdfVoxelSize);
			program.SetInt("giConeRays", Math.Clamp(RayTracing.ConeRays, 1, RayTracingSettings.MaxConeRays));
			program.SetFloat("giConeRayReach", ConeRayReach > 0f ? ConeRayReach : 1e30f);
			program.SetInt("giConeHitPlane", ConeHitPlane ? 1 : 0);
			scene.SetUniforms(program);
		}

		/// <summary>
		///     How far voxel cone tracing's rays reach (Engine/VoxelConeTracingCore.glsl), in cone widths over the distance
		///     field's band: 4 stops them where the field's term in a sample's opacity falls under a sixteenth; 0 lets them
		///     run the whole cone. A measurement switch (TestGame rtconereach=).
		/// </summary>
		public static float ConeRayReach = 4f;

		/// <summary>
		///     Voxel cone tracing's rays take a sample's distance to the plane of the triangle the axis met (true), or along
		///     the axis (false, as before). A measurement switch (TestGame rtconeplane=).
		/// </summary>
		public static bool ConeHitPlane = true;

		/// <summary>
		///     Lumen's rays tell the object at a distance field hit from the field's object-id volume (one fetch: true, the
		///     normal path), or by testing every scene object (false). A measurement switch (TestGame objectids=); it was a
		///     hidden project setting until 2026-11-24.
		/// </summary>
		public static bool SdfObjectIdLookup = true;

		/// <summary>giTraceMode of voxel cone tracing's ray query variants: the project's trace mode (1 SDF detail, 2 SDF cones).</summary>
		public static int VoxelRayTraceMode => GI.TraceMode == GITraceMode.SdfDetail ? 1 : 2;

		/// <summary>
		///     Global distance field parameters for Engine/DistanceField.glsl. Shares the GI grid placement.
		/// </summary>
		public static void SetSdfUniforms(ShaderProgram program)
		{
			program.SetVector3("sdfGridMin", GI.GridMin);
			program.SetFloat("sdfGridSize", GI.GridSize);
			program.SetInt("sdfResolution", GI.SdfResolution);
			program.SetInt3("sdfScroll", GI.SdfScroll.X, GI.SdfScroll.Y, GI.SdfScroll.Z);
			program.SetInt("sdfMaxSteps", GI.SdfMaxSteps);
			program.SetFloat("sdfMaxDistance", GI.SdfBandVoxels * GI.SdfVoxelSize);
			program.SetTexture("GlobalSdf", GI.GlobalSdf);
			// Without the id volume the shaders fall back to testing every object (A/B switch, measurement).
			program.SetTexture("GlobalSdfObjectIds", SdfObjectIdLookup ? GI.GlobalSdfObjectIds : null);
		}

		#endregion

		#region PrivateMethods


		// A changed GI.Mode becomes the method only where the editor allows it (edit mode); while the game runs it is
		// reported once and ignored. The same for the hardware ray tracing setting, once it has been taken.
		private static void UpdateGIMethod()
		{
			if (hardwareRayTracing.HasValue && hardwareRayTracing.Value != (GI.HardwareRayTracing && GraphicsCapabilities.RayQueries))
			{
				if (AllowGIMethodChange)
				{
					hardwareRayTracing = DecideRayTracing();
				}
				else if (!rayTracingWarned)
				{
					rayTracingWarned = true;
					Debug.LogWarning("[GI] Hardware ray tracing cannot change while the game runs: the GI's rays keep their way until the next start");
				}
			}
			else
			{
				rayTracingWarned = false;
			}

			if (GI.Mode == GIMethod)
			{
				giMethodWarned = false;
				return;
			}

			if (AllowGIMethodChange)
			{
				Console.WriteLine($"[GI] Method {GIMethod} -> {GI.Mode}");
				giMethod = GI.Mode;
				giMethodWarned = false;
				return;
			}

			if (!giMethodWarned)
			{
				giMethodWarned = true;
				Debug.LogWarning($"[GI] The GI method cannot change while the game runs: {GIMethod} stays, {GI.Mode} applies at the next start");
			}
		}

		// A console line whenever what is traced besides Lumen's rays changes (shadows, reflections, voxel cones), and why not.
		private static void ReportRayTracing()
		{
			RayTracingSettings settings = RayTracing;
			bool rayQueries = GraphicsCapabilities.RayQueries;
			bool reflections = RayTracedReflections;
			int flags = (RayTracedLocalShadows ? 1 : 0) | (RayTracedDirectionalShadows ? 2 : 0) | (settings.SoftShadows ? 4 : 0) | (reflections ? 8 : 0) | (settings.Reflections ? 16 : 0)
				| (rayQueries ? 32 : 0) | (settings.SkipUnneededShadowMaps ? 64 : 0) | (TransparentShadowRays ? 128 : 0) | (SurfaceCacheTracedShadows ? 256 : 0)
				| (VoxelRayTracingActive ? 512 : 0) | (MaterialConeRays ? 1024 : 0) | (settings.ShadowedLocalLights << 12) | (settings.ConeRays << 20) | (settings.SoftShadowRays << 24);
			(int, float) state = (flags, settings.ReflectionMaxRoughness);
			if (rayTracingReported && state == rayTracingState)
			{
				return;
			}

			rayTracingReported = true;
			rayTracingState = state;
			if (!rayQueries)
			{
				if (settings.LocalLightShadows || settings.DirectionalLightShadows || settings.Reflections)
				{
					Console.WriteLine("[RayTracing] Shadows and reflections: not traced (the graphics device has no ray queries): local lights unshadowed, directional lights by shadow maps, reflections from the GI");
				}

				return;
			}

			bool localTraced = RayTracedLocalShadows;
			bool directionalTraced = RayTracedDirectionalShadows;
			string local = localTraced ? $"local lights traced (up to {Math.Clamp(settings.ShadowedLocalLights, 1, RayTracingSettings.MaxShadowedLocalLights)} at once)" : "local lights unshadowed";
			string directional = directionalTraced
				? "directional lights traced on opaque surfaces" + (settings.DirectionalLightShadows ? "" : " (a discrete GPU)") + (settings.SkipUnneededShadowMaps ? ", their maps only for what still reads them" : ", their maps drawn as well")
				: "directional lights by shadow maps";
			int softRays = Math.Clamp(settings.SoftShadowRays, 1, RayTracingSettings.MaxSoftShadowRays);
			string soft = localTraced || directionalTraced ? settings.SoftShadows ? $", soft by the lights' size ({softRays} ray{(softRays == 1 ? "" : "s")} a pixel, nothing over frames)" : ", hard" : "";
			string transparent = TransparentShadowRays ? ", transparent surfaces trace theirs (hard)" : localTraced || directionalTraced ? ", transparent surfaces untraced" : "";
			string cards = HardwareRayTracingActive ? SurfaceCacheTracedShadows ? ", surface cache's directional shadows traced" : ", surface cache's directional shadows by maps" : "";
			string reflection = reflections ? $"glossy surfaces traced (roughness up to {settings.ReflectionMaxRoughness:0.##})"
				: settings.Reflections ? "from the GI (they trace with Lumen's hardware ray tracing only)" : "from the GI";
			string cones = VoxelRayTracingActive
				? $" | voxel cones: {Math.Clamp(settings.ConeRays, 1, RayTracingSettings.MaxConeRays)} ray{(settings.ConeRays > 1 ? "s" : "")} each through the triangles"
				  + (MaterialConeRays ? ", the materials' own cones too" : ", the materials' own as voxel cones")
				: "";
			Console.WriteLine($"[RayTracing] Shadows: {local}, {directional}{soft}{transparent}{cards} | reflections: {reflection}{cones}");
		}

		// Whether Lumen's rays trace with ray queries, and a console line that says which way and why.
		private static bool DecideRayTracing()
		{
			bool available = GraphicsCapabilities.RayQueries;
			bool used = GI.HardwareRayTracing && available;
			string device = GraphicsDevice.Current != null ? Gfx.Capabilities.ApiVersion + ", " + Gfx.Capabilities.Renderer : "no graphics device yet";
			if (used)
			{
				Console.WriteLine($"[GI] Rays: hardware ray tracing (ray queries through the scene's triangles, no distance fields built unless asked for; {device})");
			}
			else if (!GI.HardwareRayTracing)
			{
				Console.WriteLine("[GI] Rays: distance fields (Hardware Ray Tracing is off in Project Settings > Lighting)");
			}
			else
			{
				Console.WriteLine($"[GI] Rays: distance fields (the graphics device has no ray queries: {device})");
			}

			return used;
		}

		#endregion

		#region NestedTypes

		/// <summary>
		///     A set of directional shadow maps in one atlas (the camera's this frame, <see cref="ShadowCascades" />; a GI
		///     pass's grid-covering ones): every shadowed light's cascades as tiles. A camera cascade covers a slice of the
		///     view up to the shadow distance. Lights are indexed as <see cref="DirectionalLightBuffer.Shining" />.
		/// </summary>
		public sealed class ShadowCascadeData
		{
			/// <summary>Cascades of one light at most.</summary>
			public const int MaxCount = 4;

			public const int MaxLights = DirectionalLight.MaxLights;

			/// <summary>Tiles of the atlas at most (every light's cascades).</summary>
			public const int MaxTiles = MaxCount * MaxLights;

			/// <summary>Tiles in use, 0 when there is no shadow map this frame.</summary>
			public int TileCount;

			/// <summary>Per light: its first tile.</summary>
			public readonly int[] LightFirst = new int[MaxLights];

			/// <summary>Per light: its cascades, 0 when it casts no shadows.</summary>
			public readonly int[] LightCount = new int[MaxLights];

			/// <summary>World -> the tile of the map (<see cref="ShadowTextureMatrix(Matrix4, Matrix4, Vector4)" />).</summary>
			public readonly Matrix4[] Matrices = new Matrix4[MaxTiles];

			/// <summary>xyz = center, w = squared radius inside which a receiver uses the cascade (world units).</summary>
			public readonly Vector4[] Spheres = new Vector4[MaxTiles];

			/// <summary>The tile in the atlas's texture coordinates (min.xy, max.xy).</summary>
			public readonly Vector4[] Rects = new Vector4[MaxTiles];

			/// <summary>Shadows fade out toward <see cref="FadeDistance" /> from <see cref="FadeCenter" /> (the camera); 0: no fade.</summary>
			public Vector3 FadeCenter;

			public float FadeDistance;

			/// <summary>The main light's cascades (light 0), 0 when it has no shadow map this frame.</summary>
			public int Count => LightCount[0];

			/// <summary>No maps: no tiles, no light with cascades.</summary>
			public void Clear()
			{
				TileCount = 0;
				Array.Clear(LightFirst, 0, MaxLights);
				Array.Clear(LightCount, 0, MaxLights);
				FadeDistance = 0f;
			}
		}

		/// <summary>Textures and layout of a frame's radiance cache (see <see cref="RadianceCache" />).</summary>
		public struct RadianceCacheBinding
		{
			public bool Valid;

			/// <summary>Octahedral radiance maps of the probes (rgb radiance, a = hit distance + 1).</summary>
			public GpuTexture Atlas;

			/// <summary>Second-order spherical harmonics of every probe, 7 RGBA layers (Engine/RadianceCacheSH.shader).</summary>
			public GpuTexture SH;

			public Vector3 GridMin;
			public float ProbeSpacing;
			public int ProbesPerAxis;

			/// <summary>The probe slot of grid coordinate 0 per axis: the probes are stored toroidally (Engine/RadianceCache.glsl).</summary>
			public Vector3i Scroll;
			public int ProbesPerRow;
			public int ProbeResolution;
			public Vector2 AtlasSize;
		}

		/// <summary>
		///     A frame's traced shadows (see <see cref="RayShadows" />): per pixel of the lighting camera's view, how much of
		///     each traced light reaches the surface there (0..1), in a 2D array texture: first the local lights' slots
		///     (slot s in layer s / 4, channel s % 4; a light's slot is in the light list, Engine/Lights.glsl), then a layer
		///     of the directional lights (light i in channel i).
		/// </summary>
		public struct RayShadowBinding
		{
			/// <summary>Some frame of this process published a mask: programs may have their switches on.</summary>
			public static bool EverPublished;

			public GpuTexture Mask;

			/// <summary>Local light slots in use (0: no local light is traced).</summary>
			public int LocalSlots;

			/// <summary>Bit i: directional light i's shadow is traced (layer <see cref="DirectionalLayer" />, channel i).</summary>
			public int DirectionalLights;

			/// <summary>The layer of the directional lights (after the local slots' layers).</summary>
			public int DirectionalLayer;

			/// <summary>The shadow casters the mask was traced through (surfaces outside the view's depth trace through them too).</summary>
			public GpuAccelerationStructure TopLevel;

			public bool Valid => Mask != null && (LocalSlots > 0 || DirectionalLights != 0);
		}

		/// <summary>
		///     A frame's GI media volume (see <see cref="Media" />): a world-aligned cube of voxels with levels, rgb the
		///     light the clouds send out along a path across one voxel (premultiplied by a), a how much of that path they
		///     cover (each level's voxels are the clouds in them as they look from outside: Engine/Volumetrics/VolumetricMediaMip.shader);
		///     a second texture of the directional lights' part of that light (how much of it, and which way it is
		///     scattered on: clouds are brighter seen against the light); and two of how the clouds look from each of
		///     the six sides and how much they cover along each axis. Only the part <see cref="Used" /> ..
		///     <see cref="Used" /> + <see cref="Extent" /> holds clouds.
		/// </summary>
		public struct MediaBinding
		{
			public bool Active;
			public GpuTexture Texture;
			public GpuTexture SunTexture;

			/// <summary>
			///     The light's luminance as the clouds look from the + side of x, y, z and from the - side (the levels above
			///     the finest): a thick cloud lit from one side is bright from there, dark from behind.
			/// </summary>
			public GpuTexture FacePlusTexture;
			public GpuTexture FaceMinusTexture;

			/// <summary>World position of the texture's first corner.</summary>
			public Vector3 Min;

			/// <summary>1 / the world size of the whole texture.</summary>
			public Vector3 InvSize;

			/// <summary>World position of the first corner of the part in use (it sits in the texture's middle).</summary>
			public Vector3 Used;

			/// <summary>World size of the part in use (from <see cref="Used" />).</summary>
			public Vector3 Extent;

			/// <summary>World units per texel.</summary>
			public float Voxel;

			/// <summary>The coarsest mip level.</summary>
			public float MaxLod;
		}

		public class LightProperties
		{
			#region PublicFields

			public string ColorName;
			public string StrengthName;
			public string ShineName;
			public string DirName;
			public string PosName;
			public Color4 Color = Color4.White;
			public Vector3 Color3;
			public float Strength;
			public float Shine;
			public Vector3 Direction;
			public Vector3 Position;

			#endregion

			#region Constructors

			public LightProperties(string viewPos)
			{
				StrengthName = "LSpecular.specStrength";
				ShineName = "LSpecular.specShine";
				DirName = viewPos;
			}

			public LightProperties(string colorName, string strengthName)
			{
				ColorName = colorName;
				StrengthName = strengthName;
			}

			public LightProperties(string colorName, string strengthName, string posName)
			{
				ColorName = colorName;
				StrengthName = strengthName;
				DirName = posName;
			}

			#endregion
		}

		#endregion
	}

	/// <summary>
	///     Directional shadow map quality, project-wide (part of <see cref="ProjectSettings" />); its reach comes
	///     from the active scene (<see cref="Distance" />, <see cref="DepthRange" />). The camera's map is split into
	///     cascades, as in Unity: each covers a slice of the view up to the shadow distance, the near ones small and
	///     therefore sharp.
	/// </summary>
	[Serializable]
	public sealed class ShadowSettings
	{
		#region PublicFields

		[Tooltip("Lights cast shadows: the directional lights through their shadow maps (or traced), the local lights where they are traced. Off: no shadows at all")]
		public bool Enabled = true;

		/// <summary>
		///     Resolution of the camera shadow map. With cascades it is an atlas: two get half of it each (side by
		///     side, the map half as tall), four a quarter each (2 x 2).
		/// </summary>
		[Tooltip("Resolution of the first directional light's shadow map. With cascades it is an atlas: two get half of it each, four a quarter each (2 x 2)")]
		public int MapSize = 2048;

		/// <summary>
		///     Receivers move this many shadow-map texels toward the light before the depth comparison, against shadow
		///     acne (too much detaches the shadows from their casters). Scaled by the soft filter's radius, as in Unity.
		/// </summary>
		[Tooltip("Receivers move this many shadow map texels towards the light before the comparison, against shadow acne (too much detaches the shadows from their casters)")]
		public float DepthBiasTexels = 1f;

		/// <summary>Receivers move this many texels along their normal, the more the more grazing the light (scaled like the depth bias).</summary>
		[Tooltip("Receivers move this many texels along their normal, the more the more grazing the light")]
		public float NormalBiasTexels = 1f;

		[Tooltip("How many directional lights cast shadows at once: the main light first, then the brightest that ask (Cast Shadows on the light). Every one renders the scene again into its cascades")]
		[Range(1, DirectionalLight.MaxLights)]
		public int ShadowedLights = 2;

		[Tooltip("Resolution of the shadow map of each directional light after the first that casts shadows (an atlas of its cascades, as Map Size is the first light's): half the first light's by default, so their shadows are a little softer")]
		public int AdditionalLightMapSize = 1024;

		[Tooltip("Cascades of each directional light after the first that casts shadows. Fewer cost less (every cascade renders the casters again) and blur the shadows near the camera")]
		public ShadowCascadeCount AdditionalLightCascades = ShadowCascadeCount.Four;

		// The editor draws the splits on a bar right below the cascade count (the split fields are hidden).

		[Tooltip("Cascades of the first directional light's map: more keep the shadows sharp near the camera and reaching far, each renders the casters again. The bar below sets where each begins")]
		public ShadowCascadeCount Cascades = ShadowCascadeCount.Four;

		/// <summary>With two cascades: where the second begins, as a fraction of the shadow distance.</summary>
		[HideInInspector] public float TwoCascadeSplit = 0.333f;

		/// <summary>With four cascades: where the second, third and fourth begin, as increasing fractions of the shadow distance.</summary>
		[HideInInspector] public Vector3 FourCascadeSplits = new Vector3(0.067f, 0.2f, 0.467f);

		/// <summary>
		///     The active scene's shadow distance (<see cref="SceneShadowSettings" />): shadows reach this far from the
		///     camera and fade out over the last tenth.
		/// </summary>
		public float Distance
		{
			get => Lighting.SceneShadows.Distance;
			set => Lighting.SceneShadows.Distance = value;
		}

		/// <summary>The active scene's reach of the shadow casters toward the light from a cascade's center (and as far behind it).</summary>
		public float DepthRange
		{
			get => Lighting.SceneShadows.DepthRange;
			set => Lighting.SceneShadows.DepthRange = value;
		}

		#endregion
	}

	/// <summary>How many cascades the camera shadow map is split into (<see cref="ShadowSettings.Cascades" />).</summary>
	public enum ShadowCascadeCount
	{
		One = 1,
		Two = 2,
		Four = 4
	}

	/// <summary>
	///     Global illumination, project-wide (part of <see cref="ProjectSettings" />): the method (voxel cone tracing
	///     or Lumen) and its tunables, plus the runtime volume the passes publish ([NonSerialized]). Whether the
	///     active scene uses GI, its volume and its strengths come from the scene (<see cref="SceneGISettings" />,
	///     reached through the properties of the same names).
	/// </summary>
	[Serializable]
	public sealed class GlobalIlluminationSettings
	{
		#region PublicFields

		// ---- The active scene's part (SceneGISettings) ----

		/// <summary>The active scene uses global illumination.</summary>
		public bool Enabled
		{
			get => Lighting.SceneGI.Enabled;
			set => Lighting.SceneGI.Enabled = value;
		}

		/// <summary>World-space edge length of the active scene's cubic GI volume.</summary>
		public float GridSize
		{
			get => Lighting.SceneGI.GridSize;
			set => Lighting.SceneGI.GridSize = value;
		}

		/// <summary>The active scene's volume center when <see cref="FollowCamera" /> is off.</summary>
		public Vector3 Center
		{
			get => Lighting.SceneGI.Center;
			set => Lighting.SceneGI.Center = value;
		}

		/// <summary>Center the volume on the camera (snapped to voxels) instead of <see cref="Center" />.</summary>
		public bool FollowCamera
		{
			get => Lighting.SceneGI.FollowCamera;
			set => Lighting.SceneGI.FollowCamera = value;
		}

		/// <summary>With <see cref="FollowCamera" />: the volume's center this far along the camera's view direction.</summary>
		public float FollowCameraLookAhead
		{
			get => Lighting.SceneGI.FollowCameraLookAhead;
			set => Lighting.SceneGI.FollowCameraLookAhead = value;
		}

		public float DiffuseStrength
		{
			get => Lighting.SceneGI.DiffuseStrength;
			set => Lighting.SceneGI.DiffuseStrength = value;
		}

		public float SpecularStrength
		{
			get => Lighting.SceneGI.SpecularStrength;
			set => Lighting.SceneGI.SpecularStrength = value;
		}

		public float OcclusionStrength
		{
			get => Lighting.SceneGI.OcclusionStrength;
			set => Lighting.SceneGI.OcclusionStrength = value;
		}

		/// <summary>Weight of the voxel volume's bounces (see <see cref="SceneGISettings.BounceStrength" />).</summary>
		public float BounceStrength
		{
			get => Lighting.SceneGI.BounceStrength;
			set => Lighting.SceneGI.BounceStrength = value;
		}

		/// <summary>Radiance from outside the scene seen by cones that escape (linear RGB).</summary>
		public Vector3 SkyRadiance
		{
			get => Lighting.SceneGI.SkyRadiance;
			set => Lighting.SceneGI.SkyRadiance = value;
		}

		// ---- Project-wide ----

		// Fields marked [GIMethod] are read by one method only; the others by both. The editor's Project Settings >
		// Lighting lays them out by what they belong to and shows each only while it changes something
		// (ProjectSettingsWindow.DrawLighting): keep that in step when a field is added or what reads it changes.

		/// <summary>Voxels per axis. Memory is Resolution^3 * 8 bytes (RGBA16F) plus mips.</summary>
		[Tooltip("Voxels of the GI volume along each axis: finer light and shadow in the GI, memory and voxelization cost by the cube (128: about 100 MB)")]
		[GIMethod(GIMode.VoxelConeTracing)] public int Resolution = 128;

		/// <summary>Maximum cone length in world units. 0 uses the grid size.</summary>
		[Tooltip("How far a cone looks for light, in world units: shorter is cheaper and leaves out far surfaces. 0: the GI volume's size")]
		[GIMethod(GIMode.VoxelConeTracing)] public float ConeMaxDistance;

		/// <summary>
		///     Trace cones once per reduced-resolution pixel (GIResolvePass) instead of per material fragment.
		///     Requires the geometry prepass. Roughly 1 / ResolveScale^2 fewer cone traces.
		/// </summary>
		[Tooltip("The cones are traced once per pixel of a smaller image of the screen and filtered (Resolve Scale), instead of by every material for every pixel it draws: several times cheaper. Transparent surfaces and the other cameras of a stack always trace their own")]
		[GIMethod(GIMode.VoxelConeTracing)] public bool ScreenSpaceResolve = true;

		/// <summary>Resolution of the voxel GI resolve relative to the screen (0.5 = half width and height).</summary>
		[Tooltip("The resolve's size against the screen (before super sampling): 0.5 is half the width and height, a quarter of the cones")]
		[Range(0.25f, 1f)]
		[GIMethod(GIMode.VoxelConeTracing)] public float ResolveScale = 0.5f;

		/// <summary>
		///     Turn the six-cone sets around the normal and move their samples along the cones by a hash of the world
		///     position (the screen-space resolve per <see cref="ConeJitterCellSize" /> cell, the volume's bounces per
		///     voxel or bounce cell). Six fixed cones print small bright emitters onto nearby surfaces as rings and blobs;
		///     jittered, the prints become noise the resolve filter (<see cref="ResolveFilterPasses" />) and the mips
		///     average away. Anchored in the world: the same for every frame of a still scene, carried along by the
		///     surfaces when the camera moves.
		/// </summary>
		[Tooltip("The cones are turned around the normal and their samples moved along them by a hash of the world position, so small bright emitters do not print rings and blobs on nearby surfaces: the prints become noise the resolve's filter and the mips average away. Anchored in the world: the same in every frame of a still scene")]
		[GIMethod(GIMode.VoxelConeTracing)] public bool ConeJitter = true;

		/// <summary>
		///     World size of the cells sharing one cone jitter in the screen-space resolve; 0 = half a voxel. Smaller cells
		///     cost more (neighbouring pixels trace different directions: 5 cm +1.2 ms, 10 cm +0.65 ms, 20 cm +0.4 ms on
		///     the test room), larger ones leave blotches the filter cannot reach.
		/// </summary>
		[Tooltip("World size of the cells that share one turn of the cones in the resolve; 0: half a voxel. Smaller cells cost more (neighbouring pixels trace other directions), larger ones leave blotches the filter cannot reach")]
		[GIMethod(GIMode.VoxelConeTracing)] public float ConeJitterCellSize;

		/// <summary>
		///     Passes of the edge-aware a-trous filter over the voxel GI resolve's diffuse (3x3 taps 1, 2, 4, 8, ...
		///     texels apart, weighted by normal agreement and distance from the centre's plane; spatial only). 0 = off.
		///     A fifth pass (taps 16 texels apart) copies shadow edges to 16-texel offsets: visible doubled, banded shadows.
		/// </summary>
		[Tooltip("Passes of the edge-aware filter over the resolve's diffuse light (taps 1, 2, 4, 8 texels apart, within the same surface; nothing over frames). 0: unfiltered. A fifth pass would copy shadow edges 16 texels away")]
		[Range(0, 4)]
		[GIMethod(GIMode.VoxelConeTracing)] public int ResolveFilterPasses = 4;

		/// <summary>
		///     Re-voxelize dynamic (non-static) objects every N frames; Lumen rebuilds the dynamic part of the global
		///     distance field at the same rate. 1 = every frame.
		/// </summary>
		[Tooltip("Moving (non-static) objects are put into the GI every this many frames (voxel cone tracing: voxelized; Lumen: the distance field's dynamic part). 1: every frame. More is cheaper and lets the GI trail behind them")]
		[Range(1, 8)]
		public int DynamicUpdateInterval = 1;

		/// <summary>Recompute voxel lighting (sun, shadows, bounce) every N frames. 1 = every frame.</summary>
		[Tooltip("The volume's light (lights, shadows, bounces) is worked out every this many frames, kept as it was between. 1: every frame")]
		[Range(1, 8)]
		[GIMethod(GIMode.VoxelConeTracing)] public int LightingUpdateInterval = 1;

		/// <summary>
		///     Resolution of the shadow map covering the whole GI volume, used when lighting voxels (voxel cone
		///     tracing) or surface cache cards (Lumen).
		/// </summary>
		[Tooltip("Resolution of the directional lights' shadow maps that cover the whole GI volume, which the GI is lit through (voxel cone tracing: the voxels; Lumen: the surface cache's cards)")]
		public int GridShadowMapSize = 1024;

		/// <summary>
		///     Indirect bounces computed in the voxel volume every frame: the volume is lit (sun and emission), then lit
		///     again this many times, each pass tracing the one before. Nothing is carried over from earlier frames (no
		///     lag, no ghosting); every iteration costs one light injection and its mips. 0 = direct light and emission.
		///     The materials' own cone gather adds one more bounce on top.
		/// </summary>
		[Tooltip("Bounces of light worked out in the volume every frame, each tracing the one before (nothing carried over from earlier frames); the surfaces' own cones add one more. 0: the volume holds direct light and emission only. Each costs a light injection and its mips. The scene's Bounce Strength scales them (0 skips them)")]
		[Range(0, 4)]
		[GIMethod(GIMode.VoxelConeTracing)] public int BounceIterations = 2;

		/// <summary>
		///     Bounces per 2x2x2 voxels: the hemisphere cones traced once per group of voxels with geometry, around their
		///     average normal (exact on flat surfaces, averaged at edges), several times cheaper than
		///     <see cref="BounceConeLayout" /> from every voxel. Off traces from every voxel.
		/// </summary>
		[Tooltip("The bounces' six cones are traced once per 2 x 2 x 2 voxels with geometry, around their mean normal (exact on flat surfaces, averaged at edges): several times cheaper than tracing from every voxel")]
		[GIMethod(GIMode.VoxelConeTracing)] public bool BounceCells = true;

		/// <summary>
		///     Without <see cref="BounceCells" />: what each voxel traces for a bounce, six cones over its hemisphere or one
		///     wide cone along its normal (cheaper, coarser). Bounce cells always trace six. (It was the int BounceCones, whose
		///     values other than 1 and 6 traced the same: a new name, so an old document's number is not read as the enum.)
		/// </summary>
		[Tooltip("What every voxel traces for a bounce: six cones over its hemisphere, or one wide cone along its normal (cheaper, coarser)")]
		[GIMethod(GIMode.VoxelConeTracing)] public VoxelBounceCones BounceConeLayout = VoxelBounceCones.Six;

		/// <summary>
		///     Directional shadow samples per voxel when lighting the volume: four spread over the voxel's surface (a voxel
		///     half in shadow gets half the light, so the GI's shadow edges are smooth and do not crawl voxel by voxel), or
		///     one at its centre.
		/// </summary>
		[Tooltip("Each voxel takes the directional lights' shadow at four points of its surface: a voxel half in shadow gets half the light, so the GI's shadow edges are smooth and do not crawl voxel by voxel as things move. Off: one point, cheaper")]
		[GIMethod(GIMode.VoxelConeTracing)] public bool SoftVoxelShadows = true;

		/// <summary>
		///     Coverage voxelization: triangles are rasterized with multisampling and splatted over the voxels nearest
		///     along the projection axis, weighted by the covered area; albedo, normal and emission are weighted averages
		///     (order independent) and the occupancy follows the coverage. Objects then move through the volume smoothly
		///     instead of jumping voxel by voxel. Off = one sample per voxel column, the last fragment wins.
		/// </summary>
		[Tooltip("Surfaces fill the voxels by how much of them they cover, splatted over the nearest voxels along their axis (colour, normal and emission averaged by area), so objects move through the volume smoothly instead of jumping voxel by voxel. Off: one sample per voxel column, the last surface wins")]
		[GIMethod(GIMode.VoxelConeTracing)] public bool VoxelCoverage = true;

		/// <summary>
		///     <see cref="VoxelCoverage" />: a voxel's occupancy is its splatted weight times this (clamped to 1). 2 makes a
		///     surface between two voxel centres fill both, so a wall always stops a cone like one opaque layer, but the
		///     amount of a moving object in the volume then swings with its position within a voxel (one to two layers:
		///     emitters pulse as they cross voxels). 1 keeps that amount constant.
		/// </summary>
		[Tooltip("A voxel's opacity is its covered weight times this. 2: a surface between two voxel centres fills both, so a wall always stops a cone, but a moving object's amount swings as it crosses voxels (emitters pulse). 1: that amount stays constant, thin walls let some light through")]
		[Range(1f, 2f)]
		[GIMethod(GIMode.VoxelConeTracing)] public float CoverageOccupancyScale = 2f;

		/// <summary>
		///     <see cref="VoxelCoverage" />: how a surface is splatted over the voxels along its projection axis: two
		///     (linear tent) or three (quadratic B-spline, smoother as objects move, a third more atomics).
		/// </summary>
		[Tooltip("How a surface is spread along its axis: over two voxels (linear), or three (quadratic: smoother as objects move, a third more work)")]
		[GIMethod(GIMode.VoxelConeTracing)] public VoxelCoverageSplat CoverageSplat = VoxelCoverageSplat.Linear;

		/// <summary>
		///     <see cref="VoxelCoverage" /> where the graphics device rasterizes conservatively
		///     (<see cref="Graphics.DeviceCapabilities.ConservativeRasterization" />: Vulkan on most GPUs): one fragment per
		///     voxel column a triangle touches, its coverage the exact area of the triangle inside the column, instead of
		///     eight samples per column (a sliver between the samples counted nothing, every column's coverage a multiple
		///     of an eighth). Off, or elsewhere: multisampled.
		/// </summary>
		[Tooltip("Coverage with conservative rasterization where the graphics device has it (Vulkan on most GPUs): every voxel column a triangle touches counts the exact area of the triangle in it, where multisampling counts eight points per column. Elsewhere, or off: multisampled")]
		[GIMethod(GIMode.VoxelConeTracing)] public bool ConservativeVoxelization = true;

		/// <summary>
		///     What the voxel radiance mips keep of direction (see <see cref="VoxelMipMode" />). Isotropic mips average
		///     both sides of a wall thinner than a cell: a cone sees half the light of a lit interior wall, and the light
		///     of a sunlit exterior leaks in.
		/// </summary>
		[Tooltip("What the volume's coarser levels keep of the direction surfaces face. Isotropic: averages (cheapest; both sides of a thin wall mix, light leaks). Anisotropic: six views a level (a wall's near side hides its far side; the coarse levels change in steps as objects move). Spherical Harmonics: a gradient a texel (smooth as objects move, facing surfaces told apart)")]
		[GIMethod(GIMode.VoxelConeTracing)] public VoxelMipMode VoxelMips = VoxelMipMode.Anisotropic;

		/// <summary>
		///     <see cref="VoxelMipMode.Anisotropic" />: directional views for this many mip levels above the voxels (each
		///     twice the size of the last, all of them by default); the cones read isotropic mips above them, blended over
		///     one level. Most of the light the directional views keep (a room's walls seen without their dark outer side)
		///     is in the coarse levels, but those also change in steps while objects move (which half of a cell metres
		///     wide an object is in decides what it hides): a faint pulse of the whole GI every few voxels of motion. 3
		///     keeps motion as smooth as isotropic mips, at most of the isotropic mips' loss of light.
		/// </summary>
		[Tooltip("Levels above the voxels that keep six views (all of them at the most); the cones read averages above them. Fewer: motion as smooth as isotropic mips, with more of their light leaking")]
		[Range(1, 16)]
		[GIMethod(GIMode.VoxelConeTracing)] public int AnisotropicMipLevels = 16;

		/// <summary>
		///     Incremented by <see cref="InvalidateStatic" /> (call it after moving or re-materialing a static
		///     renderer). Every pass with a static cache (voxel geometry, global SDF) rebuilds it when the version
		///     differs from the one it last built, so several renderers (editor views) each rebuild their own.
		///     Grid and resolution changes are detected by the passes themselves. Lighting changes never require a
		///     rebuild: light is injected every frame.
		/// </summary>
		[NonSerialized] public int StaticVersion;

		// ---- Which GI pipeline runs ----

		/// <summary>
		///     The project's GI method. It is chosen before the game runs: the passes read <see cref="Lighting.GIMethod" />,
		///     which keeps the method the game started with.
		/// </summary>
		public GIMode Mode = GIMode.Lumen;

		/// <summary>Voxel cone tracing runs: the active scene uses GI and it is the method (<see cref="Lighting.GIMethod" />).</summary>
		public bool VoxelConeTracingActive => Enabled && Lighting.GIMethod == GIMode.VoxelConeTracing;

		/// <summary>Lumen runs: the active scene uses GI and it is the method (<see cref="Lighting.GIMethod" />).</summary>
		public bool LumenActive => Enabled && Lighting.GIMethod == GIMode.Lumen;

		/// <summary>
		///     These settings can read distance fields, on some machine: Lumen, or voxel cone tracing in an SDF trace mode
		///     (<see cref="TraceMode" />; <see cref="GITraceMode.VoxelCones" /> never does). Builds bake the meshes' fields and
		///     the editor's import makes them only then. <see cref="HardwareRayTracing" /> does not count: a game's players
		///     without ray queries trace the fields. Settings changed later (a game's script, the project's) cost no
		///     correctness: a field that was not baked is built on first use.
		/// </summary>
		public bool UsesDistanceFields => TracesDistanceFields(Mode);

		private bool TracesDistanceFields(GIMode method) => method == GIMode.Lumen || TraceMode != GITraceMode.VoxelCones;

		/// <summary>
		///     The global distance field is built (and with it the meshes' fields): by a method that traces it
		///     (<see cref="UsesDistanceFields" />), unless that method's rays trace the scene's triangles (<see cref="Lighting.HardwareRayTracing" />:
		///     <see cref="Lighting.HardwareRayTracingActive" />, <see cref="Lighting.VoxelRayTracingActive" />); then only
		///     while something else asks for it (<see cref="Lighting.DistanceFieldRequested" />: effects that collide with
		///     it, its debug view). The one place that decides it: the distance field passes, the GI's scene (whether objects
		///     keep fields) and the renderer's releases read this.
		/// </summary>
		public bool DistanceFieldActive => Enabled
			&& TracesDistanceFields(Lighting.GIMethod)
			&& (!Lighting.HardwareRayTracing || Lighting.DistanceFieldRequested);

		// ---- Lumen's rays (Engine/SceneRayQuery.glsl, SceneRayTracing) ----

		/// <summary>
		///     Lumen's rays (screen probes, radiance cache probes, surface cache radiosity, the local lights' GI shadows) and
		///     voxel cone tracing's distance field parts (<see cref="GITraceMode.SdfDetail" />'s near field,
		///     <see cref="GITraceMode.SdfCones" />' visibility) trace the scene's triangles with ray queries where the graphics
		///     device has them; elsewhere, or off, they trace the distance fields. Read once with the method
		///     (<see cref="Lighting.HardwareRayTracing" />). The editor draws it in each method's section with that method's
		///     own description.
		/// </summary>
		[Tooltip("The GI's rays trace the scene's triangles with the GPU's ray tracing where the graphics device has it (Vulkan on a GPU with ray queries); elsewhere, or off, they trace the distance fields. Taken when the GI first runs, like the method: it does not change while the game runs")]
		public bool HardwareRayTracing = true;

		// ---- Lumen surface cache (SurfaceCachePass) ----

		[GIMethod(GIMode.Lumen)] public int SurfaceCacheAtlasSize = 1024;

		/// <summary>Card texels per world meter.</summary>
		[GIMethod(GIMode.Lumen)] public int SurfaceCacheTexelsPerMeter = 6;

		[GIMethod(GIMode.Lumen)] public int SurfaceCacheMaxCardSize = 96;

		/// <summary>Constant history weight of the radiosity probes per update when RadiosityMaxHistorySamples is 0.</summary>
		[GIMethod(GIMode.Lumen)] public float RadiosityBlend = 0.9f;

		/// <summary>
		///     Sample-count accumulation of the radiosity probes once the scene has been quiet for
		///     RadianceCacheIdleAfterFrames: the history weight grows with the samples held up to this cap (0 = the
		///     constant RadiosityBlend instead).
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float RadiosityMaxHistorySamples = 64f;

		/// <summary>Cap of the radiosity probe history while the scene is changing or has just changed (short lag).</summary>
		[GIMethod(GIMode.Lumen)] public float RadiosityMovingHistorySamples = 16f;

		/// <summary>
		///     While the scene is quiet (see RadianceCacheIdleAfterFrames) only 1 / this of the radiosity probe rows
		///     is refreshed per frame, round robin. 1 = always refresh everything.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public int RadiosityIdleDivisor = 4;

		// ---- Lumen screen probe gather (ScreenProbeGatherPass) ----

		/// <summary>
		///     Resolution of the Lumen screen probe integration relative to the screen. 1 = per pixel, as in Lumen: at
		///     lower values detail smaller than two pixels (distant small objects) gets the blended lighting of its
		///     neighbours and turns into mush. Costs about 0.7 ms more than 0.5 on the Intel iGPU at 1280x720.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ScreenProbeResolveScale = 1f;

		/// <summary>Pixels between screen probes.</summary>
		[GIMethod(GIMode.Lumen)] public int ProbeSpacing = 16;

		/// <summary>
		///     Adaptive probe placement (Lumen): extra probes where the uniform grid cannot be interpolated (thin
		///     geometry, silhouettes), placed hierarchically at ProbeSpacing / 2 and / 4 pixel steps.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public bool ProbeAdaptivePlacement = true;

		/// <summary>Capacity of adaptive probes as a fraction of the uniform probe count.</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeAdaptiveFraction = 0.5f;

		/// <summary>A candidate pixel gets an adaptive probe when its interpolation weight from existing probes is below this.</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeAdaptiveMinCoverage = 0.05f;

		/// <summary>
		///     The finest adaptive placement level only visits screen tiles the coarser level flagged (a candidate
		///     below 0.5 coverage, or a finer candidate on another surface). Pays off in views dominated by large flat
		///     surfaces; in the test scene the flagging costs as much as it saves, so it is off by default.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public bool ProbeAdaptiveFlaggedRefine = false;

		[GIMethod(GIMode.Lumen)] public bool ProbeSpatialFilter = true;

		/// <summary>
		///     Passes of the spatial probe filter: each widens its kernel (less noise, no added lag, ~0.2 ms on the Intel
		///     iGPU) but also softens the GI (measured: two passes flatten the emitters' light pools by a few percent).
		/// </summary>
		[GIMethod(GIMode.Lumen)] public int ProbeSpatialFilterPasses = 1;

		/// <summary>Per-frame jitter of probe anchors and ray directions (needed for convergence; off = diagnostics).</summary>
		[GIMethod(GIMode.Lumen)] public bool ProbeJitter = true;

		/// <summary>
		///     How far a probe's anchor pixel moves inside its cell from frame to frame, as a fraction of the cell
		///     (1 = anywhere in the cell, 0 = always the cell centre). Lumen jitters the whole cell; here the
		///     default is off because the history a probe carries over then comes from the same surface point,
		///     which measured 2-3x less temporal variation in a static view. Set to 1 to average probe placement
		///     over time instead (thin geometry gets covered more often, lighting breathes more).
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeAnchorJitter = 0f;

		/// <summary>Jitter ray directions inside their octahedral texel every frame.</summary>
		[GIMethod(GIMode.Lumen)] public bool ProbeDirectionJitter = true;

		/// <summary>
		///     Structured importance sampling (Lumen's): directions ranked by last frame's radiance times cosine; the
		///     dimmest 2x2 blocks of directions get one ray per block, and each ray saved supersamples one of the
		///     brightest directions with four rays. Every direction is traced every frame; the budget stays 64 per probe.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public bool ProbeImportanceSampling = true;

		/// <summary>A 2x2 block of directions gets a single ray when its importance is below this fraction of the mean block (at most 12 blocks).</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeImportanceMergeFraction = 0.5f;

		/// <summary>
		///     A neighbour probe's sample is reused only when its hit point lies within this many degrees of the
		///     centre probe's own ray direction (Lumen's angle-error rejection).
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeFilterMaxAngle = 10f;

		/// <summary>
		///     Temporal probe filter (Lumen's TemporalFilterProbes): weight of the reprojected previous radiance when a
		///     direction is retraced. Reduces the frame-to-frame colour noise of probes that see small bright surfaces.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeHistoryWeight = 0.5f;

		/// <summary>A probe's history is used only when the previous probe lay within this distance (world units).</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeHistoryDistance = 0.3f;

		/// <summary>
		///     Sample-count accumulation of probe radiance: a texel's history weight is n / (n + 1) up to this many
		///     samples, so static lighting converges to a noise-free value; 0 falls back to the constant
		///     <see cref="ProbeHistoryWeight" />. Probes whose lighting changed restart their counts (see below).
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeMaxHistorySamples = 32f;

		/// <summary>
		///     Anti-lag of the probe directions (ProbeCompose.shader): besides its long history every direction keeps the
		///     mean of its last <see cref="ProbeFastHistorySamples" /> samples; when the long history is further from that
		///     mean than this many of the mean's standard deviations (from the direction's own spread) plus
		///     <see cref="ProbeChangeFloor" /> of its value, a light appeared or left and the long history restarts from it.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeChangeSigma = 4f;

		/// <summary>The relative part of the anti-lag threshold.</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeChangeFloor = 0.15f;

		/// <summary>Samples the fast history of a probe direction averages (the anti-lag reference).</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeFastHistorySamples = 4f;

		/// <summary>
		///     A probe restarts every direction when the brightness-weighted mean of its fast histories moved by more than
		///     this fraction of its long one: the light it mostly sees appeared, left or went out.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeJumpThreshold = 0.4f;

		/// <summary>History cap (samples) of a probe direction that sees, or saw in the last <see cref="ProbeMovingFrames" />, an object that moved.</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeMovingHistorySamples = 2f;

		/// <summary>Frames after its last hit on a moving object that a probe direction keeps the short history.</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeMovingFrames = 4f;

		/// <summary>
		///     Steady-state history weight of the per-pixel temporal filter (0 = off): a history accumulates up to
		///     1 / (1 - this) frames (0.9 = 10), each new frame weighted 1 / n, so a new or rejected history converges fast.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float ProbeTemporalBlend = 0.9f;

		/// <summary>Frames the per-pixel history accumulates at most on moving surfaces (their lighting changes as they move).</summary>
		[GIMethod(GIMode.Lumen)] public float ProbeTemporalMovingFrames = 3f;

		/// <summary>Length of the depth-buffer march at the start of every probe ray (world units, 0 = off).</summary>
		[GIMethod(GIMode.Lumen)] public float ScreenTraceDistance = 1.5f;

		[GIMethod(GIMode.Lumen)] public int ScreenTraceSteps = 16;

		/// <summary>Depth-buffer surfaces are assumed this thick when deciding whether a ray passed behind them.</summary>
		[GIMethod(GIMode.Lumen)] public float ScreenTraceThickness = 0.3f;

		/// <summary>Maximum plane distance (world units) for a probe to be used by a pixel or a neighbour.</summary>
		[GIMethod(GIMode.Lumen)] public float ProbePlaneTolerance = 0.3f;

		// ---- Lumen world-space radiance cache (RadianceCachePass) ----

		[GIMethod(GIMode.Lumen)] public bool RadianceCacheEnabled = true;

		/// <summary>Probes per axis over the GI grid; probe spacing is GridSize / (n - 1).</summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheProbesPerAxis = 17;

		/// <summary>Stored octahedral map resolution per probe: 8 or 16 (Lumen stores 16).</summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheProbeResolution = 16;

		/// <summary>
		///     Rays per axis traced per probe update, a multiple of 16 and of the stored resolution (Lumen traces
		///     32x32). The rays are averaged into the stored texels, so 16 -> 8 gives 4 rays per texel per update.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheTraceResolution = 32;

		/// <summary>
		///     Probes inside the static scene bounds re-traced per frame (round robin; all of them when the budget
		///     allows). Probes outside the scene get an eighth of this on top. Cost scales with this times the
		///     trace resolution squared; for a given ray budget and accumulation time the noise is the same
		///     however the budget is split, so fewer probes with more rays each is the cheaper option.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheProbesPerFrame = 160;

		/// <summary>
		///     Time constant of a probe's accumulation, in frames: an update blends with weight exp(-dt / this), dt
		///     being the frames since the probe's previous update. Rarely updated probes therefore converge as fast
		///     as frequently updated ones. 0 = no accumulation.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float RadianceCacheHistoryFrames = 20f;

		/// <summary>
		///     Sample-count accumulation of the radiance cache probes: the history weight grows with the number of
		///     updates up to this cap (0 = the time-constant blend of RadianceCacheHistoryFrames instead).
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float RadianceCacheMaxHistorySamples = 32f;

		/// <summary>
		///     Cap of the probe history until the grid has been swept RadianceCacheIdleAfterSweeps times since the last
		///     change: the cache then tracks the surface cache's convergence instead of averaging the transient in.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float RadianceCacheMovingHistorySamples = 4f;

		/// <summary>
		///     Relative change of a probe's summed radiance between its fresh estimate and its history that counts as a
		///     lighting change and restarts the probe's accumulation.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float RadianceCacheChangeThreshold = 0.25f;

		/// <summary>
		///     Probes around what changed this frame (objects that moved, materials that changed) updated before the round
		///     robin, nearest first, on top of <see cref="RadianceCacheProbesPerFrame" />: the far field follows a moving or
		///     switched light within a frame or two instead of a full sweep of the grid.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheChangeProbesPerFrame = 64;

		/// <summary>How far around a change its probes are taken first, in probe spacings.</summary>
		[GIMethod(GIMode.Lumen)] public float RadianceCacheChangeRadius = 2f;

		/// <summary>After this many frames without object, material or sun changes the probe budget drops to a trickle.</summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheIdleAfterFrames = 60;

		/// <summary>Budget divisor while idle (converged probes only need an occasional refresh).</summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheIdleDivisor = 8;

		/// <summary>
		///     Idle also requires this many full passes over the probe grid at the full budget since the last change:
		///     a quiet scene is not a converged one until the multi-bounce chain (cache -> cards -> cache) has settled.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public int RadianceCacheIdleAfterSweeps = 40;

		/// <summary>
		///     Screen probe and radiosity rays trace the distance field this far (world units) and read the
		///     radiance cache beyond it. 0 traces the whole field.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public float RadianceCacheNearDistance = 2f;

		/// <summary>Let the surface cache radiosity rays read the radiance cache too (off = radiosity traces fully).</summary>
		[GIMethod(GIMode.Lumen)] public bool RadianceCacheForRadiosity = true;

		/// <summary>
		///     Radiance cache lookups whose target is at least 4 probe spacings away skip the per-probe target
		///     visibility pass (parallax below a texel): a third fewer atlas fetches for far-field rays.
		/// </summary>
		[GIMethod(GIMode.Lumen)] public bool RadianceCacheFarShortcut = true;

		// ---- Global distance field (GlobalDistanceFieldPass): built while DistanceFieldActive ----

		/// <summary>Texels per axis of the global distance field (shares the GI grid extent).</summary>
		[Tooltip("Texels of the global distance field along each axis (over the GI volume): finer surfaces for the rays, memory and build cost by the cube")]
		public int SdfResolution = 128;

		/// <summary>Distances are clamped to this many SDF voxels; also bounds how far dynamic objects reach.</summary>
		[Tooltip("How far from surfaces the field holds distances, in its texels (further is clamped); also how far a moving object's part of the field reaches. Wider: fewer steps through empty space, a dearer build")]
		[Range(2, 16)]
		public int SdfBandVoxels = 8;

		/// <summary>Maximum sphere tracing iterations per ray.</summary>
		[Tooltip("Steps a ray takes through the field at most before it gives up (sphere tracing)")]
		[Range(8, 128)]
		public int SdfMaxSteps = 48;

		/// <summary>
		///     How voxel GI cones find geometry (see <see cref="GITraceMode" />). SDF cones are the default: voxel
		///     cones leak through walls about one voxel thick and give stepped corners, the SDF detail trace is
		///     binary per cone (banded corners). The SDF modes see the surfaces through the scene's triangles with
		///     <see cref="HardwareRayTracing" /> on a device with ray queries, else through the global distance field.
		/// </summary>
		[Tooltip("How the cones see the surfaces they run into. Voxel Cones: the voxels' opacity only (cheapest; light leaks through walls about a voxel thick, stepped corners). SDF Detail: the first stretch of every cone traced exactly (Detail Distance), voxels after. SDF Cones: the whole cone's visibility from the exact surfaces (no leaks through walls, smooth corners). The exact surfaces are the scene's triangles with Hardware Ray Tracing, else the distance field")]
		[GIMethod(GIMode.VoxelConeTracing)] public GITraceMode TraceMode = GITraceMode.SdfCones;

		/// <summary>Length of the SDF detail trace at the start of every cone (world units).</summary>
		[Tooltip("World units at the start of every cone traced exactly; past it the voxel cone goes on")]
		[GIMethod(GIMode.VoxelConeTracing)] public float SdfDetailDistance = 1.5f;

		// ---- Volumetric objects in the GI (VolumetricMediaPass) ----

		[Tooltip("The volumetric objects light the scene through the GI (those with Contribute GI): the light their clouds scatter and give off reaches the surfaces around them, and they hide the sky and the light behind them. A coarse volume of that is made every frame (about 0.2 ms on an integrated GPU). Fast: every pixel takes the clouds in with one wide cone (and one along its reflection), where its GI saw the sky; a cloud's light comes from all of the half space the surface faces at once; next to nothing on top. Accurate (voxel cone tracing): every cone of the screen-space GI reads the clouds on its way, so their light comes from where they are and stops at what stands in front of them; about half as much again for the GI's resolve where clouds are all around. Lumen's rays always read them on their way. Off: the GI does not see clouds at all")]
		public VolumeGIMode VolumesInGI = VolumeGIMode.Fast;

		[Tooltip("The GI takes a cloud as it looks from where the light is going: lit from one side (or from inside near one side) it is bright from there and dark from behind, and a flat cloud covers more seen from above than from its edge. Off: its light and what it covers are the mean of all its sides, the same every way (two fetches fewer per read of a cloud)")]
		public bool VolumeMediaSides = true;

		[Tooltip("Voxels of that volume along its longest side: more show smaller clouds and lights in the GI and cost more to make each frame (on an integrated GPU 64: about 0.3 ms and 10 MB; 128: about 2.5 ms and 80 MB)")]
		[Range(16, 128)]
		public int VolumeMediaResolution = 64;

		[Tooltip("How far the GI sees clouds, as a multiple of the GI volume's size around its centre: cones leaving the GI volume go on through the clouds beyond it (a storm far larger than the GI volume still lights what is in it). The volume covers the clouds within this reach, so a longer reach makes its voxels larger")]
		[Range(1f, 32f)]
		public float VolumeMediaReach = 8f;

		// ---- Runtime data written by VoxelGIPass / GIResolvePass ----

		/// <summary>The 3D radiance texture, null when unavailable.</summary>
		[NonSerialized] public GpuTexture VoxelTexture;

		/// <summary>
		///     The textures of the voxel radiance volume of this frame (<see cref="VoxelTexture" /> and the directional
		///     data its mips have, see <see cref="VoxelMipMode" />), for <see cref="Lighting.SetVoxelRadianceUniforms" />.
		/// </summary>
		[NonSerialized] public VoxelVolumeTextures VoxelVolume;

		/// <summary>World-space minimum corner of the volume for the current frame.</summary>
		[NonSerialized] public Vector3 GridMin;

		/// <summary>The global distance field texture, null when unavailable.</summary>
		[NonSerialized] public GpuTexture GlobalSdf;

		/// <summary>The matching object-id volume (R16UI, index + 1 of the nearest object), null when unavailable.</summary>
		[NonSerialized] public GpuTexture GlobalSdfObjectIds;

		/// <summary>Where grid voxel 0 is stored in the distance field textures (they are toroidal, see Engine/DistanceField.glsl).</summary>
		[NonSerialized] public Vector3i SdfScroll;

		[NonSerialized] public bool ResolveActive;
		[NonSerialized] public GpuTexture ResolvedDiffuse;
		[NonSerialized] public GpuTexture ResolvedSpecular;

		/// <summary>Full-resolution G-buffer normals the resolve was computed with (normal-aware upsampling).</summary>
		[NonSerialized] public GpuTexture ResolvedNormals;
		[NonSerialized] public int ResolveWidth;
		[NonSerialized] public int ResolveHeight;
		[NonSerialized] public int ScreenWidth;
		[NonSerialized] public int ScreenHeight;

		#endregion

		#region PublicMethods

		public float VoxelSize => GridSize / Resolution;
		public float SdfVoxelSize => GridSize / SdfResolution;

		public void InvalidateStatic()
		{
			StaticVersion++;
		}

		/// <summary>
		///     Positions the GI grid for this frame: around <see cref="Center" />, or, with <see cref="FollowCamera" />,
		///     around the point <see cref="FollowCameraLookAhead" /> along the camera's view, snapped to voxels (the volume
		///     moves in whole voxels: every move re-voxelizes its static geometry). Called by the volume passes.
		/// </summary>
		public void UpdateGridPlacement(Vector3 cameraPosition, Vector3 cameraForward)
		{
			Vector3 center = Center;
			if (FollowCamera)
			{
				Vector3 target = cameraPosition + cameraForward * FollowCameraLookAhead;
				float voxel = VoxelSize;
				center = new Vector3(
					(float)Math.Floor(target.X / voxel) * voxel,
					(float)Math.Floor(target.Y / voxel) * voxel,
					(float)Math.Floor(target.Z / voxel) * voxel);
			}

			GridMin = center - new Vector3(GridSize * 0.5f);
		}

		#endregion
	}

	/// <summary>How the GI takes the volumetric objects in (<see cref="GlobalIlluminationSettings.VolumesInGI" />).</summary>
	public enum VolumeGIMode
	{
		/// <summary>The GI does not see clouds.</summary>
		Off,

		/// <summary>One wide cone per pixel (and one along its reflection), counted where the pixel's GI saw the sky.</summary>
		Fast,

		/// <summary>
		///     Voxel cone tracing: every cone of the screen-space resolve reads the clouds along its way (the volume's bounces
		///     and the materials that trace themselves still take them in as <see cref="Fast" /> does).
		/// </summary>
		Accurate
	}

	/// <summary>
	///     What a voxel traces for a bounce without bounce cells (<see cref="GlobalIlluminationSettings.BounceConeLayout" />); the
	///     value is the cone count the shader takes.
	/// </summary>
	public enum VoxelBounceCones
	{
		/// <summary>Six cones over the hemisphere.</summary>
		Six = 6,

		/// <summary>One wide cone along the normal (cheaper, coarser).</summary>
		OneWide = 1
	}

	/// <summary>
	///     Over how many voxels along its projection axis the coverage voxelization spreads a surface
	///     (<see cref="GlobalIlluminationSettings.CoverageSplat" />); the value is that count.
	/// </summary>
	public enum VoxelCoverageSplat
	{
		/// <summary>Two voxels, a linear tent.</summary>
		Linear = 2,

		/// <summary>Three voxels, a quadratic B-spline (smoother as objects move, a third more atomics).</summary>
		Quadratic = 3
	}

	/// <summary>What the voxel radiance volume's mips keep of the direction its surfaces face.</summary>
	public enum VoxelMipMode
	{
		/// <summary>Box-filtered averages: every direction sees the same (cheapest, one fetch per cone step).</summary>
		Isotropic,

		/// <summary>
		///     Six views per mip level, each compositing its children front to back along an axis (two or three fetches
		///     per cone step): a wall's near side hides its far side. Not linear: the coarse levels change in steps while
		///     objects move (see <see cref="GlobalIlluminationSettings.AnisotropicMipLevels" />).
		/// </summary>
		Anisotropic,

		/// <summary>
		///     Spherical harmonics L1 per texel: every voxel's radiance and coverage weighted by (1 - n . d) for a cone
		///     travelling along d (its front side counts twice, its back side not at all), stored as the isotropic volume
		///     plus a gradient per axis at half resolution (four fetches per cone step). Linear, so the mips are plain
		///     averages and move smoothly with the objects; facing surfaces are told apart within a cell, not their order.
		/// </summary>
		SphericalHarmonics
	}

	/// <summary>The textures of a voxel radiance volume (published in <see cref="GlobalIlluminationSettings.VoxelVolume" />).</summary>
	public struct VoxelVolumeTextures
	{
		public VoxelMipMode Mode;

		/// <summary>Radiance premultiplied by occupancy (rgb) and occupancy (a), with isotropic mips.</summary>
		public GpuTexture Radiance;

		/// <summary><see cref="VoxelMipMode.Anisotropic" />: six views side by side along x, level 0 = the volume's mip 1.</summary>
		public GpuTexture Aniso;

		public int AnisoLevels;

		/// <summary>
		///     <see cref="VoxelMipMode.SphericalHarmonics" />: d.x, d.y, d.z coefficients of radiance (rgb) and coverage (a),
		///     level 0 = the volume's mip 1.
		/// </summary>
		public GpuTexture SHX;

		public GpuTexture SHY;
		public GpuTexture SHZ;
	}

	public enum GIMode
	{
		/// <summary>Voxel cone tracing: radiance volume + cones (steps 1-3 of the roadmap).</summary>
		VoxelConeTracing,

		/// <summary>Lumen-style: surface cache cards lit with radiosity, screen probes traced through the global SDF.</summary>
		Lumen
	}

	/// <summary>
	///     A GI setting (<see cref="GlobalIlluminationSettings" />, <see cref="SceneGISettings" />) that only one
	///     <see cref="GIMode" /> reads: the editor shows it only while that method is selected. Settings without it are
	///     read by both methods.
	/// </summary>
	[AttributeUsage(AttributeTargets.Field)]
	public sealed class GIMethodAttribute : Attribute
	{
		public readonly GIMode Mode;

		public GIMethodAttribute(GIMode mode)
		{
			Mode = mode;
		}

		/// <summary>The method that reads <paramref name="field" />, null when both do.</summary>
		public static GIMode? Of(FieldInfo field)
		{
			return field.GetCustomAttribute<GIMethodAttribute>(false)?.Mode;
		}
	}

	public enum GITraceMode
	{
		/// <summary>Occlusion from the voxel alpha mip chain. Cheapest, leaks through thin geometry.</summary>
		VoxelCones,

		/// <summary>
		///     The first <see cref="GlobalIlluminationSettings.SdfDetailDistance" /> of each cone is sphere traced
		///     through the global distance field (radiance read from the voxel volume at the hit), then the
		///     voxel cone continues. Removes leaks through nearby thin geometry.
		/// </summary>
		SdfDetail,

		/// <summary>
		///     The whole cone's visibility from the global distance field (distance field AO: continuous, never
		///     through a wall); radiance from the voxel volume where the cone runs into surfaces. Smooth corners,
		///     no leaks through walls.
		/// </summary>
		SdfCones
	}
}

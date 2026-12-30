using System;
using System.IO;
using LELEngine;
using LELEngine.Serialization;
using TestGame.Scenes;

namespace TestGame
{
	internal class Program
	{
		#region PrivateMethods

		/// <summary>
		///     Usage: TestGame [gi=lumen|vct|0] [voxels=0|1] [sdfview=0|1] [cacheview=0|1] [probeview=0|1] [emitters=0|1] [animate=0|1]
		///            [stats=0|1] [autocam=0|1] [dump=N] [dumpdir=path] [vsync=0|1 paced by the display] [jitter=0|1] [resolve=0|1] [static=0|1]
		///            [bounce=0|1] [trace=voxel|sdf] [voxres=64|128|256] [sdfres=64|128|256]
		///            Voxel GI: [bounces=N in-frame bounce iterations] [shadowtaps=1|4] [voxcoverage=0|1] [voxconservative=0|1 conservative rasterization where the device has it] [voxmips=iso|aniso|sh] [anisolevels=N] [bouncecells=0|1]
		///            [conejitter=0|1 world-anchored cone rotation + step jitter] [jittercell=meters] [gifilter=N a-trous passes over the resolve]
		///            [occscale=1|2 coverage occupancy scale] [splat=2|3 tent or B-spline coverage splat]
		///            [bouncecones=6|1] [furnace=1 closed box test] [furnacealbedo=0..1] [furnaceemission=radiance] [furnacewall=half thickness]
		///            Lumen quality: [spacing=N px] [adaptive=0|1] [radblend=0..1] [pblend=0..1] [tblend=0..1] [tmoving=frames]
		///            [psigma=N] [pfloor=0..1] [pmoving=samples] [pmovingframes=N] [pmerge=0..1]
		///            [importance=0|1] [pfilter=0|1] [texels=N per meter] [ajitter=0..1] [djitter=0|1]
		///            [rcache=0|1] [rcradio=0|1] [rcnear=meters] [rchistory=frames] [rcprobes=N per frame] [rcres=8|16] [rctrace=16|32]
		///            [dumpafter=seconds] [gpudriven=0|1] [stress=N extra cubes] [focus=0|1] [glass=0|1 transparent props]
		///            [refraction=1 refracting props: GrabPass glass and particles before the player]
		///            [trails=1 TrailRenderer props before the player: taper, round corners and caps, ribbon, tiled]
		///            [materials=1 Engine/LitTextured props before the player: workflows, mask / specular / emission maps, tiling]
		///            [sdfatlas=1 distance field atlas check: many box shapes in steps, logged as [SdfAtlasProbe]]
		///            Scenes: [outdoor=1 open-sky yard] [sky=0|1 procedural skybox] [skybox=asset path] [physics=1] [nav=1] [ui=1] [scene=path]
		///            [volumetrics=1 volumetric objects: storm with flashes, HQ fog bank, glowing ball, nebula wisp] [volcube=1 a cube in the fog] [volhq=1 the storm as the high quality preset] [volgi=0 volumes without GI] [voltemporal=0 volumes without their temporal filter] [vollight=1|2|3 a lamp flying through the storm, 2: stopping at 6 s, 3: still] [volbig=1 the storm with about 11 M voxels]
		///            [vollamps=N steady lamps in the storm] [vollamprange=units] [vollamppulse=1 their brightness changes every frame] [vollamplive=1 the lamps live, not baked] [vollampdynamic=1 the lamps dynamic] [vollightdynamic=1 the moving lamp (vollight=) dynamic] [volbullets=N dynamic tracer lights through the storm] [volflash=0|2 the storm's own lights dark / lit all the time]
		///            [volgiout=0 the clouds do not light the GI] [volmedia=0|1|2 the project's switch for that: off, fast, accurate] [volmediares=N] [volmediareach=x the GI's media volume] [mediaview=1|2 the clouds as the GI sees them: the volume itself / as a cone reads it] [mediaaperture=x that cone]
		///            [voltest=1|2|3|4 a cloud whose light on a grey plate is known: ceiling, ball at 10, ball at 20, the ball as a mesh] [linear=x no tonemapping, exposure x] (night=1: no sun or sky here either)
		///            [volstormonly=1 of the clouds only the storm lights the GI] [mediafaces=0 the GI takes the clouds' mean over all sides, not their look from the reader's side]
		///            [lights=1 local lights in the room: a point light, a spot, a lamp in a patch of fog (night=1: the sun down)]
		///            [suns=N directional lights: the sun and N - 1 coloured ones from other sides] [sunshadows=N of them cast shadows]
		///            [suncascades=1|2|4 and sunmap=size: the other lights' shadow maps] [sungi=0 sunvol=0 suncast=0: the extra lights out of
		///            the GI / the volumes / the shadows] [sunspin=degrees a second they turn]
		///            [impostors=1 impostors beside the meshes they stand for, in an open yard (baked at start): a ship, an axe, a car, a group]
		///            [impostorframes=N views a side] [impostorsize=texels of a view] [impostorhemi=1] [impostorsamples=1..4]
		///            [impostoryaw=deg] [impostorpitch=deg] [impostorspin=deg/s] [impostorspinframe=deg a frame] [impostorscale=x,y,z] [impostorshow=both|mesh|impostor]
		///            [impostorswap=frame the meshes until then, the impostors in their places after: frames dumped around it compare the two]
		///            [impostorfield=N ships a side with LOD groups] [impostorlod=height] [impostordump=folder for the atlases]
		///            [impostorparallax=0..1] [impostorsteps=1..4] [impostorcutoff=0..1] [impostorbias=radii]
		///            [impostorheight=y the pairs' height: low, they cut into the ground] [impostorprepass=0] [impostorlights=1 local lights]
		///            [impostormotion=frame the prepass's motion vectors summed up per quarter of the view at that frame]
		///            [impostorrepeat=N every prop baked N times more, the bakes compared]
		///            View: [view=ghost from under the ceiling down at the orbs] [camera=x,y,z] [look=x,y,z] [night=1 emitters only]
		///            Ghosting measurements (GhostTest): [emitterstep=frame] [emitteroff=frame]
		///            [mover=frame] [moverz=path depth] [moveremission=intensity] [regions=x,y,z;x,y,z;...] [regionsize=px] [regionstart=frame] [regionsource=scene|gi]
		///            [noise=frames] [noisestart=frame]
		///            [graphics=opengl|vulkan the graphics API] [hidden=1 the window never shows] [fixeddt=seconds every frame advances by]
		///            [framesinflight=1|2 frames the CPU records ahead of the GPU on Vulkan (default: 2 on a GPU of its own, 1 integrated)]
		///            Frame pacing (PacingProbe): [busy=low,high every update spins until that many ms since the last present, a fixed sequence between the two]
		///            [pacinglog=file every frame's present interval, swap wait, step and what the display showed of the presents as CSV] (environment LEL_VULKAN_VBLANK=next: every present waits for the next blank)
		///            [hwrt=0|1 the GI's rays (Lumen's, voxel cone tracing's SDF modes) through the triangles with ray queries where the device has them (1, the default) or the distance fields]
		///            [staticrebuild=1 the GI's static caches (voxel geometry, global distance field) built again every frame]
		///            Ray tracing besides (Project Settings > Lighting > Ray Tracing; devices with ray queries): [rtshadows=0|1 local lights' shadows traced (1)]
		///            [rtshadowlights=1..8 how many at once] [rtsunshadows=0|1 directional lights' shadows traced on opaque surfaces instead of the maps (0)]
		///            [rtsoft=0|1 soft by the lights' size, several rays a pixel, filtered (1)] [rtsoftrays=1..8 their rays a pixel and light (4)]
		///            [rtreflect=0|1 glossy reflections traced with Lumen's rays (1)]
		///            [rtrough=0.05..1 the roughness they trace up to (0.4)] [rtbudget=N triangles of bottom levels built a frame after the load's (250000)]
		///            [rtsundiscrete=0|1 directional shadows traced on a discrete GPU whatever rtsunshadows says (1)]
		///            [rtskipmaps=0|1 with rtsunshadows=1 the directional maps drawn only for what still reads them (1)] [rttransparent=0|1 transparent surfaces trace their shadows (1)]
		///            [rtcardsun=0|1 Lumen's surface cache traces the directional shadows (1)] [rtconerays=1..4 rays per voxel cone through the triangles (1)]
		///            [rtmatcones=0|1|2 the materials' own voxel cones on rays: never / on discrete GPUs (1) / always]
		///            [rttiles=0|1 traced reflections only in the tiles with glossy pixels (1)] [mirror=1 the GI room's props mirrored (negative scales)]
		///            Fallback tests: environment LEL_GL_DISABLE=drawparameters,indirectparameters,subgroups
		///     Loads the GI test room with the FPS controller.
		/// </summary>
		private static void Main(string[] args)
		{
			// Every message with its call stack, as the player's log has them.
			ConsoleLogWriter.Install();
			// focus=0: automated runs open the window without taking the keyboard focus.
			Window.StartFocused = GetBool(args, "focus", true);
			// hidden=1: automated runs that only dump frames never show the window.
			Window.StartHidden = GetBool(args, "hidden", false);
			// fixeddt=0.0166667: every frame advances the game by the same time (frame dumps that repeat).
			Window.FixedDeltaTime = GetFloat(args, "fixeddt", 0f);
			// graphics=opengl|vulkan: the graphics API (OpenGL when a Vulkan device cannot be made).
			string graphics = GetValue(args, "graphics");
			if (graphics != null)
			{
				if (LELEngine.Graphics.GraphicsDevice.TryParseApi(graphics, out LELEngine.Graphics.GraphicsApi api))
				{
					LELEngine.Graphics.GraphicsDevice.RequestedApi = api;
				}
				else
				{
					Console.WriteLine($"[TestGame] Unknown graphics API '{graphics}'. Using {LELEngine.Graphics.GraphicsDevice.RequestedApi}.");
				}
			}

			// framesinflight=1|2: frames the CPU may record ahead of the GPU on Vulkan (default: by the GPU's kind).
			LELEngine.Graphics.GraphicsDevice.FramesInFlight = GetInt(args, "framesinflight", LELEngine.Graphics.GraphicsDevice.FramesInFlight);
			Game.CreateWindow(1280, 720, "LELEngine");

			// outdoor=1: the open-sky yard, with the procedural skybox unless sky=0.
			bool outdoor = GetBool(args, "outdoor", false);
			string giValue = GetValue(args, "gi");
			GITestScene.Options options = new GITestScene.Options
			{
				GI = !(giValue == "0" || string.Equals(giValue, "off", StringComparison.OrdinalIgnoreCase)),
				Lumen = !string.Equals(giValue, "vct", StringComparison.OrdinalIgnoreCase),
				VoxelView = GetBool(args, "voxels", false),
				VoxelViewMip = GetFloat(args, "voxelmip", 0f),
				SdfView = GetBool(args, "sdfview", false),
				SurfaceCacheView = GetBool(args, "cacheview", false),
				ProbeView = GetBool(args, "probeview", false),
				Emitters = GetBool(args, "emitters", true),
				Animate = GetBool(args, "animate", true),
				Stats = GetBool(args, "stats", false),
				Sky = GetBool(args, "sky", outdoor),
				SkyboxAsset = GetValue(args, "skybox"),
				AutoCamera = GetBool(args, "autocam", false),
				MouseLook = GetBool(args, "mouselook", true),
				Profiler = GetBool(args, "profiler", true),
				Fullscreen = GetBool(args, "fullscreen", false),
				DumpFrames = GetInt(args, "dump", 0),
				DumpDirectory = GetValue(args, "dumpdir") ?? "framedump",
				ProbeJitter = GetBool(args, "jitter", true),
				Resolve = GetBool(args, "resolve", true),
				StaticCache = GetBool(args, "static", true),
				Bounce = GetBool(args, "bounce", true),
				BounceIterations = GetInt(args, "bounces", 2),
				BounceCones = GetInt(args, "bouncecones", 6),
				BounceCells = GetBool(args, "bouncecells", true),
				ConeJitter = GetBool(args, "conejitter", true),
				ConeJitterCellSize = GetFloat(args, "jittercell", 0f),
				CoverageOccupancyScale = GetFloat(args, "occscale", 2f),
				CoverageSplatWidth = GetInt(args, "splat", 2),
				ResolveFilterPasses = GetInt(args, "gifilter", 4),
				InjectShadowTaps = GetInt(args, "shadowtaps", 4),
				VoxelCoverage = GetBool(args, "voxcoverage", true),
				ConservativeVoxelization = GetBool(args, "voxconservative", true),
				VoxelMips = ParseVoxelMips(GetValue(args, "voxmips")),
				AnisotropicMipLevels = GetInt(args, "anisolevels", 16),
				TraceMode = ParseTraceMode(GetValue(args, "trace")),
				VoxelResolution = GetInt(args, "voxres", 128),
				SdfResolution = GetInt(args, "sdfres", 128),
				ProbeAnchorJitter = GetFloat(args, "ajitter", 0f),
				ProbeDirectionJitter = GetBool(args, "djitter", true),
				ProbeSpacing = GetInt(args, "spacing", 16),
				ProbeAdaptivePlacement = GetBool(args, "adaptive", true),
				RadiosityBlend = GetFloat(args, "radblend", 0.9f),
				RadiosityMaxHistorySamples = GetFloat(args, "radmax", 64f),
				RadiosityMovingHistorySamples = GetFloat(args, "radmoving", 16f),
				ProbeHistoryWeight = GetFloat(args, "pblend", 0.5f),
				ProbeMaxHistorySamples = GetFloat(args, "pmax", 32f),
				ProbeChangeSigma = GetFloat(args, "psigma", 4f),
				ProbeChangeFloor = GetFloat(args, "pfloor", 0.15f),
				ProbeMovingHistorySamples = GetFloat(args, "pmoving", 2f),
				ProbeMovingFrames = GetFloat(args, "pmovingframes", 4f),
				ProbeImportanceMergeFraction = GetFloat(args, "pmerge", 0.5f),
				ProbeJumpThreshold = GetFloat(args, "pjump", 0.4f),
				ProbeTemporalBlend = GetFloat(args, "tblend", 0.9f),
				ProbeTemporalMovingFrames = GetFloat(args, "tmoving", 3f),
				ProbeImportanceSampling = GetBool(args, "importance", true),
				ProbeSpatialFilter = GetBool(args, "pfilter", true),
				ProbeSpatialFilterPasses = GetInt(args, "pfilterpasses", 1),
				SurfaceCacheTexelsPerMeter = GetInt(args, "texels", 6),
				RadianceCache = GetBool(args, "rcache", true),
				SdfObjectIdLookup = GetBool(args, "objectids", true),
				HardwareRayTracing = GetBool(args, "hwrt", true),
				RadianceCacheFarShortcut = GetBool(args, "rcfar", true),
				ProbeAdaptiveFlaggedRefine = GetBool(args, "pflag", false),
				RadiosityIdleDivisor = GetInt(args, "radidle", 4),
				RadianceCacheForRadiosity = GetBool(args, "rcradio", true),
				RadianceCacheNearDistance = GetFloat(args, "rcnear", 2f),
				RadianceCacheHistoryFrames = GetFloat(args, "rchistory", 20f),
				RadianceCacheMaxHistorySamples = GetFloat(args, "rcmax", 32f),
				RadianceCacheChangeThreshold = GetFloat(args, "rcchange", 0.25f),
				RadianceCacheProbesPerFrame = GetInt(args, "rcprobes", 160),
				RadianceCacheChangeProbesPerFrame = GetInt(args, "rcchangeprobes", 64),
				RadianceCacheChangeRadius = GetFloat(args, "rcchangeradius", 2f),
				RadianceCacheProbeResolution = GetInt(args, "rcres", 16),
				RadianceCacheTraceResolution = GetInt(args, "rctrace", 32),
				DumpAfterSeconds = GetFloat(args, "dumpafter", 5f),
				DumpAfterFrames = GetInt(args, "dumpframe", 0),
				GpuDriven = GetBool(args, "gpudriven", true),
				StressObjects = GetInt(args, "stress", 0),
				ResolveScale = GetFloat(args, "resolvescale", 0.5f),
				GISpecularStrength = GetFloat(args, "gispec", 1f),
				ScreenProbeResolveScale = GetFloat(args, "presolve", 1f),
				ProbeAdaptiveFraction = GetFloat(args, "pfraction", 0.5f),
				Glass = GetBool(args, "glass", true),
				Refraction = GetBool(args, "refraction", false),
				Trails = GetBool(args, "trails", false),
				Materials = GetBool(args, "materials", false),
				Lights = GetBool(args, "lights", false),
				VolumeGI = GetBool(args, "volgi", true),
				VolumeTemporal = GetBool(args, "voltemporal", true),
				VolumeMovingLight = GetInt(args, "vollight", 0),
				VolumeBig = GetBool(args, "volbig", false),
				VolumeLamps = GetInt(args, "vollamps", 0),
				VolumeLampRange = GetFloat(args, "vollamprange", 9f),
				VolumeLampPulse = GetBool(args, "vollamppulse", false),
				VolumeLampsLive = GetBool(args, "vollamplive", false),
				VolumeLampsDynamic = GetBool(args, "vollampdynamic", false),
				VolumeMovingLightDynamic = GetBool(args, "vollightdynamic", false),
				VolumeBullets = GetInt(args, "volbullets", 0),
				VolumeBulletShadows = GetBool(args, "volbulletshadows", true),
				VolumeFlash = GetInt(args, "volflash", 1),
				VolumeContributeGI = GetBool(args, "volgiout", true),
				VolumeMedia = GetInt(args, "volmedia", 1),
				VolumeMediaResolution = GetInt(args, "volmediares", 64),
				VolumeMediaReach = GetFloat(args, "volmediareach", 8f),
				VolumeMediaView = GetInt(args, "mediaview", 0),
				VolumeMediaViewAperture = GetFloat(args, "mediaaperture", 0.002f),
				LinearExposure = GetFloat(args, "linear", 0f),
				VolumeTest = GetInt(args, "voltest", 0),
				VolumeStormOnly = GetBool(args, "volstormonly", false),
				VolumeMediaSides = GetBool(args, "mediafaces", true),
				EmitterStepFrame = GetInt(args, "emitterstep", 0),
				EmitterOffFrame = GetInt(args, "emitteroff", 0),
				MoverFrame = GetInt(args, "mover", 0),
				MoverZ = GetFloat(args, "moverz", -1.6f),
				MoverEmission = GetFloat(args, "moveremission", 0f),
				RegionPoints = GetValue(args, "regions"),
				RegionSize = GetInt(args, "regionsize", 16),
				RegionStartFrame = GetInt(args, "regionstart", 1),
				RegionSource = GetValue(args, "regionsource"),
				NoiseFrames = GetInt(args, "noise", 0),
				NoiseStartFrame = GetInt(args, "noisestart", 1),
				Night = GetBool(args, "night", false),
				Suns = GetInt(args, "suns", 1),
				SunShadows = GetInt(args, "sunshadows", 0),
				SunCascades = GetInt(args, "suncascades", 0),
				SunMapSize = GetInt(args, "sunmap", 0),
				SunGI = GetBool(args, "sungi", true),
				SunVolumes = GetBool(args, "sunvol", true),
				SunCastShadows = GetBool(args, "suncast", true),
				SunSpin = GetFloat(args, "sunspin", 0f),
				CameraPosition = GetVector3(args, "camera"),
				CameraLookAt = GetVector3(args, "look")
			};

			// What is traced besides Lumen's rays (the project's settings, every scene): shadows, reflections.
			RayTracingSettings rayTracing = ProjectSettings.Current.RayTracing;
			rayTracing.LocalLightShadows = GetBool(args, "rtshadows", rayTracing.LocalLightShadows);
			rayTracing.ShadowedLocalLights = GetInt(args, "rtshadowlights", rayTracing.ShadowedLocalLights);
			rayTracing.DirectionalLightShadows = GetBool(args, "rtsunshadows", rayTracing.DirectionalLightShadows);
			rayTracing.SoftShadows = GetBool(args, "rtsoft", rayTracing.SoftShadows);
			rayTracing.SoftShadowRays = GetInt(args, "rtsoftrays", rayTracing.SoftShadowRays);
			rayTracing.Reflections = GetBool(args, "rtreflect", rayTracing.Reflections);
			rayTracing.ReflectionMaxRoughness = GetFloat(args, "rtrough", rayTracing.ReflectionMaxRoughness);
			rayTracing.DirectionalLightShadowsOnDiscreteGpus = GetBool(args, "rtsundiscrete", rayTracing.DirectionalLightShadowsOnDiscreteGpus);
			rayTracing.SkipUnneededShadowMaps = GetBool(args, "rtskipmaps", rayTracing.SkipUnneededShadowMaps);
			rayTracing.TransparentShadows = GetBool(args, "rttransparent", rayTracing.TransparentShadows);
			rayTracing.SurfaceCacheShadows = GetBool(args, "rtcardsun", rayTracing.SurfaceCacheShadows);
			rayTracing.ConeRays = GetInt(args, "rtconerays", rayTracing.ConeRays);
			// rtmatcones=0|1|2: the materials' own voxel cones on rays never / on discrete GPUs / always.
			rayTracing.MaterialConeRays = (RayTracingUse)Math.Clamp(GetInt(args, "rtmatcones", (int)rayTracing.MaterialConeRays), 0, 2);
			// rtconereach=0 / rtconeplane=0: voxel cone tracing's rays over the whole cone / their distance along the axis (A/B).
			Lighting.ConeRayReach = GetFloat(args, "rtconereach", Lighting.ConeRayReach);
			Lighting.ConeHitPlane = GetBool(args, "rtconeplane", Lighting.ConeHitPlane);
			// rttiles=0: traced reflections over the whole resolve instead of the tiles with glossy pixels (A/B).
			LELEngine.Rendering.Passes.RayTracedReflectionPass.TileClassification = GetBool(args, "rttiles", true);
			// rtbudget=N: triangles of bottom levels a frame builds after the load's (the spreading over frames, tested small).
			LELEngine.Rendering.MeshAccelerationStructures.TrianglesPerFrame = GetInt(args, "rtbudget", (int)LELEngine.Rendering.MeshAccelerationStructures.TrianglesPerFrame);

			// view=ghost: the ghosting tests' view (from under the ceiling, down at the floor the orbs circle over).
			if (string.Equals(GetValue(args, "view"), "ghost", StringComparison.OrdinalIgnoreCase) && !options.CameraPosition.HasValue)
			{
				options.CameraPosition = GITestScene.GhostViewPosition;
				options.CameraLookAt ??= GITestScene.GhostViewLookAt;
			}

			// ssaa=2.25 super sampling (the factor; DSR's 1.2 .. 4), ssaafilter=gaussian|area|lanczos, ssaasmooth=0..1.
			string ssaa = GetValue(args, "ssaa");
			if (ssaa != null && float.TryParse(ssaa, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float factor))
			{
				QualitySettings.superSampling = factor;
			}

			if (Enum.TryParse(GetValue(args, "ssaafilter") ?? "", true, out LELEngine.Rendering.SuperSamplingFilter ssaaFilter))
			{
				QualitySettings.superSamplingFilter = ssaaFilter;
			}

			string ssaaSmooth = GetValue(args, "ssaasmooth");
			if (ssaaSmooth != null && float.TryParse(ssaaSmooth, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float smoothness))
			{
				QualitySettings.superSamplingSmoothness = smoothness;
			}

			// genmeta=dir1;dir2 creates missing .meta files for the asset files below the folders, then exits.
			string genMeta = GetValue(args, "genmeta");
			if (genMeta != null)
			{
				foreach (string folder in genMeta.Split(';', StringSplitOptions.RemoveEmptyEntries))
				{
					Console.WriteLine($"[Assets] {AssetDatabase.CreateMissingMetaFiles(folder)} meta files created in {folder}");
				}

				return;
			}

			// scene=path loads a scene file instead of building the room in code (look and quality come from the
			// file; only the harness switches apply). savescene=path writes the code-built room to a scene file.
			string scenePath = GetValue(args, "scene");
			Scene scene;
			if (scenePath != null)
			{
				scene = SceneSerializer.Load(Path.GetFullPath(scenePath));
				SceneManager.SetActiveScene(scene);
				GITestScene.ApplyHarness(scene, options);
			}
			else if (GetBool(args, "furnace", false))
			{
				// furnace=1: a closed box, every wall the same albedo and emission (expected radiance printed at start).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "Furnace";
				options.RegionPoints ??= FurnaceScene.RegionPoints;
				FurnaceScene.Load(scene, options, GetFloat(args, "furnacealbedo", 0.5f), GetFloat(args, "furnaceemission", 0.1f), GetFloat(args, "furnacewall", FurnaceScene.HalfThickness));
			}
			else if (outdoor)
			{
				// outdoor=1: the open-sky yard (sky=0 for the flat sky color, skybox=path for a project asset).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "SkyTest";
				SkyTestScene.Load(scene, options);
			}
			else if (GetBool(args, "nav", false))
			{
				// nav=1: the navigation test scene (navagents=N, navdebug=0|1).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "NavTest";
				NavTestScene.Load(scene, GetInt(args, "navagents", 24), GetBool(args, "navdebug", true), options.Animate);
				Game.Mono.Renderer.Settings.GpuDriven = options.GpuDriven;
				GITestScene.InstallHarness(scene, options);
			}
			else if (GetBool(args, "physics2d", false) || GetBool(args, "physics", false))
			{
				// physics=1 (or physics2d=1): the Box2D test scene (stack, ball, capsules, hinge chain, spring, platform, trigger, queries).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "Physics2DTest";
				Physics2DTestScene.Load(scene, options.Animate);
				Game.Mono.Renderer.Settings.GpuDriven = options.GpuDriven;
				GITestScene.InstallHarness(scene, options);
			}
			else if (GetBool(args, "anim", false))
			{
				// anim=1: the animation showcase (a grid of animated cubes with controllers built in code; animcount=N).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "AnimationTest";
				AnimationTestScene.Load(scene, options, GetInt(args, "animcount", 24));
				Game.Mono.Renderer.Settings.GpuDriven = options.GpuDriven;
			}
			else if (GetBool(args, "vfx", false))
			{
				// vfx=1: the GPU particle showcase (four effects built in code).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "VfxTest";
				if (GetBool(args, "vfxstress", false))
				{
					// vfxstress=1: the load test (vfxbig, vfxsorted, vfxsmall, vfxidle size its parts; 0 leaves one out).
					VfxStressScene.Load(scene, options, GetInt(args, "vfxbig", 1 << 20), GetInt(args, "vfxsorted", 1 << 17), GetInt(args, "vfxsmall", 200), GetInt(args, "vfxidle", 200), GetInt(args, "vfxbehind", 0));
				}
				else
				{
					// vfxsdf=1: the cube rain collides with the scene's surfaces (the distance field, or its triangles under ray
					// tracing; vfxrays=0: the distance field asked for under ray tracing too, as before).
					VfxTestScene.SdfCollisions = GetBool(args, "vfxsdf", false);
					LELEngine.VFX.VfxRuntime.TraceScene = GetBool(args, "vfxrays", true);
					VfxTestScene.Load(scene, options);
				}

				Game.Mono.Renderer.Settings.GpuDriven = options.GpuDriven;
			}
			else if (GetBool(args, "volumetrics", false))
			{
				// volumetrics=1: the volumetric objects (a storm with flashes, an HQ fog bank, a glowing ball, a nebula wisp).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "VolumetricTest";
				VolumetricTestScene.Load(scene, options, GetBool(args, "volcube", false), GetBool(args, "volhq", false));
				Game.Mono.Renderer.Settings.GpuDriven = options.GpuDriven;
			}
			else if (GetBool(args, "impostors", false))
			{
				// impostors=1: impostors beside the meshes they stand for (baked while the scene is built).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "ImpostorTest";
				ImpostorTestScene.Load(scene, options, new ImpostorTestScene.Options
				{
					Frames = GetInt(args, "impostorframes", 12),
					FrameSize = GetInt(args, "impostorsize", 128),
					Hemisphere = GetBool(args, "impostorhemi", false),
					Supersampling = GetInt(args, "impostorsamples", 4),
					Yaw = GetFloat(args, "impostoryaw", 0f),
					Pitch = GetFloat(args, "impostorpitch", 0f),
					Spin = GetFloat(args, "impostorspin", 0f),
					SpinPerFrame = GetFloat(args, "impostorspinframe", 0f),
					MotionFrame = GetInt(args, "impostormotion", 0),
					Repeat = GetInt(args, "impostorrepeat", 0),
					Scale = GetVector3(args, "impostorscale") ?? LELEngine.Mathematics.Vector3.One,
					Show = GetValue(args, "impostorshow") ?? "both",
					SwapFrame = GetInt(args, "impostorswap", 0),
					Field = GetInt(args, "impostorfield", 0),
					FieldLodHeight = GetFloat(args, "impostorlod", 0.12f),
					DumpDirectory = GetValue(args, "impostordump"),
					Parallax = GetFloat(args, "impostorparallax", 1f),
					Cutoff = GetFloat(args, "impostorcutoff", 0.5f),
					ShadowBias = GetFloat(args, "impostorbias", -1f),
					ParallaxSteps = GetInt(args, "impostorsteps", 0),
					Agreement = GetFloat(args, "impostoragree", -1f),
					Height = GetFloat(args, "impostorheight", 3f),
					Prepass = GetBool(args, "impostorprepass", true),
					Lights = GetBool(args, "impostorlights", false)
				});
			}
			else if (GetBool(args, "ui", false))
			{
				// ui=1: the UI toolkit test scene (exitafter=seconds closes the game, for screenshot runs).
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "UITest";
				UITestScene.Load(scene, options.Animate, GetFloat(args, "exitafter", 0f), GetFloat(args, "uidump", 0f), GetFloat(args, "uiscript", 0f));
				Game.Mono.Renderer.Settings.GpuDriven = options.GpuDriven;
				GITestScene.InstallHarness(scene, options);
			}
			else
			{
				scene = Game.Mono.LoadEmptyScene();
				scene.Name = "GITest";
				GITestScene.Load(scene, options);
			}

			string savePath = GetValue(args, "savescene");
			if (savePath != null)
			{
				SceneSerializer.Save(scene, Path.GetFullPath(savePath));
				Console.WriteLine("[Scene] Saved " + Path.GetFullPath(savePath));
			}

			// Added after saving: the counter is a TestGame type that saved scenes should not reference.
			scene.CreateGameObject("FrameRateCounter").AddComponent<FrameRateCounter>();

			// sdfatlas=1: boxes of many shapes in steps, logging the distance field atlas (growing, freeing, full, animated scales).
			if (GetBool(args, "sdfatlas", false))
			{
				scene.CreateGameObject("SdfAtlasProbe").AddComponent<SdfAtlasProbe>();
			}

			// staticrebuild=1: the GI's static caches (the voxel geometry, the global distance field) are built again every
			// frame, so their passes' cost shows in every frame's profile.
			if (GetBool(args, "staticrebuild", false))
			{
				Game.Mono.UpdateFrame += _ => Lighting.GI.InvalidateStatic();
			}

			// exitframe=N closes the window after N frames (automated runs).
			// exitseconds=S closes it after S seconds of game time.
			int exitFrame = GetInt(args, "exitframe", 0);
			float exitSeconds = GetFloat(args, "exitseconds", 0f);
			if (exitFrame > 0 || exitSeconds > 0f)
			{
				int frame = 0;
				Game.Mono.UpdateFrame += _ =>
				{
					if ((exitFrame > 0 && ++frame >= exitFrame) || (exitSeconds > 0f && Time.time >= exitSeconds))
					{
						Game.Mono.Close();
					}
				};
			}

			// vsync=1: frames paced by the display, as the editor's (motion tests at a game's frame rate).
			if (GetBool(args, "vsync", false))
			{
				Game.Mono.VSync = LELEngine.Windowing.VSyncMode.On;
			}

			// busy=low,high and pacinglog=file: frames at the edge of the display's refresh, and what the pacing made of them.
			PacingProbe.Install(Game.Mono, GetValue(args, "busy"), GetValue(args, "pacinglog"));

			Game.Mono.Run();
			// Main function is frozen until game window closes
		}

		/// <summary>trace=voxel (voxel alpha cones), trace=sdf (SDF detail near field), default / trace=cones (SDF cones).</summary>
		private static GITraceMode ParseTraceMode(string value)
		{
			switch (value?.ToLowerInvariant())
			{
				case "voxel": return GITraceMode.VoxelCones;
				case "sdf": return GITraceMode.SdfDetail;
				default: return GITraceMode.SdfCones;
			}
		}

		/// <summary>voxmips=iso|aniso|sh (default: the engine's default).</summary>
		private static VoxelMipMode ParseVoxelMips(string value)
		{
			switch (value?.ToLowerInvariant())
			{
				case "iso": return VoxelMipMode.Isotropic;
				case "aniso": return VoxelMipMode.Anisotropic;
				case "sh": return VoxelMipMode.SphericalHarmonics;
				default: return new GlobalIlluminationSettings().VoxelMips;
			}
		}

		private static int GetInt(string[] args, string name, int defaultValue)
		{
			string value = GetValue(args, name);
			int parsed;
			return value != null && int.TryParse(value, out parsed) ? parsed : defaultValue;
		}

		private static float GetFloat(string[] args, string name, float defaultValue)
		{
			string value = GetValue(args, name);
			float parsed;
			return value != null && float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed) ? parsed : defaultValue;
		}

		/// <summary>"x,y,z" (invariant culture), or null.</summary>
		private static LELEngine.Mathematics.Vector3? GetVector3(string[] args, string name)
		{
			string[] parts = GetValue(args, name)?.Split(',');
			if (parts == null || parts.Length != 3)
			{
				return null;
			}

			var style = System.Globalization.NumberStyles.Float;
			var culture = System.Globalization.CultureInfo.InvariantCulture;
			return float.TryParse(parts[0], style, culture, out float x) && float.TryParse(parts[1], style, culture, out float y) && float.TryParse(parts[2], style, culture, out float z)
				? new LELEngine.Mathematics.Vector3(x, y, z)
				: null;
		}

		private static string GetValue(string[] args, string name)
		{
			foreach (string arg in args)
			{
				int eq = arg.IndexOf('=');
				if (eq > 0 && string.Equals(arg.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase))
				{
					return arg.Substring(eq + 1).Trim();
				}
			}

			return null;
		}

		// Parses "name=0" / "name=1" style switches.
		private static bool GetBool(string[] args, string name, bool defaultValue)
		{
			foreach (string arg in args)
			{
				int eq = arg.IndexOf('=');
				if (eq <= 0 || !string.Equals(arg.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				string value = arg.Substring(eq + 1).Trim();
				return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
			}

			return defaultValue;
		}

		#endregion
	}
}

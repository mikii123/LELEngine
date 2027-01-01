using System;
using System.Collections.Generic;

namespace LELEngine
{
	/// <summary>
	///     A set of GameObjects and the owner of their lifecycle. The scene keeps every attached component, the
	///     lists the renderer needs (active renderers, main camera and light) and runs the component callbacks.
	///
	///     Lifecycle starts with <see cref="StartLifecycle" />: before that (while a scene is built in code or
	///     loaded from a file) components are only registered, so serialized values are in place when Awake runs.
	///     A playing scene calls every component; a scene in edit mode (editor) only calls components marked
	///     <see cref="ExecuteAlways" />.
	/// </summary>
	public sealed class Scene
	{
		#region PublicFields

		/// <summary>
		///     The scene's name: its file's ("Levels/Mine.scene" is "Mine"), following the file when it is renamed or moved
		///     (<see cref="Path" />); a scene with no file has its own (set: "Untitled", one built in code). A scene's file
		///     keeps no name of its own (the user's rule, 2026-12-18: a renamed scene went on showing its old name).
		/// </summary>
		public string Name
		{
			get => string.IsNullOrEmpty(Path) ? ownName : System.IO.Path.GetFileNameWithoutExtension(Path);
			set => ownName = value;
		}

		/// <summary>Asset path of the scene file this scene was loaded from or saved to (null when never saved).</summary>
		public string Path { get; set; }

		/// <summary>Environment, shadow and GI settings saved with the scene (live while the scene is active).</summary>
		public SceneSettings Settings { get; set; } = new SceneSettings();

		internal Navigation.SceneNavigation.Prepared PreparedNavigation;

		/// <summary>True when every component receives its callbacks (game, play mode); false in edit mode.</summary>
		public bool IsPlaying { get; private set; }

		/// <summary>True once <see cref="StartLifecycle" /> ran; component callbacks are deferred until then.</summary>
		public bool LifecycleStarted { get; private set; }

		/// <summary>Every GameObject of the scene, roots and children, in creation order.</summary>
		public IReadOnlyList<GameObject> GameObjects => objects;

		/// <summary>Renderers that are enabled on active objects, in the order they were added.</summary>
		public IReadOnlyList<MeshRenderer> Renderers
		{
			get
			{
				RebuildIfDirty();
				return renderers;
			}
		}

		/// <summary>Components currently receiving Update calls (awake, enabled, on active objects).</summary>
		public IReadOnlyList<Behaviour> ActiveBehaviours
		{
			get
			{
				RebuildIfDirty();
				return running;
			}
		}

		/// <summary>
		///     First enabled base camera on an active object: it renders the scene, with the overlay cameras of its stack
		///     (<see cref="Camera.main" /> is its stack's lighting camera).
		/// </summary>
		public Camera MainCamera
		{
			get
			{
				RebuildIfDirty();
				// Chosen on every call: a camera's render type changes without the scene noticing.
				foreach (Camera camera in cameras)
				{
					// A camera rendering into a texture is not the screen's camera.
					if (!camera.dead && camera.RenderType == CameraRenderType.Base && camera.targetTexture == null)
					{
						return camera;
					}
				}

				return null;
			}
		}

		/// <summary>First enabled directional light on an active object.</summary>
		public DirectionalLight MainLight
		{
			get
			{
				RebuildIfDirty();
				return mainLight;
			}
		}

		/// <summary>The enabled directional lights on active objects, in the scene's order (<see cref="MainLight" /> first).</summary>
		public IReadOnlyList<DirectionalLight> DirectionalLights
		{
			get
			{
				RebuildIfDirty();
				return directionalLights;
			}
		}

		/// <summary>The scene's 2D physics world (created on first use: a rigidbody or collider becoming active, a query).</summary>
		public PhysicsScene2D Physics2D => physics2D ??= new PhysicsScene2D(this);

		/// <summary>The physics world when one was created (null until then).</summary>
		public PhysicsScene2D Physics2DIfCreated => physics2D;

		#endregion

		#region PrivateFields

		/// <summary>Fixed steps per frame at most (a stalled frame does not catch up forever).</summary>
		private const int MaxFixedStepsPerFrame = 8;

		// The name of a scene with no file (Name).
		private string ownName;

		private readonly List<GameObject> objects = new List<GameObject>();
		private readonly List<Behaviour> components = new List<Behaviour>();
		private List<Behaviour> pendingStart = new List<Behaviour>();
		/// <summary>Objects destroyed this frame (every node of a destroyed subtree), waiting for the end of the frame.</summary>
		private readonly List<GameObject> destroyQueue = new List<GameObject>();

		/// <summary>Components destroyed on their own this frame.</summary>
		private readonly List<Behaviour> componentDestroyQueue = new List<Behaviour>();

		/// <summary>Destroy(target, delay) calls waiting for their time (<see cref="Time.timeD" />), with the caller's trace.</summary>
		private readonly List<(EngineObject Target, double Due, string Trace)> timedDestroys = new List<(EngineObject, double, string)>();

		private List<Behaviour> running = new List<Behaviour>();

		// Of the running components, in their order, those whose class has an Update / LateUpdate / FixedUpdate: the frame's
		// loops go over these, not over every renderer of thousands that has none.
		private List<Behaviour> updating = new List<Behaviour>();
		private List<Behaviour> lateUpdating = new List<Behaviour>();
		private List<Behaviour> fixedUpdating = new List<Behaviour>();
		private List<Behaviour> frameLate;

		/// <summary>Counts the rebuilds of every scene's lists (and changes of the loaded scenes): what caches a frame's lists checks.</summary>
		internal static int ListsGeneration;

		// Passes that work every object's activity out once (GameObject.ActiveInHierarchy), counted over all scenes.
		private static int activityPasses;

		private List<MeshRenderer> renderers = new List<MeshRenderer>();

		/// <summary>The enabled cameras on active objects, in component order.</summary>
		private List<Camera> cameras = new List<Camera>();
		private DirectionalLight mainLight;
		private List<DirectionalLight> directionalLights = new List<DirectionalLight>();
		private bool dirty = true;
		private double fixedAccumulator;
		private int activationSuspended;
		private List<Behaviour> deferredActivation = new List<Behaviour>();
		private PhysicsScene2D physics2D;
		private List<Behaviour> frameActive;
		private readonly Scene[] single = new Scene[1];

		private enum Callback
		{
			Awake,
			OnEnable,
			Start,
			OnDisable,
			OnDestroy,
			OnValidate
		}

		#endregion

		#region Constructors

		public Scene()
			: this("Untitled")
		{ }

		public Scene(string name)
		{
			Name = name;
		}

		#endregion

		#region PublicMethods

		public GameObject CreateGameObject(string Name)
		{
			return new GameObject(Name, this);
		}

		public GameObject CreateGameObject(string Name, ICollection<string> components)
		{
			GameObject result = new GameObject(Name, this);
			foreach (string ob in components)
			{
				result.AddComponent(ob);
			}

			return result;
		}

		/// <summary>GameObjects without a parent, in the hierarchy's order (creation order unless moved: Transform.SetSiblingIndex).</summary>
		public List<GameObject> GetRootGameObjects()
		{
			var roots = new List<GameObject>();
			foreach (GameObject go in objects)
			{
				if (IsRoot(go))
				{
					roots.Add(go);
				}
			}

			return roots;
		}

		/// <summary>The place of a root object among the scene's roots (-1 when it is not one of them).</summary>
		public int GetRootIndex(GameObject root)
		{
			int index = 0;
			foreach (GameObject go in objects)
			{
				if (go == root)
				{
					return IsRoot(go) ? index : -1;
				}

				if (IsRoot(go))
				{
					index++;
				}
			}

			return -1;
		}

		/// <summary>
		///     Moves a root object to <paramref name="index" /> (clamped) among the scene's roots. The roots' order is their
		///     order in the scene's object list (children stand anywhere in it): the object goes in front of the root now at
		///     that place.
		/// </summary>
		public void SetRootIndex(GameObject root, int index)
		{
			int from = objects.IndexOf(root);
			if (from < 0 || !IsRoot(root))
			{
				return;
			}

			objects.RemoveAt(from);
			int at = objects.Count;
			int count = 0;
			index = Math.Max(0, index);
			for (int i = 0; i < objects.Count; i++)
			{
				if (!IsRoot(objects[i]))
				{
					continue;
				}

				if (count == index)
				{
					at = i;
					break;
				}

				count++;
			}

			objects.Insert(at, root);
		}

		public T FindObjectOfType<T>()
			where T : Behaviour
		{
			foreach (Behaviour component in components)
			{
				if (component is T typed && !component.dead)
				{
					return typed;
				}
			}

			return null;
		}

		public List<T> FindObjectsOfType<T>()
			where T : Behaviour
		{
			var result = new List<T>();
			foreach (Behaviour component in components)
			{
				if (component is T typed && !component.dead)
				{
					result.Add(typed);
				}
			}

			return result;
		}

		public GameObject FindObjectById(ulong id)
		{
			foreach (GameObject go in objects)
			{
				if (go.Id == id)
				{
					return go;
				}
			}

			return null;
		}

		public Behaviour FindComponentById(ulong id)
		{
			foreach (Behaviour component in components)
			{
				if (component.Id == id)
				{
					return component;
				}
			}

			return null;
		}

		/// <summary>
		///     Starts the component lifecycle: Awake and OnEnable for every component that may run (all of them when
		///     <paramref name="playing" />, otherwise only <see cref="ExecuteAlways" /> ones); Start follows before
		///     the next Update.
		/// </summary>
		public void StartLifecycle(bool playing)
		{
			if (LifecycleStarted)
			{
				return;
			}

			IsPlaying = playing;
			LifecycleStarted = true;
			// The scene's baked navmeshes join the world before its components start (agents look for them in OnEnable).
			Navigation.SceneNavigation.Prepared navigation = PreparedNavigation;
			PreparedNavigation = null;
			try
			{
				long navStart = FrameProfiler.Timestamp;
				Navigation.SceneNavigation.Sync(this, navigation);
				if (navStart != 0 && Settings?.Navigation?.NavMesh != null)
				{
					FrameProfiler.EventSince(navStart, "navigation", "registered baked surfaces", Name);
				}
			}
			catch (Exception e)
			{
				Debug.LogException(e);
			}

			long started = FrameProfiler.Timestamp;
			int count = components.Count;
			foreach (Behaviour component in new List<Behaviour>(components))
			{
				TryActivate(component);
			}

			// Playing: the obstacles that started with the scene carve its navmeshes before the first frame (Start calls,
			// paths and placements see the holes).
			if (playing)
			{
				try
				{
					Navigation.NavMesh.SettleCarving(this, navigation);
				}
				catch (Exception e)
				{
					Debug.LogException(e);
				}
			}

			// Only with the hitch profiler on (its text is not built otherwise).
			if (started != 0)
			{
				FrameProfiler.EventSince(started, "scene start", Name, $"Awake and OnEnable of {count} components ({(playing ? "play" : "edit")} mode; {components.Count - count} more made meanwhile)");
			}
		}

		/// <summary>
		///     One frame of game logic: pending Start calls, FixedUpdate (fixed step), Update, LateUpdate, then the
		///     objects destroyed during the frame are removed. Scenes loaded together run their frame through
		///     <see cref="UpdateScenes" /> instead (each phase for every scene before the next phase).
		/// </summary>
		public void Update(float deltaTime)
		{
			if (!LifecycleStarted)
			{
				return;
			}

			single[0] = this;
			UpdateScenes(single, deltaTime, ref fixedAccumulator);
			single[0] = null;
		}

		/// <summary>
		///     One frame of game logic for scenes loaded together, phase by phase as in Unity: every scene's pending
		///     Start calls and UI events, then the fixed steps (each step's FixedUpdate and physics step for every scene,
		///     the fixed time advancing once), every Update, the navigation step, every LateUpdate, and last the objects
		///     destroyed during the frame. <paramref name="fixedAccumulator" /> carries the fixed time not stepped yet.
		/// </summary>
		public static void UpdateScenes(IReadOnlyList<Scene> scenes, float deltaTime, ref double fixedAccumulator)
		{
			// Every loop below by index: a foreach over the interface allocated an enumerator per phase and fixed step, every
			// frame.
			Time.frameCount++;
			using (FrameProfiler.Begin("Start, UI input"))
			{
				for (int s = 0; s < scenes.Count; s++)
				{
					scenes[s].BeginFrame();
				}

				// UI events first: callbacks run before the components read the same input. Once for the panels of every
				// playing scene together: dispatched scene by scene, a scene without panels (DontDestroyOnLoad) dropped the
				// frame's events before the next scene's panels saw them.
				try
				{
					UIElements.UIRuntime.ProcessInput(scenes);
				}
				catch (Exception e)
				{
					Debug.LogException(e);
				}
			}

			// Fixed steps (FixedUpdate, then the physics step and its collision callbacks) catch up with the frame time,
			// as in Unity; a frame longer than Time.maximumDeltaTime runs a bounded number of steps.
			double step = Math.Max(0.001, Time.fixedDeltaTimeD);
			fixedAccumulator += Math.Min(deltaTime, Math.Max(step, Time.maximumDeltaTimeD));
			int steps = 0;
			using (FrameProfiler.Begin("Fixed steps"))
			{
				while (fixedAccumulator >= step && steps < MaxFixedStepsPerFrame)
				{
					fixedAccumulator -= step;
					steps++;
					Time.inFixedTimeStep = true;
					for (int s = 0; s < scenes.Count; s++)
					{
						scenes[s].FixedStep((float)step);
					}

					Time.fixedTimeD += step;
					Time.inFixedTimeStep = false;
				}
			}

			if (steps == MaxFixedStepsPerFrame)
			{
				fixedAccumulator = 0;
			}

			float interpolation = (float)(fixedAccumulator / step);
			Time.fixedSteps = steps;
			Time.fixedInterpolation = interpolation;
			using (FrameProfiler.Begin("Physics interpolation"))
			{
				for (int s = 0; s < scenes.Count; s++)
				{
					scenes[s].AfterFixedSteps(deltaTime, interpolation);
				}
			}

			using (FrameProfiler.Begin("Update callbacks"))
			{
				for (int s = 0; s < scenes.Count; s++)
				{
					scenes[s].UpdatePhase();
				}
			}

			// Animators advance after every Update (parameters set there are seen) and before LateUpdate, as in Unity.
			using (FrameProfiler.Begin("Animation"))
			{
				for (int s = 0; s < scenes.Count; s++)
				{
					scenes[s].AnimationPhase(deltaTime, global::LELEngine.Animation.AnimatorUpdateMode.Normal);
				}
			}

			// Navigation step (agents move, obstacles carve) between Update and LateUpdate, as in Unity: once a frame for every
			// scene (the navigation world, the carver and the crowd are shared by the loaded scenes).
			using (FrameProfiler.Begin("Navigation"))
			{
				try
				{
					Navigation.NavMesh.Update(scenes, deltaTime);
				}
				catch (Exception e)
				{
					Debug.LogException(e);
				}
			}

			using (FrameProfiler.Begin("LateUpdate callbacks"))
			{
				for (int s = 0; s < scenes.Count; s++)
				{
					scenes[s].LateUpdatePhase();
				}
			}

			using (FrameProfiler.Begin("Destroy queue"))
			{
				for (int s = 0; s < scenes.Count; s++)
				{
					scenes[s].EndFrame();
				}
			}
		}

		/// <summary>Destroys every object of the scene now (unloading, reloading).</summary>
		public void Unload()
		{
			PreparedNavigation = null;
			Navigation.SceneNavigation.Unregister(this);
			foreach (GameObject root in GetRootGameObjects())
			{
				// An earlier callback may have moved a later root into a surviving scene.
				if (root.scene == this) DestroyNow(root);
			}

			// A callback can detach a pooled effect from a later root. It was absent from
			// the snapshot and is no longer in the subtree. Finish it before dropping the queues.
			if (objects.Count != 0) FinishUnload();

			destroyQueue.Clear();
			componentDestroyQueue.Clear();
			timedDestroys.Clear();
			pendingStart.Clear();
			animation?.Clear();
			physics2D?.Dispose();
			physics2D = null;
			dirty = true;
		}

		/// <summary>Calls OnValidate on a component (editor, after an inspector edit or a load; also in edit mode).</summary>
		public void Validate(Behaviour component)
		{
			Call(component, Callback.OnValidate);
		}

		#endregion

		#region InternalMethods

		internal void AddGameObject(GameObject go)
		{
			objects.Add(go);
			dirty = true;
		}

		internal void AddComponent(Behaviour component)
		{
			components.Add(component);
			dirty = true;
			if (activationSuspended > 0)
			{
				deferredActivation.Add(component);
			}
			else
			{
				TryActivate(component);
			}
		}

		/// <summary>
		///     Defers the lifecycle of components added until <see cref="ResumeActivation" /> (objects instantiated from
		///     serialized data into a running scene: Awake must see the deserialized field values).
		/// </summary>
		public void SuspendActivation()
		{
			activationSuspended++;
		}

		/// <summary>
		///     Moves an object with its descendants into <paramref name="target" /> (SceneManager.MoveGameObjectToScene: a root;
		///     Transform.SetParent: one already under its parent of that scene):
		///     its components get OnDisable here and OnEnable there, so physics bodies and other per-scene registrations
		///     move with them; Awake does not run again, and a pending Start runs in the target scene.
		/// </summary>
		internal void MoveRootTo(GameObject root, Scene target, bool transferring = false)
		{
			var subtree = new List<GameObject>();
			CollectSubtree(root, subtree);
			// The callbacks may add or destroy components of the node: each loop walks a copy of its list.
			var batch = new List<Behaviour>();
			foreach (GameObject node in subtree)
			{
				foreach (Behaviour component in Snapshot(node, batch))
				{
					// Only a committed play-to-play transfer can keep a complete hierarchy attached.
					// A pending Start must still be queued in the new scene.
					if (!transferring || !component.startCalled || component is not IKeepEnabledOnSceneTransfer)
					{
						TryDeactivate(component);
					}
				}
			}

			// What was destroyed in the subtree this frame (a dead child, a dead component) finishes in the target scene:
			// left out of both queues, it stayed in the target dead for good (no OnDestroy, its resources never released).
			foreach (GameObject node in subtree)
			{
				objects.Remove(node);
				if (destroyQueue.Remove(node))
				{
					target.destroyQueue.Add(node);
				}

				foreach (Behaviour component in node.Components)
				{
					components.Remove(component);
					pendingStart.Remove(component);
					if (componentDestroyQueue.Remove(component))
					{
						target.componentDestroyQueue.Add(component);
					}

					deferredActivation.Remove(component);
				}

				node.scene = target;
				target.objects.Add(node);
				foreach (Behaviour component in node.Components)
				{
					target.components.Add(component);
				}
			}

			// Destroy(target, delay) of the moved objects and components goes with them: left here, it was lost when this
			// scene unloaded first.
			for (int i = timedDestroys.Count - 1; i >= 0; i--)
			{
				EngineObject due = timedDestroys[i].Target;
				Scene owner = due is GameObject go ? go.scene : (due as Behaviour)?.gameObject?.scene;
				if (owner == target)
				{
					target.timedDestroys.Add(timedDestroys[i]);
					timedDestroys.RemoveAt(i);
				}
			}

			dirty = true;
			target.dirty = true;
			foreach (GameObject node in subtree)
			{
				foreach (Behaviour component in Snapshot(node, batch))
				{
					target.TryActivate(component);
				}
			}
		}

		public void ResumeActivation()
		{
			if (activationSuspended == 0 || --activationSuspended > 0)
			{
				return;
			}

			List<Behaviour> batch = deferredActivation;
			deferredActivation = new List<Behaviour>();
			foreach (Behaviour component in batch)
			{
				TryActivate(component);
			}
		}

		internal void OnComponentStateChanged(Behaviour component)
		{
			if (component.enabledSelf)
			{
				TryActivate(component);
			}
			else
			{
				TryDeactivate(component);
			}

			dirty = true;
		}

		/// <summary>The object's active flag or its parent changed: (de)activate it and its descendants.</summary>
		internal void OnHierarchyActiveChanged(GameObject go)
		{
			var subtree = new List<GameObject>();
			CollectSubtree(go, subtree);
			// Awake / OnEnable / OnDisable may add or destroy components of the node: walk a copy of its list.
			var batch = new List<Behaviour>();
			foreach (GameObject node in subtree)
			{
				bool active = node.activeInHierarchy;
				foreach (Behaviour component in Snapshot(node, batch))
				{
					if (active)
					{
						TryActivate(component);
					}
					else
					{
						TryDeactivate(component);
					}
				}
			}

			dirty = true;
		}

		/// <summary>
		///     Destroy: the object, its descendants and all their components die now (null for the game, no more
		///     callbacks but OnDisable / OnDestroy); the end of the frame finishes them (<see cref="ProcessDestroyQueue" />).
		/// </summary>
		internal void Kill(GameObject go, string trace)
		{
			var subtree = new List<GameObject>();
			CollectSubtree(go, subtree);
			foreach (GameObject node in subtree)
			{
				if (node.dead)
				{
					continue;
				}

				node.Kill(trace);
				foreach (Behaviour component in node.Components)
				{
					if (!component.dead)
					{
						component.Kill(trace);
					}
				}

				destroyQueue.Add(node);
			}

			dirty = true;
		}

		/// <summary>Destroy of one component (see <see cref="Kill(GameObject, string)" />).</summary>
		internal void Kill(Behaviour component, string trace)
		{
			component.Kill(trace);
			componentDestroyQueue.Add(component);
			dirty = true;
		}

		internal void DestroyLater(EngineObject target, float delay, string trace)
		{
			timedDestroys.Add((target, Time.timeD + delay, trace));
		}

		/// <summary>DestroyImmediate: kills the object and finishes it now.</summary>
		internal void DestroyNow(GameObject go)
		{
			if (go.destroyed)
			{
				return;
			}

			string trace = go.dead ? go.destroyTrace : EngineObject.CaptureDestroyTrace();
			var subtree = new List<GameObject>();
			CollectSubtree(go, subtree);
			foreach (GameObject node in subtree)
			{
				if (!node.dead)
				{
					node.Kill(trace);
				}

				foreach (Behaviour component in node.Components)
				{
					if (!component.dead)
					{
						component.Kill(trace);
					}
				}
			}

			FinishDestroy(subtree, null);
		}

		internal void DestroyComponentNow(Behaviour component)
		{
			if (component.destroyed)
			{
				return;
			}

			if (!component.dead)
			{
				component.Kill(null);
			}

			FinishDestroy(null, new List<Behaviour> { component });
		}

		#endregion

		#region PrivateMethods

		// The node's components as they are now, in the caller's list (one per call: the callbacks can re-enter).
		private static List<Behaviour> Snapshot(GameObject node, List<Behaviour> batch)
		{
			batch.Clear();
			batch.AddRange(node.Components);
			return batch;
		}

		private static bool IsRoot(GameObject go)
		{
			return go.transform == null || go.transform.parent == null;
		}

		private void FinishUnload()
		{
			// Don't start new behaviours spawned during final cleanup. Follow the remaining
			// hierarchy even if a callback already destroyed the parent of a late child.
			SuspendActivation();
			try
			{
				while (objects.Count != 0)
				{
					GameObject root = objects[0];
					if (root.destroyed)
					{
						objects.RemoveAt(0);
						continue;
					}
					while (root.transform?.parent?.gameObject is GameObject parent && !parent.destroyed && parent.scene == this)
					{
						root = parent;
					}
					DestroyNow(root);
				}
			}
			finally
			{
				ResumeActivation();
			}
		}

		// ---------------------------------------------------------------- frame phases (UpdateScenes)

		private void BeginFrame()
		{
			if (!LifecycleStarted)
			{
				return;
			}

			RunPendingStarts();
		}

		private void FixedStep(float step)
		{
			if (!LifecycleStarted)
			{
				return;
			}

			RebuildIfDirty();
			List<Behaviour> fixedBatch = fixedUpdating;
			using (FrameProfiler.Begin("FixedUpdate callbacks"))
			{
				bool profile = FrameProfiler.Enabled;
				foreach (Behaviour component in fixedBatch)
				{
					// Only the classes that have a FixedUpdate: a scene of thousands of renderers called theirs for nothing.
					if (!component.enableCalled || component.dead || (component.Callbacks & Behaviour.FrameCallbacks.FixedUpdate) == 0) continue;
					long started = profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
					try
					{
						component.FixedUpdate();
					}
					catch (Exception e)
					{
						Debug.LogException(e, component);
					}

					if (profile)
					{
						ReportSlow(component, "FixedUpdate", started);
					}
				}
			}

			// AnimatePhysics animators move with the fixed steps, before the physics step sees their transforms.
			AnimationPhase(step, global::LELEngine.Animation.AnimatorUpdateMode.AnimatePhysics);

			if (IsPlaying && physics2D != null && global::LELEngine.Physics2D.simulationMode == SimulationMode2D.FixedUpdate)
			{
				using (FrameProfiler.Begin("Physics2D step"))
				{
					physics2D.Step(step);
				}
			}
		}

		/// <summary>The animation system of this scene (created on first use: an Animator registered).</summary>
		internal global::LELEngine.Animation.AnimationSystem AnimationSystem => animation ?? (animation = new global::LELEngine.Animation.AnimationSystem(this));

		/// <summary>The animation system when an Animator created it (null otherwise).</summary>
		internal global::LELEngine.Animation.AnimationSystem animation;

		private void AnimationPhase(float deltaTime, global::LELEngine.Animation.AnimatorUpdateMode mode)
		{
			if (!LifecycleStarted || animation == null)
			{
				return;
			}

			try
			{
				animation.Update(deltaTime, mode);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
			}
		}

		private void AfterFixedSteps(float deltaTime, float interpolation)
		{
			if (!LifecycleStarted || !IsPlaying || physics2D == null)
			{
				return;
			}

			if (global::LELEngine.Physics2D.simulationMode == SimulationMode2D.Update)
			{
				physics2D.Step(deltaTime);
			}

			physics2D.ApplyInterpolation(interpolation);
		}

		private void UpdatePhase()
		{
			// The same components get LateUpdate: one added during Update waits for its Start. Each loop goes over the
			// components whose class has that callback (in the running components' order).
			if (LifecycleStarted)
			{
				RebuildIfDirty();
				frameActive = updating;
				frameLate = lateUpdating;
			}
			else
			{
				frameActive = null;
				frameLate = null;
			}

			if (frameActive == null)
			{
				return;
			}

			bool profile = FrameProfiler.Enabled;
			foreach (Behaviour component in frameActive)
			{
				if (!component.enableCalled || component.dead || (component.Callbacks & Behaviour.FrameCallbacks.Update) == 0) continue;
				long started = profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
				try
				{
					component.Update();
				}
				catch (Exception e)
				{
					Debug.LogException(e, component);
				}

				if (profile)
				{
					ReportSlow(component, "Update", started);
				}
			}
		}

		// A component's callback that took a millisecond or more: named in the hitch log (the profiler is on).
		private static void ReportSlow(Behaviour component, string callback, long started)
		{
			double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			if (ms >= 1.0)
			{
				FrameProfiler.Event("callback", component.GetType().Name + "." + callback, ms, "on '" + component.gameObject?.Name + "'");
			}
		}

		private void LateUpdatePhase()
		{
			if (frameLate == null)
			{
				return;
			}

			bool profile = FrameProfiler.Enabled;
			foreach (Behaviour component in frameLate)
			{
				if (!component.enableCalled || component.dead || (component.Callbacks & Behaviour.FrameCallbacks.LateUpdate) == 0) continue;
				long started = profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
				try
				{
					component.LateUpdate();
				}
				catch (Exception e)
				{
					Debug.LogException(e, component);
				}

				if (profile)
				{
					ReportSlow(component, "LateUpdate", started);
				}
			}
		}

		private void EndFrame()
		{
			frameActive = null;
			frameLate = null;
			if (LifecycleStarted)
			{
				StartTimedDestroys();
				ProcessDestroyQueue();
			}
		}

		/// <summary>Destroy(target, delay) calls whose time came: the objects die now and finish below.</summary>
		private void StartTimedDestroys()
		{
			if (timedDestroys.Count == 0)
			{
				return;
			}

			for (int i = timedDestroys.Count - 1; i >= 0; i--)
			{
				(EngineObject target, double due, string trace) = timedDestroys[i];
				if (target.dead)
				{
					timedDestroys.RemoveAt(i);
				}
				else if (due <= Time.timeD)
				{
					timedDestroys.RemoveAt(i);
					if (target is GameObject go)
					{
						go.scene?.Kill(go, trace);
					}
					else if (target is Behaviour component)
					{
						component.gameObject?.scene?.Kill(component, trace);
					}
				}
			}
		}

		private bool CanRun(Behaviour component)
		{
			return LifecycleStarted && (IsPlaying || component.executeAlways);
		}

		private void TryActivate(Behaviour component)
		{
			dirty = true;
			if (component.dead || !CanRun(component) || component.gameObject == null || !component.gameObject.activeInHierarchy)
			{
				return;
			}

			if (!component.awakeCalled)
			{
				component.awakeCalled = true;
				Call(component, Callback.Awake);
			}

			if (component.enabledSelf && !component.enableCalled && !component.dead && component.gameObject.activeInHierarchy)
			{
				component.enableCalled = true;
				Call(component, Callback.OnEnable);
				if (!component.startCalled)
				{
					pendingStart.Add(component);
				}
			}
		}

		private void TryDeactivate(Behaviour component)
		{
			dirty = true;
			if (!component.enableCalled)
			{
				return;
			}

			component.enableCalled = false;
			Call(component, Callback.OnDisable);
		}

		private void RunPendingStarts()
		{
			if (pendingStart.Count == 0)
			{
				return;
			}

			long started = FrameProfiler.Timestamp;
			int ran = 0;
			while (pendingStart.Count > 0)
			{
				List<Behaviour> batch = pendingStart;
				pendingStart = new List<Behaviour>();
				foreach (Behaviour component in batch)
				{
					// Disabled again before its Start: Start runs when it is next enabled.
					if (component.dead || component.startCalled || !component.enableCalled)
					{
						continue;
					}

					component.startCalled = true;
					ran++;
					Call(component, Callback.Start);
				}
			}

			if (ran >= 50)
			{
				// Only with the hitch profiler on (its text is not built otherwise).
				if (started != 0)
				{
					FrameProfiler.EventSince(started, "scene start", Name, $"Start of {ran} components");
				}
			}
		}

		/// <summary>
		///     Finishes the objects destroyed during the frame, together. OnDestroy may destroy more: those finish in the
		///     same frame (a bounded number of rounds).
		/// </summary>
		private void ProcessDestroyQueue()
		{
			for (int round = 0; round < 8 && (destroyQueue.Count > 0 || componentDestroyQueue.Count > 0); round++)
			{
				// Each dead object with its current descendants: a child created under it after Destroy goes too, a child
				// moved out of it after Destroy is still in the queue on its own.
				var nodes = new List<GameObject>();
				var seen = new HashSet<GameObject>();
				foreach (GameObject queued in destroyQueue)
				{
					if (queued.destroyed || seen.Contains(queued))
					{
						continue;
					}

					int first = nodes.Count;
					CollectSubtree(queued, nodes);
					for (int i = nodes.Count - 1; i >= first; i--)
					{
						GameObject node = nodes[i];
						if (node.destroyed || !seen.Add(node))
						{
							nodes.RemoveAt(i);
						}
						else if (!node.dead)
						{
							node.Kill(queued.destroyTrace);
							foreach (Behaviour component in node.Components)
							{
								if (!component.dead)
								{
									component.Kill(queued.destroyTrace);
								}
							}
						}
					}
				}

				destroyQueue.Clear();
				var lone = new List<Behaviour>(componentDestroyQueue);
				componentDestroyQueue.Clear();
				FinishDestroy(nodes, lone);
			}
		}

		/// <summary>
		///     The end of a destroy, for dead objects (every node of their subtrees, parents first) and dead components of
		///     living objects, in three passes over the batch: OnDisable; OnDestroy and the Destroyed events (the batch is
		///     still usable); then the objects become destroyed, release their engine resources and leave the scene.
		/// </summary>
		private void FinishDestroy(List<GameObject> nodes, List<Behaviour> lone)
		{
			nodes ??= new List<GameObject>();
			lone ??= new List<Behaviour>();

			// OnDisable may destroy a sibling component now (DestroyImmediate): walk a copy of each list.
			var snapshot = new List<Behaviour>();
			foreach (GameObject node in nodes)
			{
				foreach (Behaviour component in Snapshot(node, snapshot))
				{
					TryDeactivate(component);
				}
			}

			foreach (Behaviour component in lone)
			{
				TryDeactivate(component);
			}

			foreach (GameObject node in nodes)
			{
				foreach (Behaviour component in new List<Behaviour>(node.Components))
				{
					FinishComponentCallbacks(component);
				}

				if (!node.destroyCallbacksRun)
				{
					node.destroyCallbacksRun = true;
					node.RaiseDestroyed();
				}
			}

			foreach (Behaviour component in lone)
			{
				FinishComponentCallbacks(component);
			}

			var roots = new List<GameObject>();
			var batch = new HashSet<GameObject>(nodes);
			foreach (GameObject node in nodes)
			{
				if (node.destroyed)
				{
					continue;
				}

				foreach (Behaviour component in node.Components)
				{
					ReleaseComponent(component);
				}

				node.destroyed = true;
				Transform parent = node.transform?.parent;
				if (parent != null && !batch.Contains(parent.gameObject))
				{
					roots.Add(node);
				}
			}

			foreach (Behaviour component in lone)
			{
				if (ReleaseComponent(component))
				{
					component.gameObject?.RemoveComponentEntry(component);
				}
			}

			objects.RemoveAll(o => o.destroyed);
			components.RemoveAll(c => c.destroyed);

			// Out of the living parents' child lists (a destroyed object's Transform no longer notifies the scene).
			foreach (GameObject root in roots)
			{
				root.transform.SetParent(null, false);
			}

			dirty = true;
		}

		private static void FinishComponentCallbacks(Behaviour component)
		{
			// Once: an OnDestroy may DestroyImmediate an object of the batch it belongs to.
			if (component.destroyCallbacksRun)
			{
				return;
			}

			component.destroyCallbacksRun = true;
			if (component.awakeCalled)
			{
				Call(component, Callback.OnDestroy);
			}

			component.RaiseDestroyed();
		}

		/// <summary>Marks the component destroyed and releases its resources (false when that already happened).</summary>
		private static bool ReleaseComponent(Behaviour component)
		{
			if (component.destroyed)
			{
				return false;
			}

			component.destroyed = true;
			component.ReleaseResources();
			return true;
		}

		private static void CollectSubtree(GameObject go, List<GameObject> result)
		{
			result.Add(go);
			if (go.transform == null)
			{
				return;
			}

			foreach (Transform child in go.transform.Children)
			{
				CollectSubtree(child.gameObject, result);
			}
		}

		private void RebuildIfDirty()
		{
			if (!dirty)
			{
				return;
			}

			using FrameProfiler.Scope profiled = FrameProfiler.Begin("Scene lists rebuilt (every component looked at)");
			dirty = false;
			ListsGeneration++;
			int activityPass = ++activityPasses;

			// The components are looked at in runs, on all cores from RebuildAllCoresFrom on (a scene of thousands of
			// objects whose activity changes every frame rebuilt for milliseconds on one); the runs' lists are joined in
			// order. Only the components' and their objects' fields are read, and each object's activity memo written.
			int count = components.Count;
			int runCount = (count + RebuildRun - 1) / RebuildRun;
			while (rebuildRuns.Count < runCount)
			{
				rebuildRuns.Add(new RebuildRunLists());
			}

			if (count < RebuildAllCoresFrom)
			{
				for (int run = 0; run < runCount; run++)
				{
					RebuildRunOf(run, activityPass);
				}
			}
			else
			{
				System.Threading.Tasks.Parallel.For(0, runCount, run => RebuildRunOf(run, activityPass));
			}

			int runningCount = 0, updatingCount = 0, lateCount = 0, fixedCount = 0, rendererCount = 0, cameraCount = 0, lightCount = 0;
			for (int run = 0; run < runCount; run++)
			{
				RebuildRunLists lists = rebuildRuns[run];
				runningCount += lists.Running.Count;
				updatingCount += lists.Updating.Count;
				lateCount += lists.LateUpdating.Count;
				fixedCount += lists.FixedUpdating.Count;
				rendererCount += lists.Renderers.Count;
				cameraCount += lists.Cameras.Count;
				lightCount += lists.Lights.Count;
			}

			var newRunning = new List<Behaviour>(runningCount);
			var newUpdating = new List<Behaviour>(updatingCount);
			var newLateUpdating = new List<Behaviour>(lateCount);
			var newFixedUpdating = new List<Behaviour>(fixedCount);
			var newRenderers = new List<MeshRenderer>(rendererCount);
			var newCameras = new List<Camera>(cameraCount);
			var newLights = new List<DirectionalLight>(lightCount);
			for (int run = 0; run < runCount; run++)
			{
				RebuildRunLists lists = rebuildRuns[run];
				newRunning.AddRange(lists.Running);
				newUpdating.AddRange(lists.Updating);
				newLateUpdating.AddRange(lists.LateUpdating);
				newFixedUpdating.AddRange(lists.FixedUpdating);
				newRenderers.AddRange(lists.Renderers);
				newCameras.AddRange(lists.Cameras);
				newLights.AddRange(lists.Lights);
			}

			// The running list's kinds for the passes (Rendering.BehaviourIndex), from what the runs found: the passes would
			// look at every component again for them.
			Rendering.BehaviourIndex index = Rendering.BehaviourIndex.Fresh(newRunning);
			for (int run = 0; run < runCount; run++)
			{
				RebuildRunLists lists = rebuildRuns[run];
				foreach (Behaviour listed in lists.Listed)
				{
					index.Add(listed);
				}

				lists.Clear();
			}

			// New list instances: callers iterating the previous lists (Update loops) stay valid.
			running = newRunning;
			updating = newUpdating;
			lateUpdating = newLateUpdating;
			fixedUpdating = newFixedUpdating;
			renderers = newRenderers;
			cameras = newCameras;
			directionalLights = newLights;
			mainLight = newLights.Count > 0 ? newLights[0] : null;
		}

		// RebuildIfDirty's runs of components, and the count from which they go on all cores.
		private const int RebuildRun = 1024;
		private const int RebuildAllCoresFrom = 4096;
		private readonly List<RebuildRunLists> rebuildRuns = new List<RebuildRunLists>();

		private sealed class RebuildRunLists
		{
			public readonly List<Behaviour> Running = new List<Behaviour>();
			public readonly List<Behaviour> Updating = new List<Behaviour>();
			public readonly List<Behaviour> LateUpdating = new List<Behaviour>();
			public readonly List<Behaviour> FixedUpdating = new List<Behaviour>();
			public readonly List<MeshRenderer> Renderers = new List<MeshRenderer>();
			public readonly List<Camera> Cameras = new List<Camera>();
			public readonly List<DirectionalLight> Lights = new List<DirectionalLight>();

			// The running ones the passes' index lists (Rendering.BehaviourIndex.Listed).
			public readonly List<Behaviour> Listed = new List<Behaviour>();

			public void Clear()
			{
				Listed.Clear();
				Running.Clear();
				Updating.Clear();
				LateUpdating.Clear();
				FixedUpdating.Clear();
				Renderers.Clear();
				Cameras.Clear();
				Lights.Clear();
			}
		}

		private void RebuildRunOf(int run, int activityPass)
		{
			RebuildRunLists lists = rebuildRuns[run];
			int end = Math.Min(components.Count, (run + 1) * RebuildRun);
			for (int i = run * RebuildRun; i < end; i++)
			{
				Behaviour component = components[i];
				if (component.dead)
				{
					continue;
				}

				if (component.enableCalled)
				{
					lists.Running.Add(component);
					if (Rendering.BehaviourIndex.Listed(component))
					{
						lists.Listed.Add(component);
					}

					Behaviour.FrameCallbacks callbacks = component.Callbacks;
					if ((callbacks & Behaviour.FrameCallbacks.Update) != 0)
					{
						lists.Updating.Add(component);
					}

					if ((callbacks & Behaviour.FrameCallbacks.LateUpdate) != 0)
					{
						lists.LateUpdating.Add(component);
					}

					if ((callbacks & Behaviour.FrameCallbacks.FixedUpdate) != 0)
					{
						lists.FixedUpdating.Add(component);
					}
				}

				// isActiveAndEnabled, each object's activity worked out once for the whole rebuild (not up to the root for every
				// component of every part).
				if (!component.enabledSelf || component.gameObject == null || !component.gameObject.ActiveInHierarchy(activityPass))
				{
					continue;
				}

				switch (component)
				{
					case MeshRenderer renderer:
						lists.Renderers.Add(renderer);
						break;
					case Camera cam:
						lists.Cameras.Add(cam);
						break;
					case DirectionalLight dir:
						lists.Lights.Add(dir);
						break;
				}
			}
		}

		private static readonly string[] CallbackScopes = { "Awake", "OnEnable", "Start", "OnDisable", "OnDestroy", "OnValidate" };

		private static void Call(Behaviour component, Callback callback)
		{
			if (FrameProfiler.Enabled)
			{
				// One line per kind of callback in the frame's tree, and each slow one by its component's name.
				long started = System.Diagnostics.Stopwatch.GetTimestamp();
				using (FrameProfiler.Begin(CallbackScopes[(int)callback]))
				{
					CallNow(component, callback);
				}

				double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
				if (ms >= 0.5)
				{
					FrameProfiler.Event("callback", component.GetType().Name + "." + CallbackScopes[(int)callback], ms, "on '" + component.gameObject?.Name + "'");
				}

				return;
			}

			CallNow(component, callback);
		}

		private static void CallNow(Behaviour component, Callback callback)
		{
			try
			{
				switch (callback)
				{
					case Callback.Awake:
						component.Awake();
						break;
					case Callback.OnEnable:
						component.OnEnable();
						break;
					case Callback.Start:
						component.Start();
						break;
					case Callback.OnDisable:
						component.OnDisable();
						break;
					case Callback.OnDestroy:
						component.OnDestroy();
						break;
					case Callback.OnValidate:
						component.OnValidate();
						break;
				}
			}
			catch (Exception e)
			{
				Debug.LogException(e, component);
			}
		}

		#endregion
	}
}

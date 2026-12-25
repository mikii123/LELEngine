using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Hexa.NET.ImGui;
using Hexa.NET.ImGuizmo;
using LELEngine.Mathematics;
using NMatrix4 = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector2 = System.Numerics.Vector2;
using NVector3 = System.Numerics.Vector3;

namespace LELEngine.Editor
{
	/// <summary>
	///     The editable view of the scene, rendered by the game's own renderer (same lighting and GI as the game)
	///     from an editor camera that is not part of the scene.
	///     Right mouse: look + WASD/QE fly (Shift faster, wheel while flying changes the speed); middle mouse: pan (the
	///     scene follows the mouse at the depth of what is under or near it); both drags last until released, over the view
	///     or not; wheel: dolly a fifth of the way to what the mouse points at (a mesh, else the depth of what is drawn near
	///     the cursor or in the view: <see cref="NavigationDepth" />), as fast far away as close up; F: frame the selection;
	///     W / E / R: move / rotate / scale gizmo; left click: select; handles of the selection's 2D colliders
	///     (<see cref="Physics2DGizmos" />).
	/// </summary>
	internal sealed class SceneViewPanel : IDisposable, IEditorPanel
	{
		#region PublicFields

		public bool IsFocused { get; private set; }
		public ViewRenderer ViewRenderer { get; private set; }

		/// <summary>The scene camera's position and view direction (the audio listener in edit mode).</summary>
		public Vector3 CameraPosition => position;

		public Vector3 CameraForward => Forward();

		/// <summary>Depth the view looks at (pans move the scene at it).</summary>
		public float FocusDistance => focusDistance;

		/// <summary>The view's image in the main window's client coordinates (tests).</summary>
		public (NVector2 Min, NVector2 Size) ViewRect => (viewMin, viewSize);

		/// <summary>The camera drag's state and the last frame's motion (tests: logcamera=file).</summary>
		public string DescribeDrag()
		{
			string typical = TryViewDepth(out float median) ? median.ToString("0.##") : "-";
			return $"drag {cameraDrag} delta ({lastDragDelta.X:0.#}, {lastDragDelta.Y:0.#}) camera ({position.X:0.###}, {position.Y:0.###}, {position.Z:0.###}) yaw {yaw:0.##} pitch {pitch:0.##} focus {focusDistance:0.##} drawn {typical} source {navigationSource} at ({navigationAt.X:0.###}, {navigationAt.Y:0.###})";
		}

		// The last frame's drag motion (tests).
		private NVector2 lastDragDelta;

		// Where the last navigation depth came from and the point of the view it was asked for (tests).
		private string navigationSource = "-";
		private Vector2 navigationAt;

		/// <summary>Views render every frame, not only on changes (animated shaders, time-based effects).</summary>
		public bool AlwaysRefresh { get; private set; }

		/// <summary>Draw the navmesh, agents and obstacles in the view.</summary>
		public bool ShowNavigation { get; private set; } = true;

		/// <summary>
		///     Maximize / Minimize, the button at the right end of the toolbar (a video player's full screen icons): the Scene
		///     window fills the editor below the menu bar and the other windows are not drawn. The maximized window is
		///     a window of its own (not docked, not saved in the layout), so restoring gives the layout back as it was. Kept
		///     with the editor's windows (the project's UserSettings/Windows.json); Play restores it and brings the Game window forward.
		/// </summary>
		public bool Maximized { get; set; }

		#endregion

		#region PrivateFields

		private readonly EditorApplication editor;
		private readonly GameObject cameraObject;
		private readonly Camera camera;
		private readonly Physics2DGizmos physicsGizmos;
		private Vector3 position = new Vector3(0f, 3f, -9f);
		private float yaw;
		private float pitch = 15f;
		private float flySpeed = 6f;

		/// <summary>
		///     The frame time flying moves by, averaged over about ten frames (Unity's smoothDeltaTime). An editor bound by the
		///     GPU (a volume filling the view) measures frame times that alternate, 11 / 23 ms, while the display shows its
		///     frames at an even rate: moving by the raw time made every flight sideways judder, the gizmo with it
		///     (2026-11-07). Turning follows the mouse per frame and never had it.
		/// </summary>
		private float smoothDeltaTime = 1f / 60f;

		private const float DeltaTimeSmoothing = 0.1f;

		/// <summary>Depth of what the view looks at (last mouse pick or framed object): pans move the scene at it.</summary>
		private float focusDistance = 10f;

		private const float WheelShare = 0.2f;
		private const float MinFocusDistance = 0.05f;
		private const float MinNearClip = 0.05f;
		private Bounds[] clipBounds = Array.Empty<Bounds>();
		private (int Lists, int Scene, int Geometry) clipBoundsVersion = (-1, -1, -1);
		private readonly ViewRefresh refresh = new ViewRefresh();
		private const string MaximizedWindowName = "Scene###SceneMaximized";
		private bool visible;
		private bool focusRequested;
		private bool wasMaximized;
		private NVector2 viewMin;
		private NVector2 viewSize = new NVector2(640, 360);
		private string savedState;
		private ImGuizmoOperation operation = ImGuizmoOperation.Translate;
		private ImGuizmoMode mode = ImGuizmoMode.Local;
		private bool gizmoWasUsing;

		// A gizmo drag with several objects selected: the transforms it moves and their states when it started (null:
		// one object, an edit of its transform).
		private List<Transform> gizmoGroup;
		private List<byte[]> gizmoBefore;
		private NVector2 pressPosition;

		// Camera drags: look (right button, with WASD flight) and pan (middle button). One starts on a press over the view
		// and lasts while its button is held, over the view or not, moving by the cursor's motion as the UI sees it. Before
		// 2026-11-08 a pan stopped when the cursor left the view and started only past ImGui's 6 px drag threshold, while
		// looking did neither: the user found panning and turning inconsistent. The cursor is never captured (hidden with
		// relative motion): GLFW's warps came in as jumps, and remote desktops and tablets send absolute positions, which a
		// captured cursor turns into motion towards one side only (see ImGuiController.CapturedMouseDelta's history in
		// notes/editor/scene-view-navigation.md, "Camera drags").
		private enum CameraDrag
		{
			None,
			Look,
			Pan
		}

		private CameraDrag cameraDrag;

		private bool flying => cameraDrag == CameraDrag.Look;

		private const float LookDegreesPerPixel = 0.2f;

		private bool pressCanPick;

		// A prefab or model dragged over the view: its instance under the mouse (no part of the undo history), its file,
		// where it stands and the mouse's place it was put for (UpdateDragPreview).
		private GameObject dragPreview;
		private string dragPreviewAsset;
		private Vector3 dragPreviewPoint;
		private NVector2 dragPreviewMouse;

		// The view's render as depths on the CPU: the depth pans and zooms work at where the cursor is over no mesh.
		private readonly SceneDepthProbe depthProbe = new SceneDepthProbe();

		#endregion

		#region Constructors

		public SceneViewPanel(EditorApplication editor)
		{
			this.editor = editor;
			physicsGizmos = new Physics2DGizmos(editor);

			// Detached object: no scene, never saved, invisible to the game.
			cameraObject = new GameObject("Scene Camera", null) { hideFlags = HideFlags.HideAndDontSave };
			camera = cameraObject.AddComponent<Camera>();
			camera.FoV = 60f;
			camera.NearClip = MinNearClip;
			// Far enough for backdrops kilometres away (a storm thousands of units across); the depth's precision limits it.
			camera.FarClip = 100000f;
			ApplyCamera();
		}

		#endregion

		#region PublicMethods

		public void EnsureRenderer()
		{
			ViewRenderer ??= new ViewRenderer((int)viewSize.X, (int)viewSize.Y);
		}

		public void InvalidateCaches()
		{
			ViewRenderer?.Renderer.InvalidateSceneCaches();
		}

		/// <summary>Brings the Scene tab to the front on the next frame.</summary>
		public void Focus()
		{
			Open = true;
			focusRequested = true;
		}

		/// <summary>Turns the camera around the vertical axis (tests).</summary>
		public void RotateView(float yawDegrees)
		{
			yaw += yawDegrees;
			ApplyCamera();
		}

		/// <summary>
		///     Moves the selection by a world offset the way a drag of the transform gizmo does (the active object's world
		///     matrix applied, the others selected with it following, the changes notified); the caller opens and ends the drag
		///     (<see cref="BeginGizmoDrag" />, <see cref="EndGizmoDrag" />). Tests of dragging.
		/// </summary>
		internal void MoveSelectedAsGizmo(Vector3 offset)
		{
			GameObject selected = SelectedInScene();
			if (selected == null)
			{
				return;
			}

			ApplyGizmo(selected, ToNumerics(selected.transform.LocalToWorld), ToNumerics(selected.transform.LocalToWorld * Matrix4.CreateTranslation(offset)));
		}

		/// <summary>A drag of the transform gizmo starts (tests): the edit it makes is opened as the gizmo opens it.</summary>
		internal void BeginGizmoDrag()
		{
			GameObject selected = SelectedInScene();
			if (selected != null)
			{
				BeginGizmoEdit(selected);
			}
		}

		/// <summary>The drag ends (tests): one undo step, as when the gizmo is released.</summary>
		internal void EndGizmoDrag()
		{
			EndGizmoEdit();
		}

		/// <summary>Moves the camera along its own axes (x screen right, y up, z forward; tests of camera motion).</summary>
		public void MoveView(Vector3 local)
		{
			Vector3 forward = Forward();
			Vector3 right = Vector3.Cross(forward, Vector3.UnitY).Normalized();
			Vector3 up = Vector3.Cross(right, forward).Normalized();
			position += right * local.X + up * local.Y + forward * local.Z;
			ApplyCamera();
		}

		/// <summary>The window is shown (its close button and the Window menu toggle it; saved with the editor's windows).</summary>
		public bool Open = true;

		string IEditorPanel.PanelName => "Scene";

		// The window drawn now (automation finds its elements, place and screenshots there).
		string IEditorPanel.ImGuiName => Maximized && Open ? MaximizedWindowName : "Scene";
		bool IEditorPanel.PanelOpen { get => Open; set => Open = value; }
		NVector2 IEditorPanel.DefaultCaptureSize => new NVector2(1280, 760);
		void IEditorPanel.Focus() => Focus();

		/// <summary>Not drawn this frame (the Game window is maximized): nothing to render, no input.</summary>
		public void Hide()
		{
			ReleaseCameraDragIfAbandoned();
			EndDragPreview();
			visible = false;
			IsFocused = false;
		}

		public void Draw()
		{
			if (Automation.WindowCapture.Active)
			{
				DrawCapture();
				return;
			}

			ReleaseCameraDragIfAbandoned();
			if (!Open)
			{
				// Closed: nothing to render either (see Render). Closed from the Window menu while maximized: it opens docked.
				EndDragPreview();
				visible = false;
				IsFocused = false;
				Maximized = false;
				return;
			}

			bool maximized = Maximized;
			if (focusRequested || (maximized && !wasMaximized))
			{
				ImGui.SetNextWindowFocus();
				focusRequested = false;
			}

			wasMaximized = maximized;
			ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new NVector2(0, 0));
			if (maximized)
			{
				// Over the dock space below the menu bar (Play stays there), undocked and unsaved: the docked "Scene" window is
				// simply not drawn meanwhile, so the layout is untouched (as the Game window's Maximize On Play).
				ImGuiViewportPtr viewport = ImGui.GetMainViewport();
				ImGui.SetNextWindowPos(viewport.WorkPos);
				ImGui.SetNextWindowSize(viewport.WorkSize);
				ImGui.SetNextWindowViewport(viewport.ID);
				visible = ImGui.Begin(MaximizedWindowName, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize
					| ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings);
			}
			else
			{
				visible = ImGui.Begin("Scene", ref Open);
			}

			ImGui.PopStyleVar();
			IsFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
			if (visible)
			{
				try
				{
					DrawContent();
				}
				catch (Exception e)
				{
					EndDragPreview();
					Debug.LogException(e);
				}
			}
			else
			{
				EndDragPreview();
			}

			ImGui.End();
		}

		/// <summary>
		///     The window in a capture (<see cref="Automation.WindowCapture" />): the toolbar and the view at the capture's
		///     size, rendered for it, with the physics gizmos. No camera controls, transform gizmo, picking or selection
		///     outline, and nothing the editor's own frames keep (view size, focus, visibility) changes.
		/// </summary>
		private void DrawCapture()
		{
			// Under the name automation docks alone in the capture (ImGuiName: the maximized window's while maximized).
			ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new NVector2(0, 0));
			bool shown = ImGui.Begin(Maximized && Open ? MaximizedWindowName : "Scene", ref Open);
			ImGui.PopStyleVar();
			if (shown)
			{
				DrawToolbar();
				NVector2 available = ImGui.GetContentRegionAvail();
				var size = new NVector2(Math.Max(16, available.X), Math.Max(16, available.Y));
				NVector2 min = ImGui.GetCursorScreenPos();
				TestAnchors.Record("sceneview", min, min + size);
				if (editor.Scene != null)
				{
					Graphics.GpuTexture texture = Automation.WindowCapture.ViewTexture(this, ViewRenderer, visible, (int)size.X, (int)size.Y, RenderCapture);
					ImGui.Image(EditorGui.Texture(texture), size, new NVector2(0, 1), new NVector2(1, 0));
					camera.UpdateMatrices(size.X / size.Y);
					physicsGizmos.SetView(camera.ViewProjectionMatrix, min, size);
					physicsGizmos.Draw(SelectedInScene());
				}
			}

			ImGui.End();
		}

		/// <summary>One frame of the view into a capture's renderer (the editor camera, gizmos, debug primitives).</summary>
		private void RenderCapture(ViewRenderer target)
		{
			(int, int) mark = Rendering.DebugDraw.Mark;
			ApplyCamera();
			editor.AimStageLight(cameraObject.transform.rotation);
			LELEngine.VFX.VfxRuntime.FallbackCamera = camera;
			target.Renderer.Settings.DebugPrimitives = true;
			target.Renderer.Settings.RenderUI = false;
			FitNearPlane(target);
			DrawGizmos();
			target.Renderer.HiddenObjects = editor.Visibility.Filter;
			target.Render(camera, editor.Scene);
			// The gizmos queued for this image only: the editor's own frame queues its own.
			Rendering.DebugDraw.Truncate(mark);
		}

		/// <summary>Renders when the view shows something new (<see cref="ViewRefresh" />) or every frame when continuous.</summary>
		public void Render(bool continuous)
		{
			if (!visible || ViewRenderer == null || editor.Scene == null)
			{
				return;
			}

			ViewRenderer.EnsureSize((int)viewSize.X, (int)viewSize.Y);
			depthProbe.Update();
			ApplyCamera();
			// A prefab stage is lit by a light along this view.
			editor.AimStageLight(cameraObject.transform.rotation);
			// Effects orient and sort for the scene camera when the scene has no camera of its own.
			LELEngine.VFX.VfxRuntime.FallbackCamera = camera;
			if (refresh.ShouldRender(camera, ViewRenderer.Width, ViewRenderer.Height, editor.SceneVersion, continuous))
			{
				ViewRenderer.Renderer.Settings.DebugPrimitives = true;
				// Game UI belongs to the game view only.
				ViewRenderer.Renderer.Settings.RenderUI = false;
				FitNearPlane(ViewRenderer);
				DrawGizmos();
				// Objects hidden with the hierarchy's eye: this view only (the game view's renderer has no filter).
				ViewRenderer.Renderer.HiddenObjects = editor.Visibility.Filter;
				ViewRenderer.Render(camera, editor.Scene);
				depthProbe.Capture(ViewRenderer.Renderer, camera);
			}
		}

		/// <summary>World-space gizmos drawn into the view through <see cref="Rendering.DebugDraw" />.</summary>
		private void DrawGizmos()
		{
			// Gizmos are the selected object's own, each only while its component is enabled and expanded in the inspector
			// (the user's rule, as in Unity: a folded component draws nothing).
			GameObject selected = SelectedInScene();
			if (selected != null)
			{
				VFX.VisualEffectInspector.DrawGizmos(editor, selected);
				VolumetricObjectInspector.DrawGizmos(editor, selected);
				LightInspector.DrawGizmos(editor, selected);
				DirectionalLightInspector.DrawGizmos(editor, selected);
				CameraShakeInspector.DrawGizmos(editor, selected);
				editor.Extensions.DrawSceneGUI(selected);
			}

			// The editor scripts' overlays of the scene's state: not gizmos of a component, drawn whatever is selected.
			editor.Extensions.DrawSceneOverlays(editor.Scene);

			// Nav off: nothing of the navigation at all, neither the navmesh nor its components' gizmos.
			if (!ShowNavigation)
			{
				return;
			}

			if (selected != null)
			{
				foreach (Behaviour component in selected.Components)
				{
					if (!component.IsDestroyed && component.enabled && editor.IsExpandedInInspector(component))
					{
						Navigation.NavMeshDebug.DrawComponent(component);
					}
				}
			}

			// The scene's navmeshes as its settings name them now (a bake, an undo, the asset read again): an overlay, not
			// a component's gizmo.
			Navigation.SceneNavigation.Sync(editor.Scene);
			Navigation.NavMeshDebug.DrawSurfaces();
		}

		/// <summary>The selected object when this view shows its scene.</summary>
		private GameObject SelectedInScene()
		{
			GameObject selected = editor.Selected;
			return selected != null && selected.scene == editor.Scene ? selected : null;
		}

		/// <summary>Renders the next frame even if nothing changed (tests, frame dumps).</summary>
		public void RequestRender()
		{
			refresh.Request();
		}

		/// <summary>Moves the camera so the object fills the view.</summary>
		public void FrameObject(GameObject go)
		{
			if (go == null)
			{
				return;
			}

			Vector3 center = go.transform.position;
			float radius = 1f;
			MeshRenderer renderer = go.GetComponent<MeshRenderer>();
			if (renderer?.Mesh != null)
			{
				Vector3 min = renderer.Mesh.BoundsMin;
				Vector3 max = renderer.Mesh.BoundsMax;
				center = go.transform.TransformPoint((min + max) * 0.5f);
				radius = Math.Max(0.25f, ((max - min) * go.transform.lossyScale).Length * 0.5f);
			}

			focusDistance = radius * 2.5f + 0.5f;
			position = center - Forward() * focusDistance;
			ApplyCamera();
		}

		/// <summary>Where new objects appear: in front of the scene camera.</summary>
		/// <summary>
		///     Where a new object goes when nothing points at a place for it (the GameObject menu, a file dropped into the
		///     Hierarchy): in front of the camera, unless an editor script places it along the view's middle
		///     (<see cref="ObjectPlacement" />).
		/// </summary>
		public Vector3 DefaultSpawnPoint()
		{
			Vector3 forward = Forward();
			Vector3 point = position + forward * 6f;
			return editor.Extensions != null ? editor.Extensions.PlaceNewObject(position, forward, point) : point;
		}

		public void LoadState(ProjectInfo project)
		{
			savedState = null;
			try
			{
				string file = StateFile(project);
				if (!File.Exists(file))
				{
					return;
				}

				using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(file)))
				{
					JsonElement root = document.RootElement;
					JsonElement p = root.GetProperty("cameraPosition");
					position = new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle());
					yaw = root.GetProperty("cameraYaw").GetSingle();
					pitch = root.GetProperty("cameraPitch").GetSingle();
					flySpeed = root.TryGetProperty("flySpeed", out JsonElement speed) ? speed.GetSingle() : flySpeed;
					focusDistance = root.TryGetProperty("focusDistance", out JsonElement focus) ? Math.Max(MinFocusDistance, focus.GetSingle()) : focusDistance;
					AlwaysRefresh = root.TryGetProperty("alwaysRefresh", out JsonElement always) && always.ValueKind == JsonValueKind.True;
					ShowNavigation = !root.TryGetProperty("showNavigation", out JsonElement navigation) || navigation.ValueKind != JsonValueKind.False;
					if (root.TryGetProperty("gizmoOperation", out JsonElement tool) && Enum.TryParse(tool.GetString(), out ImGuizmoOperation savedOperation))
					{
						operation = savedOperation;
					}

					if (root.TryGetProperty("gizmoMode", out JsonElement space) && Enum.TryParse(space.GetString(), out ImGuizmoMode savedMode))
					{
						mode = savedMode;
					}
				}

				ApplyCamera();
				savedState = StateText();
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Editor] Cannot read the editor state: " + e.Message);
			}
		}

		public void SaveState(ProjectInfo project)
		{
			try
			{
				string file = StateFile(project);
				UserSettings.PrepareFolder(file);
				string json = StateText();
				File.WriteAllText(file, json);
				savedState = json;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Editor] Cannot write the editor state: " + e.Message);
			}
		}

		/// <summary>Writes the state when it differs from what the file holds.</summary>
		public void SaveStateIfChanged(ProjectInfo project)
		{
			if (StateText() != savedState)
			{
				SaveState(project);
			}
		}

		public void Dispose()
		{
			depthProbe.Dispose();
			ViewRenderer?.Dispose();
			ViewRenderer = null;
		}

		#endregion

		#region PrivateMethods

		private void DrawContent()
		{
			DrawToolbar();

			NVector2 available = ImGui.GetContentRegionAvail();
			viewSize = new NVector2(Math.Max(16, available.X), Math.Max(16, available.Y));
			viewMin = ImGui.GetCursorScreenPos();
			if (TestAnchors.Enabled)
			{
				TestAnchors.Record("sceneview", viewMin, viewMin + viewSize);
			}

			// While the project loads the view shows nothing (no scene yet; its last image may be another project's) and takes no
			// camera input. Its place is still an item: the toolbar moved the cursor, and ImGui asserts on a window grown by the
			// cursor alone.
			if (ViewRenderer == null || editor.IsLoadingProject)
			{
				EndDragPreview();
				ImGui.Dummy(viewSize);
				return;
			}

			// The texture is bottom-up: flip the V coordinate.
			ImGui.Image(EditorGui.Texture(ViewRenderer.Texture), viewSize, new NVector2(0, 1), new NVector2(1, 0));
			bool hovered = ImGui.IsItemHovered();

			// Drop prefabs, models, materials and scenes from the project panel. A prefab or model shows under the mouse as
			// soon as the drag comes over the view, as in Unity (DragPreview).
			bool dragOver = false;
			if (ImGui.BeginDragDropTarget())
			{
				string dragged = ProjectPanel.DraggedAsset;
				// What shows itself in the view needs neither the drag's tooltip nor the target's frame.
				ImGuiDragDropFlags flags = ImGuiDragDropFlags.AcceptBeforeDelivery;
				if (IsPreviewable(dragged))
				{
					flags |= ImGuiDragDropFlags.AcceptNoPreviewTooltip | ImGuiDragDropFlags.AcceptNoDrawDefaultRect;
				}

				ImGuiPayloadPtr payload = ImGui.AcceptDragDropPayload(ProjectPanel.DragType, flags);
				if (!payload.IsNull && dragged != null)
				{
					dragOver = true;
					if (payload.IsDelivery())
					{
						DropAsset(dragged);
					}
					else
					{
						UpdateDragPreview(dragged);
					}
				}

				ImGui.EndDragDropTarget();
			}

			if (!dragOver)
			{
				// The drag left the view, was dropped elsewhere or cancelled: its preview goes.
				EndDragPreview();
			}

			UpdateCameraControls(hovered);
			ApplyCamera();
			DrawSelectionBounds();
			GameObject selected = SelectedInScene();
			physicsGizmos.SetView(camera.ViewProjectionMatrix, viewMin, viewSize);
			// A read-only object shows its colliders' outlines, but its handles take no drag.
			physicsGizmos.Update(selected, hovered && !flying && !gizmoWasUsing && !ImGui.IsMouseDown(ImGuiMouseButton.Middle) && !TempObjects.IsReadOnly(selected));
			bool gizmoUsed = DrawGizmo();
			physicsGizmos.Draw(selected);

			// Click (press and release without dragging) selects; presses on the gizmos do not count.
			if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
			{
				pressPosition = ImGui.GetMousePos();
				pressCanPick = !gizmoUsed && !ImGuizmo.IsOver() && !physicsGizmos.IsHot;
			}

			if (hovered && pressCanPick && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
			{
				pressCanPick = false;
				if (NVector2.DistanceSquared(pressPosition, ImGui.GetMousePos()) < 16f && !gizmoUsed)
				{
					GameObject hit = PickSelection(Pick(ImGui.GetMousePos()));
					if (ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeyShift)
					{
						// With Ctrl or Shift the object joins the selection or leaves it; a click on nothing keeps it.
						editor.ToggleSelected(hit);
					}
					else
					{
						editor.Select(hit);
					}
				}
			}
		}

		/// <summary>
		///     The row above the view (2026-11-18, the user's ask: icons, not words, and a lower row): the tools as Unity's icons
		///     (elements keep their names: button:Move, button:Rotate, button:Scale, button:Local / button:World), the view's
		///     toggles, and at the right end Maximize / Minimize as a video player's full screen button (button:maximize /
		///     button:minimize). Smaller frame padding than the editor's own makes the row lower.
		/// </summary>
		private void DrawToolbar()
		{
			ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new NVector2(4, 1));
			ImGui.SetCursorPos(ImGui.GetCursorPos() + new NVector2(4, 2));
			ToolButton("Move", Icon.Move, "Move (W)", ImGuizmoOperation.Translate);
			ImGui.SameLine(0, 2);
			ToolButton("Rotate", Icon.Rotate, "Rotate (E)", ImGuizmoOperation.Rotate);
			ImGui.SameLine(0, 2);
			ToolButton("Scale", Icon.Scale, "Scale (R)", ImGuizmoOperation.Scale);
			ImGui.SameLine(0, 10);
			bool local = mode == ImGuizmoMode.Local;
			if (EditorGui.IconButton(local ? "Local" : "World", local ? Icon.Local : Icon.World, false,
				local ? "Local: the gizmo along the object's own axes (click for World)" : "World: the gizmo along the world's axes (click for Local)"))
			{
				mode = local ? ImGuizmoMode.World : ImGuizmoMode.Local;
			}

			ImGui.SameLine(0, 10);
			bool alwaysRefresh = AlwaysRefresh;
			if (EditorGui.Checkbox("Always Refresh", ref alwaysRefresh))
			{
				AlwaysRefresh = alwaysRefresh;
			}

			if (ImGui.IsItemHovered())
			{
				EditorGui.SetTooltip("Render the views every frame: effects, animated materials and edit-mode scripts keep moving.\n" +
					"Off: the views render when the camera or the scene changes, then for a few seconds while the\n" +
					"lighting settles, and keep the last image. A preview that is played, and the selected effect,\n" +
					"still show while they run.");
			}

			ImGui.SameLine();
			bool showNavigation = ShowNavigation;
			if (EditorGui.Checkbox("Nav", ref showNavigation))
			{
				ShowNavigation = showNavigation;
				editor.NotifySceneChanged();
			}

			if (ImGui.IsItemHovered())
			{
				EditorGui.SetTooltip("Show the navigation: the navmesh, and the gizmos of the selected object's navigation components\n" +
					"(agents, obstacles, bake obstacles, modifier and bounds volumes, surfaces) while they are expanded.\n" +
					"Off: nothing of it is drawn.");
			}

			ImGui.SameLine();
			ImGui.TextDisabled($"   speed {flySpeed:0.#} m/s");

			// At the right end, where the row has room (a narrow window puts it after the rest).
			ImGui.SameLine();
			float width = ImGui.GetFrameHeight() * 1.5f;
			float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width - 4;
			if (right > ImGui.GetCursorPosX())
			{
				ImGui.SetCursorPosX(right);
			}

			// In a window of the system of its own the button maximizes and restores that window (the editor's layout stays).
			ImGuiViewports viewports = Automation.WindowCapture.Active ? null : editor.Window?.Controller?.Viewports;
			uint viewportId = ImGui.GetWindowViewport().ID;
			LELEngine.Windowing.NativeWindow ownWindow = !Maximized && viewports != null && viewports.IsOwnWindow(viewportId) ? viewports.WindowOf(viewportId) : null;
			if (ownWindow != null)
			{
				bool windowMaximized = ownWindow.WindowState == LELEngine.Windowing.WindowState.Maximized;
				if (EditorGui.IconButton(windowMaximized ? "minimize" : "maximize", windowMaximized ? Icon.Minimize : Icon.Maximize, false,
					windowMaximized ? "Minimize: the window back to its size" : "Maximize: the window fills its monitor"))
				{
					viewports.RequestState(ownWindow, windowMaximized ? LELEngine.Windowing.WindowState.Normal : LELEngine.Windowing.WindowState.Maximized);
				}
			}
			else
			{
				bool maximized = Maximized;
				if (EditorGui.IconButton(maximized ? "minimize" : "maximize", maximized ? Icon.Minimize : Icon.Maximize, false,
					maximized ? "Minimize: back to the layout" : "Maximize: the Scene window fills the editor"))
				{
					Maximized = !maximized;
				}
			}

			ImGui.PopStyleVar();
			ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 1);
		}

		private void ToolButton(string id, Icon icon, string tooltip, ImGuizmoOperation target)
		{
			if (EditorGui.IconButton(id, icon, operation == target, tooltip))
			{
				operation = target;
			}
		}

		private void UpdateCameraControls(bool hovered)
		{
			controlsFrame = ImGui.GetFrameCount();
			ImGuiIOPtr io = ImGui.GetIO();
			smoothDeltaTime += (Math.Min(io.DeltaTime, 0.1f) - smoothDeltaTime) * DeltaTimeSmoothing;
			float dt = smoothDeltaTime;

			bool began = false;
			if (cameraDrag == CameraDrag.None && hovered)
			{
				if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
				{
					BeginCameraDrag(CameraDrag.Look);
					ImGui.SetWindowFocus();
					began = true;
				}
				else if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
				{
					BeginCameraDrag(CameraDrag.Pan);
					SetPanDepth();
					began = true;
				}
			}

			// This frame's motion first: the frame whose release ends the drag still moves the camera by it (it was dropped,
			// and quick strokes lost their last steps). Not the press's frame: ImGui takes the positions that came after a
			// button's press in the next frame, so this frame's motion is all from before the press.
			NVector2 mouseDelta = CameraDragDelta(io);
			if (began)
			{
				mouseDelta = NVector2.Zero;
				lastDragDelta = NVector2.Zero;
			}
			bool released = cameraDrag != CameraDrag.None && !ImGui.IsMouseDown(cameraDrag == CameraDrag.Look ? ImGuiMouseButton.Right : ImGuiMouseButton.Middle);
			if (cameraDrag == CameraDrag.Pan)
			{
				// The scene follows the mouse at the depth chosen when the drag started.
				Vector3 forward = Forward();
				Vector3 right = Vector3.Cross(forward, Vector3.UnitY).Normalized();
				Vector3 up = Vector3.Cross(right, forward).Normalized();
				float worldPerPixel = 2f * focusDistance * MathF.Tan(camera.FoV * 0.5f * MathF.PI / 180f) / Math.Max(1f, viewSize.Y);
				position += (-right * mouseDelta.X + up * mouseDelta.Y) * worldPerPixel;
				if (released)
				{
					EndCameraDrag();
				}

				return;
			}

			if (flying && released)
			{
				yaw -= mouseDelta.X * LookDegreesPerPixel;
				pitch = Math.Clamp(pitch + mouseDelta.Y * LookDegreesPerPixel, -89f, 89f);
				EndCameraDrag();
				return;
			}

			if (flying)
			{
				// Same conventions as the FPS controller: screen-right is -X.
				yaw -= mouseDelta.X * LookDegreesPerPixel;
				pitch = Math.Clamp(pitch + mouseDelta.Y * LookDegreesPerPixel, -89f, 89f);

				Vector3 forward = Forward();
				Vector3 right = Vector3.Cross(forward, Vector3.UnitY).Normalized();
				Vector3 move = Vector3.Zero;
				if (ImGui.IsKeyDown(ImGuiKey.W)) move += forward;
				if (ImGui.IsKeyDown(ImGuiKey.S)) move -= forward;
				if (ImGui.IsKeyDown(ImGuiKey.D)) move += right;
				if (ImGui.IsKeyDown(ImGuiKey.A)) move -= right;
				if (ImGui.IsKeyDown(ImGuiKey.E)) move += Vector3.UnitY;
				if (ImGui.IsKeyDown(ImGuiKey.Q)) move -= Vector3.UnitY;
				if (io.MouseWheel != 0f)
				{
					flySpeed = Math.Clamp(flySpeed * (io.MouseWheel > 0 ? 1.25f : 0.8f), 0.25f, 200f);
				}

				if (move.LengthSquared > 1e-6f)
				{
					position += move.Normalized() * flySpeed * (io.KeyShift ? 3f : 1f) * dt;
				}

				return;
			}

			if (!hovered)
			{
				if (IsFocused && !io.WantTextInput)
				{
					HandleToolKeys();
				}

				return;
			}

			// Wheel: towards what the mouse points at by a share of the distance, so a notch moves as much of the view far away
			// as close up, and never through the point.
			if (io.MouseWheel != 0f)
			{
				// Towards the point of the cursor's ray at the depth there is something to look at (NavigationDepth): the mesh
				// hit itself, or the depth of what is drawn near the cursor, or of the view's scene.
				NVector2 mouse = ImGui.GetMousePos();
				float depth = NavigationDepth(mouse);
				Vector3 ray = MouseRay(mouse);
				Vector3 target = position + ray * (depth / Math.Max(0.05f, Vector3.Dot(ray, Forward())));
				Vector3 toTarget = target - position;
				if (toTarget.LengthSquared > 1e-8f)
				{
					position += toTarget * Math.Clamp(io.MouseWheel * WheelShare, -1f, 0.9f);
					focusDistance = Math.Max(MinFocusDistance, Vector3.Dot(target - position, Forward()));
				}
			}

			if (!io.WantTextInput)
			{
				HandleToolKeys();
			}
		}

		private void BeginCameraDrag(CameraDrag drag)
		{
			cameraDrag = drag;
		}

		private void EndCameraDrag()
		{
			cameraDrag = CameraDrag.None;
		}

		/// <summary>
		///     The view stopped drawing during a camera drag (tab switched, window closed): its controls missed last frame, and
		///     the cursor is released. A drag the controls ran last frame ends there, after the frame's motion (ending it here
		///     on the release dropped the last frame's motion).
		/// </summary>
		private void ReleaseCameraDragIfAbandoned()
		{
			if (cameraDrag != CameraDrag.None && controlsFrame < ImGui.GetFrameCount() - 1)
			{
				EndCameraDrag();
			}
		}

		// The UI frame the camera controls last ran in.
		private int controlsFrame;

		/// <summary>
		///     The mouse's motion this frame for a camera drag: the cursor's, as the UI sees it (real input of any device, local
		///     or remote, and scripted input in tests alike). ImGui sets it unknown (huge) when the window lost the focus.
		/// </summary>
		private NVector2 CameraDragDelta(ImGuiIOPtr io)
		{
			NVector2 delta = io.MouseDelta;
			if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || Math.Abs(delta.X) > 1e5f || Math.Abs(delta.Y) > 1e5f)
			{
				delta = NVector2.Zero;
			}

			lastDragDelta = cameraDrag != CameraDrag.None ? delta : NVector2.Zero;
			return delta;
		}

		/// <summary>The depth a pan moves the scene at (the scene follows the mouse there): <see cref="NavigationDepth" />.</summary>
		private void SetPanDepth()
		{
			focusDistance = NavigationDepth(ImGui.GetMousePos());
		}

		/// <summary>
		///     The depth (along the view) a pan or a zoom works at for a point of the view, from what is there now:
		///     <list type="number">
		///         <item>under the cursor: the nearer of the mesh it is over (the exact pick) and a cloud (where the light through it
		///         falls to half, <see cref="Volumetrics.VolumetricObjectBase.Raycast" />);</item>
		///         <item>the surface drawn nearest to the cursor within <see cref="NearSurfaceReach" /> of the view's height
		///         (<see cref="SceneDepthProbe" />: the view's own render, reduced on the GPU and read back without a stall);</item>
		///         <item>the median depth of what the view shows: per ray of a 16 x 9 grid the nearer of the render's surface and a
		///         cloud;</item>
		///         <item>the last depth used.</item>
		///     </list>
		///     Before 2026-11-08 it was the depth of whatever the last zoom hit, or of the ground plane (y = 0) where nothing was
		///     hit, kept until the next zoom: after zooms here and there a pan over empty space barely moved or raced (the user's
		///     report). The GI's global distance field was not used: see <see cref="SceneDepthProbe" />.
		/// </summary>
		private float NavigationDepth(NVector2 mouse)
		{
			Vector3 forward = Forward();
			var view = new Vector2((mouse.X - viewMin.X) / Math.Max(1f, viewSize.X), (mouse.Y - viewMin.Y) / Math.Max(1f, viewSize.Y));
			navigationAt = view;
			float under = float.MaxValue;
			if (Pick(mouse, out _, out Vector3? point) != null && point.HasValue)
			{
				under = Vector3.Dot(point.Value - position, forward);
				navigationSource = "mesh";
			}

			Vector3 ray = MouseRay(mouse);
			float depthPerDistance = Math.Max(0.05f, Vector3.Dot(ray, forward));
			if (TryCloudHit(ray, under < float.MaxValue ? under / depthPerDistance : camera.FarClip, out float cloud) && cloud * depthPerDistance < under)
			{
				under = cloud * depthPerDistance;
				navigationSource = "cloud";
			}

			if (under < float.MaxValue && under > MinFocusDistance)
			{
				return under;
			}

			if (depthProbe.TryDepthNear(view, NearSurfaceReach, position, forward, out float near))
			{
				navigationSource = "near";
				return Math.Max(MinFocusDistance, near);
			}

			if (TryViewDepth(out float typical))
			{
				navigationSource = "view";
				return Math.Max(MinFocusDistance, typical);
			}

			if (TryNearestObjectDistance(out float around))
			{
				navigationSource = "around";
				return Math.Max(MinFocusDistance, around);
			}

			navigationSource = "last";
			return focusDistance;
		}

		/// <summary>
		///     The view shows nothing: the distance from the camera to the nearest object of the scene (a renderer's or a cloud's
		///     box), the scale of what is around it (the user's idea: the occupancy around the camera). Boxes holding the camera
		///     do not count: whatever of them lies where the camera looks would have been drawn.
		/// </summary>
		private bool TryNearestObjectDistance(out float distance)
		{
			distance = float.MaxValue;
			Scene scene = editor.Scene;
			if (scene == null)
			{
				return false;
			}

			foreach (MeshRenderer renderer in scene.Renderers)
			{
				Mesh mesh = renderer.Mesh;
				if (mesh != null && renderer.isActiveAndEnabled && !renderer.forceRenderingOff && renderer.gameObject.hideFlags == HideFlags.None && !editor.Visibility.IsHidden(renderer.gameObject))
				{
					NearestBox(mesh.BoundsMin, mesh.BoundsMax, renderer.transform.LocalToWorld, ref distance);
				}
			}

			foreach (Volumetrics.VolumetricObjectBase volume in Volumetrics.VolumetricRuntime.Objects)
			{
				if (volume.isActiveAndEnabled && volume.gameObject?.scene == scene && !editor.Visibility.IsHidden(volume.gameObject))
				{
					NearestBox(volume.Size * -0.5f, volume.Size * 0.5f, volume.transform.LocalToWorld, ref distance);
				}
			}

			return distance < float.MaxValue;
		}

		// The distance from the camera to a local box placed in the world (its world-aligned bounds), kept when nearer; a box
		// holding the camera is left out.
		private void NearestBox(Vector3 localMin, Vector3 localMax, Matrix4 localToWorld, ref float distance)
		{
			var min = new Vector3(float.MaxValue);
			var max = new Vector3(float.MinValue);
			for (int i = 0; i < 8; i++)
			{
				var corner = new Vector3((i & 1) != 0 ? localMax.X : localMin.X, (i & 2) != 0 ? localMax.Y : localMin.Y, (i & 4) != 0 ? localMax.Z : localMin.Z);
				Vector3 world = Vector3.TransformPosition(corner, localToWorld);
				min = Vector3.ComponentMin(min, world);
				max = Vector3.ComponentMax(max, world);
			}

			Vector3 outside = Vector3.ComponentMax(Vector3.ComponentMax(min - position, position - max), Vector3.Zero);
			float d = outside.Length;
			if (d > 0f && float.IsFinite(d))
			{
				distance = Math.Min(distance, d);
			}
		}

		/// <summary>The nearest cloud of the scene a ray from the camera meets (its distance along the ray), within a distance.</summary>
		private bool TryCloudHit(Vector3 ray, float maxDistance, out float distance)
		{
			distance = float.MaxValue;
			foreach (Volumetrics.VolumetricObjectBase volume in Volumetrics.VolumetricRuntime.Objects)
			{
				if (volume.isActiveAndEnabled && volume.gameObject?.scene == editor.Scene && !editor.Visibility.IsHidden(volume.gameObject) && volume.Raycast(position, ray, Math.Min(maxDistance, distance), out float t))
				{
					distance = Math.Min(distance, t);
				}
			}

			return distance < float.MaxValue;
		}

		/// <summary>The median depth of what the view shows: per ray of a 16 x 9 grid, the nearer of the render's surface and a cloud.</summary>
		private bool TryViewDepth(out float depth)
		{
			const int Columns = 16;
			const int Rows = 9;
			viewDepths.Clear();
			Vector3 forward = Forward();
			for (int row = 0; row < Rows; row++)
			{
				for (int column = 0; column < Columns; column++)
				{
					var view = new Vector2((column + 0.5f) / Columns, (row + 0.5f) / Rows);
					float nearest = depthProbe.TryDepthAt(view, position, forward, out float drawn) ? drawn : float.MaxValue;
					Vector3 ray = MouseRay(viewMin + new NVector2(view.X * viewSize.X, view.Y * viewSize.Y));
					float depthPerDistance = Math.Max(0.05f, Vector3.Dot(ray, forward));
					if (TryCloudHit(ray, nearest < float.MaxValue ? nearest / depthPerDistance : camera.FarClip, out float cloud))
					{
						nearest = Math.Min(nearest, cloud * depthPerDistance);
					}

					if (nearest < float.MaxValue)
					{
						viewDepths.Add(nearest);
					}
				}
			}

			depth = 0f;
			if (viewDepths.Count == 0)
			{
				return false;
			}

			viewDepths.Sort();
			depth = viewDepths[viewDepths.Count / 2];
			return true;
		}

		private readonly System.Collections.Generic.List<float> viewDepths = new System.Collections.Generic.List<float>();

		/// <summary>How far from the cursor (a share of the view's height) a drawn surface still sets the depth to navigate at.</summary>
		private const float NearSurfaceReach = 0.1f;

		/// <summary>The direction of the ray through a point of the view (unit length).</summary>
		private Vector3 MouseRay(NVector2 mouse)
		{
			float ndcX = (mouse.X - viewMin.X) / viewSize.X * 2f - 1f;
			float ndcY = 1f - (mouse.Y - viewMin.Y) / viewSize.Y * 2f;
			Matrix4 inverse = camera.ViewProjectionMatrix.Inverted();
			Vector3 direction = Unproject(new Vector4(ndcX, ndcY, 1f, 1f), inverse) - Unproject(new Vector4(ndcX, ndcY, -1f, 1f), inverse);
			return direction.LengthSquared > 1e-12f ? direction.Normalized() : Forward();
		}

		private void HandleToolKeys()
		{
			if (ImGui.GetIO().KeyCtrl)
			{
				return;
			}

			if (ImGui.IsKeyPressed(ImGuiKey.W, false)) operation = ImGuizmoOperation.Translate;
			if (ImGui.IsKeyPressed(ImGuiKey.E, false)) operation = ImGuizmoOperation.Rotate;
			if (ImGui.IsKeyPressed(ImGuiKey.R, false)) operation = ImGuizmoOperation.Scale;
			if (ImGui.IsKeyPressed(ImGuiKey.F, false)) FrameSelection();
		}

		/// <summary>Moves the camera so everything selected fills the view.</summary>
		private void FrameSelection()
		{
			IReadOnlyList<GameObject> objects = editor.SelectedObjects;
			if (objects.Count <= 1)
			{
				FrameObject(editor.Selected);
				return;
			}

			Vector3 min = new Vector3(float.MaxValue);
			Vector3 max = new Vector3(float.MinValue);
			foreach (GameObject go in objects)
			{
				Mesh mesh = go.GetComponent<MeshRenderer>()?.Mesh;
				if (mesh == null)
				{
					min = Vector3.ComponentMin(min, go.transform.position);
					max = Vector3.ComponentMax(max, go.transform.position);
					continue;
				}

				Matrix4 localToWorld = go.transform.LocalToWorld;
				for (int i = 0; i < 8; i++)
				{
					Vector3 corner = Vector3.TransformPosition(new Vector3((i & 1) != 0 ? mesh.BoundsMax.X : mesh.BoundsMin.X, (i & 2) != 0 ? mesh.BoundsMax.Y : mesh.BoundsMin.Y, (i & 4) != 0 ? mesh.BoundsMax.Z : mesh.BoundsMin.Z), localToWorld);
					min = Vector3.ComponentMin(min, corner);
					max = Vector3.ComponentMax(max, corner);
				}
			}

			float radius = Math.Max(0.25f, (max - min).Length * 0.5f);
			focusDistance = radius * 2.5f + 0.5f;
			position = (min + max) * 0.5f - Forward() * focusDistance;
			ApplyCamera();
		}

		private Vector3 Forward()
		{
			return (QuaternionHelper.Euler(pitch, yaw, 0f) * Vector3.UnitZ).Normalized();
		}

		private void ApplyCamera()
		{
			cameraObject.transform.position = position;
			cameraObject.transform.rotation = QuaternionHelper.Euler(pitch, yaw, 0f);
			camera.UpdateMatrices(viewSize.X / Math.Max(1f, viewSize.Y));
		}

		// With perspective depth, the distance represented by one step grows as depth squared / near.
		// A near plane at 1/256 of the focus distance gives roughly 16 bits of relative precision there.
		// Free flight can leave the focus behind, so also consider the empty space around the camera.
		private void FitNearPlane(ViewRenderer target)
		{
			float aspect = (float)target.Width / target.Height;
			float distance = NearestMeshDistance();
			// Even the corners of the near plane must stay well short of the closest mesh.
			float halfHeight = MathF.Tan(camera.FoV * MathF.PI / 360f);
			float corner = MathF.Sqrt(1f + halfHeight * halfHeight * (1f + aspect * aspect));
			float desired = Math.Max(focusDistance, distance) / 256f;
			camera.NearClip = Math.Clamp(Math.Min(desired, distance * 0.5f / corner), MinNearClip, 32f);
			camera.UpdateMatrices(aspect);
		}

		// Only on a draw. Reuse static world boxes across camera moves. List rebuilds change their
		// indices, edits and InvalidateStatic can change the boxes. Keep no scene objects alive here.
		private float NearestMeshDistance()
		{
			IReadOnlyList<MeshRenderer> renderers = editor.Scene?.Renderers;
			if (renderers == null || renderers.Count == 0)
			{
				return 0f;
			}

			var version = (Scene.ListsGeneration, editor.SceneVersion, Lighting.GI.StaticVersion);
			bool rebuild = version != clipBoundsVersion;
			if (clipBounds.Length < renderers.Count)
			{
				clipBounds = new Bounds[Math.Max(renderers.Count, clipBounds.Length * 2)];
				rebuild = true;
			}

			Func<GameObject, bool> hidden = editor.Visibility.Filter;
			float nearestSquared = float.PositiveInfinity;
			for (int i = 0; i < renderers.Count; i++)
			{
				MeshRenderer renderer = renderers[i];
				if (rebuild || !renderer.IsStatic)
				{
					clipBounds[i] = renderer.bounds;
				}

				if (renderer.Mesh == null || renderer.forceRenderingOff)
				{
					continue;
				}

				Bounds box = clipBounds[i];
				Vector3 outside = Vector3.ComponentMax((box.center - position).Abs() - box.extents, Vector3.Zero);
				float squared = outside.LengthSquared;
				if (squared < nearestSquared && hidden?.Invoke(renderer.gameObject) != true)
				{
					nearestSquared = squared;
					if (squared == 0f && !rebuild)
					{
						return 0f;
					}
				}
			}

			clipBoundsVersion = version;
			return float.IsFinite(nearestSquared) ? MathF.Sqrt(nearestSquared) : 0f;
		}

		private bool DrawGizmo()
		{
			GameObject selected = editor.Selected;
			// A read-only object gets no transform gizmo: the editor does not move it.
			if (selected == null || selected.scene != editor.Scene || TempObjects.IsReadOnly(selected))
			{
				gizmoWasUsing = false;
				return false;
			}

			ImGuizmo.SetOrthographic(false);
			ImGuizmo.SetDrawlist();
			ImGuizmo.SetRect(viewMin.X, viewMin.Y, viewSize.X, viewSize.Y);

			NMatrix4 view = ToNumerics(camera.ViewMatrix);
			NMatrix4 projection = ToNumerics(camera.ProjectionMatrix);
			NMatrix4 model = ToNumerics(selected.transform.LocalToWorld);
			NMatrix4 before = model;
			bool changed = ImGuizmo.Manipulate(ref view, ref projection, operation, mode, ref model);
			bool using_ = ImGuizmo.IsUsing();

			if (using_ && !gizmoWasUsing)
			{
				BeginGizmoEdit(selected);
			}

			if (changed)
			{
				ApplyGizmo(selected, before, model);
			}

			if (!using_ && gizmoWasUsing)
			{
				EndGizmoEdit();
			}

			gizmoWasUsing = using_;
			return using_ || changed;
		}

		/// <summary>
		///     The gizmo's result for the active object (its world matrix <paramref name="before" /> and after the drag's
		///     step): with several objects selected the others go where it goes, by the same move, turn or scale about its
		///     pivot.
		/// </summary>
		private void ApplyGizmo(GameObject selected, NMatrix4 before, NMatrix4 model)
		{
			if (gizmoGroup != null && NMatrix4.Invert(before, out NMatrix4 inverse) && float.IsFinite(model.GetDeterminant()))
			{
				NMatrix4 delta = inverse * model;
				foreach (Transform other in gizmoGroup)
				{
					if (other != selected.transform && other.gameObject != null && !other.gameObject.dead)
					{
						ApplyWorldMatrix(other, ToNumerics(other.LocalToWorld) * delta);
						editor.NotifyChanged(other.gameObject);
					}
				}
			}

			ApplyWorldMatrix(selected.transform, model);
			editor.NotifyChanged(selected);
		}

		/// <summary>
		///     A drag of the gizmo starts: one selected object is an edit of its transform as before; with several, the
		///     transforms that move (the active one's, and those of the selected objects no selected parent carries along) are
		///     noted as they are, for one undo step when the drag ends.
		/// </summary>
		private void BeginGizmoEdit(GameObject selected)
		{
			gizmoGroup = null;
			gizmoBefore = null;
			var moved = new List<Transform> { selected.transform };
			foreach (GameObject root in editor.SelectedRoots())
			{
				if (root != selected && root.scene == editor.Scene && !TempObjects.IsReadOnly(root) && !selected.transform.IsChildOf(root.transform))
				{
					moved.Add(root.transform);
				}
			}

			if (moved.Count == 1)
			{
				editor.Edits.Begin(selected.transform);
				return;
			}

			editor.Edits.Commit();
			gizmoGroup = moved;
			gizmoBefore = moved.ConvertAll(EditorSerialization.CaptureComponent);
		}

		private void EndGizmoEdit()
		{
			if (gizmoGroup == null)
			{
				editor.Edits.RequestCommit();
				return;
			}

			var group = new GroupRecord { Name = operation switch { ImGuizmoOperation.Rotate => "Rotate ", ImGuizmoOperation.Scale => "Scale ", _ => "Move " } + gizmoGroup.Count + " objects" };
			for (int i = 0; i < gizmoGroup.Count; i++)
			{
				Transform transform = gizmoGroup[i];
				if (transform.gameObject == null || transform.gameObject.dead)
				{
					continue;
				}

				byte[] after = EditorSerialization.CaptureComponent(transform);
				if (!EditorSerialization.SameState(after, gizmoBefore[i]))
				{
					group.Records.Add(new ComponentStateRecord { Name = group.Name, ComponentId = transform.Id, Before = gizmoBefore[i], After = after });
				}
			}

			if (group.Records.Count > 0)
			{
				editor.Undo.Push(group);
			}

			gizmoGroup = null;
			gizmoBefore = null;
		}

		private static void ApplyWorldMatrix(Transform transform, NMatrix4 world)
		{
			// The window lost the focus during a drag: ImGui's mouse position is invalid and ImGuizmo's result not a number.
			if (!float.IsFinite(world.GetDeterminant()))
			{
				return;
			}

			NMatrix4 local = world;
			if (transform.parent != null)
			{
				NMatrix4.Invert(ToNumerics(transform.parent.LocalToWorld), out NMatrix4 parentInverse);
				local = world * parentInverse;
			}

			if (!NMatrix4.Decompose(local, out NVector3 scale, out NQuaternion rotation, out NVector3 translation))
			{
				return;
			}

			transform.localPosition = new Vector3(translation.X, translation.Y, translation.Z);
			transform.localRotation = new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W).Normalized();
			transform.localScale = new Vector3(scale.X, scale.Y, scale.Z);
		}

		// Both libraries use the row-vector convention (v * M) with the same memory layout.
		private static NMatrix4 ToNumerics(Matrix4 m)
		{
			return new NMatrix4(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
		}

		/// <summary>The bounds of every selected object's mesh as a box; the active object's is the brightest.</summary>
		private void DrawSelectionBounds()
		{
			GameObject active = editor.Selected;
			System.Numerics.Vector4 dimmed = EditorStyle.Selection;
			dimmed.W *= 0.55f;
			foreach (GameObject go in editor.SelectedObjects)
			{
				if (go != active)
				{
					DrawBounds(go, ImGui.GetColorU32(dimmed));
				}
			}

			DrawBounds(active, ImGui.GetColorU32(EditorStyle.Selection));
		}

		private void DrawBounds(GameObject selected, uint color)
		{
			MeshRenderer renderer = selected?.GetComponent<MeshRenderer>();
			if (renderer?.Mesh == null || selected.scene != editor.Scene)
			{
				return;
			}

			Vector3 min = renderer.Mesh.BoundsMin;
			Vector3 max = renderer.Mesh.BoundsMax;
			Matrix4 localToWorld = selected.transform.LocalToWorld;
			Matrix4 viewProjection = camera.ViewProjectionMatrix;
			var corners = new NVector2[8];
			for (int i = 0; i < 8; i++)
			{
				Vector3 local = new Vector3((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
				Vector4 clip = new Vector4(Vector3.TransformPosition(local, localToWorld), 1f) * viewProjection;
				if (clip.W <= 0.01f)
				{
					return;
				}

				corners[i] = new NVector2(
					viewMin.X + (clip.X / clip.W * 0.5f + 0.5f) * viewSize.X,
					viewMin.Y + (0.5f - clip.Y / clip.W * 0.5f) * viewSize.Y);
			}

			ImDrawListPtr drawList = ImGui.GetWindowDrawList();
			int[] edges = { 0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7 };
			for (int e = 0; e < edges.Length; e += 2)
			{
				drawList.AddLine(corners[edges[e]], corners[edges[e + 1]], color, 1.5f);
			}
		}

		/// <summary>Closest renderer under the mouse (ray against the meshes' triangles).</summary>
		private GameObject Pick(NVector2 mouse)
		{
			return Pick(mouse, out _, out _);
		}

		/// <summary>
		///     What a click on <paramref name="hit" /> selects (as in Unity): the root of the prefab instance it is part of,
		///     unless the selection is in that instance already (then the object itself, so a second click goes deeper).
		/// </summary>
		private GameObject PickSelection(GameObject hit)
		{
			GameObject root = hit?.prefabInstance?.Root;
			if (root == null || root == hit || root.dead)
			{
				return hit;
			}

			GameObject selected = editor.Selected;
			bool insideInstance = selected != null && !selected.dead && (selected == root || selected.transform.IsChildOf(root.transform));
			return insideInstance ? hit : root;
		}

		/// <summary>Closest renderer under the mouse, the sub-mesh of the triangle hit and the world point hit.</summary>
		private GameObject Pick(NVector2 mouse, out int subMesh)
		{
			return Pick(mouse, out subMesh, out _);
		}

		/// <param name="ignore">An object left out with everything under it (a drag's preview: what it stands on is wanted).</param>
		private GameObject Pick(NVector2 mouse, out int subMesh, out Vector3? point, GameObject ignore = null)
		{
			subMesh = -1;
			point = null;
			Scene scene = editor.Scene;
			if (scene == null)
			{
				return null;
			}

			MouseRay(mouse, out Vector3 origin, out Vector3 direction);
			Transform ignored = ignore != null && !ignore.dead ? ignore.transform : null;

			GameObject best = null;
			float bestT = float.MaxValue;
			foreach (MeshRenderer renderer in scene.Renderers)
			{
				Mesh mesh = renderer.Mesh;
				if (mesh == null || renderer.forceRenderingOff || renderer.gameObject.hideFlags != HideFlags.None || editor.Visibility.IsHidden(renderer.gameObject))
				{
					continue;
				}

				if (ignored != null && renderer.transform.IsChildOf(ignored))
				{
					continue;
				}

				// Test in the object's local space; the ray parameter t is the same in both spaces.
				Matrix4 worldToLocal = renderer.transform.WorldToLocal;
				Vector3 localOrigin = Vector3.TransformPosition(origin, worldToLocal);
				Vector3 localDirection = Vector3.TransformVector(direction, worldToLocal);
				if (!RayBox(localOrigin, localDirection, mesh.BoundsMin, mesh.BoundsMax, out float boxT) || boxT > bestT)
				{
					continue;
				}

				// Triangle positions follow the index buffer, so a triangle's first index tells its sub-mesh.
				Vector3[] triangles = mesh.GetTrianglePositions();
				for (int i = 0; i + 2 < triangles.Length; i += 3)
				{
					if (RayTriangle(localOrigin, localDirection, triangles[i], triangles[i + 1], triangles[i + 2], out float t) && t < bestT && t > 0f)
					{
						bestT = t;
						best = renderer.gameObject;
						subMesh = SubMeshOf(mesh, i);
					}
				}
			}

			if (best != null)
			{
				point = origin + direction * bestT;
			}
			else if (Math.Abs(direction.Y) > 1e-6f && -origin.Y / direction.Y > 0f)
			{
				// Nothing hit: the ground plane.
				point = origin + direction * (-origin.Y / direction.Y);
			}

			return best;
		}

		private static int SubMeshOf(Mesh mesh, int firstIndex)
		{
			for (int s = 0; s < mesh.SubMeshCount; s++)
			{
				SubMesh range = mesh.SubMeshes[s];
				if (firstIndex >= range.FirstIndex && firstIndex < range.FirstIndex + range.IndexCount)
				{
					return s;
				}
			}

			return 0;
		}

		private static Vector3 Unproject(Vector4 ndc, Matrix4 inverseViewProjection)
		{
			Vector4 world = ndc * inverseViewProjection;
			return world.Xyz / world.W;
		}

		private static bool RayBox(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max, out float t)
		{
			float tMin = 0f;
			float tMax = float.MaxValue;
			for (int axis = 0; axis < 3; axis++)
			{
				float o = origin[axis];
				float d = direction[axis];
				if (Math.Abs(d) < 1e-9f)
				{
					if (o < min[axis] - 1e-4f || o > max[axis] + 1e-4f)
					{
						t = 0f;
						return false;
					}

					continue;
				}

				float t1 = (min[axis] - o) / d;
				float t2 = (max[axis] - o) / d;
				if (t1 > t2)
				{
					(t1, t2) = (t2, t1);
				}

				tMin = Math.Max(tMin, t1);
				tMax = Math.Min(tMax, t2);
				if (tMin > tMax)
				{
					t = 0f;
					return false;
				}
			}

			t = tMin;
			return true;
		}

		// Möller-Trumbore, both faces.
		private static bool RayTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float t)
		{
			t = 0f;
			Vector3 edge1 = b - a;
			Vector3 edge2 = c - a;
			Vector3 p = Vector3.Cross(direction, edge2);
			float determinant = Vector3.Dot(edge1, p);
			if (Math.Abs(determinant) < 1e-12f)
			{
				return false;
			}

			float inverse = 1f / determinant;
			Vector3 s = origin - a;
			float u = Vector3.Dot(s, p) * inverse;
			if (u < 0f || u > 1f)
			{
				return false;
			}

			Vector3 q = Vector3.Cross(s, edge1);
			float v = Vector3.Dot(direction, q) * inverse;
			if (v < 0f || u + v > 1f)
			{
				return false;
			}

			t = Vector3.Dot(edge2, q) * inverse;
			return true;
		}

		private void DropAsset(string assetPath)
		{
			if (IsPreviewable(assetPath))
			{
				// The instance goes where its preview stood (where the mouse points: DropPoint), as one undo step; the preview
				// goes first, so the step's scene before it has none.
				Vector3 point = dragPreview != null && !dragPreview.dead && dragPreviewAsset == assetPath ? dragPreviewPoint : DropPoint(ImGui.GetMousePos(), null);
				EndDragPreview();
				if (ModelAssets.IsModelFile(assetPath))
				{
					editor.InstantiateModel(assetPath, null, null, point);
				}
				else
				{
					editor.InstantiatePrefab(assetPath, null, point);
				}
			}
			else if (assetPath.EndsWith(".material", StringComparison.OrdinalIgnoreCase))
			{
				// The material goes into the slot of the sub-mesh under the mouse.
				GameObject target = Pick(ImGui.GetMousePos(), out int subMesh);
				MeshRenderer renderer = target?.GetComponent<MeshRenderer>();
				if (renderer != null)
				{
					editor.Edits.Begin(renderer);
					renderer.SetMaterial(Math.Max(0, subMesh), InternalStorage.GetOrCreateMaterial(assetPath));
					editor.Edits.RequestCommit();
					editor.Select(target);
					editor.NotifyChanged(target);
				}
			}
			else if (assetPath.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
			{
				editor.OpenScene(assetPath);
			}
		}

		/// <summary>A file the view shows under the mouse while it is dragged over it (prefabs and models: what makes objects).</summary>
		private static bool IsPreviewable(string assetPath)
		{
			return assetPath != null && (ModelAssets.IsModelFile(assetPath) || assetPath.EndsWith(Prefab.Extension, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		///     A prefab or model dragged over the view (the user's ask, 2026-12-18: Unity's): its instance is made as soon as the
		///     drag comes over the view and stands under the mouse as it moves (on the surface under it, itself left out, else
		///     where an editor script's placement puts it: <see cref="DropPoint" />). It is no part of the undo history; the drop
		///     replaces it with the real instance, one undo step (<see cref="DropAsset" />); leaving the view or cancelling the
		///     drag removes it (<see cref="EndDragPreview" />).
		/// </summary>
		private void UpdateDragPreview(string assetPath)
		{
			if (!IsPreviewable(assetPath))
			{
				EndDragPreview();
				return;
			}

			bool made = false;
			if (dragPreviewAsset != assetPath)
			{
				EndDragPreview();
				dragPreviewAsset = assetPath;
				// Made once per drag over the view (a file that cannot go into the scene is not tried again every frame).
				dragPreview = editor.InstantiatePreview(assetPath);
				made = true;
			}

			if (dragPreview == null || dragPreview.dead)
			{
				return;
			}

			NVector2 mouse = ImGui.GetMousePos();
			if (!made && mouse == dragPreviewMouse)
			{
				return;
			}

			dragPreviewMouse = mouse;
			dragPreviewPoint = DropPoint(mouse, dragPreview);
			dragPreview.transform.position = dragPreviewPoint;
			// The views render on demand: the scene changed under the mouse.
			Application.RequestRepaint();
		}

		/// <summary>The drag's preview goes (left the view, dropped elsewhere, cancelled, replaced by the dropped instance).</summary>
		private void EndDragPreview()
		{
			if (dragPreviewAsset == null)
			{
				return;
			}

			if (dragPreview != null && !dragPreview.dead)
			{
				GameObject.DestroyImmediate(dragPreview);
				Application.RequestRepaint();
			}

			dragPreview = null;
			dragPreviewAsset = null;
		}

		/// <summary>
		///     Where an object dropped at <paramref name="mouse" /> goes: on the surface under it (<paramref name="ignore" /> and
		///     what is under it left out: the drag's own preview), else where the mouse's ray meets the ground plane, else along
		///     the ray at the view's focus depth; an editor script's placement may move it (<see cref="ObjectPlacement" />).
		/// </summary>
		private Vector3 DropPoint(NVector2 mouse, GameObject ignore)
		{
			MouseRay(mouse, out Vector3 origin, out Vector3 direction);
			Pick(mouse, out _, out Vector3? point, ignore);
			Vector3 dropped = point ?? origin + direction.Normalized() * focusDistance;
			return editor.Extensions != null ? editor.Extensions.PlaceNewObject(origin, direction, dropped) : dropped;
		}

		/// <summary>The ray through a point of the view: from the camera's near plane to its far plane.</summary>
		private void MouseRay(NVector2 mouse, out Vector3 origin, out Vector3 direction)
		{
			float ndcX = (mouse.X - viewMin.X) / viewSize.X * 2f - 1f;
			float ndcY = 1f - (mouse.Y - viewMin.Y) / viewSize.Y * 2f;
			Matrix4 inverse = camera.ViewProjectionMatrix.Inverted();
			Vector3 near = Unproject(new Vector4(ndcX, ndcY, -1f, 1f), inverse);
			Vector3 far = Unproject(new Vector4(ndcX, ndcY, 1f, 1f), inverse);
			origin = near;
			direction = far - near;
		}

		private string StateText()
		{
			return "{\n  \"cameraPosition\": [" + F(position.X) + ", " + F(position.Y) + ", " + F(position.Z) + "],\n  \"cameraYaw\": " + F(yaw) + ",\n  \"cameraPitch\": " + F(pitch) + ",\n  \"flySpeed\": " + F(flySpeed) + ",\n  \"focusDistance\": " + F(focusDistance) + ",\n  \"alwaysRefresh\": " + (AlwaysRefresh ? "true" : "false") + ",\n  \"showNavigation\": " + (ShowNavigation ? "true" : "false") + ",\n  \"gizmoOperation\": \"" + operation + "\",\n  \"gizmoMode\": \"" + mode + "\"\n}\n";
		}

		/// <summary>
		///     editorstatefile=path: the view's state (camera, tool) is read from and written to that file instead of the
		///     project's UserSettings/SceneView.json (automated runs that place the camera leave the user's alone).
		/// </summary>
		public static string StateFileOverride;

		/// <summary>The view's state: the project's UserSettings/SceneView.json (Library/EditorState.json before 2026-12-21: gone with the Library).</summary>
		private static string StateFile(ProjectInfo project)
		{
			return StateFileOverride ?? UserSettings.PathOf(project.RootPath, UserSettings.SceneView);
		}

		private static string F(float value)
		{
			return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		#endregion
	}
}

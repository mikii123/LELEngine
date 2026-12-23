using System;
using System.Collections.Generic;
using System.Diagnostics;
using LELEngine.Mathematics;
using LELEngine.Windowing;

namespace LELEngine.UIElements
{
	/// <summary>
	///     Game-side glue of the UI: the list of enabled documents, the frame clock, and the bridge from the window's
	///     raw input (<see cref="Input" />) to the panels' events. Input runs once per frame from the scene update;
	///     the topmost panel under the pointer receives pointer events, the panel holding the focused element the
	///     keyboard.
	/// </summary>
	public static class UIRuntime
	{
		#region PublicFields

		/// <summary>Milliseconds since the engine started (transitions and scheduled callbacks run on this clock).</summary>
		public static long TimeMs => clock.ElapsedMilliseconds;

		/// <summary>DPI of the display the game runs on (ConstantPhysicalSize scaling); 96 when unknown.</summary>
		public static float DisplayDpi { get; set; } = 96f;

		/// <summary>The pointer is over a UI element (game code can ignore clicks the UI takes).</summary>
		public static bool IsPointerOverUI { get; private set; }

		/// <summary>Cursor the hovered element asks for; hosts apply it to the window.</summary>
		public static CursorType DesiredCursor { get; private set; } = CursorType.Arrow;

		/// <summary>Enabled documents (any scene).</summary>
		public static IReadOnlyList<UIDocument> Documents => documents;

		/// <summary>A document's panel runs transitions or scheduled callbacks.</summary>
		public static bool AnyPanelAnimating
		{
			get
			{
				for (int i = 0; i < documents.Count; i++)
				{
					if (documents[i].runtimePanel != null && documents[i].runtimePanel.needsContinuousUpdate)
					{
						return true;
					}
				}

				return false;
			}
		}

		/// <summary>Clipboard access for text fields; hosts assign the window's clipboard.</summary>
		public static Func<string> GetClipboard { get; set; } = () => "";

		public static Action<string> SetClipboard { get; set; } = text => { };

		#endregion

		#region PrivateFields

		private static readonly Stopwatch clock = Stopwatch.StartNew();
		private static readonly List<UIDocument> documents = new List<UIDocument>();
		private static readonly List<UIDocument> frameDocuments = new List<UIDocument>();
		private static readonly Scene[] singleScene = new Scene[1];
		private static Vector2 lastMousePosition = new Vector2(float.NaN, float.NaN);

		#endregion

		#region PublicMethods

		/// <summary>Top-level documents of these behaviours, lowest sorting order first (draw order).</summary>
		public static void CollectDocuments(IReadOnlyList<Behaviour> behaviours, List<UIDocument> result)
		{
			result.Clear();
			AddDocuments(behaviours, result);
			SortByOrder(result);
		}

		/// <summary>Dispatches the frame's raw input to the scene's panels (when it is playing): <see cref="ProcessInput(IReadOnlyList{Scene})" />.</summary>
		public static void ProcessInput(Scene scene)
		{
			singleScene[0] = scene;
			try
			{
				ProcessInput(singleScene);
			}
			finally
			{
				singleScene[0] = null;
			}
		}

		/// <summary>
		///     Dispatches the frame's raw input to the panels of the playing scenes among <paramref name="scenes" />, all of
		///     them together (topmost by sorting order, then by scene order), once a frame: <see cref="Scene.UpdateScenes" />
		///     calls it before the components update, so UI callbacks run before game logic reads the input. The events are
		///     used up by the call: a call per scene gave them to the first scene alone.
		/// </summary>
		public static void ProcessInput(IReadOnlyList<Scene> scenes)
		{
			List<Input.RawInputEvent> events = Input.UIEvents;
			Scene only = null;
			int playing = 0;
			for (int i = 0; scenes != null && i < scenes.Count; i++)
			{
				if (scenes[i] != null && scenes[i].IsPlaying && scenes[i].LifecycleStarted)
				{
					only = scenes[i];
					playing++;
				}
			}

			// No scene playing (edit mode): nothing dispatched, the events left as they are.
			if (playing == 0)
			{
				return;
			}

			if (playing > 1)
			{
				// Each scene's documents in scene order, so that equal sorting orders keep it. From the scenes' own lists:
				// their behaviours gathered into a static list first, that list's index (BehaviourIndex, one per list) kept
				// the last play mode's documents and cameras, and the scripts' old assembly, past a script reload.
				frameDocuments.Clear();
				for (int i = 0; i < scenes.Count; i++)
				{
					if (scenes[i] != null && scenes[i].IsPlaying && scenes[i].LifecycleStarted)
					{
						AddDocuments(scenes[i].ActiveBehaviours, frameDocuments);
					}
				}

				SortByOrder(frameDocuments);
			}
			else
			{
				CollectDocuments(only?.ActiveBehaviours, frameDocuments);
			}

			if (frameDocuments.Count == 0)
			{
				events.Clear();
				IsPointerOverUI = false;
				DesiredCursor = CursorType.Arrow;
				return;
			}

			// Topmost first for picking.
			frameDocuments.Reverse();

			Vector2 mouse = Input.mousePosition;
			EventModifiers modifiers = CurrentModifiers();
			int pressed = PressedButtons();

			bool moved = float.IsNaN(lastMousePosition.X) || mouse != lastMousePosition;
			lastMousePosition = mouse;
			if (moved)
			{
				DispatchPointerMove(mouse, pressed, modifiers);
			}

			for (int i = 0; i < events.Count; i++)
			{
				Input.RawInputEvent e = events[i];
				switch (e.kind)
				{
					case Input.RawInputKind.MouseDown:
					{
						RuntimePanel panel = PanelForPointer(e.position);
						panel?.ProcessPointerDown(e.position / panel.scale, MapButton(e.button), pressed | (1 << MapButton(e.button)), Convert(e.modifiers));
						break;
					}

					case Input.RawInputKind.MouseUp:
					{
						RuntimePanel panel = PanelForPointer(e.position);
						panel?.ProcessPointerUp(e.position / panel.scale, MapButton(e.button), pressed & ~(1 << MapButton(e.button)), Convert(e.modifiers));
						break;
					}

					case Input.RawInputKind.MouseWheel:
					{
						RuntimePanel panel = PanelForPointer(mouse);
						panel?.ProcessWheel(mouse / panel.scale, e.delta, modifiers);
						break;
					}

					case Input.RawInputKind.KeyDown:
					{
						RuntimePanel panel = PanelForKeyboard();
						panel?.ProcessKeyDown(e.key, Convert(e.modifiers), e.repeat);
						break;
					}

					case Input.RawInputKind.KeyUp:
					{
						RuntimePanel panel = PanelForKeyboard();
						panel?.ProcessKeyUp(e.key, Convert(e.modifiers));
						break;
					}

					case Input.RawInputKind.TextInput:
					{
						RuntimePanel panel = PanelForKeyboard();
						panel?.ProcessTextInput(e.character, modifiers);
						break;
					}
				}
			}

			events.Clear();

			RuntimePanel hovered = PanelForPointer(mouse);
			IsPointerOverUI = hovered != null;
			DesiredCursor = hovered?.cursor ?? CursorType.Arrow;

			// A scratch list of this call: kept, it held the documents of the last play mode (their scenes and the
			// game scripts' types) after the editor left it.
			frameDocuments.Clear();
		}

		/// <summary>Maps the UI cursor to a window cursor (hosts call it with the panel's desired cursor).</summary>
		public static MouseCursor ToWindowCursor(CursorType cursor)
		{
			switch (cursor)
			{
				case CursorType.Text: return MouseCursor.IBeam;
				case CursorType.ResizeHorizontal:
				case CursorType.SplitResizeLeftRight: return MouseCursor.ResizeEW;
				case CursorType.ResizeVertical:
				case CursorType.SplitResizeUpDown: return MouseCursor.ResizeNS;
				case CursorType.Link: return MouseCursor.PointingHand;
				case CursorType.MoveArrow:
				case CursorType.Pan: return MouseCursor.Crosshair;
				default: return MouseCursor.Default;
			}
		}

		#endregion

		#region InternalMethods

		internal static void Register(UIDocument document)
		{
			if (!documents.Contains(document))
			{
				documents.Add(document);
			}
		}

		internal static void Unregister(UIDocument document)
		{
			documents.Remove(document);
		}

		#endregion

		#region PrivateMethods

		// The top-level documents among the behaviours, added after what the result holds: sorted out once for the list
		// (BehaviourIndex), checked every time.
		private static void AddDocuments(IReadOnlyList<Behaviour> behaviours, List<UIDocument> result)
		{
			if (behaviours == null)
			{
				return;
			}

			foreach (UIDocument document in global::LELEngine.Rendering.BehaviourIndex.Of(behaviours).Documents)
			{
				if (document.runtimePanel != null && document.rootVisualElement != null && document.isActiveAndEnabled)
				{
					result.Add(document);
				}
			}
		}

		// Stable insertion sort in place, lowest sorting order first (equal orders keep their scene order): a handful of
		// documents, collected every frame for input and for every camera's UI pass, with nothing allocated.
		private static void SortByOrder(List<UIDocument> result)
		{
			for (int i = 1; i < result.Count; i++)
			{
				UIDocument document = result[i];
				float order = document.sortingOrder;
				int place = i;
				while (place > 0 && result[place - 1].sortingOrder.CompareTo(order) > 0)
				{
					result[place] = result[place - 1];
					place--;
				}

				result[place] = document;
			}
		}

		// A root and several of its templates can be edited together. Rebuild once,
		// after every changed file has been parsed, so controls see a consistent tree.
		internal static void ReloadDocuments(IReadOnlyList<object> assets)
		{
			foreach (UIDocument document in documents.ToArray())
			{
				if (document.runtimePanel != null)
				{
					document.runtimePanel.InvalidateStyles();
				}

				foreach (object asset in assets)
				{
					if (asset is VisualTreeAsset tree && document.UsesTemplate(tree))
					{
						try
						{
							document.RebuildTree();
						}
						catch (Exception e)
						{
							Debug.LogException(e);
						}
						break;
					}
				}
			}
		}

		private static void DispatchPointerMove(Vector2 mouse, int pressed, EventModifiers modifiers)
		{
			RuntimePanel target = PanelForPointer(mouse);
			for (int i = 0; i < frameDocuments.Count; i++)
			{
				RuntimePanel panel = frameDocuments[i].runtimePanel;
				if (panel == null)
				{
					continue;
				}

				if (panel == target || panel.pointerCapture.IsCaptured(PointerId.mousePointerId))
				{
					panel.ProcessPointerMove(mouse / panel.scale, pressed, modifiers);
				}
				else
				{
					panel.ProcessPointerLeave(modifiers);
				}
			}
		}

		/// <summary>The panel that should get pointer events: a capturing panel, else the topmost one with an element under the point.</summary>
		private static RuntimePanel PanelForPointer(Vector2 pixelPosition)
		{
			for (int i = 0; i < frameDocuments.Count; i++)
			{
				RuntimePanel panel = frameDocuments[i].runtimePanel;
				if (panel != null && panel.pointerCapture.IsCaptured(PointerId.mousePointerId))
				{
					return panel;
				}
			}

			for (int i = 0; i < frameDocuments.Count; i++)
			{
				RuntimePanel panel = frameDocuments[i].runtimePanel;
				if (panel != null && panel.HitTest(pixelPosition / panel.scale))
				{
					return panel;
				}
			}

			return null;
		}

		private static RuntimePanel PanelForKeyboard()
		{
			for (int i = 0; i < frameDocuments.Count; i++)
			{
				RuntimePanel panel = frameDocuments[i].runtimePanel;
				if (panel != null && panel.focusController.focusedElement != null)
				{
					return panel;
				}
			}

			return frameDocuments.Count > 0 ? frameDocuments[0].runtimePanel : null;
		}

		private static int MapButton(LELEngine.Windowing.MouseButton button)
		{
			switch (button)
			{
				case LELEngine.Windowing.MouseButton.Right: return 1;
				case LELEngine.Windowing.MouseButton.Middle: return 2;
				case LELEngine.Windowing.MouseButton.Left: return 0;
				default: return 0;
			}
		}

		private static int PressedButtons()
		{
			int buttons = 0;
			if (Input.GetMouseButton(LELEngine.Windowing.MouseButton.Left)) buttons |= 1;
			if (Input.GetMouseButton(LELEngine.Windowing.MouseButton.Right)) buttons |= 2;
			if (Input.GetMouseButton(LELEngine.Windowing.MouseButton.Middle)) buttons |= 4;
			return buttons;
		}

		private static EventModifiers CurrentModifiers()
		{
			EventModifiers modifiers = EventModifiers.None;
			if (Input.GetKey(Keys.LeftShift) || Input.GetKey(Keys.RightShift)) modifiers |= EventModifiers.Shift;
			if (Input.GetKey(Keys.LeftControl) || Input.GetKey(Keys.RightControl)) modifiers |= EventModifiers.Control;
			if (Input.GetKey(Keys.LeftAlt) || Input.GetKey(Keys.RightAlt)) modifiers |= EventModifiers.Alt;
			if (Input.GetKey(Keys.LeftSuper) || Input.GetKey(Keys.RightSuper)) modifiers |= EventModifiers.Command;
			return modifiers;
		}

		private static EventModifiers Convert(KeyModifiers modifiers)
		{
			EventModifiers result = EventModifiers.None;
			if ((modifiers & KeyModifiers.Shift) != 0) result |= EventModifiers.Shift;
			if ((modifiers & KeyModifiers.Control) != 0) result |= EventModifiers.Control;
			if ((modifiers & KeyModifiers.Alt) != 0) result |= EventModifiers.Alt;
			if ((modifiers & KeyModifiers.Super) != 0) result |= EventModifiers.Command;
			if ((modifiers & KeyModifiers.CapsLock) != 0) result |= EventModifiers.CapsLock;
			if ((modifiers & KeyModifiers.NumLock) != 0) result |= EventModifiers.Numeric;
			return result;
		}

		#endregion
	}
}

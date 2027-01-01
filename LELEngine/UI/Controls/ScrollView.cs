using System;
using LELEngine.Mathematics;

namespace LELEngine.UIElements
{
	/// <summary>A scroll bar: a slider with a thumb sized to the visible fraction, plus optional arrow buttons.</summary>
	[UxmlElement]
	public class Scroller : VisualElement
	{
		public static readonly string ussClassName = "unity-scroller";
		public static readonly string horizontalVariantUssClassName = ussClassName + "--horizontal";
		public static readonly string verticalVariantUssClassName = ussClassName + "--vertical";
		public static readonly string sliderUssClassName = ussClassName + "__slider";
		public static readonly string lowButtonUssClassName = ussClassName + "__low-button";
		public static readonly string highButtonUssClassName = ussClassName + "__high-button";

		public event Action<float> valueChanged;

		public Slider slider { get; }
		public RepeatButton lowButton { get; }
		public RepeatButton highButton { get; }

		[UxmlAttribute]
		public float value
		{
			get => slider.value;
			set => slider.value = value;
		}

		[UxmlAttribute("low-value")]
		public float lowValue
		{
			get => slider.lowValue;
			set => slider.lowValue = value;
		}

		[UxmlAttribute("high-value")]
		public float highValue
		{
			get => slider.highValue;
			set => slider.highValue = value;
		}

		[UxmlAttribute]
		public SliderDirection direction
		{
			get => slider.direction;
			set
			{
				slider.direction = value;
				EnableInClassList(horizontalVariantUssClassName, value == SliderDirection.Horizontal);
				EnableInClassList(verticalVariantUssClassName, value == SliderDirection.Vertical);
			}
		}

		public Scroller()
			: this(0f, 0f, null)
		{ }

		public Scroller(float lowValue, float highValue, Action<float> valueChanged, SliderDirection direction = SliderDirection.Vertical)
		{
			AddToClassList(ussClassName);
			slider = new Slider(lowValue, highValue, direction, 20f) { name = "unity-slider" };
			slider.AddToClassList(sliderUssClassName);
			slider.focusable = false;
			slider.RegisterValueChangedCallback(evt =>
			{
				evt.StopPropagation();
				this.valueChanged?.Invoke(evt.newValue);
			});
			lowButton = new RepeatButton(ScrollPageUp, 250, 30) { name = "unity-low-button" };
			lowButton.AddToClassList(lowButtonUssClassName);
			highButton = new RepeatButton(ScrollPageDown, 250, 30) { name = "unity-high-button" };
			highButton.AddToClassList(highButtonUssClassName);
			hierarchy.Add(lowButton);
			hierarchy.Add(slider);
			hierarchy.Add(highButton);
			this.direction = direction;
			if (valueChanged != null)
			{
				this.valueChanged += valueChanged;
			}
		}

		/// <summary>Sizes the thumb to the fraction of the content that is visible.</summary>
		public void Adjust(float factor)
		{
			slider.AdjustDragElement(factor);
		}

		public void ScrollPageUp()
		{
			value -= slider.pageSize * (slider.lowValue < slider.highValue ? 1f : -1f);
		}

		public void ScrollPageDown()
		{
			value += slider.pageSize * (slider.lowValue < slider.highValue ? 1f : -1f);
		}
	}

	public enum ScrollViewMode
	{
		Vertical,
		Horizontal,
		VerticalAndHorizontal
	}

	public enum ScrollerVisibility
	{
		Auto,
		AlwaysVisible,
		Hidden
	}

	/// <summary>
	///     Shows content larger than its box: children go into the <see cref="contentContainer" />, scrolled with the
	///     mouse wheel, the scroll bars or by dragging the bars.
	/// </summary>
	[UxmlElement]
	public class ScrollView : VisualElement
	{
		#region PublicFields

		public static readonly string ussClassName = "unity-scroll-view";
		public static readonly string viewportUssClassName = ussClassName + "__content-viewport";
		public static readonly string contentAndVerticalScrollUssClassName = ussClassName + "__content-and-vertical-scroll-container";
		public static readonly string contentUssClassName = ussClassName + "__content-container";
		public static readonly string hScrollerUssClassName = ussClassName + "__horizontal-scroller";
		public static readonly string vScrollerUssClassName = ussClassName + "__vertical-scroller";
		public static readonly string horizontalVariantUssClassName = ussClassName + "--horizontal";
		public static readonly string verticalVariantUssClassName = ussClassName + "--vertical";
		public static readonly string verticalHorizontalVariantUssClassName = ussClassName + "--vertical-horizontal";

		public VisualElement contentViewport { get; }
		public Scroller horizontalScroller { get; }
		public Scroller verticalScroller { get; }

		public override VisualElement contentContainer => m_ContentContainer;

		[UxmlAttribute]
		public ScrollViewMode mode
		{
			get => m_Mode;
			set
			{
				m_Mode = value;
				RemoveFromClassList(horizontalVariantUssClassName);
				RemoveFromClassList(verticalVariantUssClassName);
				RemoveFromClassList(verticalHorizontalVariantUssClassName);
				switch (value)
				{
					case ScrollViewMode.Vertical: AddToClassList(verticalVariantUssClassName); break;
					case ScrollViewMode.Horizontal: AddToClassList(horizontalVariantUssClassName); break;
					default: AddToClassList(verticalHorizontalVariantUssClassName); break;
				}

				UpdateScrollers();
			}
		}

		[UxmlAttribute("horizontal-scroller-visibility")]
		public ScrollerVisibility horizontalScrollerVisibility
		{
			get => m_HorizontalVisibility;
			set
			{
				m_HorizontalVisibility = value;
				UpdateScrollers();
			}
		}

		[UxmlAttribute("vertical-scroller-visibility")]
		public ScrollerVisibility verticalScrollerVisibility
		{
			get => m_VerticalVisibility;
			set
			{
				m_VerticalVisibility = value;
				UpdateScrollers();
			}
		}

		/// <summary>Panel units scrolled per wheel notch.</summary>
		[UxmlAttribute("mouse-wheel-scroll-size")]
		public float mouseWheelScrollSize { get; set; } = 18f;

		/// <summary>
		///     Wheel notches, <see cref="ScrollTo" /> and <see cref="ScrollToOffset" /> glide to their place instead of jumping
		///     there: a critically damped spring run on the panel's clock, so the view takes the same path at any frame rate,
		///     and notches that come during a glide add to where it goes. Dragging a scroll bar and setting
		///     <see cref="scrollOffset" /> stay immediate (and stop a glide). Off by default.
		/// </summary>
		[UxmlAttribute("smooth-scrolling")]
		public bool smoothScrolling
		{
			get => m_SmoothScrolling;
			set
			{
				m_SmoothScrolling = value;
				if (!value)
				{
					StopGlide(true);
				}
			}
		}

		/// <summary>Seconds a glide takes to arrive (within a few hundredths of its way; the last pixels a little later).</summary>
		[UxmlAttribute("smooth-scroll-time")]
		public float smoothScrollTime { get; set; } = 0.16f;

		/// <summary>Where the view is going: the end of a glide, else the scroll offset.</summary>
		public Vector2 targetScrollOffset => gliding ? glideTarget : scrollOffset;

		/// <summary>A glide is under way (<see cref="smoothScrolling" />).</summary>
		public bool isGliding => gliding;

		[UxmlAttribute("horizontal-page-size")]
		public float horizontalPageSize
		{
			get => horizontalScroller.slider.pageSize;
			set => horizontalScroller.slider.pageSize = value;
		}

		[UxmlAttribute("vertical-page-size")]
		public float verticalPageSize
		{
			get => verticalScroller.slider.pageSize;
			set => verticalScroller.slider.pageSize = value;
		}

		/// <summary>Scroll position in panel units (x, y).</summary>
		public Vector2 scrollOffset
		{
			get => new Vector2(horizontalScroller.value, verticalScroller.value);
			set
			{
				StopGlide(false);
				if (value != scrollOffset)
				{
					horizontalScroller.value = value.X;
					verticalScroller.value = value.Y;
					UpdateContentViewTransform();
				}
			}
		}

		#endregion

		#region PrivateFields

		private readonly VisualElement m_ContentContainer;
		private readonly VisualElement contentAndVerticalScrollContainer;
		private ScrollViewMode m_Mode = ScrollViewMode.Vertical;
		private ScrollerVisibility m_HorizontalVisibility = ScrollerVisibility.Auto;
		private ScrollerVisibility m_VerticalVisibility = ScrollerVisibility.Auto;

		// A glide (smoothScrolling): where it goes, how fast the view moves, the panel time it was last moved at.
		private bool m_SmoothScrolling;
		private bool gliding;
		private Vector2 glideTarget;
		private Vector2 glideVelocity;
		private long glideTime;
		private IVisualElementScheduledItem glideTicker;

		// The scrollers' values changed by the view itself (a glide's step, a clamp to new content): no glide stops.
		private bool ownChange;

		// A glide ends this close to its target (panel units) and this slow (units a second).
		private const float GlideRest = 0.25f;
		private const float GlideRestSpeed = 4f;

		#endregion

		#region Constructors

		public ScrollView()
			: this(ScrollViewMode.Vertical)
		{ }

		public ScrollView(ScrollViewMode scrollViewMode)
		{
			AddToClassList(ussClassName);
			contentAndVerticalScrollContainer = new VisualElement { name = "unity-content-and-vertical-scroll-container", pickingMode = PickingMode.Ignore };
			contentAndVerticalScrollContainer.AddToClassList(contentAndVerticalScrollUssClassName);
			hierarchy.Add(contentAndVerticalScrollContainer);

			contentViewport = new VisualElement { name = "unity-content-viewport" };
			contentViewport.AddToClassList(viewportUssClassName);
			contentViewport.pickingMode = PickingMode.Ignore;
			contentAndVerticalScrollContainer.Add(contentViewport);

			m_ContentContainer = new VisualElement { name = "unity-content-container", pickingMode = PickingMode.Ignore };
			m_ContentContainer.AddToClassList(contentUssClassName);
			contentViewport.Add(m_ContentContainer);

			verticalScroller = new Scroller(0f, 1f, OnScrollerChanged, SliderDirection.Vertical) { name = "unity-vertical-scroller" };
			verticalScroller.AddToClassList(vScrollerUssClassName);
			contentAndVerticalScrollContainer.Add(verticalScroller);

			horizontalScroller = new Scroller(0f, 1f, OnScrollerChanged, SliderDirection.Horizontal) { name = "unity-horizontal-scroller" };
			horizontalScroller.AddToClassList(hScrollerUssClassName);
			hierarchy.Add(horizontalScroller);

			contentViewport.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
			m_ContentContainer.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
			RegisterCallback<WheelEvent>(OnWheel);
			mode = scrollViewMode;
		}

		#endregion

		#region PublicMethods

		/// <summary>Scrolls so the child (anywhere inside the content) is visible: glides there with <see cref="smoothScrolling" />.</summary>
		public void ScrollTo(VisualElement child)
		{
			if (child == null || !m_ContentContainer.Contains(child))
			{
				return;
			}

			Rect childRect = child.ChangeCoordinatesTo(m_ContentContainer, new Rect(0f, 0f, child.layout.width, child.layout.height));
			Rect viewport = contentViewport.contentRect;
			// From where a glide is going: the child seen there.
			Vector2 offset = targetScrollOffset;
			if (childRect.yMin < offset.Y) offset.Y = childRect.yMin;
			else if (childRect.yMax > offset.Y + viewport.height) offset.Y = childRect.yMax - viewport.height;
			if (childRect.xMin < offset.X) offset.X = childRect.xMin;
			else if (childRect.xMax > offset.X + viewport.width) offset.X = childRect.xMax - viewport.width;
			ScrollToOffset(offset);
		}

		/// <summary>
		///     Scrolls to <paramref name="offset" /> (clamped to the content): glides there with <see cref="smoothScrolling" />,
		///     else at once.
		/// </summary>
		public void ScrollToOffset(Vector2 offset)
		{
			offset = ClampOffset(offset);
			if (!m_SmoothScrolling || elementPanel == null)
			{
				scrollOffset = offset;
				return;
			}

			if (!gliding)
			{
				if (offset == scrollOffset)
				{
					return;
				}

				// From the panel's last update: the first step, in this frame's update, covers this frame.
				gliding = true;
				glideVelocity = Vector2.Zero;
				glideTime = elementPanel.timeMs;
			}

			glideTarget = offset;
			if (glideTicker == null)
			{
				glideTicker = schedule.Execute(Glide).Every(0).Until(() => !gliding);
			}
			else if (!glideTicker.isActive)
			{
				glideTicker.Resume();
			}
		}

		#endregion

		#region PrivateMethods

		private void OnGeometryChanged(GeometryChangedEvent evt)
		{
			UpdateScrollers();
			UpdateContentViewTransform();
		}

		private void OnScrollerChanged(float value)
		{
			// A scroll bar dragged, paged or set from code: where it is now is where the view stays.
			if (!ownChange)
			{
				StopGlide(false);
			}

			UpdateContentViewTransform();
		}

		private Vector2 ClampOffset(Vector2 offset)
		{
			return new Vector2(
				Math.Clamp(offset.X, 0f, Math.Max(0f, horizontalScroller.highValue)),
				Math.Clamp(offset.Y, 0f, Math.Max(0f, verticalScroller.highValue)));
		}

		// Ends a glide: where the view is (snap: at its target).
		private void StopGlide(bool snap)
		{
			if (!gliding)
			{
				return;
			}

			gliding = false;
			glideVelocity = Vector2.Zero;
			if (snap)
			{
				SetOwnOffset(glideTarget);
			}
		}

		// One step of a glide, every panel update while it lasts: the spring solved over the time since the last step
		// (exactly, not stepped: any frame rate draws the same path).
		private void Glide()
		{
			if (!gliding)
			{
				return;
			}

			long now = elementPanel?.timeMs ?? glideTime;
			float seconds = Math.Max(0f, (now - glideTime) / 1000f);
			glideTime = now;
			float omega = 5f / Math.Max(0.01f, smoothScrollTime);
			glideTarget = ClampOffset(glideTarget);
			Vector2 offset = scrollOffset;
			Spring(ref offset.X, ref glideVelocity.X, glideTarget.X, omega, seconds);
			Spring(ref offset.Y, ref glideVelocity.Y, glideTarget.Y, omega, seconds);
			Vector2 left = glideTarget - offset;
			if (Math.Abs(left.X) < GlideRest && Math.Abs(left.Y) < GlideRest && glideVelocity.Length < GlideRestSpeed)
			{
				offset = glideTarget;
				gliding = false;
				glideVelocity = Vector2.Zero;
			}

			SetOwnOffset(offset);
		}

		// A critically damped spring towards the target: x(t) = (x0 + (v0 + w x0) t) e^(-w t).
		private static void Spring(ref float position, ref float velocity, float target, float omega, float seconds)
		{
			float x = position - target;
			float fall = MathF.Exp(-omega * seconds);
			float c = velocity + omega * x;
			position = target + (x + c * seconds) * fall;
			velocity = (velocity - omega * c * seconds) * fall;
		}

		private void SetOwnOffset(Vector2 offset)
		{
			ownChange = true;
			try
			{
				horizontalScroller.value = offset.X;
				verticalScroller.value = offset.Y;
			}
			finally
			{
				ownChange = false;
			}

			UpdateContentViewTransform();
		}

		private bool NeedsHorizontal()
		{
			return m_Mode != ScrollViewMode.Vertical && m_ContentContainer.layout.width > contentViewport.contentRect.width + 0.5f;
		}

		private bool NeedsVertical()
		{
			return m_Mode != ScrollViewMode.Horizontal && m_ContentContainer.layout.height > contentViewport.contentRect.height + 0.5f;
		}

		private void UpdateScrollers()
		{
			if (horizontalScroller == null || verticalScroller == null)
			{
				return;
			}

			bool showH = m_HorizontalVisibility == ScrollerVisibility.AlwaysVisible || (m_HorizontalVisibility == ScrollerVisibility.Auto && NeedsHorizontal());
			bool showV = m_VerticalVisibility == ScrollerVisibility.AlwaysVisible || (m_VerticalVisibility == ScrollerVisibility.Auto && NeedsVertical());
			if (m_Mode == ScrollViewMode.Vertical) showH = false;
			if (m_Mode == ScrollViewMode.Horizontal) showV = false;
			horizontalScroller.style.display = showH ? DisplayStyle.Flex : DisplayStyle.None;
			verticalScroller.style.display = showV ? DisplayStyle.Flex : DisplayStyle.None;

			Rect viewport = contentViewport.contentRect;
			Rect content = m_ContentContainer.layout;
			float maxX = Math.Max(0f, content.width - viewport.width);
			float maxY = Math.Max(0f, content.height - viewport.height);
			// The range follows the content: a glide goes on to its target within it.
			ownChange = true;
			try
			{
				horizontalScroller.lowValue = 0f;
				horizontalScroller.highValue = maxX;
				verticalScroller.lowValue = 0f;
				verticalScroller.highValue = maxY;
				horizontalScroller.Adjust(content.width > 0f ? Math.Clamp(viewport.width / content.width, 0f, 1f) : 1f);
				verticalScroller.Adjust(content.height > 0f ? Math.Clamp(viewport.height / content.height, 0f, 1f) : 1f);
				if (horizontalScroller.slider.pageSize <= 0f) horizontalScroller.slider.pageSize = Math.Max(1f, viewport.width * 0.9f);
				if (verticalScroller.slider.pageSize <= 0f) verticalScroller.slider.pageSize = Math.Max(1f, viewport.height * 0.9f);
				if (horizontalScroller.value > maxX) horizontalScroller.value = maxX;
				if (verticalScroller.value > maxY) verticalScroller.value = maxY;
			}
			finally
			{
				ownChange = false;
			}

			if (gliding)
			{
				glideTarget = ClampOffset(glideTarget);
			}
		}

		private void UpdateContentViewTransform()
		{
			Vector2 offset = scrollOffset;
			m_ContentContainer.style.translate = new Translate(-(float)Math.Round(offset.X), -(float)Math.Round(offset.Y));
		}

		private void OnWheel(WheelEvent evt)
		{
			bool vertical = m_Mode != ScrollViewMode.Horizontal && verticalScroller.highValue > 0f;
			bool horizontal = m_Mode != ScrollViewMode.Vertical && horizontalScroller.highValue > 0f;
			if (!vertical && !horizontal)
			{
				return;
			}

			// A notch during a glide adds to where it goes.
			Vector2 before = m_SmoothScrolling ? targetScrollOffset : scrollOffset;
			Vector2 after = before;
			// Shift turns the wheel's vertical amount sideways where the view scrolls that way; the horizontal amount (a tilted
			// wheel, two fingers on a touchpad) is always the horizontal offset's.
			bool sideways = horizontal && evt.shiftKey;
			if (vertical && !sideways)
			{
				after.Y += evt.delta.Y * mouseWheelScrollSize;
			}

			if (horizontal)
			{
				after.X += (sideways ? evt.delta.X + evt.delta.Y : evt.delta.X) * mouseWheelScrollSize;
			}

			after = ClampOffset(after);
			if (after == before)
			{
				// At the end already: the wheel is for whatever is under the view.
				return;
			}

			ScrollToOffset(after);
			evt.StopPropagation();
		}

		#endregion
	}
}

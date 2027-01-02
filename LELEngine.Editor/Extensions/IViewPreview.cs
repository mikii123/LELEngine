using LELEngine.Rendering;

namespace LELEngine.Editor
{
	/// <summary>
	///     An enabled [ExecuteAlways] component in an Editor folder may temporarily change values for
	///     the Scene and Game views. Both calls run on the main thread around one edit-mode render.
	///     Restore the original values in EndViewPreview, even if BeginViewPreview only partially ran.
	///     Do not change the hierarchy or component lists. Use Application.RequestRepaint when the
	///     preview changes. No calls are made while the view is idle or in play mode.
	/// </summary>
	public interface IViewPreview
	{
		void BeginViewPreview(RenderSettings settings);
		void EndViewPreview(RenderSettings settings);
	}
}

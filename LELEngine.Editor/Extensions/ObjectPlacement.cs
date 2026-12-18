using LELEngine.Mathematics;

namespace LELEngine.Editor
{
	/// <summary>
	///     Where the editor puts a new object, decided by an editor script (a game's own plane, a grid). Asked for every
	///     object that appears where the Scene view looks: a prefab or model dragged into the Scene view (along the
	///     mouse's ray, while it is dragged and where it is dropped), the GameObject menu's objects and files dropped into the
	///     Hierarchy (along the ray through the Scene view's middle). Not for objects made under a parent (they keep their
	///     place in it) nor for copies (they keep the original's). A class deriving from it in the project's editor scripts
	///     (a public constructor without parameters) is made every time the scripts load; the first that places the object
	///     decides.
	/// </summary>
	public abstract class ObjectPlacement
	{
		/// <summary>
		///     Where the object goes. <paramref name="position" /> comes in as the editor's own choice (the surface the ray
		///     hits, else where it meets the ground plane y = 0, else a point in front of the camera); return true to keep the
		///     value set here, false to leave it to the next placement or the editor.
		/// </summary>
		/// <param name="origin">Where the ray starts (on the camera's near plane).</param>
		/// <param name="direction">The ray's direction, normalized.</param>
		public abstract bool Place(Vector3 origin, Vector3 direction, ref Vector3 position);
	}
}

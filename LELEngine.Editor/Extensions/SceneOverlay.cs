namespace LELEngine.Editor
{
	/// <summary>
	///     An overlay of the scene's state in the Scene view, drawn by an editor script whatever is selected (Unity's
	///     <c>SceneView.duringSceneGui</c>): for what the scene is rather than what an object holds, as the navmesh's
	///     overlay. A class deriving from it in the project's editor scripts (a public constructor without parameters) is
	///     made every time the scripts load and asked every frame the Scene view renders; <see cref="OnSceneGUI" /> queues
	///     world-space lines through <see cref="Rendering.DebugDraw" />. Not for a component's gizmo: that is the selected
	///     object's custom editor's (<see cref="Editor.OnSceneGUI" />, only while it is expanded in the inspector).
	/// </summary>
	public abstract class SceneOverlay
	{
		/// <summary>Queues what the overlay shows of <paramref name="scene" /> (the scene the view shows) for this frame.</summary>
		public abstract void OnSceneGUI(Scene scene);
	}
}

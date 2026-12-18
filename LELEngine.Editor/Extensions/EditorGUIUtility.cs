namespace LELEngine.Editor
{
	/// <summary>Unity's EditorGUIUtility for editor scripts: showing where an object is.</summary>
	public static class EditorGUIUtility
	{
		#region PublicMethods

		/// <summary>
		///     Shows where an object is without selecting it, as a click on an object field does: a GameObject of the open
		///     scene (or a component's) flashes in the hierarchy; an asset, or an asset's path ("Folder/File.ext"), in the
		///     Project panel, its folder opened and its row scrolled into view. Selecting it is apart
		///     (<see cref="Selection.activeAssetPath" />, <see cref="Selection.activeGameObject" />).
		/// </summary>
		public static void PingObject(object target)
		{
			if (target != null)
			{
				EditorApplication.Instance?.Ping(target);
			}
		}

		#endregion
	}
}

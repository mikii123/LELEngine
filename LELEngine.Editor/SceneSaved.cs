using System;
using System.Linq;
using System.Reflection;

namespace LELEngine.Editor
{
	/// <summary>
	///     A hook of the project's editor scripts run after the editor saved a scene to its file (Unity's
	///     EditorSceneManager.sceneSaved): every class of the editor scripts (Game.Editor.dll) that implements it is made (a
	///     constructor without parameters) and called on the main thread, the scene still open and its file written. What
	///     it writes (assets made from the scene's contents) is its own; an exception it throws is logged and the save
	///     stands.
	/// </summary>
	public interface ISceneSaved
	{
		void OnSceneSaved(Scene scene, string assetPath);
	}

	internal static class SceneSavedHooks
	{
		/// <summary>Calls every <see cref="ISceneSaved" /> of <paramref name="editorScripts" /> (null: none) for the scene just saved.</summary>
		public static void Run(Assembly editorScripts, Scene scene, string assetPath)
		{
			if (editorScripts == null)
			{
				return;
			}

			Type[] types;
			try
			{
				types = editorScripts.GetTypes();
			}
			catch (ReflectionTypeLoadException e)
			{
				types = e.Types.Where(t => t != null).ToArray();
			}

			foreach (Type type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
			{
				if (!typeof(ISceneSaved).IsAssignableFrom(type) || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
				{
					continue;
				}

				try
				{
					((ISceneSaved)Activator.CreateInstance(type, true)).OnSceneSaved(scene, assetPath);
				}
				catch (Exception e)
				{
					Debug.LogError($"[Editor] {type.FullName}, after {assetPath} was saved: {(e.InnerException ?? e).Message}");
					Debug.LogException(e.InnerException ?? e);
				}
			}
		}
	}
}

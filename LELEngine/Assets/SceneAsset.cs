using System;
using System.Collections.Generic;
using LELEngine.Serialization;

namespace LELEngine
{
	/// <summary>
	///     A scene file (.scene) as an asset: what a field holds to name a scene, as Unity's SceneAsset. It is referenced like
	///     any asset, by its GUID (a renamed or moved scene is still found), drawn as an asset field that takes a scene
	///     dragged from the Project panel or picked, and set by the automation by its path. It holds the scene's path only:
	///     nothing of the scene is read. Load the scene by <see cref="AssetPath" /> (<see cref="SceneManager.LoadScene" />,
	///     <see cref="SceneManager.LoadSceneAsync" />).
	/// </summary>
	public sealed class SceneAsset : IAsset
	{
		#region PrivateFields

		private static readonly Dictionary<string, SceneAsset> cache = new Dictionary<string, SceneAsset>(StringComparer.OrdinalIgnoreCase);

		#endregion

		#region Constructors

		private SceneAsset(string assetPath)
		{
			AssetPath = assetPath;
		}

		#endregion

		#region PublicProperties

		/// <summary>The scene's path relative to the assets' root ("Scenes/Level.scene"), as the build's scenes name it.</summary>
		public string AssetPath { get; }

		public string SubAssetName => null;

		/// <summary>The scene's file name without its extension.</summary>
		public string Name => System.IO.Path.GetFileNameWithoutExtension(AssetPath ?? "");

		#endregion

		#region PublicMethods

		/// <summary>The scene file at a root-relative path (the same object for the same path); null for no path.</summary>
		public static SceneAsset Load(string assetPath)
		{
			if (string.IsNullOrEmpty(assetPath))
			{
				return null;
			}

			string path = assetPath.Replace('\\', '/');
			lock (cache)
			{
				if (!cache.TryGetValue(path, out SceneAsset scene))
				{
					scene = new SceneAsset(path);
					cache[path] = scene;
				}

				return scene;
			}
		}

		/// <summary>True for a path of a scene file.</summary>
		public static bool IsScenePath(string assetPath) => assetPath != null && assetPath.EndsWith(SceneSerializer.Extension, StringComparison.OrdinalIgnoreCase);

		public override string ToString() => AssetPath ?? "(no scene)";

		#endregion
	}
}

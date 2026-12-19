using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LELEngine.Serialization;

namespace LELEngine.Editor
{
	/// <summary>
	///     A step of the project's editor scripts run before every game build (Unity's IPreprocessBuildWithReport). Every
	///     class of the editor scripts (Game.Editor.dll) that implements it is made (it needs a constructor without
	///     parameters) and called on the editor's main thread before the build begins, by <see cref="CallbackOrder" />,
	///     then by the class's name. It can ship a changed copy of a ScriptableObject asset in place of the asset's file
	///     (<see cref="BuildPreprocess.Edit{T}" />): the project's own asset stays as it is, in the editor and on disk. An
	///     exception it throws fails the build before anything is written.
	/// </summary>
	public interface IPreprocessBuild
	{
		/// <summary>Steps with a lower order run first.</summary>
		int CallbackOrder => 0;

		void OnPreprocessBuild(BuildPreprocess build);
	}

	/// <summary>What a build's <see cref="IPreprocessBuild" /> steps see of it, and the copies of assets they change for it.</summary>
	public sealed class BuildPreprocess
	{
		#region PrivateFields

		private readonly Dictionary<string, ScriptableObject> copies = new Dictionary<string, ScriptableObject>(StringComparer.OrdinalIgnoreCase);
		private readonly Action<string> log;

		#endregion

		#region Constructors

		internal BuildPreprocess(IReadOnlyList<string> scenes, bool release, Action<string> log)
		{
			Scenes = scenes;
			Release = release;
			this.log = log ?? (_ => { });
		}

		#endregion

		#region PublicFields

		/// <summary>The scenes the build ships (the start scene first), as paths under Assets.</summary>
		public IReadOnlyList<string> Scenes { get; }

		/// <summary>A Release build (else Debug).</summary>
		public bool Release { get; }

		/// <summary>The assets a step changed for this build, by path (so far).</summary>
		public IReadOnlyCollection<string> EditedAssets => copies.Keys;

		#endregion

		#region PublicMethods

		/// <summary>Writes a line into the build's log.</summary>
		public void Log(string line) => log(line);

		/// <summary>
		///     The copy of <paramref name="asset" /> this build ships in place of its file: change the copy, and the build
		///     carries the change; the project's asset stays as it is. Every step asking for the same asset gets the same
		///     copy (their changes add up). Only an asset the build ships anyway is written (the scenes, everything in
		///     Resources folders and what those use); references a change adds are not followed.
		/// </summary>
		public T Edit<T>(T asset)
			where T : ScriptableObject
		{
			if (asset is null)
			{
				throw new ArgumentNullException(nameof(asset));
			}

			string path = asset.AssetPath ?? throw new ArgumentException($"'{asset.name}' is not an asset: only an asset's file can be shipped changed.", nameof(asset));
			if (copies.TryGetValue(path, out ScriptableObject copy))
			{
				return (T)copy;
			}

			T made = ScriptableObject.Instantiate(asset);
			made.name = asset.name;
			copies[path] = made;
			return made;
		}

		#endregion

		#region InternalMethods

		/// <summary>
		///     Runs the steps of <paramref name="editorScripts" /> (null: none) for a build of <paramref name="settings" />
		///     and puts the documents of the copies they changed into <see cref="BuildSettings.EditedDocuments" />. False
		///     (with the error in the log) when a step failed: nothing should be built then.
		/// </summary>
		internal static bool Run(Assembly editorScripts, BuildSettings settings, Action<string> log)
		{
			settings.EditedDocuments = null;
			List<IPreprocessBuild> steps = Steps(editorScripts, log, out bool found);
			if (!found)
			{
				return false;
			}

			if (steps.Count == 0)
			{
				return true;
			}

			var scenes = new List<string>(settings.Scenes);
			if (!string.IsNullOrEmpty(settings.StartScene))
			{
				scenes.Remove(settings.StartScene);
				scenes.Insert(0, settings.StartScene);
			}

			// The assets the steps look at come without their images' texels, as in the build itself (GameBuilder.Build).
			using IDisposable images = TextureImportBatch.BeginOnDemand();
			var build = new BuildPreprocess(scenes, settings.Release, log);
			foreach (IPreprocessBuild step in steps)
			{
				try
				{
					log("Preprocess: " + step.GetType().FullName);
					step.OnPreprocessBuild(build);
				}
				catch (Exception e)
				{
					log("Error: the build step " + step.GetType().FullName + " failed (" + (e.InnerException ?? e).Message + "); nothing was built.");
					Debug.LogException(e);
					return false;
				}
			}

			var documents = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
			foreach (KeyValuePair<string, ScriptableObject> copy in build.copies)
			{
				documents[copy.Key] = Documents.WriteObject(copy.Value, DocumentFormat.Json);
				ScriptableObject.Destroy(copy.Value);
			}

			settings.EditedDocuments = documents;
			if (documents.Count > 0)
			{
				log($"Preprocess: {documents.Count} asset{(documents.Count == 1 ? "" : "s")} shipped changed ({string.Join(", ", documents.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))}).");
			}

			return true;
		}

		#endregion

		#region PrivateMethods

		// The steps of the editor scripts, in their order; found is false when one could not be made (the build fails).
		private static List<IPreprocessBuild> Steps(Assembly editorScripts, Action<string> log, out bool found)
		{
			found = true;
			var steps = new List<IPreprocessBuild>();
			if (editorScripts == null)
			{
				return steps;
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

			foreach (Type type in types)
			{
				if (!typeof(IPreprocessBuild).IsAssignableFrom(type) || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
				{
					continue;
				}

				try
				{
					steps.Add((IPreprocessBuild)Activator.CreateInstance(type, true));
				}
				catch (Exception e)
				{
					log("Error: the build step " + type.FullName + " could not be made (" + (e.InnerException ?? e).Message + "): it needs a constructor without parameters; nothing was built.");
					found = false;
				}
			}

			steps.Sort((a, b) =>
			{
				int byOrder = a.CallbackOrder.CompareTo(b.CallbackOrder);
				return byOrder != 0 ? byOrder : string.CompareOrdinal(a.GetType().FullName, b.GetType().FullName);
			});
			return steps;
		}

		#endregion
	}
}

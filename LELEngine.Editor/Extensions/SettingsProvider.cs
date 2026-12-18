using System;
using System.Collections.Generic;

namespace LELEngine.Editor
{
	/// <summary>Where a <see cref="SettingsProvider" /> is listed (Unity's): the Preferences window (the user's, every project).</summary>
	[Flags]
	public enum SettingsScope
	{
		/// <summary>Edit > Preferences..., below the editor's own sections.</summary>
		User = 1,

		/// <summary>Project Settings in Unity; not listed by this editor yet.</summary>
		Project = 2
	}

	/// <summary>
	///     A section of the editor's settings drawn by an editor script (Unity's <c>SettingsProvider</c>): a static method of
	///     the project's editor scripts marked <see cref="SettingsProviderAttribute" /> makes it each time the scripts load.
	///     A provider of <see cref="SettingsScope.User" /> is listed in Edit > Preferences... below the editor's own sections,
	///     after a line, by <see cref="label" />; its <see cref="guiHandler" /> (or an override of <see cref="OnGUI" />) draws
	///     it with <see cref="EditorGUILayout" />, and keeps its values with <see cref="EditorPrefs" />.
	/// </summary>
	/// <example>
	///     <code>
	/// [SettingsProvider]
	/// public static SettingsProvider Create() => new SettingsProvider("Preferences/My Game", SettingsScope.User)
	/// {
	///     guiHandler = _ => EditorPrefs.SetBool("MyGame/Grid", EditorGUILayout.Toggle("Grid", EditorPrefs.GetBool("MyGame/Grid")))
	/// };
	/// </code>
	/// </example>
	public class SettingsProvider
	{
		private string labelText;

		/// <param name="path">"Preferences/Name": where it is listed (its last part is the label unless one is given).</param>
		public SettingsProvider(string path, SettingsScope scopes, IEnumerable<string> keywords = null)
		{
			settingsPath = path ?? "";
			scope = scopes;
			this.keywords = keywords != null ? new HashSet<string>(keywords, StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>"Preferences/Name": its place in the list.</summary>
		public string settingsPath { get; }

		public SettingsScope scope { get; }

		/// <summary>The name listed (the path's last part when not set).</summary>
		public string label
		{
			get
			{
				if (!string.IsNullOrEmpty(labelText))
				{
					return labelText;
				}

				int slash = settingsPath.LastIndexOf('/');
				return slash >= 0 ? settingsPath.Substring(slash + 1) : settingsPath;
			}
			set => labelText = value;
		}

		/// <summary>Words a search of the settings finds it by.</summary>
		public HashSet<string> keywords { get; set; }

		/// <summary>Draws the section (its argument: the search's text, empty).</summary>
		public Action<string> guiHandler { get; set; }

		/// <summary>The section is shown (chosen in the list); its argument: the search's text, empty.</summary>
		public Action<string> activateHandler { get; set; }

		/// <summary>Another section is chosen, the window closes or the scripts reload.</summary>
		public Action deactivateHandler { get; set; }

		public virtual void OnGUI(string searchContext)
		{
			guiHandler?.Invoke(searchContext);
		}

		public virtual void OnActivate(string searchContext)
		{
			activateHandler?.Invoke(searchContext);
		}

		public virtual void OnDeactivate()
		{
			deactivateHandler?.Invoke();
		}

		/// <summary>Draws the window again (it is drawn every frame: nothing to do).</summary>
		public void Repaint()
		{ }
	}

	/// <summary>Marks a static method without parameters that returns a <see cref="SettingsProvider" /> (null: none).</summary>
	[AttributeUsage(AttributeTargets.Method)]
	public sealed class SettingsProviderAttribute : Attribute
	{ }
}

using System.Globalization;

namespace LELEngine.Editor
{
	/// <summary>
	///     Values an editor script keeps for the user, the same for every project (Unity's <c>EditorPrefs</c>): what its
	///     own section of the Preferences window sets (<see cref="SettingsProvider" />), a window's choices. Kept with the
	///     editor's preferences (preferences.json in the editor's data folder, saved a moment after a change); an automated
	///     run keeps them in memory only. Keys are the scripts' own: a prefix of the project's name keeps them apart from
	///     another project's.
	/// </summary>
	public static class EditorPrefs
	{
		public static bool HasKey(string key)
		{
			return key != null && EditorPreferences.Current.Prefs.ContainsKey(key);
		}

		public static void DeleteKey(string key)
		{
			if (key != null && EditorPreferences.Current.Prefs.Remove(key))
			{
				EditorPreferences.MarkChanged();
			}
		}

		/// <summary>Deletes every value the editor scripts kept (the editor's own preferences stay).</summary>
		public static void DeleteAll()
		{
			if (EditorPreferences.Current.Prefs.Count > 0)
			{
				EditorPreferences.Current.Prefs.Clear();
				EditorPreferences.MarkChanged();
			}
		}

		public static bool GetBool(string key, bool defaultValue = false)
		{
			return Get(key) is string text && bool.TryParse(text, out bool value) ? value : defaultValue;
		}

		public static void SetBool(string key, bool value)
		{
			Set(key, value ? "true" : "false");
		}

		public static int GetInt(string key, int defaultValue = 0)
		{
			return Get(key) is string text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : defaultValue;
		}

		public static void SetInt(string key, int value)
		{
			Set(key, value.ToString(CultureInfo.InvariantCulture));
		}

		public static float GetFloat(string key, float defaultValue = 0f)
		{
			return Get(key) is string text && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : defaultValue;
		}

		public static void SetFloat(string key, float value)
		{
			Set(key, value.ToString("R", CultureInfo.InvariantCulture));
		}

		public static string GetString(string key, string defaultValue = "")
		{
			return Get(key) ?? defaultValue;
		}

		public static void SetString(string key, string value)
		{
			Set(key, value ?? "");
		}

		private static string Get(string key)
		{
			return key != null && EditorPreferences.Current.Prefs.TryGetValue(key, out string value) ? value : null;
		}

		private static void Set(string key, string value)
		{
			if (key == null)
			{
				return;
			}

			if (EditorPreferences.Current.Prefs.TryGetValue(key, out string old) && old == value)
			{
				return;
			}

			EditorPreferences.Current.Prefs[key] = value;
			EditorPreferences.MarkChanged();
		}
	}
}

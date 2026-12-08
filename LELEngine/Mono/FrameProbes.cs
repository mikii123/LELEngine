using LELEngine.Mathematics;

namespace LELEngine
{
	/// <summary>
	///     Values a game reports for the frame being recorded (the editor's play session recording writes them into the
	///     frame's row): what the engine cannot know is worth looking at when something goes wrong, e.g. where the player's
	///     object is drawn and where its body is. Off unless something records (<see cref="Recording" />): a game calls
	///     <see cref="Set(string, float)" /> every frame and it returns at once, so a built game pays nothing for it.
	///     <para>
	///         A name is a constant string (it is kept, not copied): letters, digits, dots and underscores. A name set twice
	///         in a frame keeps the last value. Main thread.
	///     </para>
	/// </summary>
	public static class FrameProbes
	{
		#region PublicFields

		/// <summary>The most values a frame keeps (more are dropped).</summary>
		public const int Capacity = 32;

		/// <summary>Something records the values now; false in a built game and in the editor outside a recording.</summary>
		public static bool Recording { get; internal set; }

		/// <summary>Values set in the frame so far.</summary>
		public static int Count => count;

		#endregion

		#region PrivateFields

		private static readonly string[] names = new string[Capacity];
		private static readonly Vector4[] values = new Vector4[Capacity];
		private static readonly byte[] dimensions = new byte[Capacity];
		private static int count;

		#endregion

		#region PublicMethods

		public static void Set(string name, float value)
		{
			if (Recording)
			{
				Put(name, new Vector4(value, 0f, 0f, 0f), 1);
			}
		}

		public static void Set(string name, Vector2 value)
		{
			if (Recording)
			{
				Put(name, new Vector4(value.X, value.Y, 0f, 0f), 2);
			}
		}

		public static void Set(string name, Vector3 value)
		{
			if (Recording)
			{
				Put(name, new Vector4(value.X, value.Y, value.Z, 0f), 3);
			}
		}

		#endregion

		#region InternalMethods

		/// <summary>The <paramref name="index" />th value of the frame (0 .. <see cref="Count" /> - 1) and how many of its components count.</summary>
		internal static string Get(int index, out Vector4 value, out int components)
		{
			value = values[index];
			components = dimensions[index];
			return names[index];
		}

		/// <summary>The frame's values were taken (or the recording ended): the next frame starts empty.</summary>
		internal static void Clear()
		{
			for (int i = 0; i < count; i++)
			{
				names[i] = null;
			}

			count = 0;
		}

		#endregion

		#region PrivateMethods

		private static void Put(string name, Vector4 value, byte components)
		{
			if (name == null)
			{
				return;
			}

			for (int i = 0; i < count; i++)
			{
				if (ReferenceEquals(names[i], name) || names[i] == name)
				{
					values[i] = value;
					dimensions[i] = components;
					return;
				}
			}

			if (count < Capacity)
			{
				names[count] = name;
				values[count] = value;
				dimensions[count] = components;
				count++;
			}
		}

		#endregion
	}
}

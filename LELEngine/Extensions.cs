using System;
using System.Collections.Generic;
using System.Linq;
using LELEngine.Mathematics;

namespace LELEngine
{
	internal static class Extensions
	{
		#region PublicMethods

		public static Quaternion QuaternionFromEulerAngles(this Quaternion q, float yaw, float pitch, float roll)
		{
			// Heading = Yaw
			// Attitude = Pitch
			// Bank = Roll

			yaw *= 0.5f;
			pitch *= 0.5f;
			roll *= 0.5f;

			// Assuming the angles are in radians.
			float c1 = (float)Math.Cos(yaw);
			float s1 = (float)Math.Sin(yaw);
			float c2 = (float)Math.Cos(pitch);
			float s2 = (float)Math.Sin(pitch);
			float c3 = (float)Math.Cos(roll);
			float s3 = (float)Math.Sin(roll);
			float c1c2 = c1 * c2;
			float s1s2 = s1 * s2;

			q.W = c1c2 * c3 - s1s2 * s3;
			q.X = c1c2 * s3 + s1s2 * c3;
			q.Y = s1 * c2 * c3 + c1 * s2 * s3;
			q.Z = c1 * s2 * c3 - s1 * c2 * s3;

			return q;
		}

		/// <summary>
		///     Parses a float written with either '.' or ',' as decimal separator, independent of the OS culture.
		/// </summary>
		public static float ParseFloat(string text)
		{
			return float.Parse(text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
		}

		public static string[] SplitAndReduceDup(this string input, char reduceChar)
		{
			var end = new List<string>();
			string temp = "";
			foreach (char ob in input)
			{
				if (ob == reduceChar)
				{
					if (temp.Count() != 0)
					{
						end.Add(temp);
						temp = "";
					}
				}
				else
				{
					temp += ob;
				}
			}

			if (end.Count == 0)
			{
				end.Add(" ");
			}
			return end.ToArray();
		}

		#endregion
	}
}

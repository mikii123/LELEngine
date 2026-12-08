using System;
using LELEngine.Mathematics;
using LELEngine.Shaders;

namespace LELEngine.Rendering
{
	/// <summary>
	///     The uniforms of Engine/DepthReadBack.glsl for a view: what reads its points back from the depth buffer relative
	///     to the camera (the traced shadows and reflections, the screen probes). The inverse of the view without its
	///     translation times the projection, computed in double precision (a float inverse of a projection with near 0.05
	///     and far 100000 is off by more than the depth's own error), the camera's position and forward, and the
	///     projection's near plane and near / far from its z column (OpenGL's -(f + n) / (f - n) and -2fn / (f - n), read in
	///     double). The inverse of the whole view-projection read the points at the scene's coordinates, where they moved by
	///     up to a unit with every step of the camera thousands of units off the origin. Graphics thread only.
	/// </summary>
	internal static class DepthReadBack
	{
		#region PrivateFields

		// The last view's inverse: the screen probes' passes set it several times a frame.
		private static Matrix4 lastView;
		private static Matrix4 lastProjection;
		private static Matrix4 lastInverse = Matrix4.Identity;

		#endregion

		#region PublicMethods

		/// <summary>Sets Engine/DepthReadBack.glsl's uniforms of the view of <paramref name="context" /> on the program in use.</summary>
		public static void SetUniforms(ShaderProgram program, RenderContext context)
		{
			if (context.View != lastView || context.Projection != lastProjection)
			{
				lastView = context.View;
				lastProjection = context.Projection;
				Matrix4 rotation = context.View;
				rotation.Row3 = new Vector4(0f, 0f, 0f, 1f);
				lastInverse = InvertPrecise(rotation * context.Projection);
			}

			double m33 = context.Projection.Row2.Z;
			double m43 = context.Projection.Row3.Z;
			program.SetMatrix4("lelReadBackInverse", lastInverse);
			program.SetVector3("lelReadBackCamera", context.CameraPosition);
			program.SetVector3("lelReadBackForward", context.CameraForward);
			program.SetVector2("lelReadBackDepth", new Vector2((float)(m43 / (m33 - 1.0)), (float)((m33 + 1.0) / (m33 - 1.0))));
		}

		#endregion

		#region PrivateMethods

		/// <summary>A matrix's inverse computed in double precision (Gauss-Jordan with partial pivoting), rounded to floats.</summary>
		private static Matrix4 InvertPrecise(Matrix4 matrix)
		{
			Span<double> a = stackalloc double[32];
			for (int r = 0; r < 4; r++)
			{
				for (int c = 0; c < 4; c++)
				{
					a[r * 8 + c] = matrix[r, c];
					a[r * 8 + 4 + c] = r == c ? 1.0 : 0.0;
				}
			}

			for (int c = 0; c < 4; c++)
			{
				int pivot = c;
				for (int r = c + 1; r < 4; r++)
				{
					if (Math.Abs(a[r * 8 + c]) > Math.Abs(a[pivot * 8 + c]))
					{
						pivot = r;
					}
				}

				if (pivot != c)
				{
					for (int k = 0; k < 8; k++)
					{
						(a[c * 8 + k], a[pivot * 8 + k]) = (a[pivot * 8 + k], a[c * 8 + k]);
					}
				}

				double scale = 1.0 / a[c * 8 + c];
				for (int k = 0; k < 8; k++)
				{
					a[c * 8 + k] *= scale;
				}

				for (int r = 0; r < 4; r++)
				{
					double factor = a[r * 8 + c];
					if (r == c || factor == 0.0)
					{
						continue;
					}

					for (int k = 0; k < 8; k++)
					{
						a[r * 8 + k] -= factor * a[c * 8 + k];
					}
				}
			}

			Matrix4 inverse = default;
			for (int r = 0; r < 4; r++)
			{
				for (int c = 0; c < 4; c++)
				{
					inverse[r, c] = (float)a[r * 8 + 4 + c];
				}
			}

			return inverse;
		}

		#endregion
	}
}

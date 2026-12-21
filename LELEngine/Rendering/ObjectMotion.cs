using System;
using LELEngine.Mathematics;

namespace LELEngine.Rendering
{
	/// <summary>
	///     Last frame's world matrix of every renderer a frame draws: the geometry prepass writes each surface point's
	///     world-space motion from it (the motion vectors the GI's temporal filters reproject with). One per
	///     <see cref="Renderer" />, so several views of the same scene (editor viewports) each see their own previous
	///     frame. A renderer seen for the first time, or again after a frame without it, has not moved.
	///     The record is kept in the renderer (<see cref="MeshRenderer" />, a place per view that draws it), not in a table:
	///     a frame of thousands of renderers looked each up twice. Different renderers can be asked about on different
	///     threads at once (the GPU scene gathers them on all cores); one renderer on one thread at a time.
	/// </summary>
	public sealed class ObjectMotion
	{
		#region PrivateFields

		// Frames counted by BeginFrame: a record of frame - 1 is last frame's. Starts past the records' 0 (none).
		private int frame = 2;

		// The view is gone (Release): its places in the renderers are free for other views.
		private bool released;

		#endregion

		#region PublicMethods

		/// <summary>Starts a frame: the matrices recorded during the last one become the previous ones.</summary>
		public void BeginFrame()
		{
			frame++;
		}

		/// <summary>The renderer's world matrix in the previous frame (its current one when it was not drawn then); records the current one.</summary>
		public Matrix4 GetPrevious(MeshRenderer renderer, Matrix4 model)
		{
			ref Record record = ref RecordOf(renderer);
			if (record.Frame == frame)
			{
				// Asked again in the same frame: the previous one stays, the latest matrix is the one recorded.
				record.Current = model;
				return record.Previous;
			}

			Matrix4 previous = record.Frame == frame - 1 ? record.Current : model;
			record.Owner = this;
			record.Frame = frame;
			record.Current = model;
			record.Previous = previous;
			return previous;
		}

		/// <summary>Forgets every renderer (the scene was replaced): nothing recorded until now counts as last frame's.</summary>
		public void Clear()
		{
			frame += 2;
		}

		/// <summary>The view is gone: the renderers' places it had are given to other views.</summary>
		public void Release()
		{
			released = true;
		}

		#endregion

		#region PrivateMethods

		// The renderer's record for this view: its own, else a free place (no view's, or a released view's), else a new one.
		private ref Record RecordOf(MeshRenderer renderer)
		{
			ref Record first = ref renderer.motionRecord;
			if (first.Owner == this)
			{
				return ref first;
			}

			Record[] more = renderer.motionRecords;
			if (more != null)
			{
				for (int i = 0; i < more.Length; i++)
				{
					if (more[i].Owner == this)
					{
						return ref more[i];
					}
				}
			}

			if (first.Owner == null || first.Owner.released)
			{
				first = default;
				return ref first;
			}

			if (more != null)
			{
				for (int i = 0; i < more.Length; i++)
				{
					if (more[i].Owner == null || more[i].Owner.released)
					{
						more[i] = default;
						return ref more[i];
					}
				}
			}

			int length = more?.Length ?? 0;
			Array.Resize(ref renderer.motionRecords, length + 1);
			return ref renderer.motionRecords[length];
		}

		#endregion

		#region NestedTypes

		/// <summary>One view's record in a renderer: the frame it was made in, the matrix then and the one before.</summary>
		internal struct Record
		{
			public ObjectMotion Owner;
			public int Frame;
			public Matrix4 Current;
			public Matrix4 Previous;
		}

		#endregion
	}
}

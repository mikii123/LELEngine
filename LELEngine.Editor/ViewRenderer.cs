using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using LELEngine.Rendering;

namespace LELEngine.Editor
{
	/// <summary>
	///     A renderer drawing into a texture shown by an editor panel (scene view, game view). Each view has its
	///     own renderer, so its GI histories (temporal accumulation, caches) follow its own camera.
	/// </summary>
	internal sealed class ViewRenderer : IDisposable
	{
		#region PublicFields

		public Renderer Renderer { get; }
		public int Width => output.Width;
		public int Height => output.Height;

		/// <summary>Texture of the last rendered frame (bottom-up, tonemapped).</summary>
		public Graphics.GpuTexture Texture => output.ColorAttachments[0].Gpu;

		#endregion

		#region PrivateFields

		private readonly Framebuffer output;
		private readonly List<IViewPreview> previews = new();

		// Scene replaces its active list on a rebuild. Discover previews once per list, without
		// retaining old scenes or scanning every component on each camera movement.
		private static readonly ConditionalWeakTable<IReadOnlyList<Behaviour>, IViewPreview[]> PreviewIndex = new();

		#endregion

		#region Constructors

		public ViewRenderer(int width, int height)
		{
			width = Math.Max(16, width);
			height = Math.Max(16, height);
			Renderer = new Renderer(width, height);
			Renderer.AddDefaultPasses();
			output = new Framebuffer(width, height);
			output.AddColorAttachment(RenderTextureFormat.RGBA8);
			output.Validate();
			Renderer.OutputTarget = output;
		}

		#endregion

		#region PublicMethods

		public void EnsureSize(int width, int height)
		{
			width = Math.Max(16, width);
			height = Math.Max(16, height);
			if (width == output.Width && height == output.Height)
			{
				return;
			}

			output.Resize(width, height);
			Renderer.Resize(width, height);
		}

		public void Render(Camera camera, Scene scene)
		{
			if (scene == null)
			{
				Renderer.RenderFrame(null, Array.Empty<MeshRenderer>(), Array.Empty<Behaviour>(), RenderQueue.PerShader);
				return;
			}

			Draw(camera, scene.Renderers, scene.ActiveBehaviours, scene);
		}

		/// <summary>Every loaded scene from <paramref name="camera" /> (the game view: play mode may load several).</summary>
		public void RenderLoadedScenes(Camera camera)
		{
			SceneManager.GetRenderLists(out IReadOnlyList<MeshRenderer> renderers, out IReadOnlyList<Behaviour> behaviours);
			Draw(camera, renderers, behaviours, null);
		}

		public void Dispose()
		{
			Renderer.Dispose();
			output.Delete();
		}

		#endregion

		#region PrivateMethods

		private void BeginPreviews(Scene scene)
		{
			if (scene.IsPlaying) return;
			foreach (IViewPreview preview in PreviewIndex.GetValue(scene.ActiveBehaviours, static list => list.OfType<IViewPreview>().ToArray()))
			{
				previews.Add(preview);
				try { preview.BeginViewPreview(Renderer.Settings); }
				catch (Exception e) { Debug.LogException(e, preview); }
			}
		}

		// Keep overrides inside the draw. Scene saves, prefab diffs, undo and play snapshots
		// outside it always see the original state, even with a preview left on.
		private void Draw(Camera camera, IReadOnlyList<MeshRenderer> renderers, IReadOnlyList<Behaviour> behaviours, Scene single)
		{
			int start = previews.Count;
			try
			{
				if (SceneManager.Lifecycle == SceneLifecycle.Edit)
				{
					if (single != null)
					{
						BeginPreviews(single);
					}
					else
					{
						for (int i = 0; i < SceneManager.LoadedScenes.Count; i++) BeginPreviews(SceneManager.LoadedScenes[i]);
					}
				}

				Renderer.RenderFrame(camera, renderers, behaviours, RenderQueue.PerShader);
			}
			finally
			{
				while (previews.Count > start)
				{
					IViewPreview preview = previews[^1];
					previews.RemoveAt(previews.Count - 1);
					try { preview.EndViewPreview(Renderer.Settings); }
					catch (Exception e) { Debug.LogException(e, preview); }
				}
			}
		}

		#endregion
	}
}

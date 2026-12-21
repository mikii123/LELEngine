using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace LELEngine.Rendering
{
	/// <summary>
	///     A frame's list of behaviours (<see cref="RenderContext.Behaviours" />) sorted once by what the per-frame passes look
	///     for in it: the trail renderers, the custom renderers, the UI documents, the components whose class has a
	///     PostRender and the cameras (those drawing into textures). The passes went over every behaviour of the list each frame for these few (a scene of thousands of
	///     renderers spent milliseconds a frame on it). Worked out again when any scene's lists were rebuilt or the loaded
	///     scenes changed (<see cref="Scene.ListsGeneration" />), or the list's length is not what it was. Main thread.
	/// </summary>
	internal sealed class BehaviourIndex
	{
		public readonly List<TrailRenderer> Trails = new List<TrailRenderer>();
		public readonly List<Behaviour> CustomRenderers = new List<Behaviour>();
		public readonly List<UIElements.UIDocument> Documents = new List<UIElements.UIDocument>();
		public readonly List<Behaviour> PostRendering = new List<Behaviour>();
		public readonly List<Camera> Cameras = new List<Camera>();

		private int generation = -1;
		private int count = -1;

		// Weakly by list, so that a scene's old lists are let go.
		private static readonly ConditionalWeakTable<IReadOnlyList<Behaviour>, BehaviourIndex> Indices = new ConditionalWeakTable<IReadOnlyList<Behaviour>, BehaviourIndex>();

		public static BehaviourIndex Of(IReadOnlyList<Behaviour> behaviours)
		{
			BehaviourIndex index = Indices.GetValue(behaviours, _ => new BehaviourIndex());
			if (index.generation != Scene.ListsGeneration || index.count != behaviours.Count)
			{
				index.Sort(behaviours);
			}

			return index;
		}

		/// <summary>
		///     Lets go of a list's index. A list that lives on (a static scratch list refilled while several scenes are
		///     loaded) keeps its index, and the index the behaviours it last sorted out, until it is used again: its owner
		///     forgets it once it holds nothing more, or the index would keep the last play mode's objects, and the
		///     scripts' old assembly behind them, past a script reload.
		/// </summary>
		public static void Forget(IReadOnlyList<Behaviour> behaviours)
		{
			if (behaviours != null)
			{
				Indices.Remove(behaviours);
			}
		}

		/// <summary>
		///     The index of a list whose maker sorts it itself (a scene's rebuild, which looks at every component anyway, on
		///     all cores): emptied and marked current for the list as it is; the caller fills it.
		/// </summary>
		public static BehaviourIndex Fresh(IReadOnlyList<Behaviour> behaviours)
		{
			BehaviourIndex index = Indices.GetValue(behaviours, _ => new BehaviourIndex());
			index.generation = Scene.ListsGeneration;
			index.count = behaviours.Count;
			index.Trails.Clear();
			index.CustomRenderers.Clear();
			index.Documents.Clear();
			index.PostRendering.Clear();
			index.Cameras.Clear();
			return index;
		}

		/// <summary>Whether the behaviour goes into one of the lists (what Sort and a maker's own sorting put where).</summary>
		public static bool Listed(Behaviour behaviour)
		{
			return behaviour is TrailRenderer || behaviour is UIElements.UIDocument || behaviour is Camera || behaviour is ICustomRenderer
			       || (behaviour.Callbacks & Behaviour.FrameCallbacks.PostRender) != 0;
		}

		/// <summary>Puts the behaviour into its lists (in the list's order: called for each in turn).</summary>
		public void Add(Behaviour behaviour)
		{
			switch (behaviour)
			{
				case TrailRenderer trail:
					Trails.Add(trail);
					break;
				case UIElements.UIDocument document:
					Documents.Add(document);
					break;
				case Camera camera:
					Cameras.Add(camera);
					break;
			}

			if (behaviour is ICustomRenderer)
			{
				CustomRenderers.Add(behaviour);
			}

			if ((behaviour.Callbacks & Behaviour.FrameCallbacks.PostRender) != 0)
			{
				PostRendering.Add(behaviour);
			}
		}

		private void Sort(IReadOnlyList<Behaviour> behaviours)
		{
			generation = Scene.ListsGeneration;
			count = behaviours.Count;
			Trails.Clear();
			CustomRenderers.Clear();
			Documents.Clear();
			PostRendering.Clear();
			Cameras.Clear();
			for (int i = 0; i < behaviours.Count; i++)
			{
				Add(behaviours[i]);
			}
		}
	}
}

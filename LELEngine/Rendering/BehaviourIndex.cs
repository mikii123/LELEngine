using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace LELEngine.Rendering
{
	/// <summary>
	///     A frame's list of behaviours (<see cref="RenderContext.Behaviours" />) sorted once by what the per-frame passes look
	///     for in it: the trail renderers, the custom renderers, the UI documents and the components whose class has a
	///     PostRender. The passes went over every behaviour of the list each frame for these few (a scene of thousands of
	///     renderers spent milliseconds a frame on it). Worked out again when any scene's lists were rebuilt or the loaded
	///     scenes changed (<see cref="Scene.ListsGeneration" />), or the list's length is not what it was. Main thread.
	/// </summary>
	internal sealed class BehaviourIndex
	{
		public readonly List<TrailRenderer> Trails = new List<TrailRenderer>();
		public readonly List<Behaviour> CustomRenderers = new List<Behaviour>();
		public readonly List<UIElements.UIDocument> Documents = new List<UIElements.UIDocument>();
		public readonly List<Behaviour> PostRendering = new List<Behaviour>();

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

		private void Sort(IReadOnlyList<Behaviour> behaviours)
		{
			generation = Scene.ListsGeneration;
			count = behaviours.Count;
			Trails.Clear();
			CustomRenderers.Clear();
			Documents.Clear();
			PostRendering.Clear();
			for (int i = 0; i < behaviours.Count; i++)
			{
				Behaviour behaviour = behaviours[i];
				switch (behaviour)
				{
					case TrailRenderer trail:
						Trails.Add(trail);
						break;
					case UIElements.UIDocument document:
						Documents.Add(document);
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
		}
	}
}

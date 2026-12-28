using System;
using System.Collections.Generic;

namespace LELEngine.UIElements
{
	/// <summary>
	///     Each property follows just the stops that name it. Missing endpoints come from the cascade.
	///     Resolve declarations (including var()) on a style change, then sample without re-running the cascade.
	/// </summary>
	internal sealed class KeyframeAnimation
	{
		private readonly Dictionary<StylePropertyId, SortedList<float, AnimValue>> tracks = new();
		private readonly StyleKeyframe[] frames;
		private readonly long startMs;
		private readonly ComputedStyle target;

		public bool AnimatesInherited { get; private set; }
		public bool Finished { get; private set; }

		public static KeyframeAnimation Resolve(KeyframeAnimation previous, StyleKeyframe[] frames, ComputedStyle target, ComputedStyle parent, long now)
		{
			if (frames == null) return null;
			if (previous?.frames == frames)
			{
				if (previous.target == target) return previous;
				// Changing a variable or a base value under the same animation keeps its clock.
				now = previous.startMs;
			}

			var animation = new KeyframeAnimation(frames, target, parent, now);
			return animation.tracks.Count > 0 ? animation : null;
		}

		private KeyframeAnimation(StyleKeyframe[] frames, ComputedStyle target, ComputedStyle parent, long startMs)
		{
			this.frames = frames;
			this.target = target;
			this.startMs = startMs;
			ComputedStyle scratch = target.Clone();
			scratch.inherited = target.inherited.Clone();
			foreach (StyleKeyframe frame in frames)
			{
				foreach (StyleDeclaration declaration in frame.Declarations)
				{
					StylePropertyId id = declaration.id;
					if (id == StylePropertyId.Custom || id == StylePropertyId.All ||
					    !StyleApplier.Apply(scratch, parent, id, declaration.name, declaration.values, declaration.usesVariables)) continue;

					StylePropertyId[] longhands = StylePropertyRegistry.GetLonghands(id);
					if (longhands.Length == 0)
					{
						AddStop(id, frame.Offset, scratch);
					}
					else
					{
						foreach (StylePropertyId property in longhands) AddStop(property, frame.Offset, scratch);
					}
				}
			}
		}

		private void AddStop(StylePropertyId id, float offset, ComputedStyle scratch)
		{
			if (StylePropertyRegistry.GetAnimationKind(id) is StyleAnimationKind.None or StyleAnimationKind.Discrete) return;
			if (!tracks.TryGetValue(id, out SortedList<float, AnimValue> stops))
			{
				AnimatesInherited |= StylePropertyRegistry.IsInherited(id);
				AnimValue basis = StyleAnimation.Get(target, id);
				tracks.Add(id, stops = new SortedList<float, AnimValue> { [0f] = basis, [1f] = basis });
			}

			stops[offset] = StyleAnimation.Get(scratch, id);
		}

		public StyleEffect Sample(ComputedStyle style, long nowMs)
		{
			if (Finished) return StyleEffect.None;
			double elapsed = (double)(nowMs - startMs) - target.animationDelay.ToSeconds() * 1000f;
			if (elapsed < 0) return StyleEffect.None;
			// A zero duration (the default) ends at once: 0 / 0 would sample every stop at NaN.
			double duration = target.animationDuration.ToSeconds() * 1000f;
			double loops = duration > 0 ? elapsed / duration : double.PositiveInfinity;
			Finished = loops >= target.animationIterationCount;
			float phase = (float)(loops - Math.Floor(loops));
			StyleEffect effect = StyleEffect.None;
			foreach (var (id, stops) in tracks)
			{
				AnimValue value;
				if (Finished)
				{
					value = StyleAnimation.Get(target, id);
				}
				else
				{
					int next = 1;
					while (next < stops.Count - 1 && stops.GetKeyAtIndex(next) < phase) next++;
					float from = stops.GetKeyAtIndex(next - 1);
					float t = (phase - from) / (stops.GetKeyAtIndex(next) - from);
					value = StyleAnimation.Lerp(stops.GetValueAtIndex(next - 1), stops.GetValueAtIndex(next),
						TransitionRunner.Ease(target.animationTimingFunction, t), id);
				}

				if (StyleAnimation.Equal(value, StyleAnimation.Get(style, id), id)) continue;
				StyleAnimation.Set(style, id, value);
				effect |= StylePropertyRegistry.GetEffect(id);
			}

			return effect;
		}
	}
}

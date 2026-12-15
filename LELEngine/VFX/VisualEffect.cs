using System;
using System.Collections.Generic;
using LELEngine.Mathematics;

namespace LELEngine.VFX
{
	/// <summary>
	///     Plays a <see cref="VfxGraph" /> asset at the GameObject's transform (Unity's VisualEffect component): the
	///     particles simulate on the GPU every frame (also in edit mode) and draw through the renderer's passes.
	///     Exposed properties of the graph can be overridden per component (<see cref="propertyOverrides" />, the
	///     inspector) or from scripts (<see cref="SetFloat" /> and friends); <see cref="SendEvent" /> raises the events
	///     the graph's spawn contexts listen to.
	/// </summary>
	[ExecuteAlways]
	[InspectorColor(InspectorColorKind.Effects)]
	public sealed class VisualEffect : Behaviour
	{
		#region PublicFields

		/// <summary>The graph asset played.</summary>
		public VfxGraph visualEffectAsset
		{
			get => asset;
			set
			{
				if (asset == value)
				{
					return;
				}

				asset = value;
				if (instance != null)
				{
					instance.SetGraph(value);
					instance.SetOverrides(propertyOverrides);
					if (value != null && playOnAwake)
					{
						instance.Play();
					}
				}
			}
		}

		/// <summary>Per-component values of the graph's exposed properties (the inspector shows them below the fields).</summary>
		[HideInInspector] public List<VfxPropertyOverride> propertyOverrides = new List<VfxPropertyOverride>();

		/// <summary>Start playing when the component becomes active.</summary>
		public bool playOnAwake = true;

		/// <summary>Speed of the simulation (1 = real time).</summary>
		public float playRate = 1f;

		/// <summary>Freezes the simulation (the particles stay as they are).</summary>
		public bool pause;

		/// <summary>Random seed; 0 draws one on every play (see <see cref="resetSeedOnPlay" />).</summary>
		public uint startSeed;

		public bool resetSeedOnPlay = true;

		/// <summary>Also simulate in the editor's edit mode (the scene view shows the effect running).</summary>
		public bool simulateInEditMode = true;

		/// <summary>The playing instance (null while disabled or without a GL context).</summary>
		public VfxInstance Instance => instance;

		/// <summary>Alive particles (a few frames behind).</summary>
		public int aliveParticleCount => instance?.AliveCount ?? 0;

		/// <summary>Every output was outside the last view.</summary>
		public bool culled => instance?.Culled ?? false;

		public bool isPlaying => instance != null && instance.Playing;

		/// <summary>
		///     Nothing left to show: no spawner runs and no particle can still be alive (exact, unlike
		///     <see cref="aliveParticleCount" />: it turns true a few frames after the last particle died, never before). A
		///     stopped effect is finished once its particles have lived out their lives; a disabled one is. One frozen off
		///     screen (Simulate When Visible) keeps its particles and is not.
		/// </summary>
		public bool isFinished => instance == null || instance.Finished;

		/// <summary>Seconds the effect has been playing.</summary>
		public float time => instance?.Time ?? 0f;

		#endregion

		#region PrivateFields

		[SerializeField] private VfxGraph asset;
		[NonSerialized] private VfxInstance instance;

		#endregion

		#region UnityMethods

		public override void OnEnable()
		{
			EnsureInstance();
			if (instance == null)
			{
				return;
			}

			instance.Enable();
			instance.SetOverrides(propertyOverrides);
			if (playOnAwake && asset != null && (gameObject.scene == null || gameObject.scene.IsPlaying || simulateInEditMode))
			{
				instance.Play();
			}
		}

		public override void OnDisable()
		{
			instance?.Disable();
		}

		public override void LateUpdate()
		{
			if (instance == null || asset == null)
			{
				return;
			}

			Scene scene = gameObject?.scene;
			if (scene != null && !scene.IsPlaying && !simulateInEditMode)
			{
				return;
			}

			instance.LocalToWorld = transform.LocalToWorld;
			instance.Layer = gameObject?.layer ?? 0;
			instance.Owner = gameObject;
			instance.Paused = pause;
			instance.PlayRate = playRate;
			instance.ResetSeedOnPlay = resetSeedOnPlay && startSeed == 0;
			instance.Simulate(Time.deltaTime);
		}

		public override void OnValidate()
		{
			if (instance == null)
			{
				return;
			}

			if (instance.Graph != asset)
			{
				instance.SetGraph(asset);
				if (asset != null && playOnAwake)
				{
					instance.Play();
				}
			}

			instance.SetOverrides(propertyOverrides);
			if (startSeed != 0)
			{
				instance.Seed = startSeed;
			}
		}

		protected internal override void ReleaseResources()
		{
			instance?.Dispose();
			instance = null;
		}

		#endregion

		#region PublicMethods

		public void Play()
		{
			EnsureInstance();
			instance?.Play();
		}

		public void Stop()
		{
			instance?.Stop();
		}

		/// <summary>Kills every particle and restarts.</summary>
		public void Reinit()
		{
			instance?.Reinit();
		}

		/// <summary>Raises a named event the graph's spawn contexts listen to.</summary>
		public void SendEvent(string eventName)
		{
			EnsureInstance();
			instance?.SendEvent(eventName);
		}

		/// <summary>Runs the simulation for a number of steps now (pre-warming).</summary>
		public void Simulate(float stepDeltaTime, int steps = 1)
		{
			if (instance == null)
			{
				return;
			}

			instance.LocalToWorld = transform.LocalToWorld;
			instance.Layer = gameObject?.layer ?? 0;
			instance.Owner = gameObject;
			for (int i = 0; i < steps; i++)
			{
				instance.Simulate(stepDeltaTime);
			}
		}

		public bool HasProperty(string propertyName)
		{
			return asset?.FindProperty(propertyName) != null;
		}

		/// <summary>The value of an exposed property for this component (its override, else the graph's default).</summary>
		public VfxValue GetProperty(string propertyName)
		{
			foreach (VfxPropertyOverride entry in propertyOverrides)
			{
				if (entry != null && entry.Enabled && entry.Name == propertyName)
				{
					return entry.Value;
				}
			}

			return asset?.FindProperty(propertyName)?.Value;
		}

		/// <summary>
		///     Overrides a property for this component (kept in <see cref="propertyOverrides" />, so it is saved with the scene):
		///     a copy of <paramref name="value" />. A number the property already has changes nothing.
		/// </summary>
		public void SetProperty(string propertyName, VfxValue value)
		{
			VfxPropertyOverride existing = FindOverride(propertyName);
			if (existing != null && existing.Enabled && value != null && existing.Value != null && existing.Value.Type == value.Type && IsNumber(value.Type) && existing.Value.Vector == value.Vector)
			{
				return;
			}

			if (existing == null)
			{
				existing = new VfxPropertyOverride { Name = propertyName };
				propertyOverrides.Add(existing);
			}

			existing.Enabled = true;
			existing.Value = value?.Clone();
			instance?.SetProperty(propertyName, existing.Value);
		}

		// Numbers set every frame (a beam's length, a reach) neither allocate nor change anything when they stay the same:
		// the override's value is changed in place, and the instance told only of a new number.
		public void SetFloat(string propertyName, float value) => SetNumber(propertyName, VfxValueType.Float, new Vector4(value, 0f, 0f, 0f));
		public void SetInt(string propertyName, int value) => SetNumber(propertyName, VfxValueType.Int, new Vector4(value, 0f, 0f, 0f));
		public void SetBool(string propertyName, bool value) => SetNumber(propertyName, VfxValueType.Bool, new Vector4(value ? 1f : 0f, 0f, 0f, 0f));
		public void SetVector2(string propertyName, Vector2 value) => SetNumber(propertyName, VfxValueType.Vector2, new Vector4(value.X, value.Y, 0f, 0f));
		public void SetVector3(string propertyName, Vector3 value) => SetNumber(propertyName, VfxValueType.Vector3, new Vector4(value.X, value.Y, value.Z, 0f));
		public void SetVector4(string propertyName, Vector4 value) => SetNumber(propertyName, VfxValueType.Vector4, value);
		public void SetColor(string propertyName, Color4 value) => SetNumber(propertyName, VfxValueType.Color, new Vector4(value.R, value.G, value.B, value.A));
		public void SetTexture(string propertyName, Texture2D value) => SetProperty(propertyName, VfxValue.FromTexture(value));
		public void SetGradient(string propertyName, VfxGradient value) => SetProperty(propertyName, VfxValue.FromGradient(value));
		public void SetCurve(string propertyName, VfxCurve value) => SetProperty(propertyName, VfxValue.FromCurve(value));
		public void SetMesh(string propertyName, Mesh value) => SetProperty(propertyName, VfxValue.FromMesh(value));

		public float GetFloat(string propertyName) => GetProperty(propertyName)?.ConvertTo(VfxValueType.Float).Float ?? 0f;
		public int GetInt(string propertyName) => GetProperty(propertyName)?.ConvertTo(VfxValueType.Int).Int ?? 0;
		public bool GetBool(string propertyName) => GetProperty(propertyName)?.ConvertTo(VfxValueType.Bool).Bool ?? false;
		public Vector3 GetVector3(string propertyName) => GetProperty(propertyName)?.ConvertTo(VfxValueType.Vector3).Vector3 ?? Vector3.Zero;
		public Vector4 GetVector4(string propertyName) => GetProperty(propertyName)?.ConvertTo(VfxValueType.Vector4).Vector ?? Vector4.Zero;
		public Color4 GetColor(string propertyName) => GetProperty(propertyName)?.ConvertTo(VfxValueType.Color).Color ?? Color4.White;

		/// <summary>Removes a component override (the graph's default applies again).</summary>
		public void ResetOverride(string propertyName)
		{
			propertyOverrides.RemoveAll(entry => entry == null || entry.Name == propertyName);
			instance?.SetOverrides(propertyOverrides);
		}

		/// <summary>World bounds of the effect's systems (false when unknown).</summary>
		public bool GetWorldBounds(out Vector3 min, out Vector3 max)
		{
			if (instance != null && instance.GetWorldBounds(out min, out max))
			{
				return true;
			}

			min = max = transform.position;
			return false;
		}

		#endregion

		#region PrivateMethods

		private VfxPropertyOverride FindOverride(string propertyName)
		{
			foreach (VfxPropertyOverride entry in propertyOverrides)
			{
				if (entry != null && entry.Name == propertyName)
				{
					return entry;
				}
			}

			return null;
		}

		private static bool IsNumber(VfxValueType type)
		{
			return type == VfxValueType.Float || type == VfxValueType.Int || type == VfxValueType.Uint || type == VfxValueType.Bool || type == VfxValueType.Vector2 ||
			       type == VfxValueType.Vector3 || type == VfxValueType.Vector4 || type == VfxValueType.Color;
		}

		// A number of a float type: the override's own value changed in place (SetProperty keeps copies), nothing when it
		// is already that.
		private void SetNumber(string propertyName, VfxValueType type, Vector4 vector)
		{
			VfxPropertyOverride existing = FindOverride(propertyName);
			if (existing?.Value == null || existing.Value.Type != type)
			{
				SetProperty(propertyName, new VfxValue { Type = type, Vector = vector });
				return;
			}

			if (existing.Enabled && existing.Value.Vector == vector)
			{
				return;
			}

			existing.Enabled = true;
			existing.Value.Vector = vector;
			instance?.SetProperty(propertyName, existing.Value);
		}

		private void EnsureInstance()
		{
			if (instance != null || !VfxRuntime.Available)
			{
				return;
			}

			instance = new VfxInstance(asset) { Name = gameObject?.Name ?? "VisualEffect" };
			if (startSeed != 0)
			{
				instance.Seed = startSeed;
			}

			instance.LocalToWorld = transform?.LocalToWorld ?? Matrix4.Identity;
			instance.Layer = gameObject?.layer ?? 0;
			instance.Owner = gameObject;
			instance.SetOverrides(propertyOverrides);
		}

		#endregion
	}
}

using System;
using LELEngine.Graphics;

namespace LELEngine
{
	public enum FilterMode
	{
		/// <summary>Nearest texel (pixel art).</summary>
		Point,

		/// <summary>Linear filtering within a mip level.</summary>
		Bilinear,

		/// <summary>Linear filtering between mip levels as well.</summary>
		Trilinear
	}

	/// <summary>How texture coordinates outside 0..1 sample (Unity's TextureWrapMode; named apart from the graphics API's enum).</summary>
	public enum TextureWrap
	{
		Repeat,
		Clamp,
		Mirror
	}

	public enum TextureDimension
	{
		Tex2D,
		Tex3D,
		Cube
	}

	/// <summary>
	///     Base of every texture asset (<see cref="Texture2D" />, <see cref="Texture3D" />, <see cref="Cubemap" />).
	///     The GL texture is created on first use of <see cref="Handle" />, so textures can be loaded before the GL
	///     context exists (asset loading, style sheet parsing). Pixels stay in memory for re-uploads and reads.
	/// </summary>
	public abstract class Texture : IAsset
	{
		#region PublicFields

		public string AssetPath { get; internal set; }
		public virtual string SubAssetName => null;
		public string name;
		public int width { get; protected set; }
		public int height { get; protected set; }
		public abstract TextureDimension dimension { get; }

		public FilterMode filterMode
		{
			get => filter;
			set
			{
				if (filter != value)
				{
					filter = value;
					ParametersChanged();
				}
			}
		}

		public TextureWrap wrapMode
		{
			get => wrap;
			set
			{
				if (wrap != value)
				{
					wrap = value;
					ParametersChanged();
				}
			}
		}

		/// <summary>Anisotropic filtering level (1 = off), applied when the context supports it.</summary>
		public int anisoLevel
		{
			get => anisotropy;
			set
			{
				int clamped = Math.Clamp(value, 1, 16);
				if (anisotropy != clamped)
				{
					anisotropy = clamped;
					ParametersChanged();
				}
			}
		}

		/// <summary>Mip chain generated on upload.</summary>
		public bool mipmapEnabled { get; protected set; }

		/// <summary>The texture on the GPU; made from the pixels on first access (null when there are none, or the upload failed).</summary>
		public GpuTexture Gpu
		{
			get
			{
				if (gpu == null && !failed)
				{
					TryUpload();
				}

				return gpu;
			}
		}

		// A baked texture has no CPU pixels (HasData false) but uploads from its KTX levels, as TryUpload does. HasData
		// goes first: it completes a pending import.
		public bool IsValid => !failed && (HasData || Ktx != null || gpu != null);

		/// <summary>Linear filtering (bilinear) when scaled; off for pixel art (UI compatibility).</summary>
		public bool filterLinear
		{
			get => filterMode != FilterMode.Point;
			set => filterMode = value ? FilterMode.Bilinear : FilterMode.Point;
		}

		/// <summary>Repeat instead of clamping outside [0, 1] uv (UI compatibility).</summary>
		public bool wrapRepeat
		{
			get => wrapMode == TextureWrap.Repeat;
			set => wrapMode = value ? TextureWrap.Repeat : TextureWrap.Clamp;
		}

		/// <summary>Anisotropic filtering level applied to loaded textures when the context supports it (default of importers).</summary>
		public static float MaxAnisotropy = 8f;

		#endregion

		#region PrivateFields

		private FilterMode filter = FilterMode.Bilinear;
		private TextureWrap wrap = TextureWrap.Repeat;
		private int anisotropy = 1;
		protected GpuTexture gpu;
		protected bool failed;

		#endregion

		#region PublicMethods

		/// <summary>Frees the texture on the GPU; it is made again on the next use of <see cref="Gpu" />.</summary>
		public void Release()
		{
			gpu?.Dispose();
			gpu = null;
			failed = false;
		}

		/// <summary>Re-uploads the pixels (after SetPixels) on the next use.</summary>
		public void Apply()
		{
			Release();
		}

		public override string ToString()
		{
			return GetType().Name + "(" + (AssetPath ?? name) + " " + width + "x" + height + ")";
		}

		#endregion

		#region InternalMethods

		// Private to one asynchronous load. Other scenes can still request the complete texture
		// synchronously. A cancellation, reimport or competing upload drops only this staging copy.
		internal struct PendingUpload : IDisposable
		{
			private KtxFile source;
			private GpuTexture target;
			private int level;
			private int row;

			public void Dispose()
			{
				target?.Dispose();
				this = default;
			}

			// A strip fits the device's ordinary frame memory block. Stop at the next row boundary
			// once the loader's deadline passes. Never expose a partially written texture.
			public bool Step(Texture asset, long deadline)
			{
				const int bytes = 1 << 20;
				KtxFile file = asset.Ktx;
				if (source != file || asset.gpu != null || asset.failed)
				{
					Dispose();
				}

				if (asset.gpu != null || asset.failed || asset.Kind != TextureKind.Texture2D || file == null
					|| file.IsCompressed || file.GetLevel(0).Length <= bytes)
				{
					return true;
				}

				long start = FrameProfiler.Timestamp;
				try
				{
					bool generate = asset.mipmapEnabled && file.Levels == 1;
					source = file;
					target ??= file.CreateTexture(asset.Kind, generate, asset.AssetPath ?? asset.name);
					do
					{
						int w = target.MipWidth(level);
						int h = target.MipHeight(level);
						ReadOnlySpan<byte> data = file.GetLevel(level);
						int stride = data.Length / h;
						int count = Math.Min(h - row, Math.Max(1, bytes / stride));
						target.SetData(level, 0, row, 0, w, count, 1, data.Slice(row * stride, count * stride));
						row += count;
						if (row == h)
						{
							row = 0;
							level++;
						}
					}
					while (level < file.Levels && System.Diagnostics.Stopwatch.GetTimestamp() < deadline);

					if (level < file.Levels)
					{
						return false;
					}

					target.Sampler = asset.CreateSampler();
					if (generate)
					{
						target.GenerateMipmaps();
					}

					asset.gpu = target;
					this = default;
				}
				catch (Exception e)
				{
					Dispose();
					Debug.LogWarning("[Texture] Incremental upload failed for " + asset.AssetPath + ": " + e.Message);
					// The normal preparation path will retry once and handle a bad asset.
				}
				finally
				{
					FrameProfiler.EventSince(start, "texture upload", asset.AssetPath ?? asset.name, "baked rows");
				}

				return true;
			}
		}

		/// <summary>What kind of texture the GPU gets.</summary>
		internal abstract TextureKind Kind { get; }

		/// <summary>Texels baked by a game build (every level as the driver takes it): uploaded instead of the pixels.</summary>
		internal KtxFile Ktx { get; private set; }

		/// <summary>Takes a baked texture's levels (a build's KTX file): no pixels on the CPU unless the data is uncompressed and asked for.</summary>
		internal void SetKtx(KtxFile ktx, bool mipmaps)
		{
			Ktx = ktx;
			SetSize(ktx.Width, ktx.Height);
			SetMipmaps(ktx.Levels > 1 || (mipmaps && !ktx.IsCompressed));
			Release();
		}

		/// <summary>The texture uploads from its pixels again (they were set or read from the baked data).</summary>
		protected void ClearKtx()
		{
			Ktx = null;
		}

		/// <summary>Pixels are available for an upload.</summary>
		protected abstract bool HasData { get; }

		/// <summary>
		///     Makes the texture on the GPU from the pixels: its first mip level filled, with a whole mip chain when
		///     <see cref="mipmapEnabled" /> (the levels below are generated after).
		/// </summary>
		protected abstract GpuTexture UploadData();

		/// <summary>Mip levels a texture of this one's pixels is made with: all of them, or one.</summary>
		protected int UploadMipLevels => mipmapEnabled ? 0 : 1;

		/// <summary>Called when the pixel data changed shape (width / height); subclasses set the fields.</summary>
		protected void SetSize(int newWidth, int newHeight)
		{
			width = newWidth;
			height = newHeight;
		}

		protected void SetMipmaps(bool enabled)
		{
			mipmapEnabled = enabled;
		}

		/// <summary>How the texture is sampled: its filter, wrap and anisotropy as a sampler of the device.</summary>
		protected GpuSampler CreateSampler()
		{
			TextureKind kind = Kind;
			SamplerDescriptor descriptor = default;
			descriptor.CompareFunction = CompareFunction.LessEqual;
			switch (filter)
			{
				case FilterMode.Point:
					descriptor.Min = descriptor.Mag = SamplerFilter.Nearest;
					descriptor.Mip = mipmapEnabled ? SamplerMipFilter.Nearest : SamplerMipFilter.None;
					break;
				case FilterMode.Bilinear:
					descriptor.Min = descriptor.Mag = SamplerFilter.Linear;
					descriptor.Mip = mipmapEnabled ? SamplerMipFilter.Nearest : SamplerMipFilter.None;
					break;
				default:
					descriptor.Min = descriptor.Mag = SamplerFilter.Linear;
					descriptor.Mip = mipmapEnabled ? SamplerMipFilter.Linear : SamplerMipFilter.None;
					break;
			}

			SamplerAddress address;
			switch (wrap)
			{
				case TextureWrap.Clamp: address = SamplerAddress.ClampToEdge; break;
				case TextureWrap.Mirror: address = SamplerAddress.MirroredRepeat; break;
				default: address = SamplerAddress.Repeat; break;
			}

			if (kind == TextureKind.Cube)
			{
				// Faces always clamp; seams are handled by sampling across faces.
				address = SamplerAddress.ClampToEdge;
			}

			descriptor.AddressU = descriptor.AddressV = address;
			// A 2D texture has no third coordinate: the device's default for it, whatever the texture's wrap.
			descriptor.AddressW = kind == TextureKind.Texture2D ? SamplerAddress.Repeat : address;
			descriptor.MaxAnisotropy = kind != TextureKind.Texture3D ? Math.Max(1, anisotropy) : 1f;
			return GraphicsDevice.Current.GetSampler(descriptor);
		}

		/// <summary>Sampler state fields set without GL side effects (importers configure textures before upload).</summary>
		internal void SetSamplerState(FilterMode filterMode, TextureWrap wrapMode, int anisoLevel)
		{
			filter = filterMode;
			wrap = wrapMode;
			anisotropy = Math.Clamp(anisoLevel, 1, 16);
		}

		#endregion

		#region PrivateMethods

		private void TryUpload()
		{
			// HasData finishes an import still running on a worker thread (the wait is part of this first use).
			long started = FrameProfiler.Timestamp;
			if (!HasData && Ktx == null)
			{
				failed = true;
				return;
			}

			long waited = FrameProfiler.Timestamp;
			try
			{
				// A baked texture brings its mip levels (compressed data cannot generate them); one level only gets them generated.
				bool generate = mipmapEnabled && (Ktx == null || (Ktx.Levels == 1 && !Ktx.IsCompressed));
				gpu = Ktx != null ? Ktx.Upload(Kind, generate, AssetPath ?? name) : UploadData();
				gpu.Sampler = CreateSampler();
				if (generate)
				{
					gpu.GenerateMipmaps();
				}

				if (FrameProfiler.Enabled)
				{
					double waitMs = (waited - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
					string how = (Ktx != null ? "baked levels" : mipmapEnabled ? "pixels, mipmaps generated" : "pixels") + (waitMs >= 0.5 ? ", after waiting " + waitMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms for its import" : "");
					FrameProfiler.EventSince(started, "texture upload", AssetPath ?? name ?? GetType().Name, width + "x" + height + " " + how);
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Texture] Cannot upload " + (AssetPath ?? name) + ": " + e.Message);
				gpu?.Dispose();
				failed = true;
				gpu = null;
			}
		}

		private void ParametersChanged()
		{
			if (gpu != null && GraphicsDevice.Current != null)
			{
				gpu.Sampler = CreateSampler();
			}
		}

		#endregion
	}
}

using System;
using System.Runtime.InteropServices;

namespace LELEngine.Interop.Shaderc
{
	/// <summary><c>shaderc_target_env</c>.</summary>
	internal enum ShadercTargetEnv
	{
		Vulkan = 0,
		OpenGL = 1,
		OpenGLCompat = 2
	}

	/// <summary><c>shaderc_env_version</c>: Vulkan's versions in Vulkan's own numbers.</summary>
	internal enum ShadercEnvVersion
	{
		Vulkan_1_0 = 1 << 22,
		Vulkan_1_1 = 1 << 22 | 1 << 12,
		Vulkan_1_2 = 1 << 22 | 2 << 12,
		Vulkan_1_3 = 1 << 22 | 3 << 12,
		Vulkan_1_4 = 1 << 22 | 4 << 12,
		OpenGL_4_5 = 450
	}

	/// <summary><c>shaderc_shader_kind</c>: the stages the engine compiles.</summary>
	internal enum ShadercShaderKind
	{
		VertexShader = 0,
		FragmentShader = 1,
		ComputeShader = 2,
		GeometryShader = 3,
		TessControlShader = 4,
		TessEvaluationShader = 5
	}

	/// <summary><c>shaderc_source_language</c>.</summary>
	internal enum ShadercSourceLanguage
	{
		Glsl = 0,
		Hlsl = 1
	}

	/// <summary><c>shaderc_profile</c>.</summary>
	internal enum ShadercProfile
	{
		None = 0,
		Core = 1,
		Compatibility = 2,
		Es = 3
	}

	/// <summary><c>shaderc_optimization_level</c>.</summary>
	internal enum ShadercOptimizationLevel
	{
		Zero = 0,
		Size = 1,
		Performance = 2
	}

	/// <summary><c>shaderc_compilation_status</c>.</summary>
	internal enum ShadercCompilationStatus
	{
		Success = 0,
		InvalidStage = 1,
		CompilationError = 2,
		InternalError = 3,
		NullResultObject = 4,
		InvalidAssembly = 5,
		ValidationError = 6,
		TransformationError = 7,
		ConfigurationError = 8
	}

	/// <summary>A shader did not compile: the message is the compiler's, one line per warning and error ("file:line: error: ...").</summary>
	internal sealed class ShadercException : Exception
	{
		public ShadercCompilationStatus Status { get; }

		public ShadercException(ShadercCompilationStatus status, string message)
			: base(message)
		{
			Status = status;
		}
	}

	/// <summary>A compiler (<c>shaderc_compiler_t</c>).</summary>
	internal readonly unsafe struct ShadercCompiler : IDisposable
	{
		public nint Handle { get; }

		public ShadercCompiler(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		/// <summary>
		///     Compiles one stage's GLSL to SPIR-V; the result is the caller's to dispose of. Throws
		///     <see cref="ShadercException" /> with the compiler's messages when it does not compile.
		/// </summary>
		/// <param name="source">The code, in UTF-8.</param>
		/// <param name="fileName">What the messages call the source, in UTF-8.</param>
		public ShadercCompilationResult Compile(ReadOnlySpan<byte> source, ShadercShaderKind kind, ReadOnlySpan<byte> fileName, ReadOnlySpan<byte> entryPoint, ShadercCompileOptions options)
		{
			if (!TryCompile(source, kind, fileName, entryPoint, options, out ShadercCompilationResult result))
			{
				ShadercCompilationStatus status = result.Status;
				string message = result.ErrorMessage;
				result.Dispose();
				throw new ShadercException(status, string.IsNullOrEmpty(message) ? status.ToString() : message);
			}

			return result;
		}

		/// <summary>
		///     <see cref="Compile" /> for who wants to know what the compiler says of any source: false when it does not
		///     compile. The result has the messages either way and is the caller's to dispose of.
		/// </summary>
		public bool TryCompile(ReadOnlySpan<byte> source, ShadercShaderKind kind, ReadOnlySpan<byte> fileName, ReadOnlySpan<byte> entryPoint, ShadercCompileOptions options, out ShadercCompilationResult compiled)
		{
			nint result;
			byte nothing = 0;
			// Unlike the source the names carry no length: a zero byte ends them.
			fixed (byte* text = source, name = Ended(fileName), entry = Ended(entryPoint))
			{
				result = Shaderc.shaderc_compile_into_spv(Handle, text != null ? text : &nothing, (nuint)source.Length, kind, name, entry, options.Handle);
			}

			if (result == 0)
			{
				throw new ShadercException(ShadercCompilationStatus.NullResultObject, "The compiler gave no result (out of memory).");
			}

			compiled = new ShadercCompilationResult(result);
			return compiled.Status == ShadercCompilationStatus.Success;
		}

		public void Dispose()
		{
			Shaderc.shaderc_compiler_release(Handle);
		}

		private static byte[] Ended(ReadOnlySpan<byte> text)
		{
			byte[] ended = new byte[text.Length + 1];
			text.CopyTo(ended);
			return ended;
		}
	}

	/// <summary>How sources are compiled (<c>shaderc_compile_options_t</c>).</summary>
	internal readonly unsafe struct ShadercCompileOptions : IDisposable
	{
		public nint Handle { get; }

		public ShadercCompileOptions(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public void SetSourceLanguage(ShadercSourceLanguage language)
		{
			Shaderc.shaderc_compile_options_set_source_language(Handle, language);
		}

		public void SetTargetEnv(ShadercTargetEnv target, ShadercEnvVersion version)
		{
			Shaderc.shaderc_compile_options_set_target_env(Handle, target, (uint)version);
		}

		/// <summary>Takes OpenGL's GLSL for Vulkan: loose uniforms go into a block.</summary>
		public void SetVulkanRulesRelaxed(bool enable)
		{
			Shaderc.shaderc_compile_options_set_vulkan_rules_relaxed(Handle, enable ? (byte)1 : (byte)0);
		}

		public void SetAutoBindUniforms(bool enable)
		{
			Shaderc.shaderc_compile_options_set_auto_bind_uniforms(Handle, enable ? (byte)1 : (byte)0);
		}

		public void SetAutoMapLocations(bool enable)
		{
			Shaderc.shaderc_compile_options_set_auto_map_locations(Handle, enable ? (byte)1 : (byte)0);
		}

		public void SetOptimizationLevel(ShadercOptimizationLevel level)
		{
			Shaderc.shaderc_compile_options_set_optimization_level(Handle, level);
		}

		/// <summary>The GLSL version and profile for every source, whatever its #version line says.</summary>
		public void SetForcedVersionProfile(int version, ShadercProfile profile)
		{
			Shaderc.shaderc_compile_options_set_forced_version_profile(Handle, version, profile);
		}

		/// <summary>As a "#define name value" before the source, in UTF-8.</summary>
		public void AddMacroDefinition(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
		{
			fixed (byte* nameText = name, valueText = value)
			{
				Shaderc.shaderc_compile_options_add_macro_definition(Handle, nameText, (nuint)name.Length, valueText, (nuint)value.Length);
			}
		}

		public void Dispose()
		{
			Shaderc.shaderc_compile_options_release(Handle);
		}
	}

	/// <summary>What came of a source (<c>shaderc_compilation_result_t</c>): its SPIR-V and the compiler's messages, until it is disposed.</summary>
	internal readonly unsafe struct ShadercCompilationResult : IDisposable
	{
		public nint Handle { get; }

		public ShadercCompilationResult(nint handle)
		{
			Handle = handle;
		}

		public bool IsNull => Handle == 0;

		public ShadercCompilationStatus Status => Shaderc.shaderc_result_get_compilation_status(Handle);

		/// <summary>The compiler's warnings and errors, one per line ("file:line: error: ..."); empty when it has none.</summary>
		public string ErrorMessage => Marshal.PtrToStringUTF8((nint)Shaderc.shaderc_result_get_error_message(Handle));

		public nuint WarningCount => Shaderc.shaderc_result_get_num_warnings(Handle);

		/// <summary>The SPIR-V's size in bytes.</summary>
		public nuint GetLength()
		{
			return Shaderc.shaderc_result_get_length(Handle);
		}

		public byte* GetBytes()
		{
			return Shaderc.shaderc_result_get_bytes(Handle);
		}

		public void Dispose()
		{
			Shaderc.shaderc_result_release(Handle);
		}
	}

	/// <summary>
	///     shaderc, the GLSL to SPIR-V compiler: the functions that the engine uses, written after shaderc.h. A compiler and
	///     options may be used by several threads at once as long as none of them changes them. The library registers exit
	///     handlers inside itself, so it must stay loaded until the process ends: a library loaded for DllImport does.
	/// </summary>
	internal static unsafe class Shaderc
	{
		/// <summary>shaderc_shared.dll, libshaderc_shared.so, libshaderc_shared.dylib.</summary>
		private const string Library = "shaderc_shared";

		public static ShadercCompiler CreateCompiler()
		{
			nint compiler = shaderc_compiler_initialize();
			if (compiler == 0)
			{
				throw new InvalidOperationException("shaderc could not make a compiler.");
			}

			return new ShadercCompiler(compiler);
		}

		public static ShadercCompileOptions CreateCompileOptions()
		{
			nint options = shaderc_compile_options_initialize();
			if (options == 0)
			{
				throw new InvalidOperationException("shaderc could not make compile options.");
			}

			return new ShadercCompileOptions(options);
		}

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern nint shaderc_compiler_initialize();

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compiler_release(nint compiler);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		private static extern nint shaderc_compile_options_initialize();

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_release(nint options);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_add_macro_definition(nint options, byte* name, nuint nameLength, byte* value, nuint valueLength);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_source_language(nint options, ShadercSourceLanguage language);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_optimization_level(nint options, ShadercOptimizationLevel level);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_forced_version_profile(nint options, int version, ShadercProfile profile);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_target_env(nint options, ShadercTargetEnv target, uint version);

		// C's bool: one byte.

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_auto_bind_uniforms(nint options, byte autoBind);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_auto_map_locations(nint options, byte autoMap);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_compile_options_set_vulkan_rules_relaxed(nint options, byte enable);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern nint shaderc_compile_into_spv(nint compiler, byte* source, nuint sourceLength, ShadercShaderKind kind, byte* fileName, byte* entryPoint, nint options);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void shaderc_result_release(nint result);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern nuint shaderc_result_get_length(nint result);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern nuint shaderc_result_get_num_warnings(nint result);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern byte* shaderc_result_get_bytes(nint result);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern byte* shaderc_result_get_error_message(nint result);

		[DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
		internal static extern ShadercCompilationStatus shaderc_result_get_compilation_status(nint result);
	}
}

using System;
using System.Runtime.InteropServices;
using System.Text;
using LELEngine.Interop.Glfw;
using LELEngine.Interop.OpenGL;

namespace LELEngine.Graphics.OpenGL
{
	/// <summary>
	///     OpenGL's functions as the OpenGL device calls them: each is the OpenGL function of the same name, called
	///     through the engine's bindings (<see cref="GL" />, loaded for the context current when the backend is made),
	///     with the engine's enumerations of OpenGL's values (<c>GLEnums.cs</c>).
	/// </summary>
	internal sealed unsafe class OpenGLBackend
	{
		// GL_INFO_LOG_LENGTH, GL_ACTIVE_UNIFORM_MAX_LENGTH
		private const uint InfoLogLength = 0x8B84;
		private const uint ActiveUniformMaxLength = 0x8B87;

		/// <summary>Loads OpenGL's functions for the context current on the calling thread.</summary>
		public OpenGLBackend()
		{
			if (!GL.Load(&Glfw.GetProcAddress))
			{
				throw new InvalidOperationException("OpenGL's functions could not be loaded: no OpenGL context is current on this thread, or the driver gave none.");
			}
		}


		#region State

		public void Enable(EnableCap cap) => GL.glEnable((uint)cap);
		public void Disable(EnableCap cap) => GL.glDisable((uint)cap);
		public void Viewport(int x, int y, int width, int height) => GL.glViewport(x, y, width, height);
		public void Scissor(int x, int y, int width, int height) => GL.glScissor(x, y, width, height);
		public void ClearColor(float red, float green, float blue, float alpha) => GL.glClearColor(red, green, blue, alpha);
		public void ClearDepth(double depth) => GL.glClearDepth(depth);
		public void Clear(ClearBufferMask mask) => GL.glClear((uint)mask);
		public void ClearBufferfv(ClearBuffer buffer, int drawBuffer, float* value) => GL.glClearBufferfv((uint)buffer, drawBuffer, value);
		public void ClearBufferuiv(ClearBuffer buffer, int drawBuffer, uint* value) => GL.glClearBufferuiv((uint)buffer, drawBuffer, value);
		public void ColorMask(bool red, bool green, bool blue, bool alpha) => GL.glColorMask(Boolean(red), Boolean(green), Boolean(blue), Boolean(alpha));
		public void DepthMask(bool flag) => GL.glDepthMask(Boolean(flag));
		public void DepthFunc(DepthFunction function) => GL.glDepthFunc((uint)function);
		public void CullFace(TriangleFace mode) => GL.glCullFace((uint)mode);
		public void PolygonMode(TriangleFace face, PolygonMode mode) => GL.glPolygonMode((uint)face, (uint)mode);
		public void PolygonOffset(float factor, float units) => GL.glPolygonOffset(factor, units);
		public void BlendEquation(BlendEquationMode mode) => GL.glBlendEquation((uint)mode);
		public void BlendEquationSeparate(BlendEquationMode modeRgb, BlendEquationMode modeAlpha) => GL.glBlendEquationSeparate((uint)modeRgb, (uint)modeAlpha);
		public void BlendFunc(BlendingFactor source, BlendingFactor destination) => GL.glBlendFunc((uint)source, (uint)destination);

		public void BlendFuncSeparate(BlendingFactorSrc sourceRgb, BlendingFactorDest destinationRgb, BlendingFactorSrc sourceAlpha, BlendingFactorDest destinationAlpha)
		{
			GL.glBlendFuncSeparate((uint)sourceRgb, (uint)destinationRgb, (uint)sourceAlpha, (uint)destinationAlpha);
		}

		public void PixelStore(PixelStoreParameter name, int value) => GL.glPixelStorei((uint)name, value);
		public void Finish() => GL.glFinish();
		public void Flush() => GL.glFlush();
		public void MemoryBarrier(MemoryBarrierFlags barriers) => GL.glMemoryBarrier((uint)barriers);

		public int GetInteger(GetPName name)
		{
			int value = 0;
			GL.glGetIntegerv((uint)name, &value);
			return value;
		}

		public void GetIntegerv(GetPName name, int* data) => GL.glGetIntegerv((uint)name, data);
		public void GetIntegeri(GetIndexedPName target, int index, int* data) => GL.glGetIntegeri_v((uint)target, (uint)index, data);

		public float GetFloat(GetPName name)
		{
			float value = 0f;
			GL.glGetFloatv((uint)name, &value);
			return value;
		}

		public string GetString(StringName name) => Marshal.PtrToStringUTF8((IntPtr)GL.glGetString((uint)name));
		public string GetStringi(StringNameIndexed name, int index) => Marshal.PtrToStringUTF8((IntPtr)GL.glGetStringi((uint)name, (uint)index));

		#endregion

		#region Buffers

		public int GenBuffer()
		{
			uint buffer;
			GL.glGenBuffers(1, &buffer);
			return (int)buffer;
		}

		public void DeleteBuffer(int buffer)
		{
			uint name = (uint)buffer;
			GL.glDeleteBuffers(1, &name);
		}

		public void BindBuffer(BufferTarget target, int buffer) => GL.glBindBuffer((uint)target, (uint)buffer);
		public void BindBufferBase(BufferRangeTarget target, int index, int buffer) => GL.glBindBufferBase((uint)target, (uint)index, (uint)buffer);

		public void BindBufferRange(BufferRangeTarget target, int index, int buffer, IntPtr offset, IntPtr size)
		{
			GL.glBindBufferRange((uint)target, (uint)index, (uint)buffer, offset, size);
		}

		public void BufferData(BufferTarget target, IntPtr size, void* data, BufferUsageHint usage) => GL.glBufferData((uint)target, size, data, (uint)usage);
		public void BufferSubData(BufferTarget target, IntPtr offset, IntPtr size, void* data) => GL.glBufferSubData((uint)target, offset, size, data);
		public void GetBufferSubData(BufferTarget target, IntPtr offset, IntPtr size, void* data) => GL.glGetBufferSubData((uint)target, offset, size, data);
		public void GetNamedBufferSubData(int buffer, IntPtr offset, IntPtr size, void* data) => GL.glGetNamedBufferSubData((uint)buffer, offset, size, data);

		public void CopyBufferSubData(BufferTarget readTarget, BufferTarget writeTarget, IntPtr readOffset, IntPtr writeOffset, IntPtr size)
		{
			GL.glCopyBufferSubData((uint)readTarget, (uint)writeTarget, readOffset, writeOffset, size);
		}

		public IntPtr MapBufferRange(BufferTarget target, IntPtr offset, IntPtr length, MapBufferAccessMask access)
		{
			return (IntPtr)GL.glMapBufferRange((uint)target, offset, length, (uint)access);
		}

		public bool UnmapBuffer(BufferTarget target) => GL.glUnmapBuffer((uint)target) != 0;

		#endregion

		#region Vertex arrays

		public int GenVertexArray()
		{
			uint array;
			GL.glGenVertexArrays(1, &array);
			return (int)array;
		}

		public void DeleteVertexArray(int array)
		{
			uint name = (uint)array;
			GL.glDeleteVertexArrays(1, &name);
		}

		public void BindVertexArray(int array) => GL.glBindVertexArray((uint)array);
		public void EnableVertexAttribArray(int index) => GL.glEnableVertexAttribArray((uint)index);

		public void VertexAttribPointer(int index, int size, VertexAttribPointerType type, bool normalized, int stride, IntPtr offset)
		{
			GL.glVertexAttribPointer((uint)index, size, (uint)type, Boolean(normalized), stride, (void*)offset);
		}

		public void VertexAttribIPointer(int index, int size, VertexAttribIntegerType type, int stride, IntPtr offset)
		{
			GL.glVertexAttribIPointer((uint)index, size, (uint)type, stride, (void*)offset);
		}

		public void VertexAttribDivisor(int index, int divisor) => GL.glVertexAttribDivisor((uint)index, (uint)divisor);

		#endregion

		#region Textures and samplers

		public int GenTexture()
		{
			uint texture;
			GL.glGenTextures(1, &texture);
			return (int)texture;
		}

		public void DeleteTexture(int texture)
		{
			uint name = (uint)texture;
			GL.glDeleteTextures(1, &name);
		}

		public void ActiveTexture(TextureUnit unit) => GL.glActiveTexture((uint)unit);
		public void BindTexture(TextureTarget target, int texture) => GL.glBindTexture((uint)target, (uint)texture);

		public void BindImageTexture(int unit, int texture, int level, bool layered, int layer, TextureAccess access, SizedInternalFormat format)
		{
			GL.glBindImageTexture((uint)unit, (uint)texture, level, Boolean(layered), layer, (uint)access, (uint)format);
		}

		public void TexParameteri(TextureTarget target, TextureParameterName name, int value) => GL.glTexParameteri((uint)target, (uint)name, value);
		public void TexParameterf(TextureTarget target, TextureParameterName name, float value) => GL.glTexParameterf((uint)target, (uint)name, value);
		public void TexParameterfv(TextureTarget target, TextureParameterName name, float* values) => GL.glTexParameterfv((uint)target, (uint)name, values);
		public void TextureParameteri(int texture, TextureParameterName name, int value) => GL.glTextureParameteri((uint)texture, (uint)name, value);

		public void TexImage2D(TextureTarget target, int level, PixelInternalFormat internalFormat, int width, int height, int border, PixelFormat format, PixelType type, void* pixels)
		{
			GL.glTexImage2D((uint)target, level, (int)internalFormat, width, height, border, (uint)format, (uint)type, pixels);
		}

		public void TexImage3D(TextureTarget target, int level, PixelInternalFormat internalFormat, int width, int height, int depth, int border, PixelFormat format, PixelType type, void* pixels)
		{
			GL.glTexImage3D((uint)target, level, (int)internalFormat, width, height, depth, border, (uint)format, (uint)type, pixels);
		}

		public int AttachmentSamples(int format)
		{
			// GL_SAMPLES returns supported counts for this target and format, highest first.
			int* counts = stackalloc int[16];
			new Span<int>(counts, 16).Clear();
			GL.glGetInternalformativ((uint)TextureTarget.Texture2DMultisample, (uint)format, 0x80A9, 16, counts);
			int bits = 1;
			for (int i = 0; i < 16; i++) bits |= counts[i];
			return bits;
		}

		public void TexStorage2DMultisample(int samples, int format, int width, int height)
		{
			GL.glTexStorage2DMultisample((uint)TextureTarget.Texture2DMultisample, samples, (uint)format, width, height, 1);
		}

		public void TexStorage2D(TextureTarget2d target, int levels, SizedInternalFormat internalFormat, int width, int height)
		{
			GL.glTexStorage2D((uint)target, levels, (uint)internalFormat, width, height);
		}

		public void TexStorage3D(TextureTarget3d target, int levels, SizedInternalFormat internalFormat, int width, int height, int depth)
		{
			GL.glTexStorage3D((uint)target, levels, (uint)internalFormat, width, height, depth);
		}

		public void TexSubImage2D(TextureTarget target, int level, int x, int y, int width, int height, PixelFormat format, PixelType type, void* pixels)
		{
			GL.glTexSubImage2D((uint)target, level, x, y, width, height, (uint)format, (uint)type, pixels);
		}

		public void TexSubImage3D(TextureTarget target, int level, int x, int y, int z, int width, int height, int depth, PixelFormat format, PixelType type, void* pixels)
		{
			GL.glTexSubImage3D((uint)target, level, x, y, z, width, height, depth, (uint)format, (uint)type, pixels);
		}

		public void CompressedTexImage2D(TextureTarget target, int level, InternalFormat internalFormat, int width, int height, int border, int imageSize, void* data)
		{
			GL.glCompressedTexImage2D((uint)target, level, (uint)internalFormat, width, height, border, imageSize, data);
		}

		public void GenerateMipmap(GenerateMipmapTarget target) => GL.glGenerateMipmap((uint)target);
		public void ClearTexImage(int texture, int level, PixelFormat format, PixelType type, void* data) => GL.glClearTexImage((uint)texture, level, (uint)format, (uint)type, data);

		public void CopyImageSubData(int source, ImageTarget sourceTarget, int sourceLevel, int sourceX, int sourceY, int sourceZ, int destination, ImageTarget destinationTarget, int destinationLevel, int destinationX, int destinationY, int destinationZ, int width, int height, int depth)
		{
			GL.glCopyImageSubData((uint)source, (uint)sourceTarget, sourceLevel, sourceX, sourceY, sourceZ, (uint)destination, (uint)destinationTarget, destinationLevel, destinationX, destinationY, destinationZ, width, height, depth);
		}

		public void GetTexImage(TextureTarget target, int level, PixelFormat format, PixelType type, void* pixels)
		{
			GL.glGetTexImage((uint)target, level, (uint)format, (uint)type, pixels);
		}

		public void GetTextureImage(int texture, int level, PixelFormat format, PixelType type, int bufferSize, void* pixels)
		{
			GL.glGetTextureImage((uint)texture, level, (uint)format, (uint)type, bufferSize, pixels);
		}

		public void GetTextureSubImage(int texture, int level, int x, int y, int z, int width, int height, int depth, PixelFormat format, PixelType type, int bufferSize, void* pixels)
		{
			GL.glGetTextureSubImage((uint)texture, level, x, y, z, width, height, depth, (uint)format, (uint)type, bufferSize, pixels);
		}

		public int GenSampler()
		{
			uint sampler;
			GL.glGenSamplers(1, &sampler);
			return (int)sampler;
		}

		public void DeleteSampler(int sampler)
		{
			uint name = (uint)sampler;
			GL.glDeleteSamplers(1, &name);
		}

		public void BindSampler(int unit, int sampler) => GL.glBindSampler((uint)unit, (uint)sampler);
		public void SamplerParameteri(int sampler, SamplerParameterName name, int value) => GL.glSamplerParameteri((uint)sampler, (uint)name, value);

		#endregion

		#region Framebuffers

		public int GenFramebuffer()
		{
			uint framebuffer;
			GL.glGenFramebuffers(1, &framebuffer);
			return (int)framebuffer;
		}

		public void DeleteFramebuffer(int framebuffer)
		{
			uint name = (uint)framebuffer;
			GL.glDeleteFramebuffers(1, &name);
		}

		public void BindFramebuffer(FramebufferTarget target, int framebuffer) => GL.glBindFramebuffer((uint)target, (uint)framebuffer);
		public FramebufferErrorCode CheckFramebufferStatus(FramebufferTarget target) => (FramebufferErrorCode)GL.glCheckFramebufferStatus((uint)target);

		public void FramebufferTexture2D(FramebufferTarget target, FramebufferAttachment attachment, TextureTarget textureTarget, int texture, int level)
		{
			GL.glFramebufferTexture2D((uint)target, (uint)attachment, (uint)textureTarget, (uint)texture, level);
		}

		public void FramebufferRenderbuffer(FramebufferTarget target, FramebufferAttachment attachment, RenderbufferTarget renderbufferTarget, int renderbuffer)
		{
			GL.glFramebufferRenderbuffer((uint)target, (uint)attachment, (uint)renderbufferTarget, (uint)renderbuffer);
		}

		public void FramebufferParameteri(FramebufferTarget target, FramebufferDefaultParameter name, int value) => GL.glFramebufferParameteri((uint)target, (uint)name, value);
		public void DrawBuffer(DrawBufferMode buffer) => GL.glDrawBuffer((uint)buffer);
		public void DrawBuffers(int count, DrawBuffersEnum* buffers) => GL.glDrawBuffers(count, (uint*)buffers);
		public void ReadBuffer(ReadBufferMode source) => GL.glReadBuffer((uint)source);

		public void ReadPixels(int x, int y, int width, int height, PixelFormat format, PixelType type, void* pixels)
		{
			GL.glReadPixels(x, y, width, height, (uint)format, (uint)type, pixels);
		}

		public void BlitFramebuffer(int sourceX0, int sourceY0, int sourceX1, int sourceY1, int destinationX0, int destinationY0, int destinationX1, int destinationY1, ClearBufferMask mask, BlitFramebufferFilter filter)
		{
			GL.glBlitFramebuffer(sourceX0, sourceY0, sourceX1, sourceY1, destinationX0, destinationY0, destinationX1, destinationY1, (uint)mask, (uint)filter);
		}

		public int GenRenderbuffer()
		{
			uint renderbuffer;
			GL.glGenRenderbuffers(1, &renderbuffer);
			return (int)renderbuffer;
		}

		public void DeleteRenderbuffer(int renderbuffer)
		{
			uint name = (uint)renderbuffer;
			GL.glDeleteRenderbuffers(1, &name);
		}

		public void BindRenderbuffer(RenderbufferTarget target, int renderbuffer) => GL.glBindRenderbuffer((uint)target, (uint)renderbuffer);

		public void RenderbufferStorage(RenderbufferTarget target, RenderbufferStorage internalFormat, int width, int height)
		{
			GL.glRenderbufferStorage((uint)target, (uint)internalFormat, width, height);
		}

		#endregion

		#region Shaders and programs

		public int CreateShader(ShaderType type) => (int)GL.glCreateShader((uint)type);
		public void DeleteShader(int shader) => GL.glDeleteShader((uint)shader);

		public void ShaderSource(int shader, string source)
		{
			int length = Encoding.UTF8.GetByteCount(source);
			byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(length + 1);
			try
			{
				Encoding.UTF8.GetBytes(source, 0, source.Length, rented, 0);
				rented[length] = 0;
				fixed (byte* text = rented)
				{
					byte* pointer = text;
					GL.glShaderSource((uint)shader, 1, &pointer, &length);
				}
			}
			finally
			{
				System.Buffers.ArrayPool<byte>.Shared.Return(rented);
			}
		}

		public void CompileShader(int shader) => GL.glCompileShader((uint)shader);

		public void GetShader(int shader, ShaderParameter name, out int value)
		{
			int result = 0;
			GL.glGetShaderiv((uint)shader, (uint)name, &result);
			value = result;
		}

		public string GetShaderInfoLog(int shader)
		{
			int length = 0;
			GL.glGetShaderiv((uint)shader, InfoLogLength, &length);
			if (length <= 0)
			{
				return string.Empty;
			}

			byte[] buffer = new byte[length];
			int written = 0;
			fixed (byte* text = buffer)
			{
				GL.glGetShaderInfoLog((uint)shader, length, &written, text);
			}

			return Encoding.UTF8.GetString(buffer, 0, Math.Max(0, Math.Min(written, length)));
		}

		public int CreateProgram() => (int)GL.glCreateProgram();
		public void DeleteProgram(int program) => GL.glDeleteProgram((uint)program);
		public void AttachShader(int program, int shader) => GL.glAttachShader((uint)program, (uint)shader);
		public void DetachShader(int program, int shader) => GL.glDetachShader((uint)program, (uint)shader);
		public void LinkProgram(int program) => GL.glLinkProgram((uint)program);
		public void UseProgram(int program) => GL.glUseProgram((uint)program);

		public void GetProgram(int program, GetProgramParameterName name, out int value)
		{
			int result = 0;
			GL.glGetProgramiv((uint)program, (uint)name, &result);
			value = result;
		}

		public string GetProgramInfoLog(int program)
		{
			int length = 0;
			GL.glGetProgramiv((uint)program, InfoLogLength, &length);
			if (length <= 0)
			{
				return string.Empty;
			}

			byte[] buffer = new byte[length];
			int written = 0;
			fixed (byte* text = buffer)
			{
				GL.glGetProgramInfoLog((uint)program, length, &written, text);
			}

			return Encoding.UTF8.GetString(buffer, 0, Math.Max(0, Math.Min(written, length)));
		}

		public void ProgramParameter(int program, ProgramParameterName name, int value) => GL.glProgramParameteri((uint)program, (uint)name, value);

		public void GetProgramBinary(int program, int bufferSize, out int length, out BinaryFormat format, void* binary)
		{
			int written = 0;
			uint binaryFormat = 0;
			GL.glGetProgramBinary((uint)program, bufferSize, &written, &binaryFormat, binary);
			length = written;
			format = (BinaryFormat)binaryFormat;
		}

		public void ProgramBinary(int program, BinaryFormat format, void* binary, int length) => GL.glProgramBinary((uint)program, (uint)format, binary, length);

		public void BindAttribLocation(int program, int index, string name)
		{
			fixed (byte* text = NullTerminated(name))
			{
				GL.glBindAttribLocation((uint)program, (uint)index, text);
			}
		}

		public int GetAttribLocation(int program, string name)
		{
			fixed (byte* text = NullTerminated(name))
			{
				return GL.glGetAttribLocation((uint)program, text);
			}
		}

		public int GetUniformLocation(int program, string name)
		{
			fixed (byte* text = NullTerminated(name))
			{
				return GL.glGetUniformLocation((uint)program, text);
			}
		}

		public string GetActiveUniform(int program, int index, out int size, out ActiveUniformType type)
		{
			int maxLength = 0;
			GL.glGetProgramiv((uint)program, ActiveUniformMaxLength, &maxLength);
			int capacity = maxLength <= 0 ? 1 : maxLength * 2;
			byte[] buffer = new byte[capacity];
			int written = 0;
			int uniformSize = 0;
			uint uniformType = 0;
			fixed (byte* text = buffer)
			{
				GL.glGetActiveUniform((uint)program, (uint)index, capacity, &written, &uniformSize, &uniformType, text);
			}

			size = uniformSize;
			type = (ActiveUniformType)uniformType;
			return Encoding.UTF8.GetString(buffer, 0, Math.Max(0, Math.Min(written, capacity)));
		}

		public void MaxShaderCompilerThreads(uint count, bool khr)
		{
			delegate* unmanaged<uint, void> function = khr ? GL.glMaxShaderCompilerThreadsKHR : GL.glMaxShaderCompilerThreadsARB;
			if (function == null)
			{
				throw new NotSupportedException("The driver has no " + (khr ? "glMaxShaderCompilerThreadsKHR" : "glMaxShaderCompilerThreadsARB") + ".");
			}

			function(count);
		}

		public void Uniform1i(int location, int value) => GL.glUniform1i(location, value);
		public void Uniform1ui(int location, uint value) => GL.glUniform1ui(location, value);
		public void Uniform1f(int location, float value) => GL.glUniform1f(location, value);
		public void Uniform2i(int location, int x, int y) => GL.glUniform2i(location, x, y);
		public void Uniform2f(int location, float x, float y) => GL.glUniform2f(location, x, y);
		public void Uniform3i(int location, int x, int y, int z) => GL.glUniform3i(location, x, y, z);
		public void Uniform3f(int location, float x, float y, float z) => GL.glUniform3f(location, x, y, z);
		public void Uniform4i(int location, int x, int y, int z, int w) => GL.glUniform4i(location, x, y, z, w);
		public void Uniform4ui(int location, uint x, uint y, uint z, uint w) => GL.glUniform4ui(location, x, y, z, w);
		public void Uniform4f(int location, float x, float y, float z, float w) => GL.glUniform4f(location, x, y, z, w);
		public void Uniform1iv(int location, int count, int* values) => GL.glUniform1iv(location, count, values);
		public void Uniform1fv(int location, int count, float* values) => GL.glUniform1fv(location, count, values);
		public void Uniform4fv(int location, int count, float* values) => GL.glUniform4fv(location, count, values);
		public void UniformMatrix4fv(int location, int count, bool transpose, float* values) => GL.glUniformMatrix4fv(location, count, Boolean(transpose), values);

		#endregion

		#region Drawing and compute

		public void DrawArrays(PrimitiveType mode, int first, int count) => GL.glDrawArrays((uint)mode, first, count);
		public void DrawArraysIndirect(PrimitiveType mode, IntPtr indirect) => GL.glDrawArraysIndirect((uint)mode, (void*)indirect);
		public void DrawElements(PrimitiveType mode, int count, DrawElementsType type, IntPtr indices) => GL.glDrawElements((uint)mode, count, (uint)type, (void*)indices);

		public void DrawElementsBaseVertex(PrimitiveType mode, int count, DrawElementsType type, IntPtr indices, int baseVertex)
		{
			GL.glDrawElementsBaseVertex((uint)mode, count, (uint)type, (void*)indices, baseVertex);
		}

		public void DrawElementsIndirect(PrimitiveType mode, DrawElementsType type, IntPtr indirect) => GL.glDrawElementsIndirect((uint)mode, (uint)type, (void*)indirect);

		public void DrawElementsInstancedBaseVertexBaseInstance(PrimitiveType mode, int count, DrawElementsType type, IntPtr indices, int instanceCount, int baseVertex, int baseInstance)
		{
			GL.glDrawElementsInstancedBaseVertexBaseInstance((uint)mode, count, (uint)type, (void*)indices, instanceCount, baseVertex, (uint)baseInstance);
		}

		public void MultiDrawElementsBaseVertex(PrimitiveType mode, int* counts, DrawElementsType type, IntPtr* indices, int drawCount, int* baseVertices)
		{
			GL.glMultiDrawElementsBaseVertex((uint)mode, counts, (uint)type, (void**)indices, drawCount, baseVertices);
		}

		public void MultiDrawElementsIndirect(PrimitiveType mode, DrawElementsType type, IntPtr indirect, int drawCount, int stride)
		{
			GL.glMultiDrawElementsIndirect((uint)mode, (uint)type, (void*)indirect, drawCount, stride);
		}

		public void MultiDrawElementsIndirectCount(PrimitiveType mode, DrawElementsType type, IntPtr indirect, IntPtr drawCount, int maxDrawCount, int stride)
		{
			GL.glMultiDrawElementsIndirectCount((uint)mode, (uint)type, (void*)indirect, drawCount, maxDrawCount, stride);
		}

		public void DispatchCompute(int groupsX, int groupsY, int groupsZ) => GL.glDispatchCompute((uint)groupsX, (uint)groupsY, (uint)groupsZ);
		public void DispatchComputeIndirect(IntPtr indirect) => GL.glDispatchComputeIndirect(indirect);

		#endregion

		#region Queries and sync

		public void GenQueries(int count, int* ids) => GL.glGenQueries(count, (uint*)ids);
		public void DeleteQueries(int count, int* ids) => GL.glDeleteQueries(count, (uint*)ids);
		public void BeginQuery(QueryTarget target, int id) => GL.glBeginQuery((uint)target, (uint)id);
		public void EndQuery(QueryTarget target) => GL.glEndQuery((uint)target);
		public void QueryCounter(int id, QueryCounterTarget target) => GL.glQueryCounter((uint)id, (uint)target);

		public void GetQueryObject(int id, GetQueryObjectParam name, out int value)
		{
			int result = 0;
			GL.glGetQueryObjectiv((uint)id, (uint)name, &result);
			value = result;
		}

		public void GetQueryObject(int id, GetQueryObjectParam name, out long value)
		{
			long result = 0;
			GL.glGetQueryObjecti64v((uint)id, (uint)name, &result);
			value = result;
		}

		public IntPtr FenceSync(SyncCondition condition, WaitSyncFlags flags) => GL.glFenceSync((uint)condition, (uint)flags);

		public WaitSyncStatus ClientWaitSync(IntPtr sync, ClientWaitSyncFlags flags, long timeout)
		{
			return (WaitSyncStatus)GL.glClientWaitSync(sync, (uint)flags, (ulong)timeout);
		}

		public void DeleteSync(IntPtr sync) => GL.glDeleteSync(sync);

		#endregion

		private static byte Boolean(bool value) => value ? (byte)1 : (byte)0;

		private static byte[] NullTerminated(string text)
		{
			byte[] bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
			Encoding.UTF8.GetBytes(text, 0, text.Length, bytes, 0);
			return bytes;
		}
	}
}

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace LELEngine
{
	public enum LogType
	{
		Log,
		Warning,
		Error,
		Exception
	}

	/// <summary>How much of the call stack a log message records (<see cref="Debug.SetStackTraceLogType" />, Unity's).</summary>
	public enum StackTraceLogType
	{
		None,

		/// <summary>The game's and the engine's frames, without the .NET runtime and third-party libraries.</summary>
		ScriptOnly,

		Full
	}

	/// <summary>
	///     Engine log. Writes to the console and raises <see cref="MessageLogged" /> so hosts (the editor console)
	///     can collect messages. Exceptions thrown by component callbacks are reported here instead of escaping
	///     the game loop. Every message records the call stack that logged it (<see cref="SetStackTraceLogType" />); warnings,
	///     errors and exceptions are written out with it, on the lines after the message (<see cref="WritesStackTrace" />),
	///     plain messages alone. The editor's console keeps every message's stack and shows it on demand.
	/// </summary>
	public static class Debug
	{
		#region PublicFields

		/// <summary>Message, stack trace (may be null), type, context object (may be null).</summary>
		public static event Action<string, string, LogType, object> MessageLogged;

		/// <summary>
		///     Where the log text is written (null: <see cref="Console.Out" />). A host's console log writer
		///     (<see cref="ConsoleLogWriter" />) points it past itself: the messages carry their stack already, and the editor's
		///     console gets them from <see cref="MessageLogged" />.
		/// </summary>
		public static TextWriter Output;

		#endregion

		#region PrivateFields

		private static readonly StackTraceLogType[] stackTraceTypes = { StackTraceLogType.ScriptOnly, StackTraceLogType.ScriptOnly, StackTraceLogType.ScriptOnly, StackTraceLogType.ScriptOnly };

		/// <summary>Namespaces of the frames <see cref="StackTraceLogType.ScriptOnly" /> leaves out.</summary>
		private static readonly string[] libraryNamespaces = { "System", "Microsoft", "Internal", "LELEngine.Interop", "Hexa", "Silk", "Mono.Cecil" };

		#endregion

		#region PublicMethods

		public static void Log(object message, object context = null)
		{
			Write(message?.ToString(), null, LogType.Log, context);
		}

		public static void LogWarning(object message, object context = null)
		{
			Write(message?.ToString(), null, LogType.Warning, context);
		}

		public static void LogError(object message, object context = null)
		{
			Write(message?.ToString(), null, LogType.Error, context);
		}

		/// <summary>The exception's message and stack trace, then its inner exceptions' (the innermost of a reflection call is the one reported).</summary>
		public static void LogException(Exception exception, object context = null)
		{
			Exception inner = exception is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : exception;
			string stackTrace = inner.StackTrace;
			for (Exception cause = inner.InnerException; cause != null; cause = cause.InnerException)
			{
				stackTrace += "\n--- Caused by " + cause.GetType().Name + ": " + cause.Message + "\n" + cause.StackTrace;
			}

			Write(inner.GetType().Name + ": " + inner.Message, stackTrace, LogType.Exception, context);
		}

		/// <summary>How much of the call stack messages of this type record (ScriptOnly by default, as Unity's).</summary>
		/// <summary>
		///     Whether text logs (log files, a batch run's or CI's output, the player's log) write a message's call stack after
		///     it: for warnings, errors and exceptions. Plain messages go alone: a stack after every progress line (a test's
		///     result, a build step) buried the log in lines that tell nothing (a CI build's output was 94 % stack frames).
		/// </summary>
		public static bool WritesStackTrace(LogType type)
		{
			return type != LogType.Log;
		}

		public static StackTraceLogType GetStackTraceLogType(LogType type)
		{
			return stackTraceTypes[(int)type];
		}

		public static void SetStackTraceLogType(LogType type, StackTraceLogType value)
		{
			stackTraceTypes[(int)type] = value;
		}

		/// <summary>
		///     The current call stack in the format of exception stack traces ("   at Type.Method(...) in file:line N"),
		///     from the first caller that is not Debug's and not one <paramref name="skipCaller" /> skips (a host's console
		///     capture: its own and the runtime's writer frames); null for <see cref="StackTraceLogType.None" />.
		/// </summary>
		public static string CaptureStackTrace(StackTraceLogType mode, Predicate<Type> skipCaller)
		{
			if (mode == StackTraceLogType.None)
			{
				return null;
			}

			var builder = new StringBuilder();
			bool caller = false;
			foreach (StackFrame frame in new StackTrace(1, true).GetFrames())
			{
				MethodBase method = frame.GetMethod();
				Type declaring = method?.DeclaringType;
				if (!caller)
				{
					// Debug's own frames (and a wrapper's call into them) are not the caller.
					if (declaring == typeof(Debug) || (declaring != null && skipCaller != null && skipCaller(declaring)))
					{
						continue;
					}

					caller = true;
				}

				if (method == null || (mode == StackTraceLogType.ScriptOnly && IsLibrary(declaring)))
				{
					continue;
				}

				if (builder.Length > 0)
				{
					builder.Append('\n');
				}

				builder.Append("   at ");
				AppendMethod(builder, method);
				string file = frame.GetFileName();
				if (file != null)
				{
					builder.Append(" in ").Append(file).Append(":line ").Append(frame.GetFileLineNumber());
				}
			}

			return builder.Length > 0 ? builder.ToString() : null;
		}

		#endregion

		#region PrivateMethods

		private static void Write(string message, string stackTrace, LogType type, object context)
		{
			// An exception's own stack, else the caller's as this type records it: written out with a warning, an error or an
			// exception (log files, batch runs, the player's log), and to the subscribers for every message (the editor's
			// console folds it away). Not captured for a plain message nobody keeps.
			bool writesStack = WritesStackTrace(type);
			if (stackTrace == null && (writesStack || MessageLogged != null))
			{
				stackTrace = CaptureStackTrace(stackTraceTypes[(int)type], null);
			}

			string prefix = type == LogType.Log ? "" : "[" + type + "] ";
			(Output ?? Console.Out).WriteLine(prefix + message + (writesStack && stackTrace != null ? "\n" + stackTrace : ""));
			MessageLogged?.Invoke(message, stackTrace, type, context);
		}

		private static bool IsLibrary(Type type)
		{
			string space = type?.Namespace;
			if (space == null)
			{
				return false;
			}

			foreach (string library in libraryNamespaces)
			{
				if (space.StartsWith(library, StringComparison.Ordinal) && (space.Length == library.Length || space[library.Length] == '.'))
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>Type.Method(ParameterType name, ...) as .NET writes it in exception stack traces.</summary>
		private static void AppendMethod(StringBuilder builder, MethodBase method)
		{
			Type declaring = method.DeclaringType;
			if (declaring != null)
			{
				builder.Append(declaring.FullName?.Replace('+', '.') ?? declaring.Name).Append('.');
			}

			builder.Append(method.Name).Append('(');
			ParameterInfo[] parameters = method.GetParameters();
			for (int i = 0; i < parameters.Length; i++)
			{
				if (i > 0)
				{
					builder.Append(", ");
				}

				builder.Append(parameters[i].ParameterType.Name).Append(' ').Append(parameters[i].Name);
			}

			builder.Append(')');
		}

		#endregion
	}
}

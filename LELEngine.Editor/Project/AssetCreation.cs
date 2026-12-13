using System;
using System.Collections.Generic;
using System.IO;
using LELEngine.Serialization;

namespace LELEngine.Editor
{
	/// <summary>
	///     New asset files: what the Project panel's Create menu makes (a folder, scripts, a material, a VFX graph, a scene,
	///     a prefab, a UI document, ...) and a ScriptableObject asset of any class. The panel's Create popup and the
	///     automation's <c>create-asset</c> both make them here, the same way.
	/// </summary>
	internal static class AssetCreation
	{
		#region PublicFields

		/// <summary>The kind that makes a ScriptableObject asset of a class (the class is given apart).</summary>
		public const string ScriptableObjectKind = "ScriptableObject";

		/// <summary>The kinds the Create menu makes: the kind's name, its menu item, its file's extension ("" for a folder) and its default name.</summary>
		public static readonly IReadOnlyList<(string Kind, string Menu, string Extension, string DefaultName)> Kinds = new List<(string, string, string, string)>
		{
			("Folder", "Create Folder", "", "New Folder"),
			("Script", "Create C# Script", ".cs", "NewBehaviour"),
			("ScriptableObjectScript", "Create C# ScriptableObject Script", ".cs", "NewData"),
			("TestScript", "Create C# Test Script", ".cs", "NewTests"),
			("Prefab", "Create Prefab", Prefab.Extension, "NewPrefab"),
			("Material", "Create Material", Shaders.Material.Extension, "NewMaterial"),
			("PhysicsMaterial2D", "Create Physics Material 2D", PhysicsMaterial2D.Extension, "NewPhysicsMaterial"),
			("VFX", "Create Visual Effect Graph", LELEngine.VFX.VfxGraph.Extension, "NewVisualEffect"),
			("AnimatorController", "Create Animator Controller", LELEngine.Animation.AnimatorController.Extension, "NewAnimator"),
			("AnimationClip", "Create Animation Clip", LELEngine.Animation.AnimationClip.Extension, "NewClip"),
			("Timeline", "Create Timeline", LELEngine.Animation.TimelineAsset.Extension, "NewTimeline"),
			("InputConfiguration", "Create Input Configuration", ScriptableObjectAssets.Extension, "Input"),
			("Scene", "Create Scene", SceneSerializer.Extension, "NewScene"),
			("UXML", "Create UI Document (UXML)", ".uxml", "NewDocument"),
			("USS", "Create Style Sheet (USS)", ".uss", "NewStyle")
		};

		#endregion

		#region PublicMethods

		/// <summary>The extension of a kind's file ("" for a folder); null for no such kind.</summary>
		public static string ExtensionOf(string kind)
		{
			if (string.Equals(kind, ScriptableObjectKind, StringComparison.OrdinalIgnoreCase))
			{
				return ScriptableObjectAssets.Extension;
			}

			foreach ((string name, string _, string extension, string _) in Kinds)
			{
				if (string.Equals(name, kind, StringComparison.OrdinalIgnoreCase))
				{
					return extension;
				}
			}

			return null;
		}

		/// <summary>The kind's name as <see cref="Kinds" /> writes it (any case in); null for no such kind.</summary>
		public static string KindNamed(string kind)
		{
			if (string.Equals(kind, ScriptableObjectKind, StringComparison.OrdinalIgnoreCase))
			{
				return ScriptableObjectKind;
			}

			foreach ((string name, string _, string _, string _) in Kinds)
			{
				if (string.Equals(name, kind, StringComparison.OrdinalIgnoreCase))
				{
					return name;
				}
			}

			return null;
		}

		/// <summary>
		///     Makes an asset of a kind (<see cref="Kinds" />, or <see cref="ScriptableObjectKind" /> with
		///     <paramref name="type" />) named <paramref name="name" /> in <paramref name="folder" /> (an asset path; "" is the
		///     Assets folder), and imports it. Returns the asset path of what it made (a script is named after its class; a
		///     folder's path for a folder). Throws <see cref="ArgumentException" /> for a bad name or kind and
		///     <see cref="InvalidOperationException" /> when the file exists.
		/// </summary>
		public static string Create(EditorApplication editor, string kind, string folder, string name, Type type = null)
		{
			if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
			{
				throw new ArgumentException("Invalid name.");
			}

			folder = (folder ?? "").Replace('\\', '/').Trim('/');
			string target;
			switch (KindNamed(kind))
			{
				case "Folder":
					target = Absolute(editor, Combine(folder, name));
					Directory.CreateDirectory(target);
					break;
				case "Script":
				{
					string className = ScriptClassName(name);
					target = Absolute(editor, Combine(folder, className + ".cs"));
					EnsureNew(target);
					File.WriteAllText(target, ScriptTemplate(className));
					break;
				}
				case "TestScript":
				{
					// Tests live in a Tests folder (Game.Tests.dll): one is made here when this folder is not in one.
					string testClass = ScriptClassName(name);
					string testFolder = BuildDependencies.IsTestAsset(Combine(folder, testClass + ".cs")) ? folder : Combine(folder, ProjectGenerator.TestsFolderName);
					Directory.CreateDirectory(Absolute(editor, testFolder));
					target = Absolute(editor, Combine(testFolder, testClass + ".cs"));
					EnsureNew(target);
					File.WriteAllText(target, TestRunnerWindow.TestScriptTemplate(testClass));
					break;
				}
				case "ScriptableObjectScript":
				{
					string dataClass = ScriptClassName(name);
					target = Absolute(editor, Combine(folder, dataClass + ".cs"));
					EnsureNew(target);
					File.WriteAllText(target, ScriptableObjectTemplate(dataClass));
					break;
				}
				case ScriptableObjectKind:
				{
					if (type == null || !typeof(ScriptableObject).IsAssignableFrom(type) || type.IsAbstract)
					{
						throw new ArgumentException("A ScriptableObject asset needs a concrete ScriptableObject class" + (type != null ? ": " + type.Name + " is not one" : "") + ".");
					}

					target = Absolute(editor, Combine(folder, name + ScriptableObjectAssets.Extension));
					EnsureNew(target);
					ScriptableObject asset = ScriptableObject.CreateInstance(type);
					try
					{
						asset.Reset();
					}
					catch (Exception e)
					{
						Debug.LogException(e);
					}

					ScriptableObjectAssets.Save(asset, AssetDatabase.ToAssetPath(target));
					break;
				}
				case "Material":
				{
					target = Absolute(editor, Combine(folder, name + Shaders.Material.Extension));
					EnsureNew(target);
					var material = new Shaders.Material(InternalStorage.GetOrCreateShader(Shaders.Material.DefaultShaderPath));
					if (!material.HasProperty("Color"))
					{
						material.SetColor("Color", new LELEngine.Mathematics.Color4(0.8f, 0.8f, 0.8f, 1f));
					}

					material.Save(AssetDatabase.ToAssetPath(target));
					InternalStorage.RegisterMaterial(material);
					break;
				}
				case "PhysicsMaterial2D":
					target = Absolute(editor, Combine(folder, name + PhysicsMaterial2D.Extension));
					EnsureNew(target);
					new PhysicsMaterial2D(name).Save(AssetDatabase.ToAssetPath(target));
					break;
				case "VFX":
				{
					target = Absolute(editor, Combine(folder, name + LELEngine.VFX.VfxGraph.Extension));
					EnsureNew(target);
					LELEngine.VFX.VfxGraph graph = LELEngine.VFX.VfxGraphBuilder.CreateDefault(name);
					graph.Save(AssetDatabase.ToAssetPath(target));
					break;
				}
				case "AnimatorController":
				{
					target = Absolute(editor, Combine(folder, name + LELEngine.Animation.AnimatorController.Extension));
					EnsureNew(target);
					LELEngine.Animation.AnimatorController controller = LELEngine.Animation.AnimatorController.CreateDefault(name);
					controller.Save(AssetDatabase.ToAssetPath(target));
					break;
				}
				case "AnimationClip":
				{
					target = Absolute(editor, Combine(folder, name + LELEngine.Animation.AnimationClip.Extension));
					EnsureNew(target);
					var clip = new LELEngine.Animation.AnimationClip { name = name };
					clip.Save(AssetDatabase.ToAssetPath(target));
					break;
				}
				case "Timeline":
					target = Absolute(editor, Combine(folder, name + LELEngine.Animation.TimelineAsset.Extension));
					EnsureNew(target);
					new LELEngine.Animation.TimelineAsset { name = name }.Save(AssetDatabase.ToAssetPath(target));
					break;
				case "InputConfiguration":
				{
					target = Absolute(editor, Combine(folder, name + ScriptableObjectAssets.Extension));
					EnsureNew(target);
					var configuration = ScriptableObject.CreateInstance<LELEngine.InputSystem.InputConfiguration>();
					configuration.Reset();
					ScriptableObjectAssets.Save(configuration, AssetDatabase.ToAssetPath(target));
					break;
				}
				case "Scene":
					target = Absolute(editor, Combine(folder, name + SceneSerializer.Extension));
					EnsureNew(target);
					SceneSerializer.Save(DefaultScene.Create(editor.Project), target);
					break;
				case "Prefab":
					target = Absolute(editor, Combine(folder, name + Prefab.Extension));
					EnsureNew(target);
					target = Absolute(editor, editor.CreateEmptyPrefab(folder, name));
					break;
				case "UXML":
				{
					target = Absolute(editor, Combine(folder, name + ".uxml"));
					EnsureNew(target);
					File.WriteAllText(target,
						"<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n" +
						"    <Style src=\"" + name + ".uss\" />\n" +
						"    <ui:VisualElement name=\"root\" class=\"root\">\n" +
						"        <ui:Label text=\"Hello\" />\n" +
						"    </ui:VisualElement>\n" +
						"</ui:UXML>\n");
					string sheet = Absolute(editor, Combine(folder, name + ".uss"));
					if (!File.Exists(sheet))
					{
						File.WriteAllText(sheet, ".root {\n    flex-grow: 1;\n}\n");
					}

					break;
				}
				case "USS":
					target = Absolute(editor, Combine(folder, name + ".uss"));
					EnsureNew(target);
					File.WriteAllText(target, ".root {\n    flex-grow: 1;\n}\n");
					break;
				default:
					throw new ArgumentException($"No kind of asset '{kind}': " + string.Join(", ", AllKindNames()) + ".");
			}

			AssetDatabase.Refresh(true);
			editor.NotifyAssetsChanged();
			return AssetDatabase.ToAssetPath(target);
		}

		#endregion

		#region PrivateMethods

		private static IEnumerable<string> AllKindNames()
		{
			foreach ((string name, string _, string _, string _) in Kinds)
			{
				yield return name;
			}

			yield return ScriptableObjectKind;
		}

		private static void EnsureNew(string path)
		{
			if (File.Exists(path))
			{
				throw new InvalidOperationException("A file with this name already exists.");
			}
		}

		private static string ScriptClassName(string name)
		{
			var builder = new System.Text.StringBuilder();
			foreach (char c in name)
			{
				if (char.IsLetterOrDigit(c) || c == '_')
				{
					builder.Append(c);
				}
			}

			string result = builder.Length > 0 ? builder.ToString() : "NewBehaviour";
			return char.IsDigit(result[0]) ? "_" + result : result;
		}

		private static string ScriptTemplate(string className)
		{
			return "using LELEngine;\nusing LELEngine.Mathematics;\n\npublic class " + className + " : Behaviour\n{\n" +
				"\tpublic float Speed = 1f;\n\n" +
				"\t[SerializeField] private Vector3 offset;\n\n" +
				"\tpublic override void Start()\n\t{\n\t}\n\n" +
				"\tpublic override void Update()\n\t{\n\t}\n}\n";
		}

		private static string ScriptableObjectTemplate(string className)
		{
			return "using System.Collections.Generic;\nusing LELEngine;\nusing LELEngine.Mathematics;\n\n" +
				"[CreateAssetMenu(fileName = \"New" + className + "\", menuName = \"Data/" + className + "\")]\n" +
				"public class " + className + " : ScriptableObject\n{\n" +
				"\tpublic string displayName = \"\";\n\n" +
				"\tpublic float value = 1f;\n\n" +
				"\tpublic List<string> tags = new List<string>();\n}\n";
		}

		private static string Absolute(EditorApplication editor, string relative)
		{
			return relative.Length == 0 ? editor.Project.AssetsPath : Path.Combine(editor.Project.AssetsPath, relative.Replace('/', Path.DirectorySeparatorChar));
		}

		private static string Combine(string a, string b)
		{
			return a.Length == 0 ? b : a + "/" + b;
		}

		#endregion
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using Hexa.NET.ImGui;
using LELEngine.Audio;
using NVector2 = System.Numerics.Vector2;

namespace LELEngine.Editor.Audio
{
	/// <summary>The browser panels: Events (folder tree), Banks, Parameters (global) and Assets (the project's audio files).</summary>
	internal sealed partial class AudioStudio
	{
		#region PrivateFields

		private string eventsSearch = "";
		private string assetsSearch = "";
		private readonly HashSet<string> collapsedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private AudioProject browserProject;
		private int browserVersion;
		private EventFolder eventRoot;
		private readonly List<EventRow> eventRows = new();
		private readonly List<EventRow> matchingEvents = new();
		private string eventFilter;
		private List<string> audioAssets;
		private int audioAssetsVersion = -1;
		private List<string> indexedAssets;
		private readonly List<string> matchingAssets = new();
		private readonly Dictionary<string, AssetRow> assetRows = new(StringComparer.Ordinal);
		private string assetFilter;
		private int activeAssetRow = -1;
		private string draggedEventId;
		private static string draggedClipPath;
		private EventInstance assetPreview;

		#endregion

		#region PrivateMethods

		// ---------------------------------------------------------------- events

		private void DrawEventsPanel()
		{
			if (ImGui.Begin("Events", ref showEvents))
			{
				if (Project == null)
				{
					ImGui.TextDisabled("No project open.");
				}
				else
				{
					ImGui.SetNextItemWidth(-62);
					EditorGui.InputTextWithHint("##search", "Search events", ref eventsSearch, 128);
					ImGui.SameLine();
					if (EditorGui.Button("+ Event")) RequestNewEvent(SelectedEvent?.Folder);
					ImGui.Separator();
					if (ImGui.BeginChild("##events_tree", NVector2.Zero))
					{
						if (Project.Events.Count == 0 && Project.Folders.Count == 0)
						{
							ImGui.PushTextWrapPos(0f);
							ImGui.TextDisabled("No events yet: + Event, or right click here.");
							ImGui.PopTextWrapPos();
						}

						DrawEventTree();
						// Empty space: deselect, context menu for the root.
						NVector2 rest = ImGui.GetContentRegionAvail();
						EditorGui.InvisibleButton("##events_rest", new NVector2(Math.Max(1f, rest.X), Math.Max(24f, rest.Y)));
						if (EditorGui.BeginPopupContextItem("##events_root_menu"))
						{
							if (EditorMenu.Item("New Event...")) RequestNewEvent(null);
							if (EditorMenu.Item("New Folder...")) openNewFolderPopup = true;
							ImGui.EndPopup();
						}

						EventDropTarget("");
					}

					ImGui.EndChild();
				}
			}

			ImGui.End();
		}

		private sealed class EventFolder
		{
			public readonly string Path;
			public readonly string Label;
			public readonly string Menu;
			public readonly List<EventFolder> Children = new();
			public readonly List<EventRow> Events = new();

			public EventFolder(string path)
			{
				Path = path;
				Label = path.Substring(path.LastIndexOf('/') + 1) + "##folder_" + path;
				Menu = "##folder_menu_" + path;
			}
		}

		private sealed class EventRow
		{
			public readonly AudioEvent Event;
			public readonly string Name;
			public readonly string Label;
			public readonly string SearchLabel;
			public readonly string Menu;

			public EventRow(AudioEvent item, AudioBank bank)
			{
				Event = item;
				Name = item.Name;
				string suffix = "##event_" + item.Id;
				if (bank != null && bank.Id != AudioProject.MasterBankId) suffix = "   [" + bank.Name + "]" + suffix;
				Label = Name + suffix;
				SearchLabel = item.Path + suffix;
				Menu = "##event_menu_" + item.Id;
			}
		}

		// Edits, undo/redo and external reloads all advance the document version.
		// Build the folder tree once, keeping the project order separately for search results.
		private void IndexEvents()
		{
			eventRoot = new EventFolder("");
			var folders = new Dictionary<string, EventFolder>(StringComparer.OrdinalIgnoreCase) { [""] = eventRoot };
			foreach (string path in Project.AllFolders())
			{
				int slash = path.LastIndexOf('/');
				var folder = new EventFolder(path);
				folders.Add(path, folder);
				folders[slash < 0 ? "" : path.Substring(0, slash)].Children.Add(folder);
			}

			eventRows.Clear();
			foreach (AudioEvent item in Project.Events)
			{
				var row = new EventRow(item, Project.FindBank(item.BankId));
				eventRows.Add(row);
				if (!folders.TryGetValue(item.Folder, out EventFolder folder)) folder = eventRoot;
				folder.Events.Add(row);
			}

			foreach (EventFolder folder in folders.Values)
			{
				folder.Events.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
			}

			matchingEvents.Clear();
			eventFilter = null;
			browserVersion = Project.Version;
			browserProject = Project;
		}

		private void DrawEventTree()
		{
			if (browserProject != Project || browserVersion != Project.Version) IndexEvents();
			RefreshLiveCounts();
			if (string.IsNullOrWhiteSpace(eventsSearch))
			{
				DrawFolder(eventRoot, 0);
				return;
			}

			if (eventFilter != eventsSearch)
			{
				eventFilter = eventsSearch;
				matchingEvents.Clear();
				foreach (EventRow row in eventRows)
				{
					if (row.Event.Path.Contains(eventFilter, StringComparison.OrdinalIgnoreCase)) matchingEvents.Add(row);
				}
			}
			foreach (EventRow row in matchingEvents) DrawEventLeaf(row, true);
		}

		private void DrawFolder(EventFolder folder, int depth)
		{
			if (depth > 32) return;
			foreach (EventFolder child in folder.Children)
			{
				string subfolder = child.Path;
				ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnDoubleClick;
				ImGui.SetNextItemOpen(!collapsedFolders.Contains(subfolder), ImGuiCond.Always);
				bool open = EditorGui.TreeNodeEx(child.Label, flags);
				if (ImGui.IsItemToggledOpen())
				{
					if (open) collapsedFolders.Remove(subfolder);
					else collapsedFolders.Add(subfolder);
				}

				if (EditorGui.BeginPopupContextItem(child.Menu)) DrawFolderMenu(subfolder);

				EventDropTarget(subfolder);
				if (open)
				{
					DrawFolder(child, depth + 1);
					ImGui.TreePop();
				}
			}

			foreach (EventRow row in folder.Events) DrawEventLeaf(row, false);
		}

		private void DrawFolderMenu(string subfolder)
		{
			if (EditorMenu.Item("New Event Here...")) RequestNewEvent(subfolder);
			if (EditorMenu.Item("New Subfolder..."))
			{
				newFolderPath = subfolder + "/Folder";
				openNewFolderPopup = true;
			}

			ImGui.Separator();
			if (EditorMenu.Item("Delete Folder", "", false, Project.Events.TrueForAll(e => !e.Folder.StartsWith(subfolder, StringComparison.OrdinalIgnoreCase))))
			{
				Edit("Delete folder", () => Project.Folders.RemoveAll(f => f == subfolder || f.StartsWith(subfolder + "/", StringComparison.OrdinalIgnoreCase)));
			}
			ImGui.EndPopup();
		}

		private void DrawEventLeaf(EventRow row, bool fullPath)
		{
			AudioEvent audioEvent = row.Event;
			bool selected = selectedEventId == audioEvent.Id;
			ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
			if (selected)
			{
				flags |= ImGuiTreeNodeFlags.Selected;
			}

			EditorGui.TreeNodeEx(fullPath ? row.SearchLabel : row.Label, flags);
			if (EditorGui.IsItemClicked() || (EditorGui.IsItemClicked(ImGuiMouseButton.Right) && !selected))
			{
				SelectEvent(audioEvent.Id);
			}

			// The game plays it (live preview): a cyan play mark with the instance count.
			if (ImGui.IsItemVisible() && audioEvent.Id != null && liveCounts.TryGetValue(audioEvent.Id, out int playing))
			{
				NVector2 itemMax = ImGui.GetItemRectMax();
				NVector2 itemMin = ImGui.GetItemRectMin();
				ImDrawListPtr draw = ImGui.GetWindowDrawList();
				string count = playing.ToString();
				float countWidth = ImGui.CalcTextSize(count).X;
				float middle = (itemMin.Y + itemMax.Y) * 0.5f;
				float x = itemMax.X - countWidth - 18f;
				draw.AddTriangleFilled(new NVector2(x, middle - 5f), new NVector2(x, middle + 5f), new NVector2(x + 8f, middle), StudioUi.LivePlayhead);
				draw.AddText(new NVector2(x + 11f, middle - ImGui.GetTextLineHeight() * 0.5f), StudioUi.LivePlayhead, count);
			}

			if (ImGui.IsItemHovered())
			{
				AudioBank bank = Project.FindBank(audioEvent.BankId);
				EditorGui.SetTooltip(audioEvent.Path + "\n" + audioEvent.Tracks.Count + " tracks, bank " + (bank?.Name ?? "?") + "\nDrag onto a folder to move it.");
			}

			if (ImGui.BeginDragDropSource())
			{
				draggedEventId = audioEvent.Id;
				unsafe
				{
					ImGui.SetDragDropPayload(EventPayload, null, 0);
				}

				ImGui.TextUnformatted(audioEvent.Path);
				ImGui.EndDragDropSource();
			}

			if (EditorGui.BeginPopupContextItem(row.Menu)) DrawEventMenu(audioEvent);
		}

		private void DrawEventMenu(AudioEvent audioEvent)
		{
			if (EditorMenu.Item("Rename...")) RequestRename(Selection.Of(SelectionKind.Event, audioEvent.Id), audioEvent.Path);
			if (EditorMenu.Item("Duplicate")) DuplicateEvent(audioEvent);
			if (EditorMenu.Begin("Move to Bank"))
			{
				foreach (AudioBank other in Project.Banks)
				{
					if (EditorMenu.Item(other.Name, "", other.Id == audioEvent.BankId))
					{
						string id = other.Id;
						Edit("Move event to bank", () => audioEvent.BankId = id);
					}
				}

				EditorMenu.End();
			}

			if (EditorMenu.Item("Copy Path")) ImGui.SetClipboardText(audioEvent.Path);
			if (EditorMenu.Item("Copy GUID")) ImGui.SetClipboardText(audioEvent.Id);
			ImGui.Separator();
			if (EditorMenu.Item("Delete")) pendingDeleteEvent = audioEvent.Id;
			ImGui.EndPopup();
		}

		/// <summary>A folder (or the root) takes dragged events.</summary>
		private void EventDropTarget(string folder)
		{
			if (!ImGui.BeginDragDropTarget())
			{
				return;
			}

			if (!ImGui.AcceptDragDropPayload(EventPayload).IsNull && draggedEventId != null)
			{
				AudioEvent moved = Project.FindEvent(draggedEventId);
				draggedEventId = null;
				if (moved != null)
				{
					string path = string.IsNullOrEmpty(folder) ? moved.Name : folder + "/" + moved.Name;
					if (Project.FindEventByPath(path) == null)
					{
						Edit("Move event", () => moved.Path = path);
					}
					else
					{
						SetStatus("An event with that name exists in the folder already");
					}
				}
			}

			ImGui.EndDragDropTarget();
		}

		// ---------------------------------------------------------------- banks

		private void DrawBanksPanel()
		{
			if (ImGui.Begin("Banks", ref showBanks))
			{
				if (Project == null)
				{
					ImGui.TextDisabled("No project open.");
				}
				else
				{
					if (EditorGui.Button("+ Bank"))
					{
						var bank = new AudioBank { Id = AudioProject.NewId(), Name = UniqueBankName("New Bank"), AutoLoad = false };
						Edit("Add bank", () => Project.Banks.Add(bank));
						selection = Selection.Of(SelectionKind.Bank, bank.Id);
					}

					ImGui.SameLine();
					if (EditorGui.Button("Build Banks"))
					{
						BuildBanks(null);
					}

					if (ImGui.IsItemHovered())
					{
						EditorGui.SetTooltip("Writes every bank into Library/AudioBanks (what a game build ships under Data/Audio/Banks) and logs their sizes.");
					}

					ImGui.Separator();
					foreach (AudioBank bank in new List<AudioBank>(Project.Banks))
					{
						bool isMaster = bank.Id == AudioProject.MasterBankId;
						int count = Project.EventsOfBank(bank.Id).Count;
						bool selected = selection.Is(SelectionKind.Bank, bank.Id);
						string label = bank.Name + "   (" + count + (count == 1 ? " event" : " events") + (bank.AutoLoad ? ", loads at start" : "") + ")";
						if (EditorGui.Selectable(label + "##bank_" + bank.Id, selected))
						{
							selection = Selection.Of(SelectionKind.Bank, bank.Id);
						}

						if (EditorGui.IsItemDoubleClicked() && !isMaster)
						{
							RequestRename(Selection.Of(SelectionKind.Bank, bank.Id), bank.Name);
						}

						if (EditorGui.BeginPopupContextItem("##bank_menu_" + bank.Id))
						{
							if (EditorMenu.Item("Rename...", "", false, !isMaster)) RequestRename(Selection.Of(SelectionKind.Bank, bank.Id), bank.Name);
							bool autoLoad = bank.AutoLoad;
							if (EditorMenu.Item("Load At Start", "", autoLoad, !isMaster)) Edit("Toggle bank auto load", () => bank.AutoLoad = !autoLoad);
							ImGui.Separator();
							if (EditorMenu.Item("Delete", "", false, !isMaster))
							{
								Edit("Delete bank", () =>
								{
									foreach (AudioEvent audioEvent in Project.Events)
									{
										if (audioEvent.BankId == bank.Id) audioEvent.BankId = AudioProject.MasterBankId;
									}

									Project.Banks.Remove(bank);
								});
							}

							ImGui.EndPopup();
						}
					}

					ImGui.Spacing();
					ImGui.TextDisabled("Drag-free: assign events to banks from the event's context menu or the Deck.");
				}
			}

			ImGui.End();
		}

		private string UniqueBankName(string baseName)
		{
			string name = baseName;
			for (int i = 2; Project.FindBankByName(name) != null; i++)
			{
				name = baseName + " " + i;
			}

			return name;
		}

		// ---------------------------------------------------------------- global parameters

		private void DrawParametersPanel()
		{
			if (ImGui.Begin("Parameters", ref showParameters))
			{
				if (Project == null)
				{
					ImGui.TextDisabled("No project open.");
				}
				else
				{
					ImGui.TextDisabled("Global parameters: one value for the whole game (AudioSystem.SetGlobalParameter).");
					if (EditorGui.Button("+ Global Parameter"))
					{
						var parameter = new AudioParameter { Id = AudioProject.NewId(), Name = UniqueParameterName(null, "Parameter") };
						Edit("Add global parameter", () => Project.GlobalParameters.Add(parameter));
						selection = Selection.Of(SelectionKind.GlobalParameter, parameter.Id);
					}

					ImGui.Separator();
					foreach (AudioParameter parameter in new List<AudioParameter>(Project.GlobalParameters))
					{
						bool selected = selection.Is(SelectionKind.GlobalParameter, parameter.Id);
						string label = parameter.Name + "   " + parameter.Min.ToString("0.##") + " .. " + parameter.Max.ToString("0.##") + (parameter.BuiltIn != BuiltInParameter.None ? "  (" + parameter.BuiltIn + ")" : "");
						if (EditorGui.Selectable(label + "##gparam_" + parameter.Id, selected))
						{
							selection = Selection.Of(SelectionKind.GlobalParameter, parameter.Id);
						}

						if (EditorGui.BeginPopupContextItem("##gparam_menu_" + parameter.Id))
						{
							if (EditorMenu.Item("Rename...")) RequestRename(Selection.Of(SelectionKind.GlobalParameter, parameter.Id), parameter.Name);
							if (EditorMenu.Item("Delete")) Edit("Delete global parameter", () => Project.GlobalParameters.Remove(parameter));
							ImGui.EndPopup();
						}
					}

					if (Project.GlobalParameters.Count == 0)
					{
						ImGui.TextDisabled("None yet.");
					}
				}
			}

			ImGui.End();
		}

		private string UniqueParameterName(AudioEvent context, string baseName)
		{
			string name = baseName;
			for (int i = 2; Project.ParametersOf(context).Exists(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
			{
				name = baseName + " " + i;
			}

			return name;
		}

		// ---------------------------------------------------------------- snapshots

		private void DrawSnapshotsPanel()
		{
			if (ImGui.Begin("Snapshots", ref showSnapshots))
			{
				if (Project == null)
				{
					ImGui.TextDisabled("No project open.");
				}
				else
				{
					ImGui.TextDisabled("Mixer snapshots: bus volumes and effect values the game switches on (AudioSystem.StartSnapshot).");
					if (EditorGui.Button("+ Snapshot"))
					{
						var snapshot = new AudioSnapshot { Id = AudioProject.NewId(), Name = UniqueSnapshotName("Snapshot") };
						Edit("Add snapshot", () => Project.Snapshots.Add(snapshot));
						selection = Selection.Of(SelectionKind.Snapshot, snapshot.Id);
					}

					ImGui.SameLine();
					ImGui.TextDisabled("first in the list wins");
					ImGui.Separator();
					for (int i = 0; i < Project.Snapshots.Count; i++)
					{
						AudioSnapshot snapshot = Project.Snapshots[i];
						bool selected = selection.Is(SelectionKind.Snapshot, snapshot.Id);
						bool active = previewSnapshot != null && previewSnapshot.IsActive && previewSnapshot.Definition.Id == snapshot.Id;
						string label = snapshot.Name + "   (" + (snapshot.Mode == SnapshotMode.Blending ? "blending" : "overriding") + ", " + snapshot.Buses.Count + (snapshot.Buses.Count == 1 ? " bus" : " buses") + (active ? ", active" : "") + ")";
						if (EditorGui.Selectable(label + "##snapshot_" + snapshot.Id, selected, ImGuiSelectableFlags.AllowDoubleClick))
						{
							selection = Selection.Of(SelectionKind.Snapshot, snapshot.Id);
							if (EditorGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
							{
								RequestRename(Selection.Of(SelectionKind.Snapshot, snapshot.Id), snapshot.Name);
							}
						}

						if (EditorGui.BeginPopupContextItem("##snapshot_menu_" + snapshot.Id))
						{
							if (EditorMenu.Item("Rename...")) RequestRename(Selection.Of(SelectionKind.Snapshot, snapshot.Id), snapshot.Name);
							if (EditorMenu.Item("Move Up (higher priority)", "", false, i > 0))
							{
								int index = i;
								Edit("Reorder snapshots", () =>
								{
									Project.Snapshots.RemoveAt(index);
									Project.Snapshots.Insert(index - 1, snapshot);
								});
							}

							if (EditorMenu.Item("Move Down (lower priority)", "", false, i < Project.Snapshots.Count - 1))
							{
								int index = i;
								Edit("Reorder snapshots", () =>
								{
									Project.Snapshots.RemoveAt(index);
									Project.Snapshots.Insert(index + 1, snapshot);
								});
							}

							ImGui.Separator();
							if (EditorMenu.Item(active ? "Stop" : "Start"))
							{
								if (active) StopPreviewSnapshot();
								else StartPreviewSnapshot(snapshot);
							}

							ImGui.Separator();
							if (EditorMenu.Item("Delete"))
							{
								if (active) StopPreviewSnapshot();
								Edit("Delete snapshot", () => Project.Snapshots.Remove(snapshot));
								if (selected) selection = default;
							}

							ImGui.EndPopup();
						}
					}

					if (Project.Snapshots.Count == 0)
					{
						ImGui.TextDisabled("None yet. A snapshot scopes bus volumes and effect values; select one and tick buses in the Mixer.");
					}
				}
			}

			ImGui.End();
		}

		private string UniqueSnapshotName(string baseName)
		{
			string name = baseName;
			for (int i = 2; Project.FindSnapshotByName(name) != null; i++)
			{
				name = baseName + " " + i;
			}

			return name;
		}

		// ---------------------------------------------------------------- assets

		private List<string> AudioAssets()
		{
			if (audioAssets == null || audioAssetsVersion != editor.AssetsVersion)
			{
				audioAssets = AssetDatabase.GetAllAssetPaths(AudioClip.Extensions);
				audioAssetsVersion = editor.AssetsVersion;
			}

			return audioAssets;
		}

		private sealed class AssetRow
		{
			public readonly string Name;
			public readonly string Label;
			public readonly string Menu;
			private (long Frames, int Channels, int Rate) header;
			private string info;

			public AssetRow(string path)
			{
				Name = Path.GetFileName(path);
				Label = Name + "##asset_" + path;
				Menu = "##asset_menu_" + path;
			}

			public string Info(AudioClip clip)
			{
				if (clip == null || clip.Error != null) return "unreadable";
				// Reload and first decode may update the header without replacing the clip.
				var current = (clip.Frames, clip.Channels, clip.SampleRate);
				if (info == null || header != current)
				{
					header = current;
					info = FormatTime(clip.Duration) + "  " + (clip.Channels == 1 ? "mono" : "stereo") + " " + clip.SampleRate / 1000f + " kHz";
				}
				return info;
			}
		}

		private List<string> FilterAssets(List<string> paths)
		{
			if (indexedAssets != paths)
			{
				indexedAssets = paths;
				assetRows.Clear();
				matchingAssets.Clear();
				assetFilter = null;
				activeAssetRow = -1;
			}

			if (string.IsNullOrWhiteSpace(assetsSearch)) return paths;
			if (assetFilter != assetsSearch)
			{
				assetFilter = assetsSearch;
				matchingAssets.Clear();
				foreach (string path in paths)
				{
					if (path.Contains(assetFilter, StringComparison.OrdinalIgnoreCase)) matchingAssets.Add(path);
				}
			}
			return matchingAssets;
		}

		private void DrawAssetsPanel()
		{
			if (ImGui.Begin("Assets", ref showAssets))
			{
				ImGui.SetNextItemWidth(-1);
				EditorGui.InputTextWithHint("##assetsearch", "Search audio files (wav, ogg, mp3)", ref assetsSearch, 128);
				ImGui.Separator();
				if (ImGui.BeginChild("##assets_list", NVector2.Zero))
				{
					List<string> assets = AudioAssets();
					if (assets.Count == 0)
					{
						ImGui.TextDisabled("No audio files under Assets. Copy .wav, .ogg or .mp3 files into the project.");
					}

					List<string> matches = FilterAssets(assets);
					ImGuiListClipperPtr clipper = ImGui.ImGuiListClipper();
					try
					{
						clipper.Begin(matches.Count);
						// Keep the source of a drag or context menu alive while scrolling away.
						if (activeAssetRow >= 0 && activeAssetRow < matches.Count) clipper.IncludeItemByIndex(activeAssetRow);
						activeAssetRow = -1;
						while (clipper.Step())
						{
							for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++) DrawAssetRow(matches[i], i);
						}
					}
					finally
					{
						clipper.End();
						clipper.Destroy();
					}
				}

				ImGui.EndChild();
			}

			ImGui.End();
		}

		private void DrawAssetRow(string path, int index)
		{
			if (!assetRows.TryGetValue(path, out AssetRow row)) assetRows.Add(path, row = new AssetRow(path));
			AudioClip clip = AudioClip.Load(path);
			bool selected = selection.Is(SelectionKind.Asset, path);
			string info = row.Info(clip);
			if (EditorGui.Selectable(row.Label, selected, ImGuiSelectableFlags.AllowDoubleClick))
			{
				selection = Selection.Of(SelectionKind.Asset, path);
				if (EditorGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
				{
					PreviewAsset(clip);
				}
			}

			if (ImGui.IsItemActive()) activeAssetRow = index;
			if (ImGui.IsItemVisible())
			{
				float right = ImGui.GetItemRectMax().X - ImGui.CalcTextSize(info).X - 8f;
				ImGui.GetWindowDrawList().AddText(new NVector2(right, ImGui.GetItemRectMin().Y + 2f), ImGui.GetColorU32(ImGuiCol.TextDisabled), info);
			}
			if (ImGui.IsItemHovered())
			{
				EditorGui.SetTooltip(path + "\n" + info + (clip != null ? "\nLoad: " + SerializationUtilityName(clip.Importer.loadType.ToString()) : "") + "\nDouble click: play. Drag onto a track to add an instrument, onto a playlist to add an entry.");
			}

			if (ImGui.BeginDragDropSource())
			{
				activeAssetRow = index;
				draggedClipPath = path;
				unsafe
				{
					ImGui.SetDragDropPayload(ClipPayload, null, 0);
				}

				ImGui.TextUnformatted(row.Name);
				ImGui.EndDragDropSource();
			}

			if (EditorGui.BeginPopupContextItem(row.Menu))
			{
				activeAssetRow = index;
				if (EditorMenu.Item("Play")) PreviewAsset(clip);
				if (EditorMenu.Item("Stop", "", false, assetPreview != null && assetPreview.IsValid)) StopAssetPreview();
				ImGui.Separator();
				if (clip != null && EditorMenu.Begin("Load Type"))
				{
					foreach (AudioLoadType loadType in Enum.GetValues<AudioLoadType>())
					{
						if (EditorMenu.Item(SerializationUtilityName(loadType.ToString()), "", clip.Importer.loadType == loadType))
						{
							SetImporter(clip, importer => importer.loadType = loadType);
						}
					}

					EditorMenu.End();
				}

				if (clip != null && EditorMenu.Item("Force Mono", "", clip.Importer.forceMono))
				{
					SetImporter(clip, importer => importer.forceMono = !importer.forceMono);
				}

				ImGui.Separator();
				if (EditorMenu.Item("Show in Project Panel")) editor.Ping(path);
				ImGui.EndPopup();
			}
		}

		private static string SerializationUtilityName(string name)
		{
			return LELEngine.Serialization.SerializationUtility.NicifyName(name);
		}

		/// <summary>Changes a clip's import settings (meta file) and reloads what plays it.</summary>
		private void SetImporter(AudioClip clip, Action<AudioImporter> change)
		{
			AssetMeta meta = AssetDatabase.GetMeta(clip.AssetPath);
			var importer = meta.importer as AudioImporter ?? new AudioImporter();
			change(importer);
			importer.version++;
			meta.importer = importer;
			AssetDatabase.SaveMeta(clip.AssetPath, meta);
			clip.Reset();
			liveUpdatePending = true;
			SetStatus("Import settings of " + Path.GetFileName(clip.AssetPath) + " saved");
		}

		private void PreviewAsset(AudioClip clip)
		{
			if (clip == null)
			{
				return;
			}

			StopAssetPreview();
			assetPreview = AudioSystem.PreviewClip(clip);
			if (assetPreview == null)
			{
				SetStatus("Cannot play " + clip.AssetPath + (clip.Error != null ? ": " + clip.Error : ""));
			}
		}

		private void StopAssetPreview()
		{
			if (assetPreview != null)
			{
				assetPreview.Stop(AudioStopMode.Immediate);
				assetPreview = null;
			}
		}

		#endregion
	}
}

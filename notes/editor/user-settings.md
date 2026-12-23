## A project's user settings (2026-12-21)

- The user's ask (2026-12-21): the editor's preferences such as the open windows, the objects' visibility, the cache
  server and the play sessions must be kept per project, in a local file of the project that is never committed; they
  mixed between projects. Until then everything lived in `%APPDATA%\LELEngine\Editor` for every project at once: one
  docking layout and one set of open windows, `hierarchy.json` keyed "project|scene", and one `preferences.json` whose
  play session and library cache servers took every project's sessions and imports (a second project uploaded to the
  first one's portal project).
- Now the project's `UserSettings/` folder (Unity's name), class `UserSettings` (`LELEngine.Editor/Project/UserSettings.cs`):
  - `Layout.ini`: the main window's docking layout (ImGui's ini file).
  - `Windows.json`: the built-in windows open, Project Settings' tab, the maximized window, what the VFX Graph /
    Animator / Animation / Timeline windows showed, the scene open last, Reload Scripts On Play (`WindowStates`, one
    value each instead of the old per-project dictionaries).
  - `Hierarchy.json`: the hierarchy's unfolded rows and the scene view's hidden objects, by scene (or prefab) path.
  - `SceneView.json`: the scene view's camera and tool (was `Library/EditorState.json`).
  - `EditorWindows.txt`: the scripted windows open (was `Library/EditorWindows.txt`): `Library/` is a cache, cleaning
    it no longer loses them.
  - `Preferences.json`: `ProjectPreferences`: Play Sessions, Cache Server (access keys as typed) and the windows'
    toggles (`EditorPreferences.GetToggle` / `SetToggle`: Maximize On Play, the Game overlay, Prefab Auto Save, the
    Animator's, Timeline's, Audio Studio's and Mesh Baker's panels and snapping).
  - `AudioStudioLayout.ini` (with its `.version`) and `UIBuilderLayout.ini`: those windows' own layouts.
- Never committed: the folder holds a `.gitignore` with `*` (`UserSettings.PrepareFolder`, every writer goes through
  it), so a project from before needs no line of its own; the template's `.gitignore` for new projects lists
  `UserSettings/` too, and New Frontier's has the line.
- Stays in `%APPDATA%\LELEngine\Editor` (the same in every project): `preferences.json` with Theme, Console, External
  Tools and the editor scripts' `EditorPrefs` (`EditorPreferences.Current`), `recent.json`, the launcher's
  `launcher.ini`, the windows' places on the desktop (`window.json`, `audio-studio-window.json`, ...).
- `EditorPreferences`: `Current` (shared file) and `Project` (the project's file, the defaults while no project is
  open, nothing saved then). `OpenProject(root)` / `CloseProject()`; `Update` saves each file 0.4 s after a change only
  when its text changed and reads either back when another editor changed it; `Version` is bumped when a project's
  preferences come or go, so the servers rebuild their settings. `preferencesfile=` (automated runs) is still one file
  holding both, as `preferences.json` was: the project's sections are merged over the rest when it is written.
  `OtherSections` (`[JsonExtensionData]`) keeps sections the class does not read, so the old shared file keeps its
  PlaySessions, CacheServer and Toggles as they were (an older editor still reads them).
- When it is read: the project's preferences before its import asks the cache server: `Program.OpenProjectPreferences`
  (project on the command line, after the chooser), `EditorApplication.OpenProjectPreferences` (the in-editor chooser,
  `SwitchProject`, and again in `OpenProjectSteps`). Windows built once per editor (Animation, Animator, Timeline, Mesh
  Baker) read their toggles again at every project open (`ReadToggles`).
- Another project in the same window (File > Close Project, the chooser, or the automation's new `open-project
  <folder> [--save|--discard]`): `ImGuiController.UseLayout` writes the old layout, `ImGuiP.ClearIniSettings()`, reads
  the new file (`LoadIniSettingsFromDisk`) and makes it ImGui's ini file (now a UTF-8 path; it was ANSI); no file:
  the default docking on the next frame (`layoutBuilt = false`). Between frames only.
- Servers per project, also across a switch: a session offered for upload keeps the server of the project it was
  recorded in (`PlaySessionServer.OfferPending(..., server)`, the queue holds it; `PlaySessionRecorder.MaintainLater`
  takes `CurrentServer` before its worker runs), an unreachable server drops only its own queued sessions; an import
  result offered to the cache server is sent to the server of the project that made it (`LibraryCacheServer.Offer`).
- Migration (`UserSettings.Seed`): the user's editor (not automated runs) opening a project without a `UserSettings`
  folder makes it from the old files: the layouts copied, `windows.json`'s open windows and this project's entries,
  `hierarchy.json`'s entries of this project (key prefix = the project folder), `Library/EditorState.json` and
  `Library/EditorWindows.txt`, `preferences.json`'s Toggles, and its PlaySessions / CacheServer only when their address
  does not name another portal project (`.../api/{project}/...` against the project's Name, case and punctuation
  aside: New Frontier's `newfrontier` servers went to New Frontier, not to the scratch projects). The old files stay
  as they are. Deleting the folder makes it again from them; deleting one file gives that part's defaults.
- Automated runs read the project's files and write none (their own: `layoutfile=`, `windowsfile=`, `hierarchyfile=`
  (keeps whole "project|scene" keys), `editorstatefile=`, `preferencesfile=`), and make no `UserSettings` folder.
- Verified 2026-12-21 (Debug editor, OpenGL scratch projects ProbeAlpha / ProbeBeta made by `-createProject`): the GUI
  editor (not automated, `-listen`) seeded ProbeAlpha's folder (the `.gitignore`, the user's layout and open windows,
  the toggles, no servers: their address names `newfrontier`); Reset Layout, Maximize On Play off and Cube hidden
  went into ProbeAlpha's files only; `open-project` ProbeBeta showed the seeded layout (window places as ProbeAlpha's
  before the reset), Maximize On Play on, nothing hidden; `open-project` ProbeAlpha again: its reset layout (the same
  places as before the switch), Maximize On Play off, Cube's closed eye (screenshot of the Hierarchy), no error in the
  log. Git with the project's line removed still lists `UserSettings/` as ignored. A batch editor with
  `preferencesfile=` (an old-format file) read its toggle, wrote the change into that file with its Theme and
  PlaySessions kept, and left `UserSettings` untouched. New Frontier opened once in the Release editor: its folder made
  with both servers, its hierarchy entries and the scene view's camera; the shared files unchanged.
- Not checked: the in-editor chooser path by hand (the same calls as `open-project`), the Audio Studio and UI Builder
  layouts after a switch (they are made with their windows, which close with the project), two editors on one
  project's `Preferences.json` reading each other back.
- Seen, older than this: New Frontier's last scene was still `Scenes/Flight.scene` (renamed to Lahar outside the
  editor), so the editor opens a new unsaved scene instead (`OpenProjectSteps`: a missing last scene is not replaced by
  the start scene).

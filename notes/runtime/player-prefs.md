## PlayerPrefs and Application.persistentDataPath (2026-11-19)

- The user's ask: PlayerPrefs, kept on disk in the persistent data path, never in the registry; in the editor in a
  folder of the project's own outside Assets; `persistentDataPath` in the engine as well.
- `Application.persistentDataPath` (`Mono/Application.cs`): a built game's is `PersistentDataPathFor(boot.Title)` =
  LELEngine/<title> in the user's local app data (the player sets it first thing in `Run`; its Player.log fallback and
  `ShaderCache` were already there and now come from it); the editor's is the project's `PersistentData` folder beside
  Assets (`ProjectInfo.PersistentDataPath`, set when a project opens; batch editors too), in new projects' .gitignore and
  New Frontier's, kept when Library is cleared; other hosts (TestGame, tools): LELEngine/<executable's name>. Made when
  something writes. Setting it saves PlayerPrefs to the old folder and drops what was read.
- `PlayerPrefs` (`Mono/PlayerPrefs.cs`, namespace LELEngine, Unity's API): `Set/GetInt`, `Set/GetFloat` (finite only),
  `Set/GetString`, `HasKey`, `DeleteKey`, `DeleteAll`, `Save`, plus `GetKeys`, `FilePath`. One file, `PlayerPrefs.json`:
  `{ "ints": {}, "floats": {}, "strings": {} }`, keys sorted, text unescaped (relaxed encoder), written beside and moved
  over (`.tmp`), only when something changed (setting the same value is no change). Read lazily, thread safe (one lock).
  A key holds one type (setting another type replaces it; reading as another type gives the default). An unreadable
  file: a warning, a copy as `PlayerPrefs.json.unreadable`, empty values. Saved by `Save`, when the player's loop ends
  (after `host.Run`), when the editor leaves play mode (`ExitPlayMode`) and when it closes a project. Edit > Clear All
  PlayerPrefs (the log names the file).
- `Screen` remembers what the game sets (Unity's Screenmanager keys): `fullScreen` = and `SetResolution` write
  `Screen.FullScreen` / `Screen.Width` / `Screen.Height` and save at once, in the editor too (where they are not
  applied). The player opens its window with them (boot.json's size and mode are the defaults, `fullscreen=` wins; log
  `[Player] Window 1100x650 windowed (the game's last choice, PlayerPrefs)`); full screen opens at the display's own mode,
  so a smaller full screen mode is set again by `Screen.SetResolution` after the window is made. F12's toggle (`Window`)
  is not remembered.
- `InputManager.UserDataPath` (remapped controls) is `InputUserData.json` in `persistentDataPath` unless set: a built game
  had it under LELEngine/<executable's name>, the editor in Library; both now in the persistent data folder.
- Verified on a scratch project (`PrefsProbe`: counts its runs without calling Save, keeps a float and a string with
  quotes and Polish letters, asks for 1100x650 on its first run, quits at frame 40): editor play twice -> the project's
  `PersistentData/PlayerPrefs.json` with runs 2 and the screen keys, Clear All PlayerPrefs emptied it; the built game
  three times -> runs 1, 2, 3 in LocalAppData/LELEngine/SsaaProbe, the second and third opened at 1100x650; a truncated
  file -> the warning, the `.unreadable` copy, runs from 1. New Frontier's settings menu (editor play, Full Screen picked
  by pointer events) wrote `Screen.FullScreen: 1` to `NewFrontier/PersistentData`. Not run: a full screen start (it takes
  the display), a remapped control saved to the new path.
- Fixed 2026-12-24 (nightly review): a file that is there but cannot be read for a moment (locked by an antivirus or a
  second instance, no access) took the unreadable file's path: empty values, and the copy aside failed on the same
  lock, so the next `Save` (a `Screen` setter saves at once) replaced every value with the few set since. Now such a
  file (`IOException`, `UnauthorizedAccessException`), or an unreadable one that could not be copied aside, is never
  written over in that run: `Save` logs that the run's changes are not saved. Bad JSON copied aside behaves as before.

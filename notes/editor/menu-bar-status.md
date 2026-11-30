## The main menu bar's status: icon and colour (2026-11-30)

- The user's ask: at the top right, beside the status text, an icon of what is going on: animated while something is in
  progress, a green disc with a check when it ended well, a red one with a cross when it failed; and the text's colour
  by the same (green, red).
- `EditorApplication.DrawStatus` (the right end of the main menu bar) shows, as before, the project's loading
  (`LoadingText`), else Force Reserialize All Assets (`AssetReserializer.Status`), else the scripts' build
  (`ScriptDomain.StatusText`). Loading and reserializing are always work going on; the scripts give their state with
  the text: `ScriptDomain.StatusState` (`ActivityState`: None, Working, Succeeded, Failed) is set at every line that
  sets `StatusText`: compiling, "Scripts changed while compiling" (a build dropped, the next one comes) -> Working;
  scripts or tests compiled, tests removed -> Succeeded; script errors, test errors (also after "Scripts compiled") ->
  Failed. ", reload after play" keeps the state of what it follows. The icon, a line high, stands at the bar's right
  end (8 px in), the text ends one item spacing before it: first it went before the text and moved with the text's
  length (the user, with a screenshot: "ikonka za tekstem, bo teraz skacze"; "wycentruj ją"). It is centred on the
  text's own rectangle (`GetItemRectMin/Max` after drawing it: the menu bar puts its text below the cursor by an
  offset of its own, so the cursor's place put the icon too high). The text space stays reserved with no state, so
  the text never shifts when the icon comes. The text
  is `EditorStyle.Added` (green) or `EditorStyle.Error` (red), dim while working or with no state. The red came from
  `HasErrors` before: now a new build after errors shows the spinner and dim text while it compiles.
- `EditorGui.ActivityIcon(draw, center, radius, state)` draws the icon (an arc of 1.4 pi turning at 6 rad/s in the
  accent colour; filled discs with white strokes): the Test Runner's Running, Passed and Failed icons are the same and
  now call it. It turns without asking for frames: the editor's UI is drawn every frame, only the views render on
  demand (`notes/editor/views-render-on-demand.md`).
- Compiled only (`dotnet build` of the editor); not seen on screen. To look at: the icon's vertical place against the
  text in the menu bar, the colours in the light theme (`Added` is a darker green there).

## Unit tests of games (Tests folders, Test Runner; 2026-10-29)

- `LELEngine.TestFramework` (new project, namespace `LELEngine.Testing`, referenced by the editor only, never by the
  player): NUnit-style attributes (`Attributes.cs`), `Assert` / `CollectionAssert` / `StringAssert` (`Assert.cs`, every
  failure through `Assert.Failed` -> `TestRun.OnAssertionFailing` for Break on Failure), `LogAssert`, `TestContext`
  (waits, output, `TemporaryDirectory`), `TestDiscovery` (`TestTree.cs`: `TestNode` tree Root > Namespace > Fixture >
  Method > Case, source lines from the portable PDB; async methods: the state machine's MoveNext), `TestRun`
  (`TestRun.cs`), `TestReport` (JUnit XML, summary). The user asked for it "like the editor assembly": scripts in any
  `Tests` folder under Assets (Tests wins over Editor around or inside it) -> `<Name>.Tests.csproj` -> `Game.Tests.dll`
  against Game.dll (ProjectReference), LELEngine.dll, LELEngine.TestFramework.dll, OpenTK; not the editor.
- `TestRun` runs on the main thread inside `Tick()` (once per editor frame from `EditorApplication.Update` via
  `EditorTests.Update`) under its own `SynchronizationContext` (`RunContext`): posted continuations run while the frame
  budget lasts (`FrameBudgetMilliseconds`, 12; batch 250), `TestContext.NextFrame` ones in the next tick; the whole run
  is one async method, sync tests run back to back until the budget is spent (`await new FrameAwaitable(this)`).
  Methods are invoked with `BindingFlags.DoNotWrapExceptions` inside `catch when (BreakOnException(e))` (the filter
  breaks with the throwing frame still on the stack). `active` is static (awaits on other threads find the run);
  `End()` clears it, closes the context and unsubscribes `Debug.MessageLogged`: nothing of the test assembly may stay
  referenced (results are strings only and survive reloads in `EditorTests.results`).
- Build (`ScriptDomain`): the game's stamp (`SourceStamp(project)`) leaves test scripts out, the tests' stamp
  (`SourceStamp(project, true)`, `Game.Tests.dll.sources`) covers everything. A build whose game assemblies are current
  is tests-only (`BuildResult.TestsOnly`: `ScriptBuilder.BuildTests` = `dotnet build <Name>.Tests.csproj
  --no-dependencies`) and reloads only the tests (`SwapTests`, the scene stays); otherwise the game build runs and the
  tests build after it (`BuildResult.Tests`). Test errors never fail the game build (logged as `[Tests]`, sticky, listed
  in the Test Runner; the tests stay unloaded). "Rebuild Scripts" forces a full build (`RequestBuild(true)`).
  Reloads wait for a test run to end like for play mode (`pendingReload`).
- `Game.Tests.dll` loads into its own collectible `ScriptDomain.TestLoadContext` that resolves Game.dll (and the game's
  packages, also lazily through `game.LoadFromAssemblyName`) from the `GameLoadContext`; `UnloadDomain` unloads it
  first (it holds the game context). Verified: tests-only and full reloads both report "Previous script assembly
  unloaded" (no leak).
- Player builds compile only `<Name>.csproj` (Tests excluded); `BuildDependencies.IsTestAsset` keeps `Tests/**/Resources`
  out. Light batch builds (`-build` alone) never compile the tests.
- Editor: `Testing/EditorTests.cs` (service: `Root`, `Results`, `Start`, `Stop` / `Abort`, `OutcomeOf`, `Find`; play
  mode or an unload aborts a run), `Testing/TestRunnerWindow.cs` (Window > Test Runner, `IEditorPanel` "Test Runner";
  rows are `item:<Name>` selectables with transparent text and drawn content; filters `filter:Passed|Failed|Skipped|Not
  Run`; Debug asks for a debugger in a modal and starts when `Debugger.IsAttached`, `BreakAtTestStart`). Batch
  `-runTests [-testFilter] [-testCategory] [-testResults x.xml]` in `BatchEditor.RunTests` (lines via
  `Console.WriteLine`: a `Debug` message during a run would count as the next test's log). Project panel: Create C#
  Test Script (into a Tests folder).
- Verify recipe (scratchpad `TestProbe` of session be6ed329): game `Inventory` + `Health` component, editor menu script,
  `Assets/Tests/InventoryTests.cs` + `SceneTests.cs` (pass, fail, exception, cases, source, LogAssert expected /
  unexpected / missing, ignore, explicit, async frames / delay / timeout / Task<int>, ThrowsAsync, scene with a
  component stepped by `scene.Update`, destroyed object null, temp folder) + `Scripts/Editor/Tests/` (Tests inside
  Editor) + `Tests/Resources/testdata.txt`. Batch `-runTests -testResults` gave 20 passed / 6 failed / 1 skipped
  (exactly the designed outcomes, exit 1); filters / category / explicit / no match; `-build` shipped Game.dll without
  test types and left testdata out; tests-only edit -> "[Tests] Tests reloaded"; a compile error in a test -> exit 1,
  game scripts fine. GUI (`project=P focus=0` + CLI `menu "Window/Test Runner"`, `click "button:Run All"`,
  `click item:FailsOnPurpose`, `screenshot "Test Runner" 1000x760 f.png`): running state, details with snippet, debug
  modal (a size forces the layout path, which does not show live popups: screenshot without a size), play during a run
  aborts it. Not verified: an IDE debugger actually attached (Debugger.Break paths).

## Tests run without the open scenes (2026-12-15)

- The ask (after a game test failed in the Test Runner and passed in a batch run): run the tests as Unity's Test Runner
  does, the scenes unloaded for the run. Why: what a loaded scene registers is global (its baked navmeshes in the one
  navigation world, its colliders, cameras, lights), so an open scene answered a test's queries: a point the test's own
  navmesh does not reach was on the open scene's navmesh for the same agent type.
- `EditorTests.Start` calls `EditorApplication.LeaveSceneForTests` (`EditorApplication.Tests.cs`): the edit scene kept
  as bytes with its path, unsaved changes (`SceneDirty`) and selection, every scene unloaded (`ReplaceScene` with an
  empty "Tests" scene). `Finish` asks for it back (`GiveSceneBackAfterTests`), and the next editor frame loads it
  (`UpdateSceneLeftForTests`), so a run that a script reload aborted does not have it loaded under the old scripts or
  overwritten by the reload's own snapshot of the empty scene. Undo is kept (object ids survive the bytes, as
  `RestoreSnapshot`). Play waits while tests run; tests do not start in prefab mode ("close prefab mode first"); a
  closed project drops the kept scene.
- Verified: a batch run with `-scene` naming a game scene with baked navmeshes passes the test that failed with it
  open (all of the project's tests); without the change the same run fails it. Not checked: the GUI editor by hand (the scene shown
  empty during a run and back after it, its unsaved changes and undo).

## Test runs are silent (2027-01-01)

- The ask: tests of sounds play them for real, and nobody wants to hear them. Every run (the Test Runner and `-runTests`)
  sends silence to the device; no project setting is needed for it or touched by it.
- `EditorTests.Start` sets `AudioSystem.OutputMuted` (internal), `AudioOutput` clears each block after the mixer rendered it.
  The mixer knows nothing of it: voices, buses, peaks, ducking, callbacks and the audio clock are what they are with sound,
  so tests can go on asserting them. The flag outlives `Shutdown` / `Initialize` within a run.
- `Finish` (also a stopped or aborted run) stops every instance and snapshot left playing. The device plays again once
  the mixer is quiet (a bus reverb rings on after its voices), after 2 s at the latest, at once when play mode starts.
- Only test runs: a batch editor in play mode or in `-executeMethod` is heard as before.

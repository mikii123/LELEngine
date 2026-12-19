## Box2D's task system (`PhysicsTaskSystem`)

- Box2D v3 steps on `PhysicsTaskSystem`: a task is cut into ranges in one queue, worker threads and the stepping thread
  (worker 0) take them, each thread with a fixed worker index that Box2D uses for its per-worker data
  (`b2World.taskContexts`, `sensorTaskContexts`, sized by the world's `workerCount` in `b2CreateWorld` and indexed by the
  thread's index in `b2CollideTask` and the sensor and finalize tasks). The world's worker count comes from Project
  Settings > Physics 2D > Worker Count (`PhysicsTaskSystem.Resolve`: 0 = half the logical processors, at most 8).
- One system per worker count (2026-12-19, nightly review): `Get` kept one shared system that only grew, so after Worker
  Count was lowered in the editor a world made with M workers had its ranges taken by threads with indices up to the
  old N - 1, past its per-worker data: those ranges failed every step (logged from the workers, their contacts and bodies
  skipped). Now `Get` returns the system with exactly that many workers, made once and never stopped (a world made with
  another count keeps all its workers; idle workers wait on a semaphore). Not run here: checked against Box2D.NET
  3.1.654's decompiled `B2Worlds` only.

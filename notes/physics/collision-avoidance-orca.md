## Collision avoidance: ORCA, the neighbour grid, a navmesh's walls (2026-12-14)

- The ask: optimal reciprocal collision avoidance (ORCA) written from scratch in the engine, for a game's local
  avoidance (bodies flown by forces among others that move: the navmesh knows only what stands still), and fast.
  Written after the paper (van den Berg, Guy, Lin, Manocha, "Reciprocal n-body collision avoidance"), not after any
  library's code. The crowd's own avoidance (`NavMeshCrowd`, Detour's sampling) is untouched: it moves `NavMeshAgent`s;
  this is a function for bodies the game moves itself.
- `Navigation/Orca.cs`: `Orca.Solve(in OrcaAgent, ReadOnlySpan<OrcaNeighbour>, ReadOnlySpan<OrcaWall>, deltaTime)`
  returns the velocity for one agent (a disc: position, velocity, preferred velocity, radius, top speed): the nearest to
  the preferred one that keeps it off the neighbours for their horizons and off the walls. Pure and without allocation
  (the half planes live on the stack, at most `Orca.MaxLines` 64: walls first, then neighbours in the order given, so
  pass the nearest first); any number of agents may be solved at once from several threads, each from the step before's
  positions and velocities. A second overload leaves the half planes in a span (`OrcaLine`: a point and the unit normal
  into the permitted side; `Orca.Inside`) for drawing or checking.
- A neighbour (`OrcaNeighbour`): a disc, or a capsule from `Position` to `End` (`Capsule`: a long body), its velocity,
  radius, its own `Horizon` (seconds ahead a collision with it is avoided) and `Share` (how much of the avoiding the
  agent takes: 0.5 when the neighbour avoids alike, 1 for one that does not avoid). In velocity space a neighbour forbids
  a cone with a round near end (the disc of radius r/T round p/T and all of it scaled up from the origin); it is convex
  for any convex shape, so the tangent at the point of its edge nearest a velocity leaves it on one side: that half
  plane, moved the share of the way. A disc: the arc of the near end or one of the two legs. A capsule: from within the
  strip it lies in the near end's disc hides the rest; from outside it the left leg touches the left end, the right leg
  the right end, and between them lie the left end's arc, the side that faces the origin, the right end's arc (the
  piece nearest the velocity counts; proven on paper that outside the strip the legs are always one from each end).
  Overlapping already: out of the disc of one step.
- Beyond the paper, each for a reason met:
  - A neighbour with a share of 1 is answered from the agent's preferred velocity, not the one it has: nothing has to
    fit together on the other side, and the agent then passes it on the side its preferred velocity leans to. The
    caller chooses the side by steering the preferred velocity (with the current velocity the side is decided by where
    the agent happens to be heading, whatever lies on that side).
  - The rule of the road (`Orca.SideBias` 0.05): a neighbour that shares is taken to be a twentieth of the radii's sum
    to the agent's left (and that much larger, so it still covers where it is). Two agents exactly head on otherwise
    only slow down for each other for ever (the nearest point of the cone is its tip, the half plane square to the
    line between them: seen in the first test, two agents creeping to 0.003 apart); with it both keep right.
  - Walls (`OrcaWall` A to B) are one-sided segments: an agent on the left is kept there; the half plane lets the
    wall's nearest point be approached no faster than reaches it (less `OrcaAgent.WallRadius`) at the end of
    `WallHorizon`. That is the wall taken for everything behind the line that parts it from the agent: safe where
    walls join and at any corner without knowing which wall follows which. The paper's obstacle cones leak where two
    walls meet in a line or a corner unless each wall knows its neighbours (worked through on paper: a velocity aimed
    at the joint lies on both cones' legs), and extending walls past their ends stalls an agent at a convex corner.
    The cost: an agent heading for a wall's end slows down as it nears it, so `OrcaAgent.PreferredClearsWalls` (the
    preferred velocity follows a path found among the walls) lets a wall never hold back the preferred velocity, only
    a dodge that goes further into it. Walls' half planes are hard: standing still satisfies them all, and when the
    neighbours leave nothing the answer breaks the neighbours' half planes by the least (the largest breach as small
    as it gets), never a wall's.
  - `OrcaAgent.WallDepth`: an agent just behind a wall (on its right, beside the wall itself, no deeper than this)
    was pushed through it and goes no further in, whatever it prefers. For walls that bound an obstacle's margin: the
    margin's width. Without it a wall holds nothing once crossed, and a body with inertia does cross (seen in a level).
- The linear program: the answer so far stays while it satisfies the next half plane; when it does not, the new answer
  is the best point of that half plane's edge among the half planes before it and the top speed's circle (the
  incremental algorithm of the computational geometry textbooks); a preferred velocity that breaks no half plane costs
  one pass of dot products.
- `Navigation/NeighbourGrid.cs`: bodies on a plane (a point and an extent each) for "the nearest k within a range":
  `Clear(cellSize)`, `Add` each, `Build`, then `Nearest(at, range, skip, found, distances)` (nearest first, distances to
  the bodies' extents; queries only read, so they may run on threads). Hashed square cells (no bounds), a counting
  sort, no allocation once grown. A query walks the cells in rings outwards and stops once it holds k and no further
  ring could hold a nearer one; with up to `LinearBelow` 24 bodies, or a range covering more cells than there are
  bodies, it looks at all of them. The answer is the same whichever way (ties by index).
- `Navigation/NavMeshWalls.cs`: the walls of a navmesh round a point as `OrcaWall`s (the polygon edges with nothing
  walkable behind them, nearest first, the walkable side on the left: a polygon's edges run with it on their right in
  (x, z), so each is turned round): `Gather(query, polygon, position, range, filter)` walks the polygons round the
  point (`FindLocalNeighbourhood`, at most 64: the query's limit) and `Covers(point, slack)` says whether what was
  gathered still serves. Where the navmesh is cut small the polygons reach less far than the range: gather often for a
  short way, not rarely for a long one (seen in a level: walls gathered for 100 units and kept for 33 of travel missed
  the ones the body then ran into).
- What ORCA alone does not do (a game has to steer the preferred velocity for these): go round a wide body or a row of
  bodies that do not move (it slows down and stops in front of a flat side: a local method), and bodies that cannot
  take a velocity at once need horizons as long as they take to change it.
- Speed (`LELEngine.Benchmarks`: `dotnet run --project LELEngine.Benchmarks -c Release -- orca [circle|crossing|gap|capsules]
  [agents=N] [steps=N] [threads=N]`; crowds of discs that take the answer at once, ten neighbours each, the grid built
  every step; a Ryzen 7 8745HS): 100 agents 0.09-0.18 ms a step on one thread (0.9-1.8 microseconds an agent, the
  neighbour query about half of it, the solve the rest), 1,000 agents 1.2-2.2 ms on one thread and 0.29 ms on eight
  (`threads=8`: `Parallel.For` over the agents), the grid's build 0.015 ms for 1,000; nothing allocated once the grid's
  arrays have grown. Runs differ by a third on this laptop. The query was 70 % of a step before the ring walk and the
  squared-distance turn-away (every body within the range looked at and sorted in). What held: no agent past a wall in
  any run; two agents overlap by at most 0.10 of their 2.0 (the middle of 1,000 on a circle; 0 in the crossing
  streams, the rule of the road's wider radius taking it up); a capsule that does not give way is entered by at most
  0.05 (agents pressed by the crowd behind: neighbours' half planes yield, walls' do not). The gap scenario (two
  crowds swapping sides through a gap) never finishes: ORCA has no notion of taking turns.
- Verified: a game's tests (`Tests/Core/OrcaTests`: nothing near: as preferred within the top speed; two agents head on
  pass and arrive, each giving way; a circle of 16 crosses its middle; one that does not give way and a body standing
  dead ahead are gone round; a capsule passed half a unit off its flank untouched, gone round its end, kept clear of
  while it drifts; a wall holds on its left only, with a wall radius, never the preferred velocity that clears walls
  but a dodge; an agent just behind a wall goes no further in; surrounded in a corner the walls' half planes hold and
  no velocity on a grid breaks the neighbours' by less; the grid against a look at every body, cells and linear;
  `Tests/AI/ShipAvoidanceTests`: a baked navmesh's walls have the walkable side on their left and stop an agent
  pushed at them, none by the navmesh's own outer edge when the game filters those) and the benchmark's own checks
  (no agent past a wall, overlaps). In a game's level: its section in that game's notes.
- Not checked: `Orca.Solve` from several threads beyond the benchmark's `threads=` run, capsules as agents (an agent is
  a disc), walls with a radius among joined walls beyond the tests.

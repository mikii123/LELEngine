## Component lookups and Rigidbody2D settings

- `GameObject` / `Behaviour`: `GetComponent<T>` / `GetComponents<T>` take interfaces (`where T : class`), plus
  `GetComponentInChildren` / `GetComponentsInChildren` (depth first, self first) and `GetComponentInParent` /
  `GetComponentsInParent` (nearest first), generic and by `Type`, with `includeInactive` (inactive = `activeSelf` off
  on the object or an ancestor) and list overloads. Dead components are skipped unless the searching object is dead
  itself (same rule as `GetComponent`). Added 2026-10-22 for the New Frontier port.
- `Rigidbody2D` settings are properties over Unity's serialized names (`m_BodyType`, `m_Material`, `m_Simulated`,
  `m_UseAutoMass`, `m_Mass`, `m_LinearDamping`, `m_AngularDamping`, `m_GravityScale`, `m_CollisionDetection`,
  `m_SleepingMode`, `m_Interpolate`, `m_Constraints`); setters push into the live body at once (`SettingsChanged`,
  `MassChanged`; deferred to `SyncToBody` while the world steps), and so does `OnValidate`. Since 2026-10-22: documents
  saved earlier with the plain names (`mass`, `bodyType`, ...) lose those values until re-saved.
- `Collider2D.GetShapes(List<PhysicsShape2D>, List<Vector2> vertices)` (2026-11-25; Unity's GetShapes, read only): appends
  the collider's live Box2D shapes (each segment of a chain too) in its rigidbody's space (a point p is at
  `position + p` turned by `rotation`; world plane coordinates for a collider without a body): `PhysicsShape2D`
  (`shapeType` Circle / Capsule / Polygon / Edge, `vertexStartIndex`, `vertexCount`, `radius`), points into the shared
  vertex list (circle: centre; capsule: its ends' centres; polygon: corners, rounded by the radius; edge: two points).
  Nothing while not simulated (a disabled collider has no shapes). For what game code needs of the exact geometry the
  physics uses (shadows, outlines) without Box2D's types (game scripts do not reference Box2D.NET).
- Interpolation (2026-11-26; a report of things jumping a physics step at a time beside interpolated bodies): the
  transform of an interpolating body is exact. Measured with two bodies side by side, frames of 60 / 144 / 165 Hz over
  50 Hz steps, even and with ±15 % jitter: the drawn speed held to 0.001-0.002 u/s, the two bodies' distance did not
  change, while `position` (the body's state) moved 0 or 117 u/s from frame to frame. What jumps is whatever is drawn
  from `position` / `rotation` / `velocity` (the state the last step left, as in Unity) next to the transform.
  `Rigidbody2D.interpolationLag`: the seconds the transform is behind that state in this frame (`(1 - alpha) x step`
  while interpolating, `-alpha x step` extrapolating, 0 without interpolation, after a teleport (the position / rotation
  setters, `MovePosition` of a dynamic body, a moved transform, a new body) until the next step); something worked out
  from the state is taken back by it to go with the transform. The position setter now also holds the angle (and the
  rotation setter the position) until the next step: the other component went on interpolating between the steps
  before while the one set held.

## 2D physics fixes (nightly review, 2026-12-26)

- `Collider2D.IsTouching` / `IsTouchingLayers` read the contacts into their own buffer (`PhysicsScene2D.touchingBuffer`):
  called from `OnCollisionStay2D` they overwrote the buffer the stay loop was reading, so the collider's remaining stay
  events that step named the wrong collider and points.
- A `Rigidbody2D` destroyed on its own (not its object) takes its object's joints' Box2D joints down with it
  (`RemoveRigidbody` matches the joint's object too): `attachedRigidbody` skips the dead component, so the joint was
  skipped, Box2D destroyed its joint with the body, and the `Joint2D` kept the dead id (motor or break settings, the
  reaction getters used it).
- A `Rigidbody2D` enabled under an object whose ancestor already has one (added to a child in play mode, or put back
  after one was destroyed) takes the colliders it is now nearest to off the ancestor's body (`AddRigidbody`): only
  colliders on their own static bodies moved, so the child's colliders stayed part of the ancestor (its mass, its
  contacts, `attachedRigidbody`) and the new body had no shapes.
- A joint whose `connectedBody` is in another scene's physics world (one of the two objects moved to another scene) is
  not made until both are in one world again (`CreateJointsIfReady`): the other world's body id went into this world's
  `b2Create*Joint`, which reads it as an index of its own bodies.

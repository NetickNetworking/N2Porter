---
name: port-netick2-to-netick3
description: Port a Unity project from Netick 2 to Netick for GameObjects (Netick 3) using N2Porter, then resolve every manual to-do and behavioural difference (render-time OnChanged, OnInputOwnerChanged, server-only callbacks, NetworkAnimator, RPC delivery, interest areas, settings, and runtime verification).
---

# Porting a Unity Project from Netick 2 to Netick 3

Use this workflow to migrate a Netick 2 Unity project to **Netick for GameObjects** (Netick 3). Let **N2Porter** do the mechanical rewrite first, then fix the report's manual items and audit every behavioural difference that still compiles cleanly.

## Phase 1 - Prepare and Run N2Porter

1. **Ensure a clean rollback point.** Work on a copy of the project or verify `git status` is clean before modifying anything.
2. **Make sure C# project files exist (recommended).** If Unity `.csproj` files are missing while Netick 2 is still installed, ask the user to open the project once in Unity (with an IDE set under **Preferences > External Tools**) so Unity generates them, then close Unity. N2Porter resolves every symbol semantically against Netick 2 when `.csproj` files are present.
3. **Run N2Porter** from the terminal (download from [N2Porter releases](https://github.com/NetickNetworking/N2Porter/releases) or build from source with .NET 10):
   ```bash
   N2Porter "<path-to-unity-project>"
   ```
   Useful flags:
   - `--dry` - preview the report without changing files.
   - `--package "file:<path>"` - point `Packages/manifest.json` at a local Netick for GameObjects folder instead of the default git URL.
   - `--check "<path-to-n3-project>/Library/ScriptAssemblies"` - compile the ported scripts against Netick 3 assemblies immediately without waiting for Unity.
   - `--report "<file>"` - write the report to a custom path (default: `<project>/N2PorterReport.md`).
4. **Remove Netick 2 cleanly.** If Netick 2 lived under `Assets/Netick` (rather than `Packages/manifest.json`), delete the old Netick 2 files **while keeping `Assets/Netick/Resources/netickConfig.asset` and its `.meta` file** (and the generated `Assets/Netick/UDP Transport.asset` + `.meta` if N2Porter created it). The two versions cannot coexist in one project.
5. **Read `<project>/N2PorterReport.md` completely.** Treat every item under **To do by hand** and **Notes** as required work - do not skip notes just because the code compiles.

## Phase 2 - Resolve Every Manual Item from `N2PorterReport.md`

Fix every manual to-do flagged by N2Porter:

- **Custom data on `NetworkPlayer.PlayerObject`:** Netick 3 has no `NetworkPlayer` object; players are `NetworkPlayerId` values.
  - For the player's avatar `NetworkObject`, mark its prefab **Player Object** on `NetworkObject` and read `sandbox.GetPlayerObject(peer)` (or assign explicitly with `sandbox.SetPlayerObject(peer, obj)`).
  - For arbitrary per-player metadata, store it in your own `Dictionary<NetworkPlayerId, T>` (cleared on `OnPlayerLeft` / `OnShutdown`).
- **`OnBecameInterested()` / `OnBecameUninterested()`:** Replace with a single override:
  ```csharp
  public override void OnInterestChanged(bool interested)
  {
      if (interested) { /* became interested */ }
      else { /* became uninterested */ }
  }
  ```
- **`OnPlayerLeft(sandbox, player)`:** Netick 3 does not pass a disconnect `reason` to `OnPlayerLeft`. If you need the `NetworkDisconnectReason`, read it in `OnPeerDisconnected(NetworkSandbox sandbox, NetworkPlayerId peer, NetworkDisconnectReason reason)`.
- **`NetworkObject.SetParent` / `Parent`:** Parenting moved to `NetworkParentable` (which `NetworkTransform` inherits from). Call `GetComponent<NetworkTransform>().SetParent(targetTransform, worldPositionStays)` (or add `NetworkParentable`).
- **`ResetInterpolationBuffers()` / `RemoteInterpolation.ResetEntityToAuth`:** Call `Teleport()` on the behaviour (or its `NetworkTransform`).
- **`FindInterpolator(name)`:** Replace with `TryGetInterpolator<T>(nameof(Prop), out var interpolator)` or `GetRender<T>(nameof(Prop))`.
- **Changed array elements in `[OnChanged]`:** `GetArrayChangedElementIndex()` / `GetArrayPreviousElementValue<T>()` become `change.GetChangedIndexes(list)` and `change.Previous[i]` (and `change.Current[i]`).
- **Collection `[Networked]` fields:** Must be get-only auto-properties with named `capacity`:
  ```csharp
  [Networked(capacity: 16)] public NetworkArray<int> Ammo { get; }
  // With starting values:
  [Networked(capacity: 16)] public NetworkArray<int> Ammo { get; } = new NetworkArray<int>(16) { 30, 12 };
  ```
  Replace `NetworkArrayStruct4<T>`..`64<T>` with a `Span<T>` property carrying `[Networked(capacity: n)]` inside the struct.
- **Input structs:** Every struct passed to `SetInput` / `GetInput` / `FetchInput` must implement `INetworkInput`.
- **Raw bytes & stats:** `connection.SendData(...)` → `sandbox.SendData(peer, bytes, reliable)`; `OnDataReceived(sandbox, peer, ReadOnlySpan<byte> data)`; `connection.RTT` / bandwidth / loss → `sandbox.GetStats(peer)` (or `sandbox.RTT` on a client).
- **Scenes:** `LoadSceneAsync(scene, localPhysicsMode)` always loads additively (drop `GetDefaultLoadSceneParameters()` / `GetDefaultPhysicsMode()`). Custom scenes register in a `NetworkSceneHandler` (`SceneCount`, `GetSceneName`, `LoadSceneAsync(index, parameters)`) and load via `sandbox.LoadSceneAsync`.
- **Replays:** `sandbox.Recorder.Start(file: path)`, `await sandbox.Recorder.Stop()`, `Network.StartAsReplay(path, prefabs)`.
- **Transports:** Netick 2 transports do not work in Netick 3. Use Netick 3's built-in `UdpTransport` asset (N2Porter converts Netick 2's LiteNetLib asset automatically), a Netick 3 transport package (such as Facepunch Steam), or implement `INetworkTransport`.
- **Lag compensation (Netick 2 Pro):** Install the **Lag Compensation for GameObjects** package after Netick for GameObjects. Replace `using Netick.Unity.Pro;` with `using Netick.Unity;`, rename `inputSource:` / `includeInputSource:` arguments to `inputOwner:` / `includeInputOwner:`, and access via `sandbox.GetLagCompensation()`.

## Phase 3 - Behavioural Porting (Critical: Code That Compiles But Behaves Differently)

Do **not** stop when compilation succeeds. Audit every file in the project for the following behavioural changes:

### 1. `[OnChanged]` runs at render time - never write `[Networked]` state inside it
In Netick 2, `[OnChanged]` could fire from property setters or during resimulation (`invokeDuringResimulation: true`). In Netick 3, `[OnChanged]` runs **at most once per render frame, before `NetworkRender()`**, when the displayed value changes - never inside the tick that wrote the property.

- **Check every `[OnChanged]` handler** (and every helper method, override, or event listener it invokes) - N2Porter lists state-writing handlers in `N2PorterReport.md`, but verify manually too.
- **Move gameplay rules / `[Networked]` mutations out of `[OnChanged]` into `NetworkFixedUpdate()`** (or into the method that triggers the state transition inside the tick).
- **Keep only presentation in `[OnChanged]`** (VFX, SFX, UI, animations, mesh toggles).
- **Where Netick 2 used `[OnChanged(..., invokeDuringResimulation: true)]`** to push networked state into Unity components (colliders, renderers, physics flags) before each tick/resimulation, move that sync into `NetcodeIntoGameEngine()`.
- **Check `change.IsCatchingUp`** to skip one-shot effects (explosions, hit sounds, camera shakes) on late-join or interest-reentry catch-up.
- **Check timeline:** On a proxy, `[OnChanged]` fires when the interpolated view moves to the received tick. If a callback needs the newest received state immediately instead, use `[OnChanged(nameof(Prop), OnChangedSource.Local)]`.

### 2. `OnInputOwnerChanged(previous)` runs on every peer and at spawn
In Netick 2, a client only got this callback when it gained or lost input itself. In Netick 3, it fires on **every peer for every change**, and once on spawn when an object starts with an input owner (`previous == NetworkPlayerId.Invalid`).

- Audit every `OnInputOwnerChanged` override. Any local-player setup (attaching cameras, enabling HUD/audio listeners, locking cursor) **must** check `IsInputOwner`:
  ```csharp
  public override void OnInputOwnerChanged(NetworkPlayerId previous)
  {
      if (IsInputOwner) AttachCamera();
      else if (previous == Sandbox.LocalPeer) DetachCamera();
  }
  ```

### 3. Player and peer connection callbacks run on every peer
In Netick 2, `OnPlayerConnected`, `OnPlayerDisconnected`, `OnClientConnected`, and `OnClientDisconnected` only ran on the server. In Netick 3, `OnPlayerJoined`, `OnPlayerLeft`, `OnPeerConnected`, and `OnPeerDisconnected` run on **every peer** (including clients).

- N2Porter inserts `if (!sandbox.IsServer) return;` at the top of ported handlers so existing server logic doesn't accidentally spawn objects or mutate server state on clients.
- Review each inserted guard: keep it for server-only logic (spawning players, assigning teams), and remove it only where clients genuinely want the notification (for example, updating a scoreboard UI).

### 4. `NetworkAnimator` owns its parameters
Netick 3's `NetworkAnimator` does **not** poll parameters written directly to Unity's `Animator`; it overwrites them from networked state each frame.

- Search for every `Animator.SetFloat`, `SetInteger`, `SetBool`, `SetTrigger`, `ResetTrigger`, and `SetLayerWeight` on networked objects, and switch them to the matching methods on `NetworkAnimator` inside `NetworkFixedUpdate()`.
- Remind the user to check `NetworkAnimator`'s sync options in prefabs (they start at defaults after upgrade).

### 5. RPC reliability defaults to `true`
In Netick 2, `[Rpc]` defaulted to unreliable. In Netick 3, `[Rpc]` defaults to **reliable** (`isReliable: true`).

- N2Porter adds `isReliable: false` to ported `[Rpc]` attributes that omitted it, preserving Netick 2 behaviour.
- Audit all RPCs anyway:
  - Any RPC called every tick or for disposable effects **must** keep `isReliable: false` (reliable calls over a poor connection can fill the reliable queue and throw).
  - One-shot important RPCs (chat, match events, pickups) can safely omit `isReliable` to become reliable.

### 6. Interest management areas and groups are stateful
In Netick 2, `AddInterestBoxArea` and `AddInterestGroup` were called every tick. In Netick 3, areas and groups **persist until changed or cleared**.

- Replace per-tick `AddInterestBoxArea` loops with a single `sandbox.InterestManagement.Follow(peer, transform, size, layer)` (or `SetArea(peer, bounds, layer)` when it changes), and clear with `ClearArea` / `ClearAreas(peer)`.
- Replace per-tick `AddInterestGroup` calls with `sandbox.SetGroupInterest(peer, group, true)` when the player enters a group and `false` when they leave.
- If using `NetworkObject.SetInterest(peer, interested)`, enable **Per Peer Rates** (`PerPeerRates`) in `NetickConfig`.

### 7. Parenting (`NetworkParentable` / `NetworkTransform.SetParent`)
- Parenting moved from `NetworkObject` to `NetworkParentable` (inherited by `NetworkTransform`, `NetworkRigidbody`, `NetworkRigidbody2D`).
- `SetParent(transform)` accepts another object's root or any child transform holding a `NetworkBehaviour` (e.g. a hand bone with `NetworkParentable` and **Sync Parent** off); `SetParent(null)` returns the transform home.
- Only the state owner may call `SetParent` (or a predicting client inside `NetworkFixedUpdate` for a predicted object whose parent is already server-spawned - calling it from `Update` or on a non-predicted object throws).
- Parent changes apply on the interpolated timeline and always snap (teleport). Destroying a parent sends attached objects from other prefabs home instead of destroying them. Nested `NetworkObject`s cannot be reparented.

### 8. Object lifecycle, `SetActive`, interpolation, and physics
- **`NetworkAwake` vs `NetworkStart`:** `NetworkInstantiate` runs `NetworkAwake` immediately and defers `NetworkStart` to the end of the tick (first `NetworkFixedUpdate` is the next tick). Initialize component lookups used by post-spawn property setters in `NetworkAwake`.
- **Deferred `Destroy`:** `Sandbox.Destroy(obj)` stops simulation at once, while `NetworkDestroy` / `OnObjectDestroyed` run at the next safe point in the tick with final state still readable.
- **Replicated `SetActive`:** Calling `gameObject.SetActive(false)` on the state owner deactivates the object on every peer; on non-owners it is local only.
- **Execution order:** Network callbacks follow Unity's **Script Execution Order** and `[DefaultExecutionOrder]` by default (`[ExecutionOrder]`, `[ExecuteBefore]`, `[ExecuteAfter]` override for network callbacks only).
- **Interpolation & local physics:** `Interpolate State Owner` is on by default on `NetworkTransform` and `[Smooth]` (turn off if the state owner moves the object in `Update`). Local non-networked rigidbodies interpolate automatically (`InterpolateLocalRigidbodies`) - apply forces in `NetworkFixedUpdate` and read `Rigidbody.position` outside ticks.

### 9. Settings, scenes, and disconnect lifecycle
- **`NetickConfig` (`Assets/Netick/Resources/netickConfig.asset`):**
  - `ExtraInterpolationDelay` is now in **seconds**, not sync intervals. Convert the old value as `oldValue * ServerDivisor / TickRate`.
  - `MaxConnections` counts **clients only** (for a host, one less than Netick 2's `MaxPlayers`), and `MaxPeers` must be strictly greater than `MaxConnections`.
  - `EnableAreaOfInterest` only toggles AoI grid cells; custom interest groups and `PerPeerRates` work even when it is off.
  - Check **Auto Get Prefabs** / `PrefabFolders` - peers with mismatched prefab lists or **Game Version** are refused as `Incompatible`.
- **Client disconnect lifecycle:** A client sandbox stays alive after `Leave()`, kick, or disconnect (its objects are destroyed and it can `Connect` or `Reconnect()`). If the game expects the sandbox to shut down on disconnect, verify `sandbox.Shutdown()` is called in `OnDisconnectedFromServer`.
- **Input accumulation on low/high FPS:** On frames that run multiple ticks, Netick repeats the input and sets `isDuplicated = true` on the extra ticks; on frames with no tick, `SetInput` is kept for the next tick, so accumulate one-shot actions (like jump/fire) by reading back with `GetInput` first.
- **`NetworkEvents` component in scenes/prefabs:** Inspector UnityEvents pointing to methods whose signature changed (e.g. `OnObjectCreated`, `OnDisconnectedFromServer`, `OnDataReceived`) must be rebound if Unity shows them as missing.

## Phase 4 - Verify the Port

1. **Compile cleanly:** Open the project in Unity (or run `N2Porter --check`) and confirm zero C# errors and zero Netick weaver errors.
2. **Audit Unity Inspector assets:** Check **Tools > Netick > Settings** (`NetickConfig`), transport asset references, `NetworkAnimator` sync options, and `NetworkEvents` Inspector bindings.
3. **Run a live Host + Client smoke test** in Play Mode (or via `GameStarter` / automated PlayMode tests):
   - Host starts and client connects cleanly.
   - Player spawns, `OnInputOwnerChanged` attaches camera/input only on the owning client.
   - Movement, client-side prediction, physics, and `[Smooth]` interpolation behave without snapping or jitter.
   - `[OnChanged]` visuals/UI trigger properly without writing networked state (and without firing one-shot VFX on late-join catch-up).
   - RPCs, animations (`NetworkAnimator`), interest management, scene switches, and disconnect/reconnect work end-to-end.

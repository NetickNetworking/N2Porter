# N2Porter

N2Porter ports a Unity project from Netick 2 to Netick for GameObjects, the Unity integration of Netick 3. It rewrites
the project's scripts, scenes, prefabs, assets, assembly definitions and package manifest in place, and writes a report
of what it changed and what is left to do by hand.

## Download

Each [release](https://github.com/NetickNetworking/N2Porter/releases) has a build for Windows (x64, Arm64), macOS
(Apple silicon, Intel) and Linux (x64, Arm64). It is one executable and needs nothing installed. On macOS, a build
downloaded with a browser is quarantined; clear that with `xattr -d com.apple.quarantine N2Porter` before running it.

## Porting a project

1. Run it on a copy of the project, or on a clean git checkout, so that every change it makes can be reviewed.
2. Open the project in Unity with Netick 2 once, with an editor set under **Preferences > External Tools** so that Unity
   writes the project's C# projects, then close Unity. The porter reads each script against what it binds to in
   Netick 2. Without those C# projects it reads every script under `Assets` against the Unity install the project
   names, with a default set of defines.
3. Run the porter from a terminal:

   ```
   N2Porter <Unity project> [options]
     --netick2 <folder>   Netick 2's package folder (found from the project's C# projects or manifest)
     --package <spec>     manifest entry for Netick for GameObjects (default: its git URL)
     --check <folder>     compile the ported scripts against the Netick 3 assemblies in this folder
                          (a project's Library/ScriptAssemblies with Netick 3 in it) and list the errors
     --report <file>      write the report there instead (default: <project>/N2PorterReport.md)
     --dry                change nothing; report what would change
     --code-only, --assets-only
     --version
   ```

4. When Netick 2 is in the project's `Assets` folder, delete it as the report says, keeping
   `Resources/netickConfig.asset` and its `.meta`.
5. Open the project. The Package Manager installs Netick for GameObjects from the manifest entry the porter wrote
   (with the default git URL, Unity needs git installed).
6. Work through the report's to-do list. The
   [migration guide](https://netick.net/docs/3/host-client/articles/migrating-from-netick-2.html) explains each change.

## Porting with an AI coding agent

[SKILL.md](SKILL.md) is an agent skill you can hand to an AI coding agent (Claude Code, Cursor, Codex, Copilot, Antigravity, etc.) to run N2Porter, work through `N2PorterReport.md`, and audit the behavioural differences that still compile cleanly (such as moving `[Networked]` writes out of render-time `[OnChanged]` callbacks, checking `IsInputOwner` in `OnInputOwnerChanged`, and updating `NetworkAnimator` calls).

## What it changes

- **Scripts.** Each name is ported by what it binds to in Netick 2, so the game's own members of the same name stay as
  they are. Renames, `Connect`'s argument order, `OnChangedData<T>` from the property each callback is for (and the
  helpers and events it is passed on to), listener and event handler parameters, `[Networked]` arguments and collection
  fields, `Engine` members, the input owner setter, RPC callers through an `RpcContext` parameter, replay recording,
  launch data and the rest of the table in [Rules.cs](Rules.cs). A script gets the usings for the types Netick 3 keeps
  in another namespace, such as `using Netick.Unity;` for `[Networked]`. Handlers of `OnPlayerConnected`,
  `OnPlayerDisconnected`, `OnClientConnected` and `OnClientDisconnected`, which Netick 2 raised on the server only,
  return at once on other peers, since their Netick 3 counterparts are raised on every peer.
- **Scenes, prefabs and assets.** Components of Netick 2 classes, inside its DLLs or its scripts, are pointed at Netick
  3's scripts of the same name; the LiteNetLib transport asset becomes a UDP transport asset with the same GUID. When
  a scene or prefab uses the transport asset Netick 2 ships, a copy of it goes to `Assets/Netick/UDP Transport.asset`
  with that GUID, so the reference holds once Netick 2 is removed. A `PlayerSpawner`'s player prefab, a GameObject in
  Netick 2, is set to that prefab's `NetworkObject`, which Netick 3 holds.
- **Assembly definitions.** References to Netick 2's sample and Pro assemblies and to LiteNetLib are moved or dropped.
- **Lag compensation.** HitShapes, HitShape Containers and Netick 2 Pro's code move to Lag Compensation for GameObjects,
  which the report asks to install.
- **Package manifest.** `com.karrar.netick` is replaced with `com.karrar.netick.gameobjects`.

## The report

`N2PorterReport.md` lists what was ported, notes on renames that mean something a little different, and what is left to
do by hand, with lines in the ported files. Among those are change callbacks that write networked state, themselves or
through the methods, overrides and event handlers they reach: Netick 3 calls a change callback once the change is shown,
not from the setter, so game rules written there move into the tick. With `--check` it also compiles the ported scripts
against Netick 3's assemblies (a `Library/ScriptAssemblies` of a project with Netick for GameObjects) and lists the
errors.

## Building from source

With the .NET 10 SDK:

```
dotnet run -c Release -- <Unity project> [options]
dotnet publish -c Release -r <runtime> --self-contained -p:PublishSingleFile=true -o out
```

Members are keyed in [Rules.cs](Rules.cs) by the Netick 2 type that declares them. A value is a new name, a path from
the same receiver (`Recorder.IsRecording`), or empty to drop the member. Calls whose arguments change are in
`Rewriter.VisitInvocationExpression` in [CodePass.cs](CodePass.cs). [Netick3.cs](Netick3.cs) holds the GUIDs of Netick
for GameObjects' scripts and assembly definitions.

## License

The porter is under the MIT license; see [LICENSE.md](LICENSE.md). Its release builds include the .NET runtime and
Roslyn; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

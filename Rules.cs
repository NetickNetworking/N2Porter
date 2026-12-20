namespace N2Porter;

/// <summary>Netick 2 names and what Netick 3 calls them, keyed by the Netick 2 type that declares them.</summary>
static class Rules
{
    // Member -> a new name; a path from the same receiver ("Recorder.IsRecording"); or "" to drop the member (E.M -> E).
    // Keys are "DeclaringType.Member", or "*.Member" for a name that means one thing wherever Netick 2 declares it.
    public static readonly Dictionary<string, string> Members = new()
    {
        ["Network.Launch"]                             = "Start",
        ["NetworkSandbox.LocalPlayer"]                 = "LocalPeer",
        ["NetworkSandbox.ContainsPlayer"]              = "HasPlayer",
        ["NetworkSandbox.ConnectedPlayers"]            = "Players",
        ["NetworkSandbox.ConnectedClients"]            = "Players",
        ["NetworkSandbox.StartMode"]                   = "Mode",
        ["NetworkSandbox.DisconnectFromServer"]        = "Leave",
        ["NetworkSandbox.IsReplay"]                    = "IsReplaySandbox",
        ["NetworkSandbox.IsRecording"]                 = "Recorder.IsRecording",
        ["NetworkSandbox.Resimulations"]               = "ResimulationCount",
        ["NetworkSandbox.Instantiate"]                 = "LocalInstantiate",
        ["NetworkSandbox.ServerEndPoint"]              = "ServerAddress",
        ["NetworkSandbox.FindPlayerByEndPoint"]        = "FindPlayerByAddress",
        ["NetworkSandbox.AttachNonNetworkedRigidbody"] = "AttachRigidbody",
        ["NetworkSandbox.DetachNonNetworkedRigidbody"] = "DetachRigidbody",
        ["NetworkSandbox.PreNetworkUpdate"]            = "OnBeforeNetworkUpdate",
        ["NetworkSandbox.PostNetworkUpdate"]           = "OnAfterNetworkUpdate",
        ["NetworkSandbox.PreNetworkFixedUpdate"]       = "OnBeforeNetworkFixedUpdate",
        ["NetworkSandbox.PostNetworkFixedUpdate"]      = "OnAfterNetworkFixedUpdate",
        ["NetworkSandbox.PreNetworkRender"]            = "OnBeforeNetworkRender",
        ["NetworkSandbox.PostNetworkRender"]           = "OnAfterNetworkRender",
        ["*.IsOwner"]                                  = "IsStateOwner",
        ["*.IsInputSource"]                            = "IsInputOwner",
        ["*.InputSource"]                              = "InputOwner",
        ["*.InputSourcePlayerId"]                      = "InputOwner",
        ["*.StateSize"]                                = "StateBytes",
        ["*.OnInputSourceLeft"]                        = "OnInputOwnerLeft",
        ["*.OnInputSourceChanged"]                     = "OnInputOwnerChanged",
        ["NetworkBehaviour.IsInterested"]              = "Object.IsInterested",
        ["NetworkBehaviour.IsPlayer"]                  = "Sandbox.IsPlayer",
        ["NetworkObject.SetNarrowphaseInterest"]       = "SetInterest",
        ["NetworkPlayer.PlayerId"]                     = "",
        ["InterpolationSource.PredictedSnapshot"]      = "Local",
        ["InterpolationSource.RemoteSnapshot"]         = "Remote",
        ["NetworkConnection.PlayerId"]                 = "",
        ["Replay.Playback"]                            = "",
        ["NetworkConnectionRequest.Source"]            = "Address",
        ["NetworkConnectionRequest.DataLength"]        = "Data.Length",
        ["RpcPeers.Owner"]                             = "StateOwner",
        ["InterpolationSource.RemoteSnapshot"]         = "Remote",
        ["NetickStartMode.ReplayClient"]               = "Replay",
        ["StartMode.ReplayClient"]                     = "Replay",
        ["NetickConfig.MaxPlayers"]                    = "MaxConnections",
        ["NetickConfig.MaxSendableDataSize"]           = "MaxStateBytesPerTick",
        ["NetickConfig.ServerDivisor"]                 = "SyncDivisor",
        ["NetickConfig.CustomGroupCount"]              = "CustomInterestGroupCount",
        ["NetickConfig.WorldSize"]                     = "AoIWorldSize",
        ["NetworkCallbacks.OnInputRead"]               = "OnInput",
        ["NetworkCallbacks.OnClientConnected"]         = "OnPeerConnected",
        ["NetworkCallbacks.OnClientDisconnected"]      = "OnPeerDisconnected",
        ["NetworkCallbacks.OnPlayerConnected"]         = "OnPlayerJoined",
        ["NetworkCallbacks.OnPlayerDisconnected"]      = "OnPlayerLeft",
        ["NetworkCallbacks.OnSceneLoaded"]             = "OnSceneOperationDone",
        ["NetworkCallbacks.OnSceneLoadStarted"]        = "OnSceneOperationBegan",
    };

    // sandbox.Engine.X -> sandbox.<value>; "" has no Netick 3 counterpart.
    public static readonly Dictionary<string, string> Engine = new()
    {
        ["IsInvokingNetworkRender"] = "IsRendering",
        ["PreRollback"]             = "OnBeforeRollback",
        ["PostRollback"]            = "OnAfterRollback",
        ["PostResimulation"]        = "OnAfterResimulation",
        ["AllEntities"]             = "Objects",
        ["GetPlayerEntity"]         = "GetPlayerObject",
        ["SetPlayerEntity"]         = "SetPlayerObject",
        ["IsIMEnabled"]             = "InterestManagement.AreaOfInterestEnabled",
        ["MaxClients"]              = "Config.MaxConnections",
        ["GetWorldStateTotalSize"]  = "GetWorldStateTotalSize",
        ["GetWorldStateBlockSize"]  = "GetWorldStateBlockSize",
        ["GetWorldStateBlockCount"] = "GetWorldStateBlockCount",
        ["CopyWorldStateTo"]        = "CopyWorldStateTo",
        ["Tick"]                    = "Tick",
        ["IsServer"]                = "IsServer",
        ["IsClient"]                = "IsClient",
        ["SimulatedLossIn"]         = "",
        ["SimulatedLossOut"]        = "",
        ["IsReplayEnabled"]         = "",
        ["LagCompensation"]         = "GetLagCompensation()",
    };

    // Members of Netick 2's `Timer` (a SimulationClock): the sandbox members that replace them.
    public static readonly Dictionary<string, string> Timer = new()
    {
        ["Alpha"]      = "LocalAlpha",
        ["FixedDelta"] = "FixedDeltaTime",
        ["DeltaTime"]  = "DeltaTime",
    };

    public static readonly Dictionary<string, string> Types = new()
    {
        ["NetworkPlayer"]               = "NetworkPlayerId",
        ["NetworkConnection"]           = "NetworkPlayerId",
        ["ServerConnection"]            = "NetworkPlayerId",
        ["TransportDisconnectReason"]   = "NetworkDisconnectReason",
        ["NetickStartMode"]             = "NetworkStartMode",
        ["Relevancy"]                   = "NetworkPredictionMode",
        ["LiteNetLibTransportProvider"] = "UdpTransportProvider",
        ["NetickTransport"]             = "UdpTransport",
        ["NetworkTransport"]            = "INetworkTransport",
    };

    // Members with no direct counterpart: what to do instead.
    public static readonly Dictionary<string, string> Manual = new()
    {
        ["NetworkSandbox.ConnectedServer"]               = "`ConnectedServer`: a client's server is peer 0.",
        ["NetworkSandbox.CurrentRpcCaller"]              = "`CurrentRpcCaller` outside an RPC: read the caller from an `RpcContext` parameter of the RPC.",
        ["NetworkSandbox.CurrentRpcSource"]              = "`CurrentRpcSource` outside an RPC: read the caller from an `RpcContext` parameter of the RPC.",
        ["NetworkSandbox.CreateMatch"]                   = "Matchmaking: use the platform's lobbies with a transport that runs its sessions in them.",
        ["NetworkSandbox.RefreshMatchList"]              = "Matchmaking: use the platform's lobbies with a transport that runs its sessions in them.",
        ["NetworkSandbox.Timer"]                         = "`Timer`: use `FixedDeltaTime`, `LocalAlpha`, `NetworkTime` and the other timing members of the sandbox.",
        ["NetworkSandbox.StartReplayPlayback"]           = "Replay playback: start it with `Network.StartAsReplay(path, prefabs)`.",
        ["NetworkSandbox.ReplayTransport"]               = "`ReplayTransport`: a recording is a file or a clip in memory.",
        ["NetworkSandbox.GetDefaultLoadSceneParameters"] = "Not needed: `LoadSceneAsync` loads additively and takes a `LocalPhysicsMode`.",
        ["NetworkSandbox.GetDefaultPhysicsMode"]         = "Not needed: `LoadSceneAsync` loads additively and takes a `LocalPhysicsMode`.",
        ["NetworkSandbox.LoadCustomSceneAsync"]          = "Custom scenes join the scene catalog through the scene handler; load them with `LoadSceneAsync` by index or name.",
        ["NetworkSandbox.UnloadCustomSceneAsync"]        = "Custom scenes join the scene catalog through the scene handler; unload them with `UnloadSceneAsync`.",
        ["NetworkPlayer.PlayerObject"]                   = "`PlayerObject` was a slot for your own data: keep that data yourself, keyed by the player id. The player's network object is `sandbox.GetPlayerObject(peer)`.",
        ["NetworkPlayer.AddInterestBoxArea"]             = "Interest areas are set once: `sandbox.InterestManagement.SetArea(peer, bounds, layer)` or `Follow(peer, transform, size, layer)`.",
        ["NetworkPlayer.AddInterestGroup"]               = "Interest groups are set once: `sandbox.SetGroupInterest(peer, group, true)`.",
        ["NetworkPlayer.RTT"]                            = "Connection stats: `sandbox.GetStats(peer)`.",
        ["NetworkConnection.RTT"]                        = "Connection stats: `sandbox.GetStats(peer)`.",
        ["NetworkConnection.SendData"]                   = "`SendData`: `sandbox.SendData(peer, bytes, reliable)`.",
        ["NetworkObject.ResetInterpolationBuffers"]      = "`ResetInterpolationBuffers`: call `Teleport()` on the behaviour or its `NetworkTransform`.",
        ["NetworkObject.SetParent"]                      = "Parenting: `SetParent(transform)` on a `NetworkParentable`, which `NetworkTransform` is.",
        ["NetworkBehaviour.FindInterpolator"]            = "`FindInterpolator`: `TryGetInterpolator<T>(name, out interpolator)`, or `GetRender<T>(name)`.",
        ["NetworkBehaviour.OnBecameInterested"]          = "`OnBecameInterested`: override `OnInterestChanged(bool interested)`.",
        ["NetworkBehaviour.OnBecameUninterested"]        = "`OnBecameUninterested`: override `OnInterestChanged(bool interested)`.",
        ["OnChangedData.GetArrayChangedElementIndex"]    = "Changed elements: `change.GetChangedIndexes(list)`, then `change.Previous[i]`.",
        ["OnChangedData.GetArrayPreviousElementValue"]   = "Changed elements: `change.GetChangedIndexes(list)`, then `change.Previous[i]`.",
        ["Network.StartAsServerAndClient"]               = "Several sandboxes: `Network.Start(settings, NetworkStartMode.Host, clients, i => transport, port)`.",
        ["Network.StartAsMultiplePeers"]                 = "Several sandboxes: `Network.Start(settings, NetworkStartMode.Host, clients, i => transport, port)`.",
        ["Network.StartAsReplayClient"]                  = "Replay playback: `Network.StartAsReplay(path, prefabs)`.",
        ["RemoteInterpolation.ResetEntityToAuth"]        = "Call `Teleport()` on the behaviour or its `NetworkTransform`.",
        ["NetworkEventsListener.OnDataReceived"]         = "`OnDataReceived(sandbox, peer, data)` takes the bytes as a `ReadOnlySpan<byte>`.",
        ["NetworkEventsListener.OnMatchListUpdate"]      = "Matchmaking: use the platform's lobbies.",
        ["NetworkEventsListener.OnMatchCreated"]         = "Matchmaking: use the platform's lobbies.",
        ["NetickConfig.EnableReplay"]                    = "Every sandbox can record.",
        ["LagCompensation.CanRewind"]                    = "`CanRewind(connection)`: on the server, `Sandbox.GetLagCompensation().CanRewind(player)`.",
        ["Network.GameVersion"]                          = "A server refuses a client of another game version by itself, and its `OnConnectFailed` reports `Incompatible`. `Network.GameVersion` is the version string.",
    };

    // Renames that keep compiling but mean something a little different: noted once in the report.
    public static readonly Dictionary<string, string> Notes = new()
    {
        ["NetickConfig.MaxPlayers"]               = "`MaxConnections` counts clients only, so a host's is one less than its Netick 2 `MaxPlayers`.",
        ["NetworkBehaviour.OnInputSourceChanged"] = "`OnInputOwnerChanged` runs on every peer for every change; code that sets up the local player checks `IsInputOwner` first.",
    };

    /// <summary>A listener callback or sandbox event whose parameters changed: Netick 2's parameters kept, by index,
    /// and the ones added before or after them. <c>ServerOnly</c>: Netick 2 told only the server and Netick 3 tells
    /// every member, so the handler gets a server check.</summary>
    public sealed record Signature(string Name, int[] Keep, string Before = null, string After = null, bool ServerOnly = false);

    public static readonly Dictionary<string, Signature> Signatures = new()
    {
        ["OnConnectedToServer"]      = new("OnConnectedToServer", [0]),
        ["OnDisconnectedFromServer"] = new("OnDisconnectedFromServer", [0, 2]),
        ["OnClientConnected"]        = new("OnPeerConnected", [0, 1], ServerOnly: true),
        ["OnClientDisconnected"]     = new("OnPeerDisconnected", [0, 1, 2], ServerOnly: true),
        ["OnPlayerConnected"]        = new("OnPlayerJoined", [0, 1], ServerOnly: true),
        ["OnPlayerDisconnected"]     = new("OnPlayerLeft", [0, 1], ServerOnly: true),
        ["OnObjectCreated"]          = new("OnObjectCreated", [0], Before: "NetworkSandbox sandbox"),
        ["OnObjectDestroyed"]        = new("OnObjectDestroyed", [0], Before: "NetworkSandbox sandbox"),
        ["OnSceneLoaded"]            = new("OnSceneOperationDone", [0], After: "NetworkSceneOperation operation"),
        ["OnSceneLoadStarted"]       = new("OnSceneOperationBegan", [0], After: "NetworkSceneOperation operation"),
        ["OnInputRead"]              = new("OnInput", [0]),
    };
}

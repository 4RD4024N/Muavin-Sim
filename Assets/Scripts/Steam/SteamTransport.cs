using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Steamworks;
using Unity.Netcode;
using UnityEngine;

// Netcode over Steam's own networking (SteamNetworkingSockets, peer to peer through Valve's
// relays): no ports to open, no addresses - the host listens, a friend connects to the host's
// Steam ID (found through the Steam lobby, SteamHub). Put on the NetworkManager in place of the
// UnityTransport for a Steam game; LAN games keep the UnityTransport.
public class SteamTransport : NetworkTransport
{
    private const ulong HostId = 0;
    private const int MaxMessagesPerPoll = 256;

    // The host to connect to (a client's), set by SteamHub before StartClient.
    public ulong HostSteamId;

    private bool isServer;
    private HSteamListenSocket listenSocket = HSteamListenSocket.Invalid;
    private HSteamNetConnection hostConnection = HSteamNetConnection.Invalid;
    private readonly Dictionary<ulong, HSteamNetConnection> clients = new Dictionary<ulong, HSteamNetConnection>();
    private readonly Queue<(NetworkEvent kind, ulong id, byte[] data)> events = new Queue<(NetworkEvent, ulong, byte[])>();
    private readonly IntPtr[] incoming = new IntPtr[MaxMessagesPerPoll];
    private Callback<SteamNetConnectionStatusChangedCallback_t> statusChanged;

    public override ulong ServerClientId => HostId;

    public override void Initialize(NetworkManager networkManager = null)
    {
        statusChanged ??= Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatusChanged);
    }

    public override bool StartServer()
    {
        if (!SteamHub.Available)
            return false;
        isServer = true;
        SteamNetworkingUtils.InitRelayNetworkAccess();
        listenSocket = SteamNetworkingSockets.CreateListenSocketP2P(0, 0, null);
        return listenSocket != HSteamListenSocket.Invalid;
    }

    public override bool StartClient()
    {
        if (!SteamHub.Available || HostSteamId == 0)
            return false;
        isServer = false;
        SteamNetworkingUtils.InitRelayNetworkAccess();
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID64(HostSteamId);
        hostConnection = SteamNetworkingSockets.ConnectP2P(ref identity, 0, 0, null);
        return hostConnection != HSteamNetConnection.Invalid;
    }

    private void OnStatusChanged(SteamNetConnectionStatusChangedCallback_t change)
    {
        HSteamNetConnection connection = change.m_hConn;
        ulong id = connection.m_HSteamNetConnection;
        switch (change.m_info.m_eState)
        {
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                // Someone knocking on the host's door: let them in (Netcode's approval decides).
                if (isServer && change.m_info.m_hListenSocket == listenSocket
                    && SteamNetworkingSockets.AcceptConnection(connection) != EResult.k_EResultOK)
                    SteamNetworkingSockets.CloseConnection(connection, 0, "Kabul edilemedi", false);
                break;
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                if (isServer)
                {
                    clients[id] = connection;
                    events.Enqueue((NetworkEvent.Connect, id, null));
                }
                else if (connection == hostConnection)
                {
                    events.Enqueue((NetworkEvent.Connect, HostId, null));
                }
                break;
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                SteamNetworkingSockets.CloseConnection(connection, 0, null, false);
                if (isServer)
                {
                    if (clients.Remove(id))
                        events.Enqueue((NetworkEvent.Disconnect, id, null));
                }
                else if (connection == hostConnection)
                {
                    hostConnection = HSteamNetConnection.Invalid;
                    events.Enqueue((NetworkEvent.Disconnect, HostId, null));
                }
                break;
        }
    }

    public override NetworkEvent PollEvent(out ulong clientId, out ArraySegment<byte> payload, out float receiveTime)
    {
        if (events.Count == 0)
            Receive();
        receiveTime = Time.realtimeSinceStartup;
        if (events.Count == 0)
        {
            clientId = 0;
            payload = default;
            return NetworkEvent.Nothing;
        }
        (NetworkEvent kind, ulong id, byte[] data) next = events.Dequeue();
        clientId = next.id;
        payload = next.data != null ? new ArraySegment<byte>(next.data) : default;
        return next.kind;
    }

    // Everything that came in since the last time, as Data events.
    private void Receive()
    {
        if (isServer)
        {
            foreach (KeyValuePair<ulong, HSteamNetConnection> client in clients)
                Drain(client.Value, client.Key);
        }
        else if (hostConnection != HSteamNetConnection.Invalid)
        {
            Drain(hostConnection, HostId);
        }
    }

    private void Drain(HSteamNetConnection connection, ulong id)
    {
        int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(connection, incoming, MaxMessagesPerPoll);
        for (int i = 0; i < count; i++)
        {
            SteamNetworkingMessage_t message = SteamNetworkingMessage_t.FromIntPtr(incoming[i]);
            var data = new byte[message.m_cbSize];
            Marshal.Copy(message.m_pData, data, 0, message.m_cbSize);
            SteamNetworkingMessage_t.Release(incoming[i]);
            events.Enqueue((NetworkEvent.Data, id, data));
        }
    }

    public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery)
    {
        HSteamNetConnection connection = isServer
            ? (clients.TryGetValue(clientId, out HSteamNetConnection client) ? client : HSteamNetConnection.Invalid)
            : hostConnection;
        if (connection == HSteamNetConnection.Invalid || payload.Count == 0)
            return;
        int flags = networkDelivery == NetworkDelivery.Unreliable || networkDelivery == NetworkDelivery.UnreliableSequenced
            ? Constants.k_nSteamNetworkingSend_UnreliableNoNagle
            : Constants.k_nSteamNetworkingSend_ReliableNoNagle;
        GCHandle pinned = GCHandle.Alloc(payload.Array, GCHandleType.Pinned);
        try
        {
            IntPtr start = pinned.AddrOfPinnedObject() + payload.Offset;
            SteamNetworkingSockets.SendMessageToConnection(connection, start, (uint)payload.Count, flags, out _);
        }
        finally
        {
            pinned.Free();
        }
    }

    public override void DisconnectRemoteClient(ulong clientId)
    {
        if (clients.TryGetValue(clientId, out HSteamNetConnection connection))
        {
            SteamNetworkingSockets.CloseConnection(connection, 0, "Oyundan çıkarıldı", true);
            clients.Remove(clientId);
        }
    }

    public override void DisconnectLocalClient()
    {
        if (hostConnection != HSteamNetConnection.Invalid)
            SteamNetworkingSockets.CloseConnection(hostConnection, 0, "Ayrıldı", true);
        hostConnection = HSteamNetConnection.Invalid;
    }

    public override ulong GetCurrentRtt(ulong clientId)
    {
        HSteamNetConnection connection = isServer
            ? (clients.TryGetValue(clientId, out HSteamNetConnection client) ? client : HSteamNetConnection.Invalid)
            : hostConnection;
        if (connection == HSteamNetConnection.Invalid)
            return 0;
        var status = new SteamNetConnectionRealTimeStatus_t();
        var lanes = new SteamNetConnectionRealTimeLaneStatus_t();
        return SteamNetworkingSockets.GetConnectionRealTimeStatus(connection, ref status, 0, ref lanes) == EResult.k_EResultOK
            ? (ulong)Mathf.Max(0, status.m_nPing) : 0;
    }

    public override void Shutdown()
    {
        foreach (HSteamNetConnection connection in clients.Values)
            SteamNetworkingSockets.CloseConnection(connection, 0, "Oyun kapandı", false);
        clients.Clear();
        if (hostConnection != HSteamNetConnection.Invalid)
            SteamNetworkingSockets.CloseConnection(hostConnection, 0, "Ayrıldı", false);
        hostConnection = HSteamNetConnection.Invalid;
        if (listenSocket != HSteamListenSocket.Invalid)
            SteamNetworkingSockets.CloseListenSocket(listenSocket);
        listenSocket = HSteamListenSocket.Invalid;
        events.Clear();
        statusChanged?.Dispose();
        statusChanged = null;
    }
}

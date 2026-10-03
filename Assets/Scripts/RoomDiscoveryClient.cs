using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

// Sits on the multiplayer menu: while enabled, broadcasts a discovery ping on the LAN
// every second and collects replies from RoomBroadcastService into a live server list,
// so players can pick a room from a list instead of typing a host's IP address.
public class RoomDiscoveryClient : MonoBehaviour
{
    private const string ProtocolTag = "MUAVIN1";
    private const float BroadcastInterval = 1f;
    private const float RoomStaleTime = 3f;

    private readonly Dictionary<string, RoomInfo> rooms = new Dictionary<string, RoomInfo>();
    private readonly ConcurrentQueue<(string key, RoomInfo room)> incoming = new ConcurrentQueue<(string, RoomInfo)>();
    private readonly ConcurrentDictionary<long, long> pendingRequestSentMs = new ConcurrentDictionary<long, long>();

    private UdpClient socket;
    private Thread receiveThread;
    private Stopwatch stopwatch;
    private long nextRequestId;
    private volatile bool running;
    private float broadcastTimer;
    private List<IPAddress> broadcastTargets;
    private float nextTargetRefresh;
    private bool warnedBroadcastFailed;

    public IReadOnlyCollection<RoomInfo> Rooms => rooms.Values;
    public IReadOnlyDictionary<string, RoomInfo> RoomsByKey => rooms;

    private void Awake()
    {
        stopwatch = Stopwatch.StartNew();
    }

    private void OnEnable()
    {
        rooms.Clear();
        while (incoming.TryDequeue(out _)) { }
        broadcastTimer = BroadcastInterval;
        StartSocket();
    }

    private void OnDisable()
    {
        StopSocket();
    }

    private void StartSocket()
    {
        if (running)
            return;

        try
        {
            socket = new UdpClient(0);
            socket.EnableBroadcast = true;
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogError($"RoomDiscoveryClient: failed to open socket: {e.Message}");
            socket = null;
            return;
        }

        running = true;
        receiveThread = new Thread(ReceiveLoop) { IsBackground = true };
        receiveThread.Start();
    }

    private void StopSocket()
    {
        running = false;
        socket?.Close();
        socket = null;
        receiveThread = null;
        pendingRequestSentMs.Clear();
    }

    private void Update()
    {
        broadcastTimer += Time.unscaledDeltaTime;
        if (broadcastTimer >= BroadcastInterval)
        {
            broadcastTimer = 0f;
            SendDiscoveryRequest();
        }

        while (incoming.TryDequeue(out var entry))
        {
            entry.room.LastSeenRealtime = Time.realtimeSinceStartup;
            // The same room heard over two networks: keep the quicker route while it lasts.
            if (rooms.TryGetValue(entry.key, out RoomInfo known) && known.Address != entry.room.Address
                && known.Ping < entry.room.Ping && entry.room.LastSeenRealtime - known.LastSeenRealtime < BroadcastInterval * 1.5f)
            {
                known.PlayerCount = entry.room.PlayerCount;
                known.HasPassword = entry.room.HasPassword;
                known.Name = entry.room.Name;
                continue;
            }
            rooms[entry.key] = entry.room;
        }

        PruneStaleRooms();
    }

    private void PruneStaleRooms()
    {
        if (rooms.Count == 0)
            return;

        List<string> stale = null;
        foreach (KeyValuePair<string, RoomInfo> kvp in rooms)
        {
            if (Time.realtimeSinceStartup - kvp.Value.LastSeenRealtime > RoomStaleTime)
            {
                stale ??= new List<string>();
                stale.Add(kvp.Key);
            }
        }

        if (stale == null)
            return;

        foreach (string key in stale)
            rooms.Remove(key);
    }

    private void SendDiscoveryRequest()
    {
        if (socket == null)
            return;

        long requestId = ++nextRequestId;
        pendingRequestSentMs[requestId] = stopwatch.ElapsedMilliseconds;

        string message = $"{ProtocolTag}|DISCOVER|{requestId}";
        byte[] data = Encoding.UTF8.GetBytes(message);

        // 255.255.255.255 only leaves through Windows' preferred adapter, so a room on a VPN
        // (Radmin, Hamachi, ZeroTier) or a second network card would never hear it - each
        // network's own broadcast address gets the ping too.
        if (broadcastTargets == null || Time.realtimeSinceStartup > nextTargetRefresh)
        {
            broadcastTargets = FindBroadcastTargets();
            nextTargetRefresh = Time.realtimeSinceStartup + 10f;
        }

        bool anySent = false;
        foreach (IPAddress target in broadcastTargets)
        {
            try
            {
                socket.Send(data, data.Length, new IPEndPoint(target, RoomBroadcastService.DiscoveryPort));
                anySent = true;
            }
            catch (Exception)
            {
                // That network is down or refuses broadcasts - the others still get it.
            }
        }
        if (!anySent && !warnedBroadcastFailed)
        {
            warnedBroadcastFailed = true;
            UnityEngine.Debug.LogWarning("RoomDiscoveryClient: broadcast failed on every network.");
        }
    }

    private static List<IPAddress> FindBroadcastTargets()
    {
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (UnicastIPAddressInformation unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask == null)
                        continue;
                    byte[] address = unicast.Address.GetAddressBytes();
                    byte[] mask = unicast.IPv4Mask.GetAddressBytes();
                    if (address.Length != 4 || mask.Length != 4)
                        continue;
                    var broadcast = new byte[4];
                    for (int i = 0; i < 4; i++)
                        broadcast[i] = (byte)(address[i] | ~mask[i]);
                    var target = new IPAddress(broadcast);
                    if (!targets.Contains(target))
                        targets.Add(target);
                }
            }
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning($"RoomDiscoveryClient: couldn't list network adapters: {e.Message}");
        }
        // The host may be on this very machine (a second window).
        targets.Add(IPAddress.Loopback);
        return targets;
    }

    private void ReceiveLoop()
    {
        UdpClient localSocket = socket;
        while (running && localSocket != null)
        {
            IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
            byte[] data;
            try
            {
                data = localSocket.Receive(ref remoteEndPoint);
            }
            catch (Exception)
            {
                // Socket closed (OnDisable) or transient network error - exit the loop.
                break;
            }

            ParseResponse(data, remoteEndPoint);
        }
    }

    private void ParseResponse(byte[] data, IPEndPoint remoteEndPoint)
    {
        string message;
        try
        {
            message = Encoding.UTF8.GetString(data);
        }
        catch (Exception)
        {
            return;
        }

        string[] parts = message.Split('|');
        if (parts.Length != 9 || parts[0] != ProtocolTag || parts[1] != "ROOM")
            return;

        if (!long.TryParse(parts[2], out long requestId))
            return;
        if (!bool.TryParse(parts[4], out bool hasPassword))
            return;
        if (!int.TryParse(parts[5], out int playerCount))
            return;
        if (!int.TryParse(parts[6], out int maxPlayers))
            return;
        if (!ushort.TryParse(parts[7], out ushort gamePort))
            return;

        string roomName = Uri.UnescapeDataString(parts[3]);

        int ping = 0;
        if (pendingRequestSentMs.TryGetValue(requestId, out long sentMs))
            ping = (int)Math.Max(0, stopwatch.ElapsedMilliseconds - sentMs);

        string address = remoteEndPoint.Address.ToString();
        string key = string.IsNullOrEmpty(parts[8]) ? $"{address}:{gamePort}" : parts[8];

        RoomInfo room = new RoomInfo
        {
            Name = roomName,
            HasPassword = hasPassword,
            PlayerCount = playerCount,
            MaxPlayers = maxPlayers,
            Ping = ping,
            Address = address,
            Port = gamePort,
        };

        incoming.Enqueue((key, room));
    }
}

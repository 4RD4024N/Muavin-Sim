using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

// Lives on the NetworkManager while hosting: answers LAN discovery broadcasts from
// RoomDiscoveryClient so joiners get a server list instead of having to type an IP.
public class RoomBroadcastService : MonoBehaviour
{
    public const ushort DiscoveryPort = 47776;
    private const string ProtocolTag = "MUAVIN1";

    private UdpClient socket;
    private Thread listenThread;
    private volatile bool running;

    private volatile string roomName = "Room";
    private volatile bool hasPassword;
    private volatile int playerCount;
    private volatile int maxPlayers = 4;
    private volatile ushort gamePort;

    // Tells the same room apart when it answers on several networks (LAN and a VPN).
    private readonly string hostId = Guid.NewGuid().ToString("N");

    public void Configure(string name, bool passwordProtected, int max, ushort port)
    {
        roomName = string.IsNullOrWhiteSpace(name) ? "Room" : name.Length > 32 ? name.Substring(0, 32) : name;
        hasPassword = passwordProtected;
        maxPlayers = max;
        gamePort = port;
    }

    public void SetPlayerCount(int count)
    {
        playerCount = count;
    }

    public void BeginBroadcasting()
    {
        if (running)
            return;

        try
        {
            socket = new UdpClient();
            socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
        }
        catch (Exception e)
        {
            Debug.LogError($"RoomBroadcastService: failed to bind discovery socket: {e.Message}");
            socket = null;
            return;
        }

        running = true;
        listenThread = new Thread(ListenLoop) { IsBackground = true };
        listenThread.Start();
    }

    public void StopBroadcasting()
    {
        running = false;
        socket?.Close();
        socket = null;
        listenThread = null;
    }

    private void OnDestroy()
    {
        StopBroadcasting();
    }

    private void ListenLoop()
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
                // Socket closed (StopBroadcasting) or transient network error - exit the loop.
                break;
            }

            HandleRequest(data, remoteEndPoint, localSocket);
        }
    }

    private void HandleRequest(byte[] data, IPEndPoint remoteEndPoint, UdpClient localSocket)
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
        if (parts.Length != 3 || parts[0] != ProtocolTag || parts[1] != "DISCOVER")
            return;

        string requestId = parts[2];
        string encodedName = Uri.EscapeDataString(roomName);
        string response = $"{ProtocolTag}|ROOM|{requestId}|{encodedName}|{hasPassword}|{playerCount}|{maxPlayers}|{gamePort}|{hostId}";
        byte[] responseData = Encoding.UTF8.GetBytes(response);

        try
        {
            localSocket.Send(responseData, responseData.Length, remoteEndPoint);
        }
        catch (Exception)
        {
            // Best effort - the requester may already be gone.
        }
    }
}

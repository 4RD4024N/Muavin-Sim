using System.Text;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

public class NetworkGameManager : MonoBehaviour
{
    [SerializeField] private int maxPlayers = 4;
    [SerializeField] private Transform[] spawnPoints;

    // How long a join may try before giving up (attempts x timeout), and how long a silent
    // peer (a crashed host, a pulled cable) is waited for before the game counts it as gone.
    // The transport defaults are 60 s and 30 s - a long time to stare at a frozen world.
    private const int ConnectTimeoutMs = 1000;
    private const int MaxConnectAttempts = 12;
    private const int DisconnectTimeoutMs = 15000;

    private const string PayloadTag = "MUAVIN";

    private string expectedPasswordHash = string.Empty;

    public int MaxPlayers => maxPlayers;

    // Start (not Awake): this and NetworkManager are components on the same GameObject, and
    // Unity only guarantees Awake() runs before Start() across all components - not that
    // sibling components' Awake() methods run in Add order. When Unity happened to run
    // NetworkManager's own Awake() (which sets Singleton) after this one, Singleton was
    // still null here and threw a NullReferenceException on startup. Every component's
    // Awake() is guaranteed to have already run by the time any Start() runs, so this is
    // the first point where NetworkManager.Singleton is reliably non-null.
    private void Start()
    {
        NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;

        if (TryGetComponent(out UnityTransport transport))
        {
            transport.ConnectTimeoutMS = ConnectTimeoutMs;
            transport.MaxConnectAttempts = MaxConnectAttempts;
            transport.DisconnectTimeoutMS = DisconnectTimeoutMs;
        }
    }

    // Set from MultiplayerMenu when a room is created; empty means no password required.
    public void SetRoomPassword(string passwordHash)
    {
        expectedPasswordHash = passwordHash ?? string.Empty;
    }

    // What a joiner (and the host's own client) sends along: which build it is and the
    // password's hash, so a mismatched build is turned away with a reason instead of
    // desyncing in confusing ways.
    public static byte[] BuildPayload(string passwordHash)
    {
        return Encoding.UTF8.GetBytes($"{PayloadTag}|{BuildId}|{passwordHash ?? string.Empty}");
    }

    // Unique per build; empty in the editor, which then matches any build (testing a build
    // against the editor stays possible).
    private static string BuildId => Application.buildGUID ?? string.Empty;

    private void ApprovalCheck(
        NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        int connectedCount = NetworkManager.Singleton.ConnectedClientsIds.Count;

        if (connectedCount >= maxPlayers)
        {
            Reject(response, "Oda dolu.");
            return;
        }

        string payload = request.Payload != null && request.Payload.Length > 0
            ? Encoding.UTF8.GetString(request.Payload)
            : string.Empty;
        string[] parts = payload.Split('|');
        if (parts.Length != 3 || parts[0] != PayloadTag)
        {
            Reject(response, "Oyun sürümün odayı kuranınkiyle aynı değil - ikiniz de aynı sürümü kullanın.");
            return;
        }

        string clientBuild = parts[1];
        if (!string.IsNullOrEmpty(clientBuild) && !string.IsNullOrEmpty(BuildId) && clientBuild != BuildId)
        {
            Reject(response, "Oyun sürümün odayı kuranınkiyle aynı değil - ikiniz de aynı sürümü kullanın.");
            return;
        }

        if (!string.IsNullOrEmpty(expectedPasswordHash) && parts[2] != expectedPasswordHash)
        {
            Reject(response, "Şifre yanlış.");
            return;
        }

        response.Approved = true;
        response.CreatePlayerObject = true;

        if (spawnPoints != null && spawnPoints.Length > 0)
        {
            Transform spawn = spawnPoints[connectedCount % spawnPoints.Length];
            response.Position = spawn.position;
            response.Rotation = spawn.rotation;
            // Joining with the bus out on the road (or the world's origin moved along a long
            // route - WorldOrigin): beside its front door instead of back at the start.
            BusInterior bus = Vehicle.OnServiceBus<BusInterior>(); // the bus in service, not a parked one
            if (bus != null && Vector3.Distance(bus.FrontDoorWorld, spawn.position) > 100f)
                response.Position = bus.FrontDoorWorld + bus.DoorSideWorld * (1.5f + (connectedCount % 4) * 0.8f) + Vector3.up * 0.6f;
        }

        response.Pending = false;
    }

    private static void Reject(NetworkManager.ConnectionApprovalResponse response, string reason)
    {
        response.Approved = false;
        response.Reason = reason;
        response.Pending = false;
    }
}

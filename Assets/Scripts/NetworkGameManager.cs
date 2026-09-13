using System.Text;
using Unity.Netcode;
using UnityEngine;

public class NetworkGameManager : MonoBehaviour
{
    [SerializeField] private int maxPlayers = 4;
    [SerializeField] private Transform[] spawnPoints;

    private string expectedPasswordHash = string.Empty;

    public int MaxPlayers => maxPlayers;

    private void Awake()
    {
        NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;
    }

    // Set from MultiplayerMenu when a room is created; empty means no password required.
    public void SetRoomPassword(string passwordHash)
    {
        expectedPasswordHash = passwordHash ?? string.Empty;
    }

    private void ApprovalCheck(
        NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        int connectedCount = NetworkManager.Singleton.ConnectedClientsIds.Count;

        if (connectedCount >= maxPlayers)
        {
            response.Approved = false;
            response.Reason = "Server is full.";
            response.Pending = false;
            return;
        }

        if (!string.IsNullOrEmpty(expectedPasswordHash))
        {
            string suppliedHash = request.Payload != null && request.Payload.Length > 0
                ? Encoding.UTF8.GetString(request.Payload)
                : string.Empty;

            if (suppliedHash != expectedPasswordHash)
            {
                response.Approved = false;
                response.Reason = "Incorrect password.";
                response.Pending = false;
                return;
            }
        }

        response.Approved = true;
        response.CreatePlayerObject = true;

        if (spawnPoints != null && spawnPoints.Length > 0)
        {
            Transform spawn = spawnPoints[connectedCount % spawnPoints.Length];
            response.Position = spawn.position;
            response.Rotation = spawn.rotation;
        }

        response.Pending = false;
    }
}

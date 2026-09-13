using Unity.Netcode;
using UnityEngine;

public class NetworkGameManager : MonoBehaviour
{
    [SerializeField] private int maxPlayers = 4;
    [SerializeField] private Transform[] spawnPoints;

    private void Awake()
    {
        NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;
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

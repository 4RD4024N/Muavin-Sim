using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

public class NetworkBootstrap : MonoBehaviour
{
    [SerializeField] private ushort port = 7777;

    private string joinAddress = "127.0.0.1";

    private void OnGUI()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null)
            return;

        if (networkManager.IsClient || networkManager.IsServer)
        {
            string role = networkManager.IsHost ? "Host" : networkManager.IsServer ? "Server" : "Client";
            GUI.Label(new Rect(10f, 10f, 300f, 20f),
                $"{role} - {networkManager.ConnectedClientsIds.Count} player(s) connected");
            return;
        }

        GUI.Label(new Rect(10f, 10f, 200f, 20f), "Join address:");
        joinAddress = GUI.TextField(new Rect(10f, 30f, 150f, 20f), joinAddress);

        if (GUI.Button(new Rect(10f, 60f, 100f, 30f), "Host"))
            networkManager.StartHost();

        if (GUI.Button(new Rect(120f, 60f, 100f, 30f), "Join"))
        {
            UnityTransport transport = networkManager.GetComponent<UnityTransport>();
            if (transport != null)
                transport.SetConnectionData(joinAddress, port);
            networkManager.StartClient();
        }

        if (GUI.Button(new Rect(230f, 60f, 100f, 30f), "Dedicated Server"))
            networkManager.StartServer();
    }
}

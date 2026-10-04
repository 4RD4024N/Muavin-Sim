using Unity.Netcode;
using UnityEngine;

// The conductor's (muavin's) seat by the front door, facing the road: E sits down, E again gets
// up (PlayerController.SitDown / StandUp). One person at a time - the server keeps who sits
// there; the seat point is where the hips go, the stand point a step in front of it.
public class CrewSeat : Interactable
{
    [SerializeField] private Transform seatPoint;
    [SerializeField] private Transform standPoint;

    private readonly NetworkVariable<ulong> occupant = new NetworkVariable<ulong>(
        PickupInteractable.UnheldSentinel, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public Transform SeatPoint => seatPoint != null ? seatPoint : transform;
    public Transform StandPoint => standPoint != null ? standPoint : transform;
    public bool Taken => occupant.Value != PickupInteractable.UnheldSentinel;

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player == null || !player.IsOwner || Taken)
            return;
        ClaimServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void ClaimServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (Taken)
            return;
        // From inside the bus, beside the seat (not through a window from the curb).
        PlayerController player = PlayerController.OfClient(sender);
        if (player == null || !player.InsideBusByPosition || Vector3.Distance(player.transform.position, SeatPoint.position) > 3f)
            return;
        occupant.Value = sender;
        SitRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void SitRpc(RpcParams rpcParams)
    {
        PlayerController local = NetworkManager.LocalClient?.PlayerObject != null
            ? NetworkManager.LocalClient.PlayerObject.GetComponent<PlayerController>() : null;
        if (local != null)
            local.SitDown(this);
    }

    public void Release() => ReleaseServerRpc();

    [Rpc(SendTo.Server)]
    private void ReleaseServerRpc(RpcParams rpcParams = default)
    {
        if (occupant.Value == rpcParams.Receive.SenderClientId)
            occupant.Value = PickupInteractable.UnheldSentinel;
    }

    // Whoever sat here left the game: the seat is free again.
    public override void OnNetworkSpawn()
    {
        if (IsServer)
            NetworkManager.OnClientDisconnectCallback += HandleDisconnect;
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && NetworkManager != null)
            NetworkManager.OnClientDisconnectCallback -= HandleDisconnect;
    }

    private void HandleDisconnect(ulong clientId)
    {
        if (occupant.Value == clientId)
            occupant.Value = PickupInteractable.UnheldSentinel;
    }
}

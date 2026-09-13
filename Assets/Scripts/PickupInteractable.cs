using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Events;

// Networked pickup: a NetworkVariable<ulong> tracks who (if anyone) is holding this
// object, ownership transfers to that client so their hand movement replicates via
// NetworkTransform, and the server always applies the actual drop/throw physics so
// every client sees the same trajectory instead of each simulating it independently.
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NetworkTransform))]
public class PickupInteractable : Interactable
{
    public const ulong UnheldSentinel = ulong.MaxValue;

    [SerializeField] private UnityEvent onUse;

    private readonly NetworkVariable<ulong> holderClientId = new NetworkVariable<ulong>(
        UnheldSentinel,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public Rigidbody Body { get; private set; }
    public bool IsHeld => holderClientId.Value != UnheldSentinel;

    private Collider bodyCollider;

    private void Awake()
    {
        Body = GetComponent<Rigidbody>();
        bodyCollider = GetComponent<Collider>();
    }

    public override void OnNetworkSpawn()
    {
        holderClientId.OnValueChanged += HandleHolderChanged;
        ApplyHolderState(holderClientId.Value);
    }

    public override void OnNetworkDespawn()
    {
        holderClientId.OnValueChanged -= HandleHolderChanged;
    }

    protected override void OnOwnershipChanged(ulong previous, ulong current)
    {
        base.OnOwnershipChanged(previous, current);
        ApplyPhysicsAuthority();
    }

    public override void Interact(GameObject interactor)
    {
        if (IsHeld)
            return;

        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.BeginPickUp(this);
    }

    public void Use(GameObject user)
    {
        UseServerRpc();
    }

    public void RequestPickUp()
    {
        RequestPickUpServerRpc();
    }

    public void RequestRelease(Vector3 impulse)
    {
        RequestReleaseServerRpc(impulse);
    }

    [Rpc(SendTo.Server)]
    private void UseServerRpc()
    {
        UseClientRpc();
    }

    [ClientRpc]
    private void UseClientRpc()
    {
        onUse?.Invoke();
    }

    [Rpc(SendTo.Server)]
    private void RequestPickUpServerRpc(RpcParams rpcParams = default)
    {
        if (IsHeld)
            return;

        ulong requesterId = rpcParams.Receive.SenderClientId;
        NetworkObject.ChangeOwnership(requesterId);
        holderClientId.Value = requesterId;
    }

    [Rpc(SendTo.Server)]
    private void RequestReleaseServerRpc(Vector3 impulse, RpcParams rpcParams = default)
    {
        if (holderClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        holderClientId.Value = UnheldSentinel;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);

        if (Body != null)
        {
            Body.isKinematic = false;
            Body.useGravity = true;
            Body.linearVelocity = Vector3.zero;
            Body.angularVelocity = Vector3.zero;
            Body.AddForce(impulse, ForceMode.VelocityChange);
        }
    }

    private void HandleHolderChanged(ulong previous, ulong current)
    {
        ApplyHolderState(current);
    }

    private void ApplyHolderState(ulong holder)
    {
        ApplyPhysicsAuthority();

        if (bodyCollider != null)
            bodyCollider.enabled = holder == UnheldSentinel;

        if (holder == UnheldSentinel)
        {
            // Not held: make sure this peer's local copy isn't left dangling
            // parented to whoever's hand last held it.
            if (transform.parent != null)
                transform.SetParent(null, true);

            NotifyLocalPlayerReleased();
            return;
        }

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || holder != networkManager.LocalClientId)
            return;

        PlayerController holderController = GetLocalPlayerController();
        Transform holdPoint = holderController != null ? holderController.HoldPoint : null;
        if (holdPoint == null)
            return;

        transform.SetParent(holdPoint, false);
        transform.localPosition = Vector3.zero;
        transform.localRotation = Quaternion.identity;

        holderController.NotifyHoldingPickup(this);
    }

    private void ApplyPhysicsAuthority()
    {
        if (Body == null)
            return;

        if (!IsOwner)
        {
            Body.isKinematic = true;
            return;
        }

        bool held = IsHeld;
        Body.isKinematic = held;
        if (held)
            Body.useGravity = false;
    }

    private void NotifyLocalPlayerReleased()
    {
        PlayerController localPlayer = GetLocalPlayerController();
        if (localPlayer != null)
            localPlayer.NotifyReleasedPickup(this);
    }

    private static PlayerController GetLocalPlayerController()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return null;

        return networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
    }
}

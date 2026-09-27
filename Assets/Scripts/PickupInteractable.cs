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

    private readonly NetworkVariable<bool> isPlaced = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public Rigidbody Body { get; private set; }
    public bool IsHeld => holderClientId.Value != UnheldSentinel;
    public bool IsPlaced => isPlaced.Value;

    private Collider bodyCollider;

    private void Awake()
    {
        Body = GetComponent<Rigidbody>();
        bodyCollider = GetComponent<Collider>();
    }

    public override void OnNetworkSpawn()
    {
        holderClientId.OnValueChanged += HandleHolderChanged;
        isPlaced.OnValueChanged += HandlePlacedChanged;
        ApplyHolderState(holderClientId.Value);
    }

    public override void OnNetworkDespawn()
    {
        holderClientId.OnValueChanged -= HandleHolderChanged;
        isPlaced.OnValueChanged -= HandlePlacedChanged;

        // A successful delivery (RequestDeliverServerRpc) despawns this object while it's
        // still held - without this, the holder's PlayerController.heldPickup/heldBaggage
        // would keep pointing at a now-destroyed object instead of clearing back to "empty
        // hands".
        NotifyLocalPlayerReleased();
    }

    protected override void OnOwnershipChanged(ulong previous, ulong current)
    {
        base.OnOwnershipChanged(previous, current);
        ApplyPhysicsAuthority();
    }

    public override void Interact(GameObject interactor)
    {
        if (IsHeld || IsPlaced)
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

    // Baggage placement: unlike a drop/throw, the item is meant to come to rest exactly
    // where the grid says it fits, so no impulse is applied and it's marked placed so it
    // can't be picked back up (matches auto-placed NPC bags, which are never held).
    public void RequestPlace(Vector3 worldPosition, Quaternion worldRotation)
    {
        RequestPlaceServerRpc(worldPosition, worldRotation);
    }

    // Reverses a placement (Retrieve/R): clears isPlaced and hands the item back to
    // whoever asked for it, same ownership/holder transfer as a fresh pickup.
    public void RequestRetrieve()
    {
        RequestRetrieveServerRpc();
    }

    // Delivering a bag to its passenger: the server (not the client) checks the code
    // against the target's ticket before doing anything, since a client claiming "this
    // delivery succeeded" can't be trusted - only once PassengerTicketHolder.TryDeliverBag
    // actually flips a ticket slot does the bag get despawned.
    public void RequestDeliver(NetworkObjectReference targetNpc, short deliveryCode)
    {
        RequestDeliverServerRpc(targetNpc, deliveryCode);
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

    [Rpc(SendTo.Server)]
    private void RequestPlaceServerRpc(Vector3 worldPosition, Quaternion worldRotation, RpcParams rpcParams = default)
    {
        if (holderClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        holderClientId.Value = UnheldSentinel;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
        isPlaced.Value = true;

        // Parenting under the compartment (BaggageCompartment.PlaceHeldInstance, done
        // locally by whoever placed it) is peer-local, same as the hand-attach above -
        // AutoObjectParentSync is off, so only the world position/rotation set here is
        // what actually replicates to every client.
        transform.SetPositionAndRotation(worldPosition, worldRotation);

        if (Body != null)
        {
            // No linearVelocity/angularVelocity reset here - the body is already
            // kinematic at this point (it was kinematic while held), and Unity doesn't
            // allow setting angularVelocity on a kinematic Rigidbody ("Setting angular
            // velocity of a kinematic body is not supported"). A kinematic body ignores
            // velocity during simulation anyway, so there's nothing to clear.
            Body.isKinematic = true;
            Body.useGravity = false;
        }
    }

    [Rpc(SendTo.Server)]
    private void RequestRetrieveServerRpc(RpcParams rpcParams = default)
    {
        if (!IsPlaced || IsHeld)
            return;

        ulong requesterId = rpcParams.Receive.SenderClientId;
        isPlaced.Value = false;
        NetworkObject.ChangeOwnership(requesterId);
        holderClientId.Value = requesterId;
    }

    [Rpc(SendTo.Server)]
    private void RequestDeliverServerRpc(NetworkObjectReference targetNpc, short deliveryCode, RpcParams rpcParams = default)
    {
        if (holderClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        if (!targetNpc.TryGet(out NetworkObject npcObject))
            return;

        PassengerTicketHolder ticketHolder = npcObject.GetComponent<PassengerTicketHolder>();
        if (ticketHolder == null || !ticketHolder.TryDeliverBag(deliveryCode))
            return;

        // Deactivate the GameObject on every peer BEFORE clearing holderClientId. Clearing
        // holderClientId first (as release/place do) fires ApplyHolderState on the
        // holder's own client while the object is still active, which unparents it from
        // HoldPoint with worldPositionStays true - since nothing then repositions it, it
        // was left floating in mid-air right where the hand had been, for however long
        // remained before despawn actually landed (occasionally never, if that
        // replication got lost). Deactivating first means ApplyHolderState's unparent (and
        // the despawn itself) both happen to an already-invisible object, so there's never
        // a visible floating-bag frame. This has to be a ClientRpc broadcast from here -
        // simply calling gameObject.SetActive(false) locally would only affect the server's
        // own copy, not the object every client is currently rendering.
        HideBeforeDeliveryClientRpc();

        holderClientId.Value = UnheldSentinel;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);

        NetworkObject.Despawn(false);
    }

    [ClientRpc]
    private void HideBeforeDeliveryClientRpc()
    {
        gameObject.SetActive(false);
    }

    private void HandleHolderChanged(ulong previous, ulong current)
    {
        ApplyHolderState(current);
    }

    private void HandlePlacedChanged(bool previous, bool current)
    {
        ApplyPhysicsAuthority();

        if (current && bodyCollider != null)
            bodyCollider.enabled = true;
    }

    private void ApplyHolderState(ulong holder)
    {
        ApplyPhysicsAuthority();

        if (bodyCollider != null)
            bodyCollider.enabled = holder == UnheldSentinel;

        if (holder == UnheldSentinel)
        {
            // Not held: make sure this peer's local copy isn't left dangling parented to
            // whoever's hand last held it - unless it was just placed into a baggage
            // compartment, which intentionally reparents it there (see PlaceHeldInstance).
            if (!IsPlaced && transform.parent != null)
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

        // Placed bags stay kinematic/gravity-off forever - a normal held->released
        // transition would otherwise re-enable physics on whichever peer currently
        // owns the object once holderClientId clears, undoing the placement freeze.
        if (IsPlaced)
        {
            Body.isKinematic = true;
            return;
        }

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

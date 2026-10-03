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

    // Frozen: out of play - kinematic and not pick-up-able (a bag stowed in a luggage bay, or
    // parked between trips; see BaggagePickup).
    private readonly NetworkVariable<bool> isPlaced = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public Rigidbody Body { get; private set; }
    public bool IsHeld => holderClientId.Value != UnheldSentinel;
    public bool IsPlaced => isPlaced.Value;
    public ulong HolderClientId => holderClientId.Value;

    private Collider bodyCollider;

    // Thrown hard into someone (the server sees it): they go down (PlayerController.ServerKnockDown).
    // Hard: at least this fast (a toss is 4 m/s, a full charge 18) - the bags all weigh about
    // the same in the game, so it's the speed that counts. The thrower isn't hit by their own
    // throw leaving their hands.
    [SerializeField] private float knockDownSpeed = 9f;
    private ulong lastThrower = UnheldSentinel;
    private float lastThrowTime;
    private Vector3 flightVelocity;

    private void FixedUpdate()
    {
        if (IsServer && Body != null && !Body.isKinematic)
            flightVelocity = Body.linearVelocity;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!IsServer || IsHeld || IsPlaced || Body == null)
            return;
        float speed = flightVelocity.magnitude;
        if (speed < knockDownSpeed)
            return;
        PlayerController person = collision.collider.GetComponentInParent<PlayerController>();
        if (person == null || (person.OwnerClientId == lastThrower && Time.time - lastThrowTime < 0.4f))
            return;
        float push = Mathf.Clamp(speed * 0.45f, 3f, 8f);
        Vector3 point = collision.contactCount > 0 ? collision.GetContact(0).point : collision.collider.bounds.center;
        person.ServerKnockDown(flightVelocity.normalized * push + Vector3.up * 0.8f, point);
    }

    private void Awake()
    {
        Body = GetComponent<Rigidbody>();
        bodyCollider = GetComponent<Collider>();
        // Thrown at 10-18 m/s it covers a person's width in a physics step or two: swept, not
        // stepped, so it can't pass through someone without touching them.
        if (Body != null)
            Body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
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

    // --- Server-side control (BaggagePickup moves bags in and out of play) ---

    public void ServerSetFrozen(bool frozen)
    {
        if (!IsServer)
            return;
        isPlaced.Value = frozen;
        if (!frozen && Body != null)
            Body.useGravity = true;
    }

    // Out of anyone's hands, back to the server's authority.
    public void ServerRelease()
    {
        if (!IsServer)
            return;
        if (holderClientId.Value != UnheldSentinel)
            holderClientId.Value = UnheldSentinel;
        if (OwnerClientId != NetworkManager.ServerClientId)
            NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }

    // Straight into a player's hands (taking a bag out of a luggage bay).
    public void ServerGiveTo(ulong clientId)
    {
        if (!IsServer)
            return;
        NetworkObject.ChangeOwnership(clientId);
        holderClientId.Value = clientId;
    }

    // Only while the server has authority over it (not held by a client).
    public void ServerTeleport(Vector3 position, Quaternion rotation)
    {
        if (!IsServer)
            return;
        if (Body != null)
        {
            if (!Body.isKinematic)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
            }
            Body.position = position;
            Body.rotation = rotation;
        }
        NetworkTransform networkTransform = GetComponent<NetworkTransform>();
        if (networkTransform != null && IsOwner)
            networkTransform.Teleport(position, rotation, transform.localScale);
        else
            transform.SetPositionAndRotation(position, rotation);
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
        lastThrower = rpcParams.Receive.SenderClientId;
        lastThrowTime = Time.time;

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
    private void RequestDeliverServerRpc(NetworkObjectReference targetNpc, short deliveryCode, RpcParams rpcParams = default)
    {
        if (holderClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        if (!targetNpc.TryGet(out NetworkObject npcObject))
            return;

        // Bags are handed back only at the destination - at the terminal they go into the bay.
        if (TripManager.Instance == null || TripManager.Instance.CurrentPhase != TripManager.Phase.Arrived)
            return;

        BaggagePickup baggage = GetComponent<BaggagePickup>();
        PassengerTicketHolder ticketHolder = npcObject.GetComponent<PassengerTicketHolder>();
        if (baggage == null || baggage.DeliveryCode != deliveryCode || ticketHolder == null || !ticketHolder.TryDeliverBag(deliveryCode))
            return;

        // Out of play until the next trip hands it out again (hidden on every peer).
        baggage.ServerDelivered();
        TripManager.Instance.OnBagDelivered();
    }

    private void HandleHolderChanged(ulong previous, ulong current)
    {
        ApplyHolderState(current);
    }

    // Whether its collider is on is BaggagePickup's call (hidden while out of play).
    private void HandlePlacedChanged(bool previous, bool current) => ApplyPhysicsAuthority();

    private void ApplyHolderState(ulong holder)
    {
        ApplyPhysicsAuthority();

        if (bodyCollider != null)
            bodyCollider.enabled = holder == UnheldSentinel;

        if (holder == UnheldSentinel)
        {
            // Not held: make sure this peer's local copy isn't left dangling parented to
            // whoever's hand last held it.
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

        // Frozen bags stay kinematic - a normal held->released transition would otherwise
        // re-enable physics on whichever peer owns the object once holderClientId clears.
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

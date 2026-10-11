using System.Collections.Generic;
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
// After PlayerController's LateUpdate (riders placed in their bus), so a bag in someone else's
// hands is put in front of where their figure now is.
[DefaultExecutionOrder(1000)]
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
        // Not spawned yet (the host still starting up, the scene's bags settling) or the game
        // shutting down: nobody to tell.
        if (!IsServer || !IsSpawned || IsHeld || IsPlaced || Body == null)
            return;
        float hit = collision.relativeVelocity.magnitude;
        if (hit > 1.8f && Time.time - lastImpactTime > 0.12f)
        {
            lastImpactTime = Time.time;
            Vector3 at = collision.contactCount > 0 ? collision.GetContact(0).point : transform.position;
            ImpactClientRpc(WorldOrigin.ToRoute(at), Mathf.InverseLerp(1.8f, 12f, hit));
        }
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

    // Landing and knocking into things (seen by the server, heard by everyone): a thud, deeper
    // for bigger things, louder the harder it hit.
    private static AudioClip[] impactClips;
    private AudioSource impactSource;
    private float lastImpactTime;

    [ClientRpc]
    private void ImpactClientRpc(Vector3 inRoute, float strength)
    {
        Vector3 point = WorldOrigin.ToWorld(inRoute);
        // Unity null too: a runtime clip held only by a static field is unloaded with the scene
        // (back to the title and into another game), leaving destroyed clips behind.
        if (impactClips == null || impactClips[0] == null)
        {
            impactClips = new AudioClip[3];
            for (int i = 0; i < impactClips.Length; i++)
                impactClips[i] = ProceduralAudio.Clunk($"PickupThud{i}", 0.22f, 4100 + i);
        }
        if (impactSource == null)
        {
            impactSource = gameObject.AddComponent<AudioSource>();
            impactSource.playOnAwake = false;
            impactSource.spatialBlend = 1f;
            impactSource.dopplerLevel = 0f;
            impactSource.minDistance = 1.5f;
            impactSource.maxDistance = 30f;
        }
        float size = bodyCollider != null ? bodyCollider.bounds.size.magnitude : 0.6f;
        impactSource.pitch = Mathf.Clamp(1.5f - size * 0.6f, 0.75f, 1.6f) * Random.Range(0.93f, 1.07f);
        impactSource.PlayOneShot(impactClips[Random.Range(0, impactClips.Length)], Mathf.Lerp(0.25f, 1f, strength) * GameAudio.EffectsVolume);
    }

    // Held by another player: in front of their figure on this peer. The network's world
    // positions for it come a moment late - a bag in the hands of someone riding a moving bus
    // trailed metres behind them, and lagged a little behind anyone walking.
    private static readonly Vector3 HeldInFrontOfOthers = new Vector3(0f, 1.0f, 0.5f);

    private void LateUpdate()
    {
        if (!IsSpawned || !IsHeld || holderClientId.Value == NetworkManager.LocalClientId)
            return;
        foreach (PlayerNetInfo player in PlayerNetInfo.All)
        {
            if (player != null && player.OwnerClientId == holderClientId.Value)
            {
                Transform holder = player.transform;
                transform.SetPositionAndRotation(holder.TransformPoint(HeldInFrontOfOthers), holder.rotation);
                return;
            }
        }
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

    // Every spawned pickup (the server asks whether someone's hands are already full).
    private static readonly List<PickupInteractable> spawned = new List<PickupInteractable>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetSpawned() => spawned.Clear();

    // The hardest throw (PlayerController's max, and a knock-down's push) with room to spare.
    private const float MaxImpulse = 25f;

    // Server: whether this client already holds one (only one at a time - checked here, not
    // just on their own machine).
    public static bool HandsFull(ulong clientId)
    {
        foreach (PickupInteractable pickup in spawned)
        {
            if (pickup != null && pickup.holderClientId.Value == clientId)
                return true;
        }
        return false;
    }

    public override void OnNetworkSpawn()
    {
        if (!spawned.Contains(this))
            spawned.Add(this);
        WorldOrigin.Shifted += OnWorldShifted;
        holderClientId.OnValueChanged += HandleHolderChanged;
        isPlaced.OnValueChanged += HandlePlacedChanged;
        ApplyHolderState(holderClientId.Value);
        if (IsServer)
            NetworkManager.OnClientDisconnectCallback += HandleClientLeft;
    }

    // Server: whoever held it left the game - it drops where it is, the server's again.
    private void HandleClientLeft(ulong clientId)
    {
        if (IsSpawned && holderClientId.Value == clientId)
            ServerRelease();
    }

    public override void OnNetworkDespawn()
    {
        spawned.Remove(this);
        WorldOrigin.Shifted -= OnWorldShifted;
        holderClientId.OnValueChanged -= HandleHolderChanged;
        isPlaced.OnValueChanged -= HandlePlacedChanged;
        if (NetworkManager != null)
            NetworkManager.OnClientDisconnectCallback -= HandleClientLeft;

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

    // The world's origin moved (WorldOrigin): lying out in the world, it moves with it - here
    // where it's simulated (its owner); held, set down somewhere or parked out of the way
    // under the world, it's left alone.
    private void OnWorldShifted(Vector3 delta)
    {
        if (!IsSpawned || !IsOwner || IsHeld || transform.parent != null || transform.position.y < -20f)
            return;
        Vector3 position = transform.position + delta;
        if (Body != null)
            Body.position = position;
        NetworkTransform networkTransform = GetComponent<NetworkTransform>();
        if (networkTransform != null)
            networkTransform.Teleport(position, transform.rotation, transform.localScale);
        else
            transform.position = position;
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
        if (IsHeld || IsPlaced)
            return; // someone has it, or it's out of play (stowed in a bay)
        ulong requesterId = rpcParams.Receive.SenderClientId;
        BaggagePickup bag = GetComponent<BaggagePickup>();
        if (bag != null && !bag.InUse)
            return; // parked in the pool between trips
        // Within reach of the one asking, and their hands free - a client's word isn't enough.
        PlayerController requester = PlayerController.OfClient(requesterId);
        if (requester == null || Vector3.Distance(requester.transform.position, transform.position) > PlayerController.ServerReach)
            return;
        if (HandsFull(requesterId))
            return;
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
            Body.AddForce(Vector3.ClampMagnitude(impulse, MaxImpulse), ForceMode.VelocityChange);
        }
    }

    [Rpc(SendTo.Server)]
    private void RequestDeliverServerRpc(NetworkObjectReference targetNpc, short deliveryCode, RpcParams rpcParams = default)
    {
        if (holderClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        if (!targetNpc.TryGet(out NetworkObject npcObject))
            return;
        PlayerController giver = PlayerController.OfClient(rpcParams.Receive.SenderClientId);
        if (giver == null || Vector3.Distance(giver.transform.position, npcObject.transform.position) > PlayerController.ServerReach)
            return; // handed over at arm's length, not from anywhere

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

using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// A piece of baggage from the scene's pool. TripManager hands it to a passenger for a trip
// (a delivery code, a spot on the ground next to them); the conductor carries it to the bus
// and stows it in a luggage bay (left click), takes it back out (R) and at the destination
// hands it to its owner (E). Between trips, and while stowed, the networked object is parked
// out of sight - a stowed bag is drawn by each peer as a local copy in the bay's grid (see
// BaggageCompartment), which rides along with the bus without any networked movement.
[RequireComponent(typeof(PickupInteractable))]
public class BaggagePickup : NetworkBehaviour
{
    public static readonly List<BaggagePickup> All = new List<BaggagePickup>();

    // Out of the way: under the ground, each bag in its own spot.
    private static readonly Vector3 ParkOrigin = new Vector3(-150f, -30f, -150f);

    [SerializeField] private BaggageItemData data;
    [SerializeField] private BaggageSizeCategory sizeCategory;
    [SerializeField] private byte colorIndex;
    [SerializeField] private int poolIndex;

    // 0 = not in use this trip. Real codes are 100-999.
    private readonly NetworkVariable<short> deliveryCode = new NetworkVariable<short>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Where in a bay it's stowed, turned how many quarter turns, and which bay (-1 = not
    // stowed). Declared in that order so a peer receiving a stow gets the spot before the bay
    // and never draws the bag (or fills cells) at a stale spot in between.
    private readonly NetworkVariable<Vector3Int> stowedOrigin = new NetworkVariable<Vector3Int>(
        Vector3Int.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> stowedTurns = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> stowedIn = new NetworkVariable<int>(
        -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private PickupInteractable pickup;
    private Renderer[] renderers;
    private Collider bodyCollider;

    // Local copy shown in a bay while stowed, and the cells it took there.
    private GameObject stowedCopy;
    private BaggageCompartment stowedCompartment;
    private Vector3Int stowedCells;
    private Vector3Int stowedFootprint;

    public BaggageItemData Data => data;
    public BaggageSizeCategory SizeCategory => sizeCategory;
    public byte ColorIndex => colorIndex;
    public short DeliveryCode => deliveryCode.Value;
    public bool InUse => deliveryCode.Value != 0;
    public bool IsStowed => stowedIn.Value >= 0;
    public PickupInteractable Pickup => pickup;

    public static Vector3Int Footprint(Vector3Int size, int turns) =>
        turns % 2 == 0 ? size : new Vector3Int(size.y, size.x, size.z);

    public void SetData(BaggageItemData value, BaggageSizeCategory size, byte color, int index)
    {
        data = value;
        sizeCategory = size;
        colorIndex = color;
        poolIndex = index;
    }

    private void Awake()
    {
        pickup = GetComponent<PickupInteractable>();
        renderers = GetComponentsInChildren<Renderer>(true);
        bodyCollider = GetComponent<Collider>();
    }

    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    public override void OnNetworkSpawn()
    {
        deliveryCode.OnValueChanged += (_, _) => ApplyState();
        stowedIn.OnValueChanged += (_, _) => ApplyState();
        stowedOrigin.OnValueChanged += (_, _) => ApplyState();
        stowedTurns.OnValueChanged += (_, _) => ApplyState();
        ApplyState();

        if (IsServer)
            ServerPark();
    }

    public override void OnNetworkDespawn() => RemoveStowedCopy();

    // Every peer: stowed, but its bay copy went with a bus that was swapped for another - shown
    // again in the new bus's bay of the same number.
    private void Update()
    {
        if (IsSpawned && InUse && IsStowed && stowedCopy == null && BaggageCompartment.Get(stowedIn.Value) != null)
            ApplyState();
    }

    // Server, after the bus was swapped on the road: still in a bay of the new bus - the same
    // bay and spot when it has them, else any bay with room. False: no room (it's parked).
    public bool ServerRestowAfterSwap()
    {
        if (!IsServer || !InUse || !IsStowed)
            return true;
        Vector3Int footprint = Footprint(data.gridSize, stowedTurns.Value);
        BaggageCompartment same = BaggageCompartment.Get(stowedIn.Value);
        if (same != null && same.InService && same.CanPlace(stowedOrigin.Value, footprint))
        {
            ApplyState(); // its cells taken now, before the next bag looks for room
            return true;
        }
        for (int bay = 0; bay < 8; bay++)
        {
            BaggageCompartment compartment = BaggageCompartment.Get(bay);
            if (compartment == null || !compartment.InService)
                continue;
            Vector3Int grid = compartment.GridSize;
            for (int x = 0; x + footprint.x <= grid.x; x++)
            {
                for (int y = 0; y + footprint.y <= grid.y; y++)
                {
                    if (!compartment.TryGetPlacement(new Vector3Int(x, y, 0), footprint, out Vector3Int origin))
                        continue;
                    stowedOrigin.Value = origin;
                    stowedIn.Value = bay;
                    ApplyState();
                    return true;
                }
            }
        }
        ServerPark();
        return false;
    }

    // Every peer: show the real bag only while it's in play on the ground or in someone's
    // hands, and the bay copy while stowed.
    private void ApplyState()
    {
        bool visible = InUse && !IsStowed;
        foreach (Renderer r in renderers)
        {
            if (r != null)
                r.enabled = visible;
        }
        if (bodyCollider != null && !visible)
            bodyCollider.enabled = false;
        else if (bodyCollider != null && !pickup.IsHeld)
            bodyCollider.enabled = true;

        RemoveStowedCopy();
        if (InUse && IsStowed)
            CreateStowedCopy();
    }

    private void CreateStowedCopy()
    {
        BaggageCompartment compartment = BaggageCompartment.Get(stowedIn.Value);
        if (compartment == null || data == null)
            return;

        int turns = stowedTurns.Value;
        Vector3Int footprint = Footprint(data.gridSize, turns);
        compartment.Occupy(stowedOrigin.Value, footprint, data);
        stowedCompartment = compartment;
        stowedCells = stowedOrigin.Value;
        stowedFootprint = footprint;

        // The bag's own model (its child), copied without any of the networked parts.
        stowedCopy = new GameObject($"Stowed_{deliveryCode.Value}");
        stowedCopy.transform.SetParent(compartment.transform, false);
        stowedCopy.transform.SetPositionAndRotation(
            compartment.GridToWorld(stowedCells, footprint),
            compartment.transform.rotation * Quaternion.Euler(0f, turns * 90f, 0f));
        foreach (Transform child in transform)
        {
            GameObject model = Instantiate(child.gameObject, stowedCopy.transform, false);
            foreach (Renderer r in model.GetComponentsInChildren<Renderer>(true))
                r.enabled = true;
        }

        // What R aims at to take it back out.
        BoxCollider source = bodyCollider as BoxCollider;
        BoxCollider aim = stowedCopy.AddComponent<BoxCollider>();
        aim.isTrigger = true;
        if (source != null)
        {
            aim.center = source.center;
            aim.size = source.size;
        }
        stowedCopy.AddComponent<StowedBag>().Bag = this;
    }

    private void RemoveStowedCopy()
    {
        if (stowedCompartment != null)
            stowedCompartment.Free(stowedCells, stowedFootprint);
        stowedCompartment = null;
        if (stowedCopy != null)
            Destroy(stowedCopy);
        stowedCopy = null;
    }

    // --- Server: the trip hands bags out and takes them back ---

    public void ServerAssign(short code, Vector3 position, Quaternion rotation)
    {
        if (!IsServer)
            return;
        stowedIn.Value = -1;
        deliveryCode.Value = code;
        pickup.ServerRelease();
        pickup.ServerTeleport(position, rotation);
        pickup.ServerSetFrozen(false);
    }

    // Its box (the collider, m): x across, y up, z along - for standing it on the ground.
    public Vector3 Size
    {
        get
        {
            BoxCollider box = GetComponent<BoxCollider>();
            if (box == null)
                return new Vector3(0.45f, 0.6f, 0.3f);
            return Vector3.Scale(box.size, transform.lossyScale);
        }
    }

    // Out of play: no code, not stowed, frozen under the ground.
    public void ServerPark()
    {
        if (!IsServer)
            return;
        deliveryCode.Value = 0;
        stowedIn.Value = -1;
        pickup.ServerRelease();
        pickup.ServerSetFrozen(true);
        pickup.ServerTeleport(ParkOrigin + new Vector3(poolIndex % 10, 0f, poolIndex / 10) * 1.5f, Quaternion.identity);
    }

    // --- Stowing (left click with the bag in hand) and taking out (R) ---

    public void RequestStow(int compartmentIndex, Vector3Int origin, int turns) =>
        StowServerRpc(compartmentIndex, origin, (byte)(turns & 3));

    public void RequestTakeOut() => TakeOutServerRpc();

    [Rpc(SendTo.Server)]
    private void StowServerRpc(int compartmentIndex, Vector3Int origin, byte turns, RpcParams rpcParams = default)
    {
        if (!InUse || IsStowed || pickup.HolderClientId != rpcParams.Receive.SenderClientId)
            return;
        BaggageCompartment compartment = BaggageCompartment.Get(compartmentIndex);
        if (compartment == null || !compartment.CanPlace(origin, Footprint(data.gridSize, turns))
            || !CanReachBay(compartment, rpcParams.Receive.SenderClientId))
            return;

        stowedOrigin.Value = origin;
        stowedTurns.Value = turns;
        stowedIn.Value = compartmentIndex;
        pickup.ServerRelease();
        pickup.ServerSetFrozen(true);
        pickup.ServerTeleport(ParkOrigin + new Vector3(poolIndex % 10, 0f, poolIndex / 10) * 1.5f, Quaternion.identity);
        TripManager.Instance?.OnBagStowed(this, true);
    }

    [Rpc(SendTo.Server)]
    private void TakeOutServerRpc(RpcParams rpcParams = default)
    {
        if (!InUse || !IsStowed || pickup.IsHeld)
            return;
        ulong requester = rpcParams.Receive.SenderClientId;
        if (PickupInteractable.HandsFull(requester) || !CanReachBay(BaggageCompartment.Get(stowedIn.Value), requester))
            return;
        stowedIn.Value = -1;
        pickup.ServerSetFrozen(false);
        pickup.ServerGiveTo(requester);
        TripManager.Instance?.OnBagStowed(this, false);
    }

    // Server: a bay is reached from outside the bus, through its open door, from beside it.
    private static bool CanReachBay(BaggageCompartment compartment, ulong clientId)
    {
        if (compartment == null || (BusHatches.Instance != null && !BusHatches.Instance.IsBayOpen(compartment.Index)))
            return false;
        PlayerController player = PlayerController.OfClient(clientId);
        if (player == null || player.InsideBusByPosition)
            return false;
        Vector3 nearest = compartment.TryGetComponent(out Collider area) ? area.ClosestPoint(player.transform.position) : compartment.transform.position;
        return Vector3.Distance(player.transform.position, nearest) <= BusHatches.ReachFromOutside;
    }

    // Server: handed to its owner at the destination - out of play again.
    public void ServerDelivered() => ServerPark();
}

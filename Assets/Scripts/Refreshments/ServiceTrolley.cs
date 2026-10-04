using Unity.Netcode;
using UnityEngine;

// The bus's catering trolley (Assets/Models/equipments/ServiceTrolley.glb): parked in the aisle
// behind the galley, E takes it and it rolls along the aisle in front of whoever pushes it -
// between the first row and the rear bench, on the deck. Pushing it, E at a seated passenger
// who has asked for something hands it over straight from the trolley (it carries what the
// galley counter has: RefreshmentStock), no walking back and forth. E at it again lets go
// where it is; leaving the bus with it, or the pusher gone, it goes back to its place.
// Every peer places it from who's pushing (synced) and that player's position.
public class ServiceTrolley : Interactable
{
    [SerializeField] private Vector3 park;     // bus space
    [SerializeField] private float railFront;  // bus-space x, the aisle's front end (the bus's front is -X)
    [SerializeField] private float railBack;   // ...and its back end
    [SerializeField] private float aisleZ;
    [SerializeField] private float floorY;
    [SerializeField] private float reachFromPusher = 0.8f;

    private readonly NetworkVariable<ulong> pusher = new NetworkVariable<ulong>(ulong.MaxValue,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Where it was let go (bus-space x; NaN: at its park).
    private readonly NetworkVariable<float> leftAt = new NetworkVariable<float>(float.NaN,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Transform bus;
    private float facing = -1f; // which way along the bus it points (-1: toward the front)

    public bool Pushed => pusher.Value != ulong.MaxValue;
    public ulong Pusher => pusher.Value;
    public bool PushedByLocalPlayer => Pushed && NetworkManager != null && pusher.Value == NetworkManager.LocalClientId;

    // The trolley the given player is pushing (one bus in service: at most one).
    public static ServiceTrolley PushedBy(ulong client)
    {
        foreach (ServiceTrolley trolley in FindObjectsByType<ServiceTrolley>())
        {
            if (trolley.isActiveAndEnabled && trolley.IsSpawned && trolley.pusher.Value == client)
                return trolley;
        }
        return null;
    }

    private void Awake()
    {
        bus = transform.parent;
    }

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player == null)
            return;
        if (!Pushed && (player.HeldDrink != DrinkType.None || player.IsHoldingPickup))
        {
            TripHud.Toast("Elin dolu - önce elindekini bırak (G).");
            return;
        }
        ToggleServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (!Pushed)
        {
            pusher.Value = sender;
            ToastClientRpc("İkram arabası sende - isteyen yolcuya E ile arabadan ver; arabaya E: bırak.", RpcTarget.Single(sender, RpcTargetUse.Temp));
        }
        else if (pusher.Value == sender)
        {
            leftAt.Value = transform.localPosition.x;
            pusher.Value = ulong.MaxValue;
        }
    }

    // Server: what a pushed trolley does when its pusher's gone or got off the bus.
    private void Update()
    {
        if (!IsSpawned)
            return;
        if (IsServer && Pushed)
        {
            NetworkClient client = NetworkManager.ConnectedClients.TryGetValue(pusher.Value, out NetworkClient c) ? c : null;
            BusInterior interior = bus != null ? bus.GetComponent<BusInterior>() : null;
            if (client == null || client.PlayerObject == null
                || (interior != null && !interior.Contains(client.PlayerObject.transform.position + Vector3.up * 0.1f)))
            {
                pusher.Value = ulong.MaxValue;
                leftAt.Value = float.NaN; // back to its place
            }
        }
    }

    private void LateUpdate()
    {
        if (bus == null)
            return;
        Vector3 local;
        if (Pushed && FindPusher(out Transform body))
        {
            // In front of the pusher along the aisle, pointing the way they face.
            Vector3 ahead = bus.InverseTransformDirection(body.forward);
            if (Mathf.Abs(ahead.x) > 0.3f)
                facing = Mathf.Sign(ahead.x);
            float x = bus.InverseTransformPoint(body.position).x + facing * reachFromPusher;
            local = new Vector3(Mathf.Clamp(x, Mathf.Min(railFront, railBack), Mathf.Max(railFront, railBack)), floorY, aisleZ);
        }
        else
        {
            local = float.IsNaN(leftAt.Value) ? park : new Vector3(leftAt.Value, floorY, aisleZ);
            if (float.IsNaN(leftAt.Value))
                facing = -1f;
        }
        transform.localPosition = Vector3.Lerp(transform.localPosition, local, 1f - Mathf.Exp(-14f * Time.deltaTime));
        // The model's front (+Z) along the bus: -X is toward the bus's front.
        transform.localRotation = Quaternion.LookRotation(new Vector3(facing, 0f, 0f), Vector3.up);
    }

    private bool FindPusher(out Transform body)
    {
        body = null;
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null)
            return false;
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (player.OwnerClientId == pusher.Value)
            {
                body = player.transform;
                return true;
            }
        }
        return false;
    }

    // Server: hand a passenger what they asked for, from the trolley (the galley's stock).
    public bool ServerServe(Passenger passenger, ulong from)
    {
        if (!IsServer || pusher.Value != from || passenger == null || !passenger.IsSeated)
            return false;
        DrinkType wanted = passenger.WantedDrink;
        if (wanted == DrinkType.None)
            return false;
        if (Vector3.Distance(passenger.transform.position, transform.position) > 2.6f)
        {
            ToastClientRpc("Arabayı yolcunun yanına getir.", RpcTarget.Single(from, RpcTargetUse.Temp));
            return false;
        }
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock != null && !stock.ServerTake(wanted))
        {
            ToastClientRpc($"Arabada {DrinkTypes.DisplayName(wanted).ToLowerInvariant()} kalmadı - tezgâha kasa getir.", RpcTarget.Single(from, RpcTargetUse.Temp));
            return false;
        }
        return passenger.TryServe(wanted, 1f);
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void ToastClientRpc(string message, RpcParams rpcParams) => TripHud.Toast(message);
}

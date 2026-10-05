using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// The bus's catering trolley (Assets/Models/equipments/ServiceTrolley.glb): parked in the aisle
// behind the galley. Its top is a tray with six places: a drink taken from the galley counter
// goes onto it with E at the trolley, and stands there (what's on it is shared state, the same
// for everyone). Empty-handed, E at the trolley takes it: it rolls along the aisle in front of
// whoever pushes it - between the first row and the rear bench, on the deck - and E at a
// seated passenger hands them what they asked for off the tray (nothing asked: the first thing
// on it is offered). Aimed at an item on the tray, E takes it back in hand. E at the trolley
// again lets go where it is; leaving the bus with it, or the pusher gone, it goes back to its
// place, the tray as it was. The model's own cups, bottles and glass case (its Food_* and
// Vendor_* parts) are stripped at start so the tray is clear.
// Every peer places it from who's pushing (synced) and that player's position.
public class ServiceTrolley : Interactable
{
    public const int Slots = 6;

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
    // What stands on the tray, first to last: the item (DrinkType) in the high byte, how full
    // its cup is (0-100) in the low one.
    private readonly NetworkList<ushort> tray = new NetworkList<ushort>();

    private Transform bus;
    private float facing = -1f; // which way along the bus it points (-1: toward the front)
    private readonly Transform[] slots = new Transform[Slots];
    private readonly GameObject[] shown = new GameObject[Slots];
    private readonly ushort[] shownItem = new ushort[Slots];

    public bool Pushed => pusher.Value != ulong.MaxValue;
    public bool PushedByLocalPlayer => Pushed && NetworkManager != null && pusher.Value == NetworkManager.LocalClientId;
    public int TrayCount => IsSpawned ? tray.Count : 0;
    public bool TrayHas(DrinkType drink) => IndexOf(drink) >= 0;
    public DrinkType FirstItem
    {
        get
        {
            if (!IsSpawned || tray.Count == 0)
                return DrinkType.None;
            Unpack(tray[0], out DrinkType drink, out _);
            return drink;
        }
    }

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

    private static ushort Pack(DrinkType drink, float fill) =>
        (ushort)(((int)drink << 8) | Mathf.Clamp(Mathf.RoundToInt(fill * 100f), 0, 100));

    private static void Unpack(ushort packed, out DrinkType drink, out float fill)
    {
        drink = (DrinkType)(packed >> 8);
        fill = (packed & 0xFF) / 100f;
    }

    private int IndexOf(DrinkType drink)
    {
        if (!IsSpawned)
            return -1;
        for (int i = 0; i < tray.Count; i++)
        {
            if ((DrinkType)(tray[i] >> 8) == drink)
                return i;
        }
        return -1;
    }

    private void Awake()
    {
        bus = transform.parent;
        StripProps();
        BuildTray();
        // Aimed at, not walked into - up over the tray too, so an item on it is aimed through it.
        if (TryGetComponent(out BoxCollider reach))
        {
            reach.center = new Vector3(0f, 0.62f, 0f);
            reach.size = new Vector3(0.5f, 1.24f, 0.9f);
        }
    }

    public override void OnNetworkSpawn()
    {
        tray.OnListChanged += OnTrayChanged;
        RefreshTray();
    }

    public override void OnNetworkDespawn()
    {
        tray.OnListChanged -= OnTrayChanged;
    }

    private void OnTrayChanged(NetworkListEvent<ushort> change) => RefreshTray();

    // The model comes with cups, bottles and a glass case on top (Food_*, Vendor_* materials):
    // those parts go, the trolley itself stays - a copy of the mesh without their sub-meshes.
    private void StripProps()
    {
        foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh source = filter.sharedMesh;
            if (source == null || !filter.TryGetComponent(out MeshRenderer renderer))
                continue;
            Material[] materials = renderer.sharedMaterials;
            if (materials.Length != source.subMeshCount)
                continue;
            var keep = new List<int>();
            for (int i = 0; i < materials.Length; i++)
            {
                string name = materials[i] != null ? materials[i].name : "";
                if (!(name.StartsWith("Food_") || name.StartsWith("Vendor_")))
                    keep.Add(i);
            }
            if (keep.Count == materials.Length)
                continue;
            if (!source.isReadable)
            {
                // Can't rebuild it here: the parts drawn with nothing instead.
                Material clear = new Material(RuntimeMaterials.UnlitTransparent != null ? RuntimeMaterials.UnlitTransparent : RuntimeMaterials.Unlit) { name = "Trolley_Hidden" };
                clear.SetColor("_BaseColor", Color.clear);
                clear.color = Color.clear;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (!keep.Contains(i))
                        materials[i] = clear;
                }
                renderer.sharedMaterials = materials;
                continue;
            }
            Mesh trimmed = new Mesh { name = source.name + " (tray cleared)", indexFormat = source.indexFormat };
            trimmed.vertices = source.vertices;
            trimmed.normals = source.normals;
            trimmed.tangents = source.tangents;
            trimmed.uv = source.uv;
            trimmed.colors = source.colors;
            trimmed.subMeshCount = keep.Count;
            var kept = new Material[keep.Count];
            for (int k = 0; k < keep.Count; k++)
            {
                trimmed.SetTriangles(source.GetTriangles(keep[k]), k);
                kept[k] = materials[keep[k]];
            }
            trimmed.RecalculateBounds();
            filter.sharedMesh = trimmed;
            renderer.sharedMaterials = kept;
        }
    }

    // Six places on the tray (the model's Point_Tray, or its top): two across, three along.
    private void BuildTray()
    {
        Vector3 top = new Vector3(0f, 0.93f, 0f);
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Point_Tray")
            {
                top = transform.InverseTransformPoint(t.position);
                break;
            }
        }
        for (int i = 0; i < Slots; i++)
        {
            GameObject slot = new GameObject($"TraySlot_{i + 1}");
            slot.transform.SetParent(transform, false);
            slot.transform.localPosition = top + new Vector3((i % 2 == 0 ? -1f : 1f) * 0.09f, 0.005f, (i / 2 - 1) * 0.17f);
            slots[i] = slot.transform;
        }
    }

    // The items on the tray as the shared list has them: one visual a place, remade as they change.
    private void RefreshTray()
    {
        for (int i = 0; i < Slots; i++)
        {
            ushort wanted = IsSpawned && i < tray.Count ? tray[i] : (ushort)0;
            if (shownItem[i] == wanted)
                continue;
            if (shown[i] != null)
                Destroy(shown[i]);
            shown[i] = null;
            shownItem[i] = wanted;
            if (wanted == 0 || slots[i] == null)
                continue;
            Unpack(wanted, out DrinkType drink, out float fill);
            shown[i] = DrinkVisual.Create(drink, slots[i], out Transform liquid);
            DrinkVisual.SetFill(liquid, fill);
        }
    }

    // The place on the tray the local player's aim is on (within 11 cm of an item), or -1.
    private int AimedSlot()
    {
        Camera camera = Camera.main;
        if (camera == null || !IsSpawned)
            return -1;
        Vector3 origin = camera.transform.position, direction = camera.transform.forward;
        int best = -1;
        float bestOff = 0.11f;
        for (int i = 0; i < tray.Count && i < Slots; i++)
        {
            Vector3 to = slots[i].position + Vector3.up * 0.06f - origin;
            float along = Vector3.Dot(to, direction);
            if (along < 0f || along > 3f)
                continue;
            float off = Vector3.Cross(direction, to).magnitude;
            if (off < bestOff)
            {
                bestOff = off;
                best = i;
            }
        }
        return best;
    }

    private static PlayerController LocalPlayer()
    {
        NetworkManager manager = NetworkManager.Singleton;
        NetworkObject player = manager != null && manager.LocalClient != null ? manager.LocalClient.PlayerObject : null;
        return player != null ? player.GetComponent<PlayerController>() : null;
    }

    public override string Prompt
    {
        get
        {
            PlayerController player = LocalPlayer();
            if (player == null || !IsSpawned)
                return base.Prompt;
            if (DrinkTypes.IsServable(player.HeldDrink))
            {
                return tray.Count < Slots
                    ? $"E - {DrinkTypes.DisplayName(player.HeldDrink)} arabaya koy ({tray.Count}/{Slots})"
                    : "İkram arabasının üstü dolu - önce birini ver";
            }
            if (player.HeldDrink != DrinkType.None || player.IsHoldingPickup)
                return "İkram arabası - elin dolu";
            int slot = AimedSlot();
            if (slot >= 0)
            {
                Unpack(tray[slot], out DrinkType drink, out _);
                return $"E - Arabadan {DrinkTypes.DisplayName(drink).ToLowerInvariant()} al";
            }
            if (Pushed)
                return PushedByLocalPlayer ? "E - Arabayı bırak" : "İkram arabası - başkası itiyor";
            return tray.Count > 0
                ? $"E - İkram arabasını it ({tray.Count} ikram üstünde)"
                : "E - İkram arabasını it (üstü boş - tezgâhtan ikram alıp koy)";
        }
    }

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player == null || !IsSpawned)
            return;
        if (DrinkTypes.IsServable(player.HeldDrink))
        {
            if (tray.Count >= Slots)
            {
                TripHud.Toast("İkram arabasının üstü dolu.");
                return;
            }
            PlaceServerRpc(player.DrinkFill);
            return;
        }
        if (player.HeldDrink != DrinkType.None || player.IsHoldingPickup)
        {
            TripHud.Toast("Elin dolu - önce elindekini bırak (G).");
            return;
        }
        int slot = AimedSlot();
        if (slot >= 0)
        {
            TakeServerRpc(slot);
            return;
        }
        ToggleServerRpc();
    }

    private PlayerController PlayerOf(ulong client)
    {
        return NetworkManager.ConnectedClients.TryGetValue(client, out NetworkClient c) && c.PlayerObject != null
            ? c.PlayerObject.GetComponent<PlayerController>() : null;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (!Pushed)
        {
            pusher.Value = sender;
            ToastClientRpc(tray.Count > 0
                ? "İkram arabası sende - isteyen yolcuya E ile arabadan ver; arabaya E: bırak."
                : "İkram arabası sende - üstü boş: tezgâhtan ikram alıp E ile arabaya koy.", RpcTarget.Single(sender, RpcTargetUse.Temp));
        }
        else if (pusher.Value == sender)
        {
            leftAt.Value = transform.localPosition.x;
            pusher.Value = ulong.MaxValue;
        }
    }

    // What's in the sender's hand onto the tray, as full as it is.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void PlaceServerRpc(float fill, RpcParams rpcParams = default)
    {
        PlayerController player = PlayerOf(rpcParams.Receive.SenderClientId);
        if (player == null || tray.Count >= Slots || !DrinkTypes.IsServable(player.HeldDrink))
            return;
        DrinkType drink = player.ServerTakeFromHand();
        if (drink != DrinkType.None)
            tray.Add(Pack(drink, fill));
    }

    // The item at 'slot' off the tray into the sender's empty hand.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TakeServerRpc(int slot, RpcParams rpcParams = default)
    {
        PlayerController player = PlayerOf(rpcParams.Receive.SenderClientId);
        if (player == null || slot < 0 || slot >= tray.Count || player.HeldDrink != DrinkType.None)
            return;
        Unpack(tray[slot], out DrinkType drink, out float fill);
        if (player.ServerGiveDrink(drink, fill))
            tray.RemoveAt(slot);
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

    // Server: hand a passenger what they asked for off the tray - or, with nothing asked, offer
    // them the first thing on it (Passenger.TryServe decides whether they take it). False when
    // nothing was handed over; what wasn't taken stays on the tray.
    public bool ServerServe(Passenger passenger, ulong from)
    {
        if (!IsServer || pusher.Value != from || passenger == null || !passenger.IsSeated)
            return false;
        if (Vector3.Distance(passenger.transform.position, transform.position) > 2.6f)
        {
            ToastClientRpc("Arabayı yolcunun yanına getir.", RpcTarget.Single(from, RpcTargetUse.Temp));
            return false;
        }
        DrinkType wanted = passenger.WantedDrink;
        int slot = wanted != DrinkType.None ? IndexOf(wanted) : tray.Count > 0 ? 0 : -1;
        if (slot < 0)
        {
            ToastClientRpc(wanted != DrinkType.None
                ? $"Arabada {DrinkTypes.DisplayName(wanted).ToLowerInvariant()} yok - tezgâhtan alıp arabaya koy."
                : "Arabanın üstünde ikram yok.", RpcTarget.Single(from, RpcTargetUse.Temp));
            return false;
        }
        Unpack(tray[slot], out DrinkType drink, out float fill);
        if (!passenger.TryServe(drink, fill))
            return false;
        tray.RemoveAt(slot);
        return true;
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void ToastClientRpc(string message, RpcParams rpcParams) => TripHud.Toast(message);
}

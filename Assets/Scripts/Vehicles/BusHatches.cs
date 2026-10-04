using Unity.Netcode;
using UnityEngine;

// The bus's outside hatches - the luggage bay doors and the engine cover - each opened on its
// own from right beside it (E, BusHatch). Plug-type: the panel first steps a few centimeters out
// of the body, then slides straight up over the opening. Bags only go in and out of a bay
// whose door is open; the engine is only reached with its cover up.
public class BusHatches : NetworkBehaviour
{
    public static BusHatches Instance { get; private set; }

    [SerializeField] private Transform[] hatches = new Transform[0];
    [SerializeField] private string[] labels = new string[0];    // "Bagaj", "Motor"
    [SerializeField] private int[] bayOfHatch = new int[0];      // luggage bay index, -1 for none
    [SerializeField] private int engineHatch = -1;
    [SerializeField] private Collider engineAccess;              // the engine's interaction box, live while its cover is up
    [SerializeField] private float seconds = 1.1f;
    [SerializeField] private float stepOut = 0.05f;

    private readonly NetworkVariable<ushort> openMask = new NetworkVariable<ushort>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vector3[] closedLocal;
    private Vector3[] outLocal;   // the step out of the body, bus space
    private Vector3[] upLocal;    // the slide up, bus space
    private float[] amount;
    private AudioSource[] sounds;

    public int Count => hatches.Length;

    // How far from a hatch (or a luggage bay) a player outside may be and still reach it, with
    // room for the server seeing them a moment late.
    public const float ReachFromOutside = 4.5f;
    public bool IsOpen(int hatch) => hatch >= 0 && hatch < 16 && (openMask.Value & (1 << hatch)) != 0;
    public bool EngineOpen => IsOpen(engineHatch);
    public string Label(int hatch) => hatch >= 0 && hatch < labels.Length ? labels[hatch] : "Kapak";

    // A bay is reachable through any of its doors that's open.
    public bool IsBayOpen(int bay)
    {
        for (int i = 0; i < bayOfHatch.Length; i++)
        {
            if (bayOfHatch[i] == bay && IsOpen(i))
                return true;
        }
        return false;
    }

    private void Awake()
    {
        Instance = this;
        int count = hatches.Length;
        closedLocal = new Vector3[count];
        outLocal = new Vector3[count];
        upLocal = new Vector3[count];
        amount = new float[count];
        sounds = new AudioSource[count];
        AudioClip clunk = ProceduralAudio.Clunk("HatchLatch", 0.35f, 2468);
        Vector3 scale = transform.lossyScale;
        BoxCollider hull = GetComponent<BoxCollider>();
        Vector3 hullCenter = hull != null ? hull.center : Vector3.zero;
        Vector3 hullHalf = hull != null ? hull.size * 0.5f : Vector3.one;

        for (int i = 0; i < count; i++)
        {
            Transform hatch = hatches[i];
            if (hatch == null)
                continue;
            closedLocal[i] = hatch.localPosition;
            Renderer renderer = hatch.GetComponentInChildren<Renderer>();
            Bounds world = renderer != null ? renderer.bounds : new Bounds(hatch.position, Vector3.one * 0.5f);
            Vector3 center = transform.InverseTransformPoint(world.center) - hullCenter;
            float height = Mathf.Abs(transform.InverseTransformVector(world.size).y);

            // Out of the side it's on: the long sides (local Z), or the back (local +X).
            Vector3 outward = Mathf.Abs(center.z) / Mathf.Max(0.01f, hullHalf.z) > Mathf.Abs(center.x) / Mathf.Max(0.01f, hullHalf.x)
                ? new Vector3(0f, 0f, Mathf.Sign(center.z))
                : new Vector3(Mathf.Sign(center.x), 0f, 0f);
            outLocal[i] = Vector3.Scale(outward * stepOut, new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z));
            upLocal[i] = new Vector3(0f, height * 0.95f / Mathf.Max(0.0001f, scale.y), 0f);

            AudioSource sound = ProceduralAudio.AddLoopSource(hatch.gameObject, clunk, 2f, 30f);
            sound.loop = false;
            sound.volume = 0.45f;
            sounds[i] = sound;
        }
    }

    public override void OnNetworkSpawn()
    {
        openMask.OnValueChanged += (previous, current) =>
        {
            for (int i = 0; i < hatches.Length && i < 16; i++)
            {
                bool was = (previous & (1 << i)) != 0, now = (current & (1 << i)) != 0;
                if (was != now && sounds[i] != null)
                {
                    sounds[i].pitch = now ? 1f : 0.85f;
                    sounds[i].Play();
                }
            }
        };
        for (int i = 0; i < hatches.Length; i++)
            amount[i] = IsOpen(i) ? 1f : 0f; // as joined: no animation
        PoseAll();
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        base.OnDestroy();
    }

    // Anyone standing by it may open or close it - outside the bus, within reach.
    [Rpc(SendTo.Server)]
    public void ToggleServerRpc(int hatch, RpcParams rpcParams = default)
    {
        if (hatch < 0 || hatch >= hatches.Length || hatch >= 16 || hatches[hatch] == null)
            return;
        PlayerController player = PlayerController.OfClient(rpcParams.Receive.SenderClientId);
        if (player == null || player.InsideBusByPosition || Vector3.Distance(player.transform.position, hatches[hatch].position) > ReachFromOutside)
            return;
        openMask.Value = (ushort)(openMask.Value ^ (1 << hatch));
    }

    private void Update()
    {
        bool moved = false;
        for (int i = 0; i < hatches.Length; i++)
        {
            float target = IsOpen(i) ? 1f : 0f;
            if (Mathf.Approximately(amount[i], target))
                continue;
            amount[i] = Mathf.MoveTowards(amount[i], target, Time.deltaTime / Mathf.Max(0.05f, seconds));
            moved = true;
        }
        if (moved)
            PoseAll();
    }

    // Out first, then up.
    private void PoseAll()
    {
        for (int i = 0; i < hatches.Length; i++)
        {
            if (hatches[i] == null)
                continue;
            float outAmount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(amount[i] / 0.25f));
            float upAmount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((amount[i] - 0.25f) / 0.75f));
            hatches[i].localPosition = closedLocal[i] + outLocal[i] * outAmount + upLocal[i] * upAmount;
        }
        if (engineAccess != null)
            engineAccess.enabled = engineHatch >= 0 && engineHatch < amount.Length && amount[engineHatch] > 0.9f;
    }
}

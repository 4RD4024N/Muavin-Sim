using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// The company's name on the bus - both sides and the back - from the host's profile
// (PlayerProfile.Company), the same on every peer, and the company's look from the livery editor
// (LiveryStyle): a paint of its own, and a logo badge with its letters before each name. Before a
// game (behind the title screen) it shows this machine's own.
public class BusLivery : NetworkBehaviour
{
    [SerializeField] private TextMesh[] letters = new TextMesh[0];

    private readonly NetworkVariable<FixedString64Bytes> company = new NetworkVariable<FixedString64Bytes>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> customPaint = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<uint> paint = new NetworkVariable<uint>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> logoShape = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<uint> logoColor = new NetworkVariable<uint>(0xFFFFFF, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<uint> logoBack = new NetworkVariable<uint>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<FixedString32Bytes> logoLetters = new NetworkVariable<FixedString32Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The host's modifications for the bus in service (BusMods.Set, packed).
    private readonly NetworkVariable<ulong> mods = new NetworkVariable<ulong>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The accessories' models (BusModParts.glb: Mod_* pieces), copied onto the bus when fitted.
    [SerializeField] private GameObject modParts;
    private int modsModel = -1;

    // What the bus wears now, and its logo badges (one before each name).
    private LiveryStyle.Style shown;
    private class Logo
    {
        public TextMesh beside;
        public GameObject root;
        public Material badge;
        public TextMesh letters;
        public float size;
    }
    private readonly List<Logo> logos = new List<Logo>();
    private bool placeLogos;

    // The paint picked in the livery editor, or none (the model's own).
    public Color? CustomPaint => shown.customPaint ? shown.paint : (Color?)null;

    // Copies of side lettering riding on a door leaf (see SplitOverDoors), painted along with it.
    private readonly List<TextMesh> doorCopies = new List<TextMesh>();
    private static readonly int ClipMode = Shader.PropertyToID("_ClipMode");
    private static readonly int ClipCount = Shader.PropertyToID("_ClipCount");
    private static readonly int ClipRects = Shader.PropertyToID("_ClipRects");
    private static readonly int ClipWorldToText = Shader.PropertyToID("_ClipWorldToText");
    // Every clipped lettering: its renderer, and the transform whose plane its rectangles are in
    // (its own - the door copies' move with their door).
    private readonly List<(MeshRenderer renderer, Transform plane)> clipped = new List<(MeshRenderer, Transform)>();
    private MaterialPropertyBlock clipBlock;

    private void Start()
    {
        // Painted on: one-sided and on the body (not seen from inside or through the bus).
        foreach (TextMesh text in letters)
        {
            if (text != null && text.TryGetComponent(out MeshRenderer renderer))
                renderer.sharedMaterial = UiTheme.PaintTextMaterial;
        }
        SplitOverDoors();
        Paint(PlayerProfile.Company);
        ShowStyle(LiveryStyle.Current);
    }

    // Server: the last look anyone saved in a game (host or guest), kept for a bus swapped in
    // later; none yet - the host's own.
    private static LiveryStyle.Style? sharedStyle;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetShared() => sharedStyle = null;

    // Anyone in the game: this look on the bus, for everyone - whoever saves it in the livery
    // editor changes it on every peer.
    public void RequestStyle(LiveryStyle.Style style)
    {
        if (IsServer)
            ServerSetStyle(style);
        else
            StyleServerRpc(style.customPaint, LiveryStyle.Pack(style.paint), (byte)style.shape, LiveryStyle.Pack(style.logoColor),
                LiveryStyle.Pack(style.logoBack), new FixedString32Bytes(LiveryStyle.Clean(style.letters)));
    }

    [Rpc(SendTo.Server)]
    private void StyleServerRpc(bool custom, uint paintColor, byte shape, uint logo, uint back, FixedString32Bytes text)
    {
        ServerSetStyle(new LiveryStyle.Style
        {
            customPaint = custom,
            paint = LiveryStyle.Unpack(paintColor),
            shape = (LiveryStyle.Shape)shape,
            logoColor = LiveryStyle.Unpack(logo),
            logoBack = LiveryStyle.Unpack(back),
            letters = text.ToString(),
        });
    }

    // Server: this look on this bus, to everyone (the livery editor, or the bus spawning).
    public void ServerSetStyle(LiveryStyle.Style style)
    {
        if (!IsServer)
            return;
        sharedStyle = style;
        customPaint.Value = style.customPaint;
        paint.Value = LiveryStyle.Pack(style.paint);
        logoShape.Value = (byte)style.shape;
        logoColor.Value = LiveryStyle.Pack(style.logoColor);
        logoBack.Value = LiveryStyle.Pack(style.logoBack);
        logoLetters.Value = new FixedString32Bytes(LiveryStyle.Clean(style.letters));
    }

    // Back to what it wears for real (the livery editor closed without saving).
    public void RestoreStyle() => ShowStyle(IsSpawned ? NetworkStyle() : LiveryStyle.Current);

    private LiveryStyle.Style NetworkStyle() => new LiveryStyle.Style
    {
        customPaint = customPaint.Value,
        paint = LiveryStyle.Unpack(paint.Value),
        shape = (LiveryStyle.Shape)logoShape.Value,
        logoColor = LiveryStyle.Unpack(logoColor.Value),
        logoBack = LiveryStyle.Unpack(logoBack.Value),
        letters = logoLetters.Value.ToString(),
    };

    // On this bus now (a preview in the editor too, before it's sent).
    public void ShowStyle(LiveryStyle.Style style)
    {
        shown = style;
        Vehicle vehicle = GetComponent<Vehicle>();
        if (vehicle != null)
            BusLook.Apply(vehicle, vehicle.Spec);
        BuildLogos();
    }

    // A badge (the shape, its letters on it) before every name - on the same part as the name
    // (the back one rides the engine cover). Placed a frame later, once the names have their
    // final width (PlaceLogos).
    private void BuildLogos()
    {
        if (logos.Count == 0)
        {
            foreach (TextMesh text in letters)
            {
                if (text == null)
                    continue;
                bool side = Mathf.Abs(Vector3.Dot(text.transform.forward, transform.right)) < 0.7f;
                var logo = new Logo { beside = text, size = side ? 0.55f : 0.36f };
                logo.root = new GameObject("CompanyLogo");
                logo.root.transform.SetParent(text.transform.parent, false);
                GameObject quad = RuntimeMaterials.Primitive(PrimitiveType.Quad);
                DestroyImmediate(quad.GetComponent<Collider>()); // now: under the bus's body it'd be a concave collider on a Rigidbody
                quad.name = "Badge";
                quad.transform.SetParent(logo.root.transform, false);
                Renderer renderer = quad.GetComponent<Renderer>();
                logo.badge = new Material(RuntimeMaterials.UnlitTransparent != null ? RuntimeMaterials.UnlitTransparent : RuntimeMaterials.Unlit);
                renderer.sharedMaterial = logo.badge;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                var lettersObject = new GameObject("Letters");
                lettersObject.transform.SetParent(logo.root.transform, false);
                lettersObject.transform.localPosition = new Vector3(0f, 0f, -0.002f);
                logo.letters = lettersObject.AddComponent<TextMesh>();
                logo.letters.font = UiTheme.Font;
                logo.letters.fontSize = 100;
                logo.letters.fontStyle = FontStyle.Bold;
                logo.letters.anchor = TextAnchor.MiddleCenter;
                logo.letters.alignment = TextAlignment.Center;
                lettersObject.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.PaintTextMaterial;
                logos.Add(logo);
            }
        }
        foreach (Logo logo in logos)
        {
            bool on = shown.shape != LiveryStyle.Shape.None;
            logo.root.SetActive(on);
            if (!on)
                continue;
            logo.badge.SetTexture("_BaseMap", LiveryStyle.Badge(shown.shape, shown.logoBack, shown.logoColor));
            logo.badge.SetColor("_BaseColor", Color.white);
            string text = LiveryStyle.Clean(shown.letters);
            logo.letters.text = text;
            logo.letters.color = shown.logoColor;
            // Two letters fill about half the badge's width; three a little smaller.
            logo.letters.characterSize = text.Length >= 3 ? 0.028f : 0.036f; // the badge's scale sizes them with it
        }
        placeLogos = true;
    }

    private void LateUpdate()
    {
        UpdateClipPlanes();
        if (!placeLogos)
            return;
        placeLogos = false;
        foreach (Logo logo in logos)
        {
            if (logo.beside == null || logo.root == null || !logo.beside.TryGetComponent(out MeshRenderer name))
                continue;
            Transform text = logo.beside.transform;
            // Before the name as you read it (a TextMesh reads from its -Z side: its +X to the right).
            float halfWidth = name.localBounds.extents.x * Mathf.Abs(text.lossyScale.x);
            Vector3 at = text.position - text.right * (halfWidth + 0.25f + logo.size * 0.5f);
            logo.root.transform.SetPositionAndRotation(at, text.rotation);
            Vector3 parentScale = logo.root.transform.parent != null ? logo.root.transform.parent.lossyScale : Vector3.one;
            logo.root.transform.localScale = new Vector3(logo.size / Mathf.Max(0.0001f, parentScale.x), logo.size / Mathf.Max(0.0001f, parentScale.y), 1f / Mathf.Max(0.0001f, parentScale.z));
        }
    }

    // A name along the side that runs across a door: the part over the door goes with the door
    // when it opens (else it was left hanging in the air over the doorway), the rest stays on the
    // body. The lettering is drawn twice - on the body leaving out each door's rectangle, and a
    // copy on each such door leaf keeping only its rectangle - the rectangles taken in the
    // lettering's own space with the doors shut, so whatever the name's length the two halves
    // meet exactly when the door is closed.
    private void SplitOverDoors()
    {
        BusInterior interior = GetComponent<BusInterior>();
        if (interior == null)
            return;
        foreach (TextMesh text in letters)
        {
            if (text == null || Mathf.Abs(Vector3.Dot(text.transform.forward, transform.right)) > 0.7f)
                continue; // the back one (on the engine cover)
            var rects = new List<Vector4>();
            foreach (GameObject door in interior.DoorPanels)
            {
                if (door == null || !RectIn(text.transform, door.transform, out Vector4 rect))
                    continue;
                rects.Add(rect);
                TextMesh copy = Instantiate(text, door.transform, true);
                copy.name = "CompanyNameOnDoor";
                Clip(copy.GetComponent<MeshRenderer>(), copy.transform, 2f, new List<Vector4> { rect });
                doorCopies.Add(copy);
                if (rects.Count == 4)
                    break;
            }
            if (rects.Count > 0)
                Clip(text.GetComponent<MeshRenderer>(), text.transform, 1f, rects);
        }
    }

    // A door leaf's outline in the lettering's plane (its x/y), if it's on that side of the bus
    // and up where the lettering runs.
    private static bool RectIn(Transform text, Transform door, out Vector4 rect)
    {
        rect = default;
        bool any = false;
        Vector2 min = Vector2.zero, max = Vector2.zero;
        float nearest = float.MaxValue;
        foreach (MeshFilter filter in door.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null || filter.GetComponent<TextMesh>() != null)
                continue;
            Bounds b = filter.sharedMesh.bounds;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                Vector3 local = text.InverseTransformPoint(filter.transform.TransformPoint(corner));
                Vector2 p = new Vector2(local.x, local.y);
                min = any ? Vector2.Min(min, p) : p;
                max = any ? Vector2.Max(max, p) : p;
                nearest = Mathf.Min(nearest, Mathf.Abs(Vector3.Scale(local, text.lossyScale).z));
                any = true;
            }
        }
        // On this side (its leaf within a few cm of the lettering's plane), across its line, and
        // where the lettering could reach along it (not the front door at the far end).
        float reach = 4.5f / Mathf.Max(0.0001f, Mathf.Abs(text.lossyScale.x));
        if (!any || nearest > 0.25f || min.y > 0f || max.y < 0f || max.x < -reach || min.x > reach)
            return false;
        rect = new Vector4(min.x, min.y, max.x, max.y);
        return true;
    }

    private void Clip(MeshRenderer renderer, Transform plane, float mode, List<Vector4> rects)
    {
        if (renderer == null)
            return;
        var block = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(block);
        var padded = new List<Vector4>(rects);
        while (padded.Count < 4)
            padded.Add(Vector4.zero);
        block.SetFloat(ClipMode, mode);
        block.SetFloat(ClipCount, rects.Count);
        block.SetVectorArray(ClipRects, padded);
        block.SetMatrix(ClipWorldToText, plane.worldToLocalMatrix);
        renderer.SetPropertyBlock(block);
        clipped.Add((renderer, plane));
    }

    // The bus moves and the doors slide: each clipped lettering's plane, where it is now.
    private void UpdateClipPlanes()
    {
        if (clipped.Count == 0)
            return;
        clipBlock ??= new MaterialPropertyBlock();
        foreach ((MeshRenderer renderer, Transform plane) in clipped)
        {
            if (renderer == null || plane == null)
                continue;
            renderer.GetPropertyBlock(clipBlock);
            clipBlock.SetMatrix(ClipWorldToText, plane.worldToLocalMatrix);
            renderer.SetPropertyBlock(clipBlock);
        }
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
            company.Value = new FixedString64Bytes(PlayerProfile.Company);
        company.OnValueChanged += (_, value) => Paint(value.ToString());
        Paint(company.Value.ToString());

        if (IsServer)
            ServerSetStyle(sharedStyle ?? LiveryStyle.Current);
        customPaint.OnValueChanged += (_, _) => ShowStyle(NetworkStyle());
        paint.OnValueChanged += (_, _) => ShowStyle(NetworkStyle());
        logoShape.OnValueChanged += (_, _) => ShowStyle(NetworkStyle());
        logoColor.OnValueChanged += (_, _) => ShowStyle(NetworkStyle());
        logoBack.OnValueChanged += (_, _) => ShowStyle(NetworkStyle());
        logoLetters.OnValueChanged += (_, _) => ShowStyle(NetworkStyle());
        ShowStyle(NetworkStyle());

        mods.OnValueChanged += (_, value) => ShowMods(new BusMods.Set { packed = value });
        if (IsServer)
        {
            BusMods.Changed += ServerRefreshMods;
            ServerRefreshMods();
        }
        ShowMods(new BusMods.Set { packed = mods.Value });
    }

    public override void OnNetworkDespawn()
    {
        BusMods.Changed -= ServerRefreshMods;
        base.OnNetworkDespawn();
    }

    // Server: the host's set for the model in service (again when it changes, or the garage
    // fits something).
    private void ServerRefreshMods()
    {
        if (!IsServer || !IsSpawned)
            return;
        Vehicle vehicle = GetComponent<Vehicle>();
        if (vehicle == null)
            return;
        modsModel = vehicle.BusModel;
        ulong value = BusMods.For(modsModel).packed;
        if (mods.Value != value)
            mods.Value = value;
        else
            ShowMods(new BusMods.Set { packed = value });
    }

    private void Update()
    {
        // The bus in service took another model's role (the garage, a dev swap): its set.
        if (IsServer && IsSpawned && TryGetComponent(out Vehicle vehicle) && vehicle.BusModel != modsModel)
            ServerRefreshMods();
    }

    // Back to the set it wears for real (the Modifiye page's preview undone).
    public void RestoreMods() => ShowMods(new BusMods.Set { packed = mods.Value });

    // Whether the accessories' model has this piece (Mod_*).
    public bool HasModPart(string name) => modParts != null && modParts.transform.Find(name) != null;

    // On this bus now: the engine and suspension (Vehicle), and the looks.
    public void ShowMods(BusMods.Set set)
    {
        Vehicle vehicle = GetComponent<Vehicle>();
        if (vehicle == null)
            return;
        vehicle.Mods = set;
        BusModsVisual.Apply(vehicle, set, modParts);
    }

    private void Paint(string name)
    {
        if (string.IsNullOrEmpty(name))
            return;
        string upper = name.ToUpper(new System.Globalization.CultureInfo("tr-TR"));
        foreach (TextMesh text in letters)
        {
            if (text != null)
                text.text = upper;
        }
        foreach (TextMesh text in doorCopies)
        {
            if (text != null)
                text.text = upper;
        }
        placeLogos = true; // the names' widths changed
    }
}

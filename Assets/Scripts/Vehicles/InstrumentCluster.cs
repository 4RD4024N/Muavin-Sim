using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// Each bus body's own instrument cluster, in place of the one its model was derived with: the
// worn midibus a few yellowed dials and a mechanical odometer, the 80s coach chrome rings and a
// clock, the 90s coach an amber LCD, the modern ones a colour screen between the dials, the
// electric one a power meter, the two top coaches a full digital cluster (the flagship a second
// screen too). The model (Cluster_<body>.glb, ClusterModels) brings the housing, the needles
// (Needle_<what>), the warning lamps (Lamp_<what>) and the screens' glass (Screen_<which>);
// what each needle reads and what each screen shows is in Styles below. Every peer runs it from
// the bus's state (BusTelemetry). Switched on, the needles sweep and every lamp lights for a
// moment, as a real cluster tests itself; the backlight comes on and goes off with the engine.
[RequireComponent(typeof(Vehicle))]
public class InstrumentCluster : MonoBehaviour
{
    private enum Channel { Speed, Rpm, Boost, Fuel, Coolant, Oil, AirFront, AirRear, Volts, AdBlue, Power, ClockHour, ClockMinute }
    private enum Screen { None, Lcd, Tft, TftElectric, Virtual }

    private struct Dial
    {
        public string Node;      // Needle_<...>
        public Channel Channel;
        public float Min, Max;
        public float Sweep;      // degrees, centred on straight up (360: a clock hand from 12)

        public Dial(string node, Channel channel, float min, float max, float sweep)
        {
            Node = node;
            Channel = channel;
            Min = min;
            Max = max;
            Sweep = sweep;
        }
    }

    private class Style
    {
        public string Body;
        public Dial[] Dials;
        public Color Backlight = Color.white;   // the marks and needles lit
        public Color Ink = Color.white;         // the screens' text
        public Color Accent = new Color(0.3f, 0.7f, 1f);
        public Screen Main;                     // Screen_Main
        public bool Lcd;                        // Screen_Info: a two-line LCD
        public bool Odometer;                   // Screen_Odometer: the mileage drum
        public bool Aux;                        // Screen_Aux: the flagship's second screen
        public float SpeedScale = 140f;         // the digital clusters' speed ring
        public float RpmMax = 3000f;            // ...and rev ring
    }

    private static Dial Speed(float max, float sweep) => new Dial("Needle_Speed", Channel.Speed, 0f, max, sweep);
    private static Dial Rpm(float sweep, float max = 3000f) => new Dial("Needle_Rpm", Channel.Rpm, 0f, max, sweep);
    private static readonly Dial FuelDial = new Dial("Needle_Fuel", Channel.Fuel, 0f, 1f, 90f);
    private static readonly Dial CoolantDial = new Dial("Needle_Coolant", Channel.Coolant, 40f, 120f, 90f);
    private static readonly Dial OilDial = new Dial("Needle_Oil", Channel.Oil, 0f, 6f, 90f);
    private static readonly Dial AdBlueDial = new Dial("Needle_AdBlue", Channel.AdBlue, 0f, 1f, 90f);
    private static Dial AirFront(float sweep) => new Dial("Needle_AirFront", Channel.AirFront, 0f, 12f, sweep);
    private static Dial AirRear(float sweep) => new Dial("Needle_AirRear", Channel.AirRear, 0f, 12f, sweep);
    private static Dial Boost(float max) => new Dial("Needle_Boost", Channel.Boost, 0f, max, 180f);

    private static readonly Style[] Styles =
    {
        new Style { Body = "Bus_MidiOld", Odometer = true, Backlight = new Color(1f, 0.78f, 0.42f),
            Dials = new[] { Speed(120f, 240f), Rpm(240f), FuelDial, CoolantDial, AirFront(240f) } },
        new Style { Body = "Bus_Retro80", Odometer = true, Backlight = new Color(1f, 0.84f, 0.55f),
            Dials = new[] { Speed(120f, 240f), Rpm(240f), FuelDial, CoolantDial, OilDial,
                new Dial("Needle_Volts", Channel.Volts, 16f, 32f, 90f), AirFront(240f), AirRear(240f),
                new Dial("Needle_ClockHour", Channel.ClockHour, 0f, 12f, 360f), new Dial("Needle_ClockMinute", Channel.ClockMinute, 0f, 60f, 360f) } },
        new Style { Body = "Bus_CoachOld", Lcd = true, Backlight = new Color(1f, 0.55f, 0.15f), Ink = new Color(1f, 0.62f, 0.2f),
            Dials = new[] { Speed(125f, 240f), Rpm(240f), Boost(2.5f), FuelDial, CoolantDial, AirFront(240f), AirRear(240f) } },
        new Style { Body = "Bus_Midi", Lcd = true, Backlight = new Color(0.9f, 0.95f, 1f), Ink = new Color(0.78f, 0.95f, 0.88f),
            Dials = new[] { Speed(120f, 240f), Rpm(240f), FuelDial, CoolantDial } },
        new Style { Body = "Bus_Coach", Main = Screen.Tft, Backlight = Color.white, Accent = new Color(0.95f, 0.3f, 0.25f),
            Dials = new[] { Speed(125f, 270f), Rpm(270f), FuelDial, AdBlueDial, CoolantDial, AirFront(180f), AirRear(180f) } },
        new Style { Body = "Bus_Electric", Main = Screen.TftElectric, Backlight = new Color(0.45f, 0.9f, 1f), Accent = new Color(0.3f, 0.95f, 0.75f),
            Dials = new[] { new Dial("Needle_Power", Channel.Power, -1f, 1f, 240f), Speed(120f, 240f) } },
        new Style { Body = "Bus_Big", Main = Screen.Tft, Backlight = new Color(1f, 0.95f, 0.86f), Accent = new Color(1f, 0.78f, 0.35f),
            Dials = new[] { Speed(125f, 270f), Rpm(270f), Boost(3f), OilDial, CoolantDial, FuelDial, AdBlueDial, AirFront(240f), AirRear(240f) } },
        new Style { Body = "Bus_SuperLux", Main = Screen.Virtual, Backlight = new Color(0.55f, 0.8f, 1f), Accent = new Color(0.3f, 0.7f, 1f),
            Dials = new[] { AirFront(240f), AirRear(240f) } },
        new Style { Body = "Bus_Flagship", Main = Screen.Virtual, Aux = true, Backlight = new Color(1f, 0.85f, 0.6f), Accent = new Color(1f, 0.74f, 0.28f),
            SpeedScale = 150f, Dials = new[] { AirFront(240f), AirRear(240f), Boost(3f) } },

        // The cars (Car): sporty, red-lit hatch; the coupe's big white dials; the AWD saloon all digital.
        new Style { Body = "Car_Hatch", Main = Screen.Tft, Backlight = new Color(1f, 0.25f, 0.18f), Accent = new Color(1f, 0.25f, 0.18f), RpmMax = 8000f,
            Dials = new[] { Speed(260f, 270f), Rpm(270f, 8000f), Boost(2f), FuelDial, CoolantDial } },
        new Style { Body = "Car_Coupe", Main = Screen.Tft, Backlight = new Color(1f, 0.97f, 0.92f), Accent = new Color(1f, 0.55f, 0.15f), RpmMax = 9000f,
            Dials = new[] { Speed(320f, 270f), Rpm(270f, 9000f), OilDial, CoolantDial, FuelDial } },
        new Style { Body = "Car_Rally", Main = Screen.Virtual, Backlight = new Color(0.35f, 0.85f, 1f), Accent = new Color(0.2f, 0.85f, 1f),
            SpeedScale = 320f, RpmMax = 8000f, Dials = new[] { Boost(2.5f), OilDial } },
    };

    private class Needle
    {
        public Dial Dial;
        public Transform Part;
        public Quaternion Rest;
        public Vector3 Axis;
        public float Shown, Velocity;
    }

    private class Lamp
    {
        public string Name;
        public Material Glow;
        public Color On;
    }

    [SerializeField] private float needleSmoothing = 0.08f;
    [SerializeField] private float testSeconds = 1.6f;
    [SerializeField] private float drawDistance = 8f; // the screens' text is only made up near enough to read

    private Vehicle vehicle;
    private BusTelemetry data;
    private Style style;
    private Transform cluster;
    private readonly List<Needle> needles = new List<Needle>();
    private readonly List<Lamp> lamps = new List<Lamp>();
    private readonly List<(Material material, Color on)> backlit = new List<(Material, Color)>();
    private float backlight = -1f;
    private bool wasRunning;
    private float testStart = -10f;
    private float nextText;
    private int page;
    private float nextPage;

    // The screens.
    private readonly List<GameObject> canvases = new List<GameObject>();
    private Text odometer, lcdTop, lcdBottom;
    private Text clockText, outsideText, gearText, speedText, retarderText, warningText, unitText;
    private readonly Text[] lines = new Text[3];
    private Image speedRing, rpmRing, fuelBar, coolantBar, socBar;
    private Text socText, rangeText, powerText, batteryText, statusText;
    private Text auxTitle;
    private readonly Text[] auxLines = new Text[6];

    private static Sprite ringSprite, squareSprite;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        data = GetComponent<BusTelemetry>();
    }

    private void Start()
    {
        GameObject model = ClusterModels.For(vehicle.BodyModel);
        style = System.Array.Find(Styles, s => s.Body == vehicle.BodyModel);
        if (model == null || style == null || data == null)
        {
            enabled = false; // the model's own cluster stays (DashboardGauges)
            return;
        }
        Build(model);
    }

    // --- Building ---

    private void Build(GameObject model)
    {
        Vector3 eye = vehicle.DriverEyePosition;
        // A car's Point_Cluster marker, or where the old cluster stood (lowered by the scene
        // builder), or ahead of the driver.
        Transform mount = FindDeep(transform, "Point_Cluster");
        Transform old = FindDeep(transform, "Gauge_Cluster");
        Bounds oldBounds = mount != null ? new Bounds(mount.position, Vector3.zero)
            : old != null ? RendererBounds(old)
            : new Bounds(eye - transform.right * (vehicle.IsCar ? 0.6f : 0.75f) - transform.up * (vehicle.IsCar ? 0.18f : 0.3f), Vector3.one * 0.3f);
        HideOldCluster(old, oldBounds);
        if (TryGetComponent(out DashboardGauges oldGauges))
            oldGauges.enabled = false;

        GameObject instance = Instantiate(model, transform);
        instance.name = "InstrumentCluster";
        cluster = instance.transform;
        foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
            Destroy(collider);
        Vector3 lossy = transform.lossyScale;
        cluster.localScale = new Vector3(1f / Mathf.Max(0.0001f, lossy.x), 1f / Mathf.Max(0.0001f, lossy.y), 1f / Mathf.Max(0.0001f, lossy.z));

        // Which side is the face: the needles stand proud of it.
        cluster.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        Bounds housing = new Bounds(), parts = new Bounds();
        bool anyHousing = false, anyPart = false;
        foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer.name.StartsWith("Needle_"))
            {
                if (anyPart) parts.Encapsulate(renderer.bounds); else parts = renderer.bounds;
                anyPart = true;
            }
            else if (renderer.name.StartsWith("Cluster_"))
            {
                if (anyHousing) housing.Encapsulate(renderer.bounds); else housing = renderer.bounds;
                anyHousing = true;
            }
        }
        float facing = !anyPart || !anyHousing || parts.center.z >= housing.center.z ? 1f : -1f;
        Vector3 toEye = (eye - oldBounds.center).normalized;
        cluster.SetPositionAndRotation(oldBounds.center, Quaternion.LookRotation(facing * toEye, transform.up));
        Vector3 towardDriver = cluster.forward * facing;

        foreach (Dial dial in style.Dials)
        {
            Transform part = FindDeep(cluster, dial.Node);
            if (part == null)
            {
                Debug.LogWarning($"[InstrumentCluster] {vehicle.BodyModel}: '{dial.Node}' modelde yok.");
                continue;
            }
            needles.Add(new Needle
            {
                Dial = dial,
                Part = part,
                Rest = part.localRotation,
                Axis = part.InverseTransformDirection(towardDriver).normalized,
            });
        }

        // The lamps and the backlit parts (the dials' marks, the needles, the glow strips): the
        // model's materials (glTFast's, which take no emission from here) swapped for glowing
        // copies with the same colour and print.
        foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                Material source = materials[i];
                if (source == null)
                    continue;
                string name = source.name;
                bool lamp = renderer.name.StartsWith("Lamp_") && name.StartsWith("Cluster_Lamp");
                bool lit = name.StartsWith("Cluster_Marks") || name.StartsWith("Cluster_Needle") || name.StartsWith("Cluster_Glow");
                if (!lamp && !lit)
                    continue;
                Material glow = Glowing(source, out Color color);
                materials[i] = glow;
                changed = true;
                if (lamp)
                    lamps.Add(new Lamp { Name = renderer.name.Substring("Lamp_".Length), Glow = glow, On = color * 4f });
                else
                    backlit.Add((glow, style.Backlight * (name.StartsWith("Cluster_Glow") ? 1.2f : 2f)));
            }
            if (changed)
                renderer.sharedMaterials = materials;
        }

        BuildScreens(towardDriver);
    }

    // A lit-and-glowing copy of a model material: its colour and its texture (the dial print glows
    // with it), the glow itself off until set.
    private static Material Glowing(Material source, out Color color)
    {
        color = source.HasProperty("baseColorFactor") ? source.GetColor("baseColorFactor")
            : source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor") : Color.white;
        Texture print = source.HasProperty("baseColorTexture") ? source.GetTexture("baseColorTexture")
            : source.HasProperty("_BaseMap") ? source.GetTexture("_BaseMap") : null;
        Material glow = new Material(RuntimeMaterials.LitEmission) { name = source.name + " (glow)" };
        glow.SetColor("_BaseColor", color);
        if (print != null)
        {
            glow.SetTexture("_BaseMap", print);
            glow.SetTexture("_EmissionMap", print);
        }
        glow.EnableKeyword("_EMISSION");
        glow.SetColor("_EmissionColor", Color.black);
        return glow;
    }

    // The model's own cluster - its face, needles and lamps - out of sight.
    private void HideOldCluster(Transform old, Bounds bounds)
    {
        if (old == null)
            return;
        bounds.Expand(0.03f);
        foreach (Renderer renderer in old.GetComponentsInChildren<Renderer>(true))
            renderer.enabled = false;
        foreach (Transform part in transform)
        {
            if (part == old || !(part.name.StartsWith("Gauge_") || part.name.StartsWith("Lamp_")))
                continue;
            foreach (Renderer renderer in part.GetComponentsInChildren<Renderer>(true))
            {
                if (bounds.Contains(renderer.bounds.center))
                    renderer.enabled = false;
            }
        }
    }

    private void BuildScreens(Vector3 towardDriver)
    {
        Transform odometerGlass = FindDeep(cluster, "Screen_Odometer");
        if (style.Odometer && odometerGlass != null)
        {
            RectTransform root = Canvas(odometerGlass, towardDriver, 420f, Color.black);
            odometer = Label(root, "", 0f, 0f, 1f, 1f, 68, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        Transform info = FindDeep(cluster, "Screen_Info");
        if (style.Lcd && info != null)
        {
            RectTransform root = Canvas(info, towardDriver, 600f, new Color(0.03f, 0.04f, 0.03f));
            lcdTop = Label(root, "", 0.03f, 0.5f, 0.97f, 1f, 54, style.Ink, TextAnchor.MiddleLeft, FontStyle.Bold);
            lcdBottom = Label(root, "", 0.03f, 0f, 0.97f, 0.5f, 42, style.Ink, TextAnchor.MiddleLeft, FontStyle.Normal);
        }

        Transform main = FindDeep(cluster, "Screen_Main");
        if (main != null)
        {
            switch (style.Main)
            {
                case Screen.Tft: BuildTft(main, towardDriver, false); break;
                case Screen.TftElectric: BuildTft(main, towardDriver, true); break;
                case Screen.Virtual: BuildVirtual(main, towardDriver); break;
            }
        }

        Transform aux = FindDeep(cluster, "Screen_Aux");
        if (style.Aux && aux != null)
        {
            RectTransform root = Canvas(aux, towardDriver, 800f, new Color(0.02f, 0.025f, 0.035f));
            auxTitle = Label(root, "", 0.05f, 0.82f, 0.95f, 0.97f, 46, style.Accent, TextAnchor.MiddleLeft, FontStyle.Bold);
            for (int i = 0; i < auxLines.Length; i++)
                auxLines[i] = Label(root, "", 0.05f, 0.68f - i * 0.12f, 0.95f, 0.8f - i * 0.12f, 36, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal);
        }
    }

    // A colour screen between the dials: the gear big, the speed, the retarder, three lines of
    // trip computer and the warnings - or, on the electric bus, the battery.
    private void BuildTft(Transform glass, Vector3 towardDriver, bool electric)
    {
        RectTransform root = Canvas(glass, towardDriver, 800f, new Color(0.015f, 0.02f, 0.03f));
        clockText = Label(root, "", 0.04f, 0.86f, 0.5f, 0.98f, 40, style.Ink, TextAnchor.MiddleLeft, FontStyle.Bold);
        outsideText = Label(root, "", 0.5f, 0.86f, 0.96f, 0.98f, 40, style.Ink, TextAnchor.MiddleRight, FontStyle.Bold);
        Bar(root, 0.04f, 0.845f, 0.96f, 0.85f, new Color(1f, 1f, 1f, 0.25f));
        if (electric)
        {
            socText = Label(root, "", 0.04f, 0.5f, 0.6f, 0.84f, 120, style.Accent, TextAnchor.MiddleLeft, FontStyle.Bold);
            gearText = Label(root, "", 0.6f, 0.5f, 0.96f, 0.84f, 110, Color.white, TextAnchor.MiddleRight, FontStyle.Bold);
            Bar(root, 0.04f, 0.43f, 0.96f, 0.49f, new Color(1f, 1f, 1f, 0.12f));
            socBar = Bar(root, 0.04f, 0.43f, 0.96f, 0.49f, style.Accent, true);
            rangeText = Label(root, "", 0.04f, 0.3f, 0.5f, 0.42f, 40, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal);
            powerText = Label(root, "", 0.5f, 0.3f, 0.96f, 0.42f, 40, Color.white, TextAnchor.MiddleRight, FontStyle.Normal);
            batteryText = Label(root, "", 0.04f, 0.18f, 0.5f, 0.3f, 36, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal);
            statusText = Label(root, "", 0.5f, 0.18f, 0.96f, 0.3f, 36, style.Accent, TextAnchor.MiddleRight, FontStyle.Bold);
        }
        else
        {
            gearText = Label(root, "", 0.3f, 0.5f, 0.7f, 0.84f, 130, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            speedText = Label(root, "", 0.04f, 0.55f, 0.3f, 0.8f, 56, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            retarderText = Label(root, "", 0.7f, 0.55f, 0.96f, 0.8f, 36, style.Accent, TextAnchor.MiddleRight, FontStyle.Bold);
            for (int i = 0; i < lines.Length; i++)
                lines[i] = Label(root, "", 0.04f, 0.37f - i * 0.11f, 0.96f, 0.48f - i * 0.11f, 36, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal);
        }
        warningText = Label(root, "", 0.04f, 0.02f, 0.96f, 0.14f, 34, new Color(1f, 0.75f, 0.2f), TextAnchor.MiddleCenter, FontStyle.Bold);
    }

    // A fully digital cluster: two rings (speed, revs) round the speed and the gear, the trip
    // computer between them, bars for fuel and coolant, the warnings.
    private void BuildVirtual(Transform glass, Vector3 towardDriver)
    {
        RectTransform root = Canvas(glass, towardDriver, 1600f, new Color(0.01f, 0.012f, 0.02f));
        float aspect = root.sizeDelta.y / root.sizeDelta.x;
        float ring = Mathf.Min(0.26f, 0.9f * aspect);
        speedRing = Ring(root, 0.17f, 0.5f, ring, style.Accent);
        rpmRing = Ring(root, 0.83f, 0.5f, ring, Color.white);
        speedText = Label(root, "", 0.05f, 0.42f, 0.29f, 0.66f, 120, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        unitText = Label(root, "km/h", 0.05f, 0.3f, 0.29f, 0.42f, 34, style.Accent, TextAnchor.MiddleCenter, FontStyle.Normal);
        gearText = Label(root, "", 0.71f, 0.38f, 0.95f, 0.66f, 130, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        Label(root, $"0-{style.RpmMax / 1000f:0} x1000 1/min", 0.71f, 0.28f, 0.95f, 0.38f, 28, new Color(1f, 1f, 1f, 0.6f), TextAnchor.MiddleCenter, FontStyle.Normal);
        clockText = Label(root, "", 0.36f, 0.86f, 0.5f, 0.98f, 40, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
        outsideText = Label(root, "", 0.5f, 0.86f, 0.64f, 0.98f, 40, Color.white, TextAnchor.MiddleRight, FontStyle.Bold);
        retarderText = Label(root, "", 0.36f, 0.74f, 0.64f, 0.85f, 34, style.Accent, TextAnchor.MiddleCenter, FontStyle.Bold);
        for (int i = 0; i < lines.Length; i++)
            lines[i] = Label(root, "", 0.36f, 0.6f - i * 0.12f, 0.64f, 0.72f - i * 0.12f, 36, Color.white, TextAnchor.MiddleCenter, FontStyle.Normal);
        Label(root, "YAKIT", 0.36f, 0.2f, 0.44f, 0.27f, 24, new Color(1f, 1f, 1f, 0.6f), TextAnchor.MiddleLeft, FontStyle.Normal);
        Bar(root, 0.44f, 0.215f, 0.64f, 0.245f, new Color(1f, 1f, 1f, 0.12f));
        fuelBar = Bar(root, 0.44f, 0.215f, 0.64f, 0.245f, style.Accent, true);
        Label(root, "SU °C", 0.36f, 0.12f, 0.44f, 0.19f, 24, new Color(1f, 1f, 1f, 0.6f), TextAnchor.MiddleLeft, FontStyle.Normal);
        Bar(root, 0.44f, 0.135f, 0.64f, 0.165f, new Color(1f, 1f, 1f, 0.12f));
        coolantBar = Bar(root, 0.44f, 0.135f, 0.64f, 0.165f, Color.white, true);
        warningText = Label(root, "", 0.05f, 0.02f, 0.95f, 0.11f, 34, new Color(1f, 0.75f, 0.2f), TextAnchor.MiddleCenter, FontStyle.Bold);
    }

    // A world-space canvas laid on a screen's glass, facing the driver, 'width' pixels across.
    private RectTransform Canvas(Transform glass, Vector3 towardDriver, float width, Color background)
    {
        // The glass's own width and height, measured along the cluster's axes (the cluster is in
        // world meters).
        Bounds local = LocalBounds(glass);
        float w = Mathf.Max(local.size.x, 0.05f), h = Mathf.Max(local.size.y, 0.02f);
        GameObject host = new GameObject(glass.name + "_Canvas", typeof(RectTransform));
        host.transform.SetParent(cluster, false);
        host.transform.position = cluster.TransformPoint(local.center) + towardDriver * 0.0012f;
        // A canvas is seen from its -Z side: that side to the driver.
        host.transform.rotation = Quaternion.LookRotation(-towardDriver, cluster.up);
        Canvas canvas = host.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        RectTransform rect = (RectTransform)host.transform;
        rect.sizeDelta = new Vector2(width, width * h / w);
        float scale = w / width;
        Vector3 parentScale = cluster.lossyScale;
        host.transform.localScale = new Vector3(scale / parentScale.x, scale / parentScale.y, scale / parentScale.z);
        Image back = host.AddComponent<Image>();
        back.color = background;
        back.raycastTarget = false;
        canvases.Add(host);
        return rect;
    }

    private static Text Label(RectTransform parent, string text, float x0, float y0, float x1, float y1, int size, Color color, TextAnchor anchor, FontStyle fontStyle)
    {
        GameObject go = new GameObject("Text", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(x0, y0);
        rect.anchorMax = new Vector2(x1, y1);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        Text label = go.AddComponent<Text>();
        label.font = UiTheme.Font;
        label.fontSize = size;
        label.fontStyle = fontStyle;
        label.color = color;
        label.alignment = anchor;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.raycastTarget = false;
        label.text = text;
        return label;
    }

    private static Image Bar(RectTransform parent, float x0, float y0, float x1, float y1, Color color, bool fill = false)
    {
        GameObject go = new GameObject("Bar", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(x0, y0);
        rect.anchorMax = new Vector2(x1, y1);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        Image image = go.AddComponent<Image>();
        image.sprite = squareSprite ??= Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
        image.color = color;
        image.raycastTarget = false;
        if (fill)
        {
            image.type = Image.Type.Filled;
            image.fillMethod = Image.FillMethod.Horizontal;
            image.fillAmount = 0f;
        }
        return image;
    }

    // A 270° ring (its track dim, its fill bright), lower left round over the top to lower right.
    private static Image Ring(RectTransform parent, float cx, float cy, float diameter, Color color)
    {
        ringSprite ??= RingSprite(256, 0.86f);
        Image track = RingImage(parent, cx, cy, diameter, new Color(1f, 1f, 1f, 0.1f));
        track.fillAmount = 0.75f;
        Image fill = RingImage(parent, cx, cy, diameter, color);
        fill.fillAmount = 0f;
        return fill;
    }

    private static Image RingImage(RectTransform parent, float cx, float cy, float diameter, Color color)
    {
        GameObject go = new GameObject("Ring", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)go.transform;
        float height = parent.sizeDelta.y, width = parent.sizeDelta.x;
        rect.anchorMin = rect.anchorMax = new Vector2(cx, cy);
        rect.sizeDelta = Vector2.one * diameter * width;
        if (rect.sizeDelta.y > height * 0.95f)
            rect.sizeDelta = Vector2.one * height * 0.95f;
        rect.localRotation = Quaternion.Euler(0f, 0f, -45f); // the fill starts at the lower left
        Image image = go.AddComponent<Image>();
        image.sprite = ringSprite;
        image.color = color;
        image.type = Image.Type.Filled;
        image.fillMethod = Image.FillMethod.Radial360;
        image.fillOrigin = (int)Image.Origin360.Bottom;
        image.fillClockwise = true;
        image.raycastTarget = false;
        return image;
    }

    private static Sprite RingSprite(int size, float inner)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        float radius = size * 0.5f;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(radius, radius));
                float a = Mathf.Clamp01(radius - d) * Mathf.Clamp01(d - radius * inner);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    // --- Every frame ---

    private void LateUpdate()
    {
        if (!vehicle.CameraNear)
            return; // nobody near enough to read it
        float dt = Time.deltaTime;
        bool running = vehicle.EngineRunning;
        if (running && !wasRunning)
            testStart = Time.time;
        wasRunning = running;
        float since = Time.time - testStart;
        float test = since < testSeconds ? Mathf.Sin(since / testSeconds * Mathf.PI) : 0f;
        bool testing = since < testSeconds;

        foreach (Needle needle in needles)
        {
            float value = Read(needle.Dial.Channel, running);
            float t = Mathf.Clamp01(Mathf.InverseLerp(needle.Dial.Min, needle.Dial.Max, value));
            bool clock = needle.Dial.Sweep >= 359f;
            if (!clock)
                t = Mathf.Max(t, test);
            needle.Shown = clock ? t : Mathf.SmoothDamp(needle.Shown, t, ref needle.Velocity, needleSmoothing, Mathf.Infinity, dt);
            float angle = clock ? needle.Shown * 360f : Mathf.Lerp(-needle.Dial.Sweep * 0.5f, needle.Dial.Sweep * 0.5f, needle.Shown);
            needle.Part.localRotation = needle.Rest * Quaternion.AngleAxis(angle, needle.Axis);
        }

        bool blink = Mathf.Repeat(Time.time, 0.75f) < 0.4f;
        foreach (Lamp lamp in lamps)
        {
            bool lit = (testing && running) || LampLit(lamp.Name, running, blink);
            lamp.Glow.SetColor("_EmissionColor", lit ? lamp.On : Color.black);
        }

        UpdateBacklight(running, since, dt);
        UpdateScreens(running, testing, dt);
    }

    private float Read(Channel channel, bool running)
    {
        switch (channel)
        {
            case Channel.Speed: return data.SpeedKmh;
            case Channel.Rpm: return data.Rpm;
            case Channel.Boost: return data.BoostBar;
            case Channel.Fuel: return vehicle.IsOccupied || running ? data.FuelShare : 0f;
            case Channel.Coolant: return running || vehicle.IsOccupied ? data.CoolantC : 40f;
            case Channel.Oil: return data.OilBar;
            case Channel.AirFront: return data.AirFront;
            case Channel.AirRear: return data.AirRear;
            case Channel.Volts: return vehicle.IsOccupied || running ? data.Volts : 16f;
            case Channel.AdBlue: return vehicle.IsOccupied || running ? data.AdBlue : 0f;
            case Channel.Power: return running ? data.PowerShare : 0f;
            case Channel.ClockHour: return Mathf.Repeat(data.ClockHours, 12f);
            case Channel.ClockMinute: return Mathf.Repeat(data.ClockHours, 1f) * 60f;
            default: return 0f;
        }
    }

    private bool LampLit(string name, bool running, bool blink)
    {
        Vehicle.CabinSettings settings = vehicle.Cabin;
        Vehicle.Signal signal = vehicle.CurrentSignal;
        switch (name)
        {
            case "TurnLeft": return blink && (signal == Vehicle.Signal.Left || signal == Vehicle.Signal.Hazard);
            case "TurnRight": return blink && (signal == Vehicle.Signal.Right || signal == Vehicle.Signal.Hazard);
            case "HighBeam": return (vehicle.HighBeam && data.HeadlampsOn) || vehicle.Flashing;
            case "LowBeam": return data.HeadlampsOn;
            case "Park": return vehicle.IsOccupied && settings.Lights != Vehicle.CabinSettings.LightsOff;
            case "FogFront": return settings.FogFront && settings.Lights != Vehicle.CabinSettings.LightsOff;
            case "FogRear": return settings.FogRear && settings.Lights != Vehicle.CabinSettings.LightsOff;
            case "Handbrake": return vehicle.Handbrake;
            case "Doors": return vehicle.DoorsOpen;
            case "ASR": return running && (settings.AsrOff || (vehicle.AsrIntervening && blink));
            case "ESP": return running && (settings.EspOff || (vehicle.EspIntervening && blink));
            case "Retarder": return vehicle.RetarderStage > 0;
            case "Cruise": return vehicle.CruiseSpeed > 0f;
            case "EngineFault": return data.EngineFault;
            case "LowFuel": return running && data.LowFuel;
            case "Battery": return data.NotCharging;
            case "OilPressure": return data.LowOil;
            case "Coolant": return data.Overheating;
            case "AirPressure": return data.LowAir;
            case "Glow": return vehicle.IsOccupied && !running && data.OutsideC < 5f;
            case "Ready": return running && data.Electric;
            case "Charging": return data.Charging;
            case "Stop": return (data.EngineFault && !running && vehicle.IsOccupied) || data.CoolantC > 110f || (running && Mathf.Min(data.AirFront, data.AirRear) < 4.5f);
            case "Info": return running && (data.LowFuel || data.LowAir || data.Overheating || data.EngineFault);
            default: return false; // ABS, and anything else: only in the self-test
        }
    }

    // On: a flicker as the voltage settles, then full; off with the engine.
    private void UpdateBacklight(bool running, float since, float dt)
    {
        float target = !running ? 0f : since < 0.35f ? (Mathf.PerlinNoise(since * 40f, 0.5f) > 0.45f ? 1.2f : 0.3f) : 1f;
        float next = running ? (since < 0.35f ? target : Mathf.MoveTowards(Mathf.Max(0f, backlight), target, dt * 4f)) : Mathf.MoveTowards(backlight, 0f, dt * 2.5f);
        if (Mathf.Approximately(next, backlight))
            return;
        backlight = next;
        foreach (var (material, on) in backlit)
            material.SetColor("_EmissionColor", on * backlight);
    }

    private void UpdateScreens(bool running, bool testing, float dt)
    {
        // Dark with the engine off (the odometer drum is printed, always readable).
        bool on = running;
        Camera view = Camera.main;
        bool near = view != null && cluster != null && (view.transform.position - cluster.position).sqrMagnitude < drawDistance * drawDistance;
        foreach (GameObject canvas in canvases)
        {
            bool shown = near && (on || canvas.name.StartsWith("Screen_Odometer"));
            if (canvas.activeSelf != shown)
                canvas.SetActive(shown);
        }
        if (!near)
            return;

        // The rings and bars every frame, the words ten times a second.
        float speedShare = Mathf.Clamp01(data.SpeedKmh / style.SpeedScale);
        float rpmShare = Mathf.Clamp01(data.Rpm / style.RpmMax);
        if (testing)
        {
            float t = Mathf.Sin((Time.time % 1.6f) / 1.6f * Mathf.PI);
            speedShare = Mathf.Max(speedShare, t);
            rpmShare = Mathf.Max(rpmShare, t);
        }
        if (speedRing != null)
            speedRing.fillAmount = Mathf.Lerp(speedRing.fillAmount, speedShare * 0.75f, 1f - Mathf.Exp(-dt * 12f));
        if (rpmRing != null)
        {
            rpmRing.fillAmount = Mathf.Lerp(rpmRing.fillAmount, rpmShare * 0.75f, 1f - Mathf.Exp(-dt * 12f));
            rpmRing.color = data.Rpm > vehicle.RedlineRpm - 150f ? new Color(1f, 0.3f, 0.25f) : Color.white;
        }
        if (fuelBar != null)
            fuelBar.fillAmount = data.FuelShare;
        if (coolantBar != null)
        {
            coolantBar.fillAmount = Mathf.InverseLerp(40f, 120f, data.CoolantC);
            coolantBar.color = data.Overheating ? new Color(1f, 0.3f, 0.25f) : Color.white;
        }
        if (socBar != null)
            socBar.fillAmount = data.FuelShare;

        if (Time.time < nextText)
            return;
        nextText = Time.time + 0.1f;
        if (Time.time >= nextPage)
        {
            nextPage = Time.time + 5f;
            page = (page + 1) % 3;
        }

        if (odometer != null)
            odometer.text = Mathf.FloorToInt(data.OdometerKm).ToString("0000000");
        if (lcdTop != null)
        {
            lcdTop.text = $"{data.GearText,-4}  {data.Clock}   {data.OutsideC:0}°C";
            lcdBottom.text = page == 0 ? $"ODO {data.OdometerKm:0} km"
                : page == 1 ? $"TRIP {data.TripKm:0.0} km"
                : $"ORT {data.AveragePer100:0.0} {(data.Electric ? "kWh" : "L")}/100";
        }
        if (clockText != null)
            clockText.text = data.Clock;
        if (outsideText != null)
            outsideText.text = $"{data.OutsideC:0}°C";
        if (gearText != null)
            gearText.text = data.GearText;
        if (speedText != null)
            speedText.text = $"{data.SpeedKmh:0}" + (unitText == null ? " km/h" : "");
        if (retarderText != null)
        {
            int stage = vehicle.RetarderStage;
            retarderText.text = vehicle.CruiseSpeed > 0f ? $"SABİT {vehicle.CruiseSpeed * 3.6f:0}"
                : stage > 0 ? "RETARDER " + new string('■', stage) + new string('□', Mathf.Max(0, vehicle.RetarderStages - stage)) : "";
        }
        if (lines[0] != null)
        {
            string unit = data.Electric ? "kWh" : "L";
            string[] text = page == 0
                ? new[] { $"Yolculuk  {data.TripKm:0.0} km", $"Ort. tüketim  {data.AveragePer100:0.0} {unit}/100", $"Menzil  {data.RangeKm:0} km" }
                : vehicle.IsCar
                    ? (page == 1
                        ? new[] { $"Yağ  {data.OilBar:0.0} bar", $"Su  {data.CoolantC:0} °C", $"Turbo  {data.BoostBar:0.0} bar" }
                        : new[] { $"{vehicle.Car.Spec.Name}", $"{vehicle.Car.Spec.Horsepower:0} hp  ·  {(vehicle.Car.Spec.Drive == Car.Drive.Front ? "önden çekiş" : vehicle.Car.Spec.Drive == Car.Drive.Rear ? "arkadan itiş" : "4x4")}", $"Kilometre  {data.OdometerKm:0} km" })
                : page == 1
                    ? new[] { $"Hava  {data.AirFront:0.0} / {data.AirRear:0.0} bar", $"Yağ  {data.OilBar:0.0} bar", $"Su  {data.CoolantC:0} °C" }
                    : new[] { $"Yolcu  {data.Passengers}", $"Toplam  {vehicle.TotalMass / 1000f:0.0} t", data.Electric ? $"Batarya  {data.BatteryC:0} °C" : $"AdBlue  %{data.AdBlue * 100f:0}" };
            for (int i = 0; i < lines.Length; i++)
                lines[i].text = text[i];
        }
        if (socText != null)
        {
            socText.text = $"%{data.FuelShare * 100f:0}";
            rangeText.text = $"Menzil  {data.RangeKm:0} km";
            float kw = data.PowerShare * vehicle.Spec.horsepower * 0.7457f;
            powerText.text = kw >= 0f ? $"Güç  {kw:0} kW" : $"Geri kazanım  {-kw:0} kW";
            batteryText.text = $"Batarya  {data.BatteryC:0} °C";
            statusText.text = data.Charging ? "ŞARJ OLUYOR" : running ? "READY" : "";
        }
        if (warningText != null)
            warningText.text = Warnings();
        if (auxTitle != null)
            UpdateAux();
    }

    // The worst few things wrong, for the screens.
    private string Warnings()
    {
        var list = new List<string>();
        if (data.EngineFault)
            list.Add("MOTOR ARIZASI");
        if (data.Overheating)
            list.Add("MOTOR ISINDI");
        if (data.LowAir)
            list.Add("HAVA BASINCI DÜŞÜK");
        if (data.LowFuel)
            list.Add(data.Electric ? "BATARYA AZ" : "YAKIT AZ");
        if (vehicle.Handbrake)
            list.Add("EL FRENİ");
        if (vehicle.DoorsOpen)
            list.Add("KAPI AÇIK");
        TireSystem tires = GetComponent<TireSystem>();
        if (tires != null && tires.AnyFlat)
            list.Add("LASTİK PATLAK");
        Vehicle.CabinSettings settings = vehicle.Cabin;
        if (settings.AsrOff)
            list.Add("ASR KAPALI");
        if (settings.EspOff)
            list.Add("ESP KAPALI");
        return list.Count == 0 ? "" : string.Join("  ·  ", list.GetRange(0, Mathf.Min(3, list.Count)));
    }

    // The flagship's second screen: the tyres, the air, the load, in turn.
    private void UpdateAux()
    {
        for (int i = 0; i < auxLines.Length; i++)
            auxLines[i].text = "";
        TireSystem tires = GetComponent<TireSystem>();
        if (page == 0 && tires != null)
        {
            auxTitle.text = "LASTİKLER";
            int wheels = Mathf.Min(auxLines.Length, vehicle.AllWheels != null ? vehicle.AllWheels.Length : 0);
            for (int i = 0; i < wheels; i++)
                auxLines[i].text = tires.IsFlat(i) ? $"{tires.WheelName(i)}:  0,0 bar  PATLAK" : $"{tires.WheelName(i)}:  8,5 bar";
        }
        else if (page == 1)
        {
            auxTitle.text = "HAVA SİSTEMİ";
            auxLines[0].text = $"Devre 1 (ön)  {data.AirFront:0.0} bar";
            auxLines[1].text = $"Devre 2 (arka)  {data.AirRear:0.0} bar";
            auxLines[2].text = $"Akü  {data.Volts:0.0} V";
            auxLines[3].text = $"Yağ  {data.OilBar:0.0} bar   Su  {data.CoolantC:0} °C";
        }
        else
        {
            auxTitle.text = "YOLCU VE YÜK";
            auxLines[0].text = $"Yolcu  {data.Passengers} / {vehicle.Spec.seats}";
            auxLines[1].text = $"Toplam kütle  {vehicle.TotalMass / 1000f:0.0} t";
            auxLines[2].text = $"Kabin  {data.CabinC:0} °C   Dışarı  {data.OutsideC:0} °C";
            auxLines[3].text = $"Kilometre  {data.OdometerKm:0} km";
        }
    }

    // --- Helpers ---

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform part in root.GetComponentsInChildren<Transform>(true))
        {
            if (part.name == name)
                return part;
        }
        return null;
    }

    // A part's mesh box in the cluster's own axes.
    private Bounds LocalBounds(Transform part)
    {
        Bounds bounds = new Bounds(cluster.InverseTransformPoint(part.position), Vector3.zero);
        foreach (MeshFilter filter in part.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null)
                continue;
            Bounds own = filter.sharedMesh.bounds;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = own.center + Vector3.Scale(own.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                bounds.Encapsulate(cluster.InverseTransformPoint(filter.transform.TransformPoint(corner)));
            }
        }
        return bounds;
    }

    private static Bounds RendererBounds(Transform root)
    {
        Bounds bounds = new Bounds(root.position, Vector3.zero);
        bool any = false;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (any) bounds.Encapsulate(renderer.bounds); else bounds = renderer.bounds;
            any = true;
        }
        return bounds;
    }
}

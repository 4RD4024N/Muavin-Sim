using System.Collections.Generic;
using UnityEngine;

// The driver's switches as real ones on panels around the seat, not keys: the start button and
// the light switch, the front and rear doors, the handbrake, the hazards, the wipers and washer,
// the fog lamps, the ceiling and ambient lights, the climate (temperature, fan, recirculation,
// demister), the two cab windows, ASR / ESP, the radio (power, station, volume), the passengers'
// call lamp - and a few spare blanks, as on a real dash. In the cockpit view the driver looks at
// one (its outline lights up, its name is printed over it) and left-clicks it; the knobs also
// turn with the mouse wheel (PlayerController). Built on every peer, each switch posed from the
// bus's synced state (Vehicle), so everyone sees the same rocker down and the same lamp lit.
//
// Four panels placed from the driver's eye (right console; the climate-and-radio unit under it;
// left by the side window; the drive pod left of the wheel), their offsets tunable below. Each
// is its model from Assets/Models/busses/dashboard (DashModels), its moving parts found by name
// (Rocker_FrontDoor, Knob_Fan, Lever_Handbrake...).
//
// Right of the seat the automatic's D/N/R lever (GearSelector): held with the left button and
// dragged - forward toward R, back toward D, a notch at a time (PlayerController).
[RequireComponent(typeof(Vehicle))]
public class DashPanel : MonoBehaviour
{
    public enum Control : byte
    {
        FrontDoor, RearDoor, Handbrake, Hazard, Wipers, CabinLights, Ambient,
        Temperature, Fan, Recirculate, WindowLeft, WindowRight,
        RadioPower, RadioPrev, RadioNext, Volume,
        EngineStart, Lights, FogFront, FogRear, Defrost, Washer, Asr, Esp, PassengerCall, Spare,
        // The old buses' turn-key ignition; the stalks on the column; the extra panel; the props.
        KeyStart, CruiseSet, CruiseUp, CruiseDown, SignalUp, SignalDown, Flash, WiperMode,
        Announce, SunVisor, Limiter, Kneel, AirHorn, ReadingLights,
        GearSelector,
    }

    // Shifter: the D/N/R lever, dragged rather than clicked.
    public enum Kind : byte { Rocker, Button, Knob, Lever, Key, Shifter }

    public class Switch
    {
        public Control Control;
        public Kind Kind;
        public Transform Root;          // its middle, for aiming
        public Transform Moving;        // what moves: the rocker, the cap, the knob, the lever
        public Vector3 MovingRest;
        public Quaternion MovingRestRotation = Quaternion.identity;
        public float Facing = 1f;       // the panel's local Z toward the driver: -1 or +1
        public Renderer Lamp;           // its indicator, lit while on
        public Color LampColor;
        public TextMesh State;          // printed under it: what it's set to
        public string ShownState;
        public GameObject[] OutlineOf;  // what its outline goes around
        public List<GameObject> Outline;
        public float Radius;            // how big it is to aim at (m)
        public float Pose;              // eased: -1..1 rocker, 0..1 button/lever, 0..1 knob, 0..1 key (off, on, start)
        public float Kick;              // a moment pressed in (the spares)
        public Vector3 PressAxis;       // a button's way in, in its parent's frame (away from the driver on a panel)
        public float PressDepth = 0.003f;
        public Vector3 KnobAxis = Vector3.forward; // what a knob turns about (a stalk's collar: its X)
        // The gear lever: what it tilts about (in its parent's frame), which way round is toward
        // the front, how far it's being pushed against the next notch (-1..1 of one), and its
        // R, N, D lamps.
        public Vector3 ShiftAxis = Vector3.right;
        public float ShiftSign = 1f;
        public float Lean;
        public Renderer[] GearLamps;
    }

    // A switch: its part names in the model ("Rocker_" + Node, "Bezel_" + Node...), its printed
    // name and its lamp's colour.
    private struct Spec
    {
        public Control Control;
        public Kind Kind;
        public string Node;
        public string Label;
        public Color Lamp;

        public bool Bare;   // on a stalk or a prop: no printed name or setting (the prompt says it all)

        public Spec(Control control, Kind kind, string node, string label, Color lamp, bool bare = false)
        {
            Control = control;
            Kind = kind;
            Node = node;
            Label = label;
            Lamp = lamp;
            Bare = bare;
        }
    }

    // Panel middles from the driver's eye, in meters: x ahead, y up, z to the right.
    [SerializeField] private Vector3 rightPanelOffset = new Vector3(0.55f, -0.40f, 0.42f);
    // The climate-and-radio unit's origin is its climate section's middle; the radio stands 16 cm
    // above that.
    [SerializeField] private Vector3 centerPanelOffset = new Vector3(0.52f, -0.655f, 0.66f); // well right of the wheel: nearer, the wheel hid its buttons from the seat
    [SerializeField] private Vector3 leftPanelOffset = new Vector3(0.20f, -0.42f, -0.40f);
    [SerializeField] private Vector3 drivePanelOffset = new Vector3(0.58f, -0.30f, -0.34f);
    // The gear lever's foot: beside the seat on the right, at the hand's height.
    [SerializeField] private Vector3 gearSelectorOffset = new Vector3(0.32f, -0.62f, 0.38f);
    [SerializeField] private float outlineWidth = 0.0022f;
    [SerializeField] private float reach = 1.6f;

    private static readonly Color Green = new Color(0.25f, 1f, 0.35f);
    private static readonly Color Amber = new Color(1f, 0.6f, 0.1f);
    private static readonly Color Red = new Color(1f, 0.12f, 0.08f);
    private static readonly Color Blue = new Color(0.3f, 0.6f, 1f);
    private static readonly Color StateOn = new Color(0.55f, 1f, 0.6f);
    private static readonly Color StateOff = new Color(0.7f, 0.72f, 0.75f);

    private static readonly Spec[] RightSpecs =
    {
        new Spec(Control.FrontDoor, Kind.Rocker, "FrontDoor", "ÖN KAPI", Amber),
        new Spec(Control.RearDoor, Kind.Rocker, "RearDoor", "ARKA KAPI", Amber),
        new Spec(Control.Hazard, Kind.Rocker, "Hazard", "DÖRTLÜ", Red),
        new Spec(Control.Wipers, Kind.Rocker, "Wipers", "SİLECEK", Green),
        new Spec(Control.CabinLights, Kind.Rocker, "CabinLights", "TAVAN IŞIĞI", Green),
        new Spec(Control.Ambient, Kind.Rocker, "Ambient", "AMBİYANS", Blue),
        new Spec(Control.FogFront, Kind.Rocker, "FogFront", "ÖN SİS", Green),
        new Spec(Control.FogRear, Kind.Rocker, "FogRear", "ARKA SİS", Amber),
    };

    // The climate-and-radio unit: the climate's switches and the head unit's.
    private static readonly Spec[] CenterSpecs =
    {
        new Spec(Control.Temperature, Kind.Knob, "Temperature", "SICAKLIK", Amber),
        new Spec(Control.Fan, Kind.Knob, "Fan", "FAN", Blue),
        new Spec(Control.Recirculate, Kind.Button, "Recirculate", "İÇ HAVA", Green),
        new Spec(Control.Defrost, Kind.Button, "Defrost", "BUĞU", Amber),
        new Spec(Control.Washer, Kind.Button, "Washer", "FISKİYE", Blue),
        new Spec(Control.Volume, Kind.Knob, "Volume", "SES", Blue),
        new Spec(Control.RadioPower, Kind.Button, "RadioPower", "AÇ/KAPA", Green),
        new Spec(Control.RadioPrev, Kind.Button, "RadioPrev", "GERİ", Blue),
        new Spec(Control.RadioNext, Kind.Button, "RadioNext", "İLERİ", Blue),
        new Spec(Control.Spare, Kind.Button, "RadioSpare1", "YEDEK", Green),
        new Spec(Control.Spare, Kind.Button, "RadioSpare2", "YEDEK", Green),
    };

    private static readonly Spec[] LeftSpecs =
    {
        new Spec(Control.Handbrake, Kind.Lever, "Handbrake", "EL FRENİ", Red),
        new Spec(Control.WindowLeft, Kind.Rocker, "WindowLeft", "SOL CAM", Green),
        new Spec(Control.Asr, Kind.Rocker, "ASR", "ASR", Amber),
        new Spec(Control.Esp, Kind.Rocker, "ESP", "ESP", Amber),
    };

    // Left of the steering wheel: the start button, the light switch and the passengers' call lamp.
    private static readonly Spec[] DriveSpecs =
    {
        new Spec(Control.EngineStart, Kind.Button, "EngineStart", "MARŞ", Green),
        new Spec(Control.Lights, Kind.Knob, "Lights", "FARLAR", Green),
        new Spec(Control.PassengerCall, Kind.Button, "PassengerCall", "YOLCU ÇAĞRI", Amber),
        new Spec(Control.Spare, Kind.Button, "DriveSpare1", "YEDEK", Green),
    };

    // The old buses' pod (DashPanel_Drive_Old): a turn-key ignition instead of the start button.
    private static readonly Spec[] DriveOldSpecs =
    {
        new Spec(Control.KeyStart, Kind.Key, "EngineStart", "KONTAK", Amber),
        new Spec(Control.Lights, Kind.Knob, "Lights", "FARLAR", Green),
        new Spec(Control.PassengerCall, Kind.Button, "PassengerCall", "YOLCU ÇAĞRI", Amber),
        new Spec(Control.Spare, Kind.Button, "DriveSpare1", "YEDEK", Green),
    };
    private static readonly string[] OldBodies = { "Bus_MidiOld", "Bus_CoachOld", "Bus_Retro80" };

    // The small panel over the right console (DashPanel_Extra).
    private static readonly Spec[] ExtraSpecs =
    {
        new Spec(Control.Limiter, Kind.Rocker, "Limiter", "HIZ SINIRI", Amber),
        new Spec(Control.Kneel, Kind.Rocker, "Kneel", "ALÇALTMA", Green),
        new Spec(Control.AirHorn, Kind.Rocker, "AirHorn", "HAVALI KORNA", Blue),
        new Spec(Control.ReadingLights, Kind.Rocker, "ReadingLights", "OKUMA LAMBASI", Green),
    };

    // The stalks on the column (CruiseStalk, IndicatorStalk), the microphone on the console
    // (PaHandset) and the visor over the windscreen (SunVisor): bare - nothing printed on them.
    private static readonly Spec[] CruiseStalkSpecs =
    {
        new Spec(Control.CruiseSet, Kind.Button, "CruiseSet", "", Green, bare: true),
        new Spec(Control.CruiseUp, Kind.Button, "CruiseUp", "", Green, bare: true),
        new Spec(Control.CruiseDown, Kind.Button, "CruiseDown", "", Green, bare: true),
    };
    private static readonly Spec[] IndicatorStalkSpecs =
    {
        new Spec(Control.SignalUp, Kind.Button, "SignalUp", "", Green, bare: true),
        new Spec(Control.SignalDown, Kind.Button, "SignalDown", "", Green, bare: true),
        new Spec(Control.Flash, Kind.Button, "Flash", "", Blue, bare: true),
        new Spec(Control.WiperMode, Kind.Knob, "Wipers", "", Green, bare: true),
        new Spec(Control.Washer, Kind.Button, "Washer", "", Blue, bare: true),
    };
    private static readonly Spec[] HandsetSpecs = { new Spec(Control.Announce, Kind.Button, "Announce", "", Red, bare: true) };
    private static readonly Spec[] VisorSpecs = { new Spec(Control.SunVisor, Kind.Lever, "SunVisor", "", Green, bare: true) };
    private static readonly Spec[] GearSelectorSpecs = { new Spec(Control.GearSelector, Kind.Shifter, "Gear", "", Green, bare: true) };
    // The lever's lamps, R N D, and how far it leans each way from N (degrees).
    private static readonly string[] GearLampNames = { "Lamp_GearR", "Lamp_GearN", "Lamp_GearD" };
    private static readonly Color[] GearLampColors = { Red, Amber, Green };
    private const float ShifterTilt = 16f;

    // A car's centre console (Console_<car>.glb, at the car model's Point_Console): its switches
    // are buttons and two knobs, small and close together.
    private static readonly Spec[] CarSpecs =
    {
        new Spec(Control.EngineStart, Kind.Button, "EngineStart", "START", Red),
        new Spec(Control.Hazard, Kind.Button, "Hazard", "DÖRTLÜ", Red),
        new Spec(Control.Handbrake, Kind.Button, "Handbrake", "EL FRENİ", Red),
        new Spec(Control.Lights, Kind.Knob, "Lights", "FARLAR", Green),
        new Spec(Control.FogFront, Kind.Button, "FogFront", "ÖN SİS", Green),
        new Spec(Control.FogRear, Kind.Button, "FogRear", "ARKA SİS", Amber),
        new Spec(Control.Temperature, Kind.Knob, "Temperature", "SICAKLIK", Amber),
        new Spec(Control.Fan, Kind.Knob, "Fan", "FAN", Blue),
        new Spec(Control.Recirculate, Kind.Button, "Recirculate", "İÇ HAVA", Green),
        new Spec(Control.Asr, Kind.Button, "ASR", "ASR", Amber),
        new Spec(Control.Esp, Kind.Button, "ESP", "ESP", Amber),
        new Spec(Control.Spare, Kind.Button, "CarSpare1", "YEDEK", Green),
    };

    private static AudioClip clickClip;

    private readonly List<Switch> switches = new List<Switch>();
    private Vehicle vehicle;
    private BusInterior interior;
    private BusClimate climate;
    private BusRadio radio;
    private TextMesh display;
    private string shownDisplay;
    private AudioSource clicker;
    private AudioSource chime;
    private static AudioClip chimeClip;
    private int calls = -1; // passengers wanting something (the call lamp)
    private float nextCallCount;
    private Switch highlighted;
    // The old buses' key: turned to ON (this machine's driver), and the moment it's at START.
    private bool keyOn;
    private float keyStartUntil;
    private float announceUntil; // the handset lifted a moment after an announcement

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        interior = GetComponent<BusInterior>();
    }

    private void Start()
    {
        climate = GetComponent<BusClimate>();
        radio = GetComponent<BusRadio>();
        Build();
    }

    // --- Aiming and pressing (the driver's machine, PlayerController) ---

    // The switch the view ray passes over (nearest to its middle), within reach.
    public Switch Aim(Vector3 eye, Vector3 direction)
    {
        Switch best = null;
        float bestScore = 1f;
        foreach (Switch s in switches)
        {
            if (s.Root == null)
                continue;
            Vector3 to = s.Root.position - eye;
            float distance = to.magnitude;
            if (distance > reach || distance < 0.05f)
                continue;
            float limit = Mathf.Atan2(s.Radius, distance) * Mathf.Rad2Deg + 0.3f;
            float score = Vector3.Angle(direction, to) / limit;
            if (score < bestScore)
            {
                bestScore = score;
                best = s;
            }
        }
        return best;
    }

    public void Highlight(Switch aimed)
    {
        if (aimed == highlighted)
            return;
        if (highlighted != null)
            OutlineHighlight.Show(highlighted.Outline, false);
        highlighted = aimed;
        if (highlighted != null)
            OutlineHighlight.Show(highlighted.Outline, true);
    }

    // A click (step +1, the knobs going round past the end) or the mouse wheel on a knob (+1 / -1,
    // stopping at the ends).
    public void Press(Switch s, int step, bool wrap)
    {
        if (s == null || vehicle == null || !vehicle.IsDrivenByLocalPlayer)
            return;
        Vehicle.CabinSettings cabin = vehicle.Cabin;
        switch (s.Control)
        {
            case Control.FrontDoor:
                vehicle.DriverToggleDoor(true);
                break;
            case Control.RearDoor:
                if (interior != null && !interior.HasRearDoor)
                {
                    TripHud.Toast("Bu otobüste arka kapı yok - yolcular ön kapıdan iner biner.");
                    s.Kick = 1f;
                    break;
                }
                vehicle.DriverToggleDoor(false);
                break;
            case Control.Handbrake:
                vehicle.DriverToggleHandbrake();
                break;
            case Control.Hazard:
                vehicle.DriverToggleHazard();
                break;
            case Control.CabinLights:
                vehicle.DriverCycleCabinLights();
                break;
            case Control.Wipers:
                cabin.Wipers = (byte)((cabin.Wipers + 1) % 3);
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Ambient:
                cabin.AmbientOff = !cabin.AmbientOff;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Temperature:
                cabin.Temperature = Step(cabin.Temperature, step, Vehicle.CabinSettings.TempMin, Vehicle.CabinSettings.TempMax, wrap);
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Fan:
                cabin.Fan = Step(cabin.Fan, step, 0, Vehicle.CabinSettings.FanMax, wrap);
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Recirculate:
                cabin.Recirculate = !cabin.Recirculate;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.WindowLeft:
                cabin.WindowLeft = !cabin.WindowLeft;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.WindowRight:
                cabin.WindowRight = !cabin.WindowRight;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.RadioPower:
                if (radio != null && radio.IsSpawned)
                    radio.TogglePowerServerRpc();
                break;
            case Control.RadioPrev:
            case Control.RadioNext:
                s.Kick = 1f;
                if (radio != null && radio.IsSpawned)
                    radio.StepChannelServerRpc(s.Control == Control.RadioNext ? 1 : -1);
                break;
            case Control.Volume:
                if (radio != null && radio.IsSpawned)
                    radio.SetVolumeServerRpc(Step(radio.Volume, step, 0, BusRadio.VolumeMax, wrap));
                break;
            case Control.EngineStart:
                s.Kick = 1f;
                vehicle.DriverToggleEngine();
                break;
            case Control.Lights:
                cabin.Lights = Step(cabin.Lights, step, 0, Vehicle.CabinSettings.LightsAuto, wrap);
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.FogFront:
                cabin.FogFront = !cabin.FogFront;
                vehicle.DriverSetCabin(cabin);
                if (cabin.FogFront && cabin.Lights == Vehicle.CabinSettings.LightsOff)
                    TripHud.Toast("Sis farları için far anahtarı en az PARK'ta olmalı.");
                break;
            case Control.FogRear:
                cabin.FogRear = !cabin.FogRear;
                vehicle.DriverSetCabin(cabin);
                if (cabin.FogRear && cabin.Lights == Vehicle.CabinSettings.LightsOff)
                    TripHud.Toast("Sis farları için far anahtarı en az PARK'ta olmalı.");
                break;
            case Control.Defrost:
                cabin.Defrost = !cabin.Defrost;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Washer:
                s.Kick = 1f;
                vehicle.DriverWash();
                break;
            case Control.Asr:
                cabin.AsrOff = !cabin.AsrOff;
                vehicle.DriverSetCabin(cabin);
                TripHud.Toast(cabin.AsrOff ? "ASR kapalı - tekerlekler patinaj yapabilir (karda kalkışta işe yarar)." : "ASR açık - patinaj önleniyor.");
                break;
            case Control.Esp:
                cabin.EspOff = !cabin.EspOff;
                vehicle.DriverSetCabin(cabin);
                TripHud.Toast(cabin.EspOff ? "ESP kapalı - kayan otobüsü kimse toparlamaz, dikkat!" : "ESP açık.");
                break;
            case Control.PassengerCall:
                s.Kick = 1f;
                TripHud.Toast(CallList());
                break;
            case Control.KeyStart:
                // OFF -> ON (a click) -> START (another: the engine, the key springing back to ON);
                // running, a click turns it OFF and the engine with it.
                if (vehicle.EngineSwitchedOn)
                {
                    vehicle.DriverToggleEngine();
                    keyOn = false;
                }
                else if (!keyOn)
                {
                    keyOn = true;
                    TripHud.Toast("Kontak açık - bir daha çevir: marş.");
                }
                else
                {
                    keyStartUntil = Time.time + 0.5f;
                    vehicle.DriverToggleEngine();
                }
                break;
            case Control.CruiseSet:
                s.Kick = 1f;
                vehicle.DriverToggleCruise();
                break;
            case Control.CruiseUp:
            case Control.CruiseDown:
                s.Kick = 1f;
                vehicle.DriverAdjustCruise(s.Control == Control.CruiseUp ? 5f : -5f);
                break;
            case Control.SignalUp:
                s.Kick = 1f;
                vehicle.DriverSetSignal(Vehicle.Signal.Right);
                break;
            case Control.SignalDown:
                s.Kick = 1f;
                vehicle.DriverSetSignal(Vehicle.Signal.Left);
                break;
            case Control.Flash:
                s.Kick = 1f;
                vehicle.DriverFlash();
                break;
            case Control.WiperMode:
                cabin.Wipers = (byte)Step(cabin.Wipers, step, 0, 2, wrap);
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Announce:
                announceUntil = Time.time + 3f;
                TripManager.Instance?.RequestCabinAnnouncement();
                break;
            case Control.SunVisor:
                cabin.Visor = !cabin.Visor;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.Limiter:
                cabin.Limiter = !cabin.Limiter;
                vehicle.DriverSetCabin(cabin);
                TripHud.Toast(cabin.Limiter ? $"Hız sınırlayıcı açık - {Vehicle.LimiterKmh:0} km/s üstüne çıkmaz." : "Hız sınırlayıcı kapalı.");
                break;
            case Control.Kneel:
                cabin.Kneel = !cabin.Kneel;
                vehicle.DriverSetCabin(cabin);
                TripHud.Toast(cabin.Kneel ? "Süspansiyon alçaltma açık - otobüs durunca 6 cm iner." : "Süspansiyon normal.");
                break;
            case Control.AirHorn:
                s.Kick = 1f;
                vehicle.DriverAirHorn();
                break;
            case Control.ReadingLights:
                cabin.ReadingLights = !cabin.ReadingLights;
                vehicle.DriverSetCabin(cabin);
                break;
            case Control.GearSelector:
                return; // dragged, not clicked
            default:
                s.Kick = 1f;
                TripHud.Toast("Yedek tuş - şimdilik bir şeye bağlı değil.");
                break;
        }
        if (clicker != null && clickClip != null)
        {
            clicker.transform.position = s.Root.position;
            clicker.pitch = s.Kind == Kind.Knob ? 1.35f : s.Kind == Kind.Lever ? 0.7f : 1f;
            clicker.PlayOneShot(clickClip, s.Kind == Kind.Lever ? 1f : 0.7f);
        }
    }

    // The gear lever dragged a notch (PlayerController): -1 forward toward R, +1 back toward D.
    // False when the gate stops it - the driver's told why reverse won't go in.
    public bool Shift(Switch s, int step)
    {
        if (s == null || vehicle == null || !vehicle.IsDrivenByLocalPlayer)
            return false;
        if (!vehicle.DriverSelectGear(step))
        {
            if (step < 0 && vehicle.Gear == 0 && !vehicle.StandingStill)
                TripHud.Toast("Geri vites için önce tam dur.");
            return false;
        }
        if (clicker != null && clickClip != null)
        {
            clicker.transform.position = s.Root.position;
            clicker.pitch = 0.55f;
            clicker.PlayOneShot(clickClip, 1f);
        }
        return true;
    }

    // How far the lever is being pushed toward the next notch while dragged (-1..1 of a notch
    // toward D), shown on it.
    public void Lean(Switch s, float lean)
    {
        if (s != null)
            s.Lean = Mathf.Clamp(lean, -1f, 1f);
    }

    private static string GearName(int gear) => gear < 0 ? "R (geri)" : gear == 0 ? "N (boş)" : "D (ileri)";

    private static int Step(int value, int step, int min, int max, bool wrap)
    {
        int next = value + step;
        if (wrap)
            return next > max ? min : next < min ? max : next;
        return Mathf.Clamp(next, min, max);
    }

    // What the aimed switch does now, for the prompt under the crosshair.
    public string PromptFor(Switch s)
    {
        if (s == null || vehicle == null)
            return null;
        Vehicle.CabinSettings cabin = vehicle.Cabin;
        switch (s.Control)
        {
            case Control.FrontDoor:
                return $"Sol tık - Ön kapıyı {(vehicle.FrontDoorOpen ? "kapat" : "aç")}";
            case Control.RearDoor:
                if (interior != null && !interior.HasRearDoor)
                    return "Arka kapı - bu otobüste yok";
                return $"Sol tık - Arka (yolcu) kapısını {(vehicle.RearDoorOpen ? "kapat" : "aç")}";
            case Control.Handbrake:
                return vehicle.Handbrake ? "Sol tık - El frenini indir" : "Sol tık - El frenini çek";
            case Control.Hazard:
                return vehicle.CurrentSignal == Vehicle.Signal.Hazard ? "Sol tık - Dörtlüleri söndür" : "Sol tık - Dörtlüleri yak";
            case Control.Wipers:
                return $"Sol tık - Silecek: {WiperName(cabin.Wipers)} → {WiperName((cabin.Wipers + 1) % 3)}";
            case Control.CabinLights:
                return $"Sol tık - Tavan ışıkları: {LightName(vehicle.CabinLights)} → {LightName((Vehicle.CabinLightMode)(((int)vehicle.CabinLights + 1) % 3))}";
            case Control.Ambient:
                return cabin.AmbientOff ? "Sol tık - Ambiyans ışığını aç (karanlıkta yanar)" : "Sol tık - Ambiyans ışığını kapat";
            case Control.Temperature:
                return $"Sol tık - Klima sıcaklığı {cabin.Temperature}°C (tekerlek de çevirir; kabin {CabinText()})";
            case Control.Fan:
                return $"Sol tık - Klima fanı {(cabin.Fan == 0 ? "kapalı" : cabin.Fan.ToString())} (tekerlek de çevirir; 0: klima kapalı)";
            case Control.Recirculate:
                return cabin.Recirculate ? "Sol tık - İç hava kapat (dışarıdan taze hava al)" : "Sol tık - İç hava (dışarıdan hava alma)";
            case Control.WindowLeft:
                return cabin.WindowLeft ? "Sol tık - Sol camı kaldır" : "Sol tık - Sol camı indir";
            case Control.WindowRight:
                return cabin.WindowRight ? "Sol tık - Sağ camı kaldır" : "Sol tık - Sağ camı indir";
            case Control.RadioPower:
                return radio == null ? "Radyo" : radio.Channel == 0 ? "Sol tık - Radyoyu aç" : $"Sol tık - Radyoyu kapat ({radio.ChannelName})";
            case Control.RadioPrev:
                return radio != null ? $"Sol tık - Önceki istasyon ({radio.ChannelName})" : "Radyo";
            case Control.RadioNext:
                return radio != null ? $"Sol tık - Sonraki istasyon ({radio.ChannelName})" : "Radyo";
            case Control.Volume:
                return radio != null ? $"Sol tık - Radyo sesi {radio.Volume}/{BusRadio.VolumeMax} (tekerlek de çevirir)" : "Radyo sesi";
            case Control.EngineStart:
                return vehicle.EngineSwitchedOn ? "Sol tık - Motoru durdur" : "Sol tık - Motoru çalıştır (marş)";
            case Control.Lights:
                return $"Sol tık - Farlar: {LightSwitchName(cabin.Lights)} → {LightSwitchName((cabin.Lights + 1) % 4)} (tekerlek de çevirir)";
            case Control.FogFront:
                return cabin.FogFront ? "Sol tık - Ön sis farlarını kapat" : "Sol tık - Ön sis farlarını yak";
            case Control.FogRear:
                return cabin.FogRear ? "Sol tık - Arka sis lambasını kapat" : "Sol tık - Arka sis lambasını yak";
            case Control.Defrost:
                return cabin.Defrost ? "Sol tık - Buğu çözücüyü kapat" : "Sol tık - Buğu çözücü (ön camın buğusunu alır)";
            case Control.Washer:
                return "Sol tık - Cam suyu fıskiyesi (silecekler de çalışır)";
            case Control.Asr:
                return cabin.AsrOff ? "Sol tık - ASR'yi aç (patinaj önleme)" : "Sol tık - ASR'yi kapat";
            case Control.Esp:
                return cabin.EspOff ? "Sol tık - ESP'yi aç (savrulma önleme)" : "Sol tık - ESP'yi kapat";
            case Control.PassengerCall:
                return calls > 0 ? $"Sol tık - Yolcu çağrısı: {calls} yolcu bir şey istiyor (kim?)" : "Yolcu çağrı lambası - çağrı yok";
            case Control.KeyStart:
                return vehicle.EngineSwitchedOn ? "Sol tık - Kontağı kapat (motor durur)"
                    : keyOn ? "Sol tık - Marş (anahtarı sonuna kadar çevir)" : "Sol tık - Kontağı aç (anahtarı çevir)";
            case Control.CruiseSet:
                return vehicle.CruiseSpeed > 0f ? $"Sol tık - Hız sabitleyiciyi kapat ({vehicle.CruiseSpeed * 3.6f:0} km/s)" : "Sol tık - Hız sabitleyici: bu hızı tut";
            case Control.CruiseUp:
                return vehicle.CruiseSpeed > 0f ? $"Sol tık - Sabit hızı artır (+5: {vehicle.CruiseSpeed * 3.6f + 5f:0} km/s)" : "Sol tık - Hız sabitleyici: bu hızı tut";
            case Control.CruiseDown:
                return vehicle.CruiseSpeed > 0f ? $"Sol tık - Sabit hızı azalt (-5: {vehicle.CruiseSpeed * 3.6f - 5f:0} km/s)" : "Sol tık - Hız sabitleyici: bu hızı tut";
            case Control.SignalUp:
                return vehicle.CurrentSignal == Vehicle.Signal.Right ? "Sol tık - Sağ sinyali kapat" : "Sol tık - Sağ sinyal";
            case Control.SignalDown:
                return vehicle.CurrentSignal == Vehicle.Signal.Left ? "Sol tık - Sol sinyali kapat" : "Sol tık - Sol sinyal";
            case Control.Flash:
                return "Sol tık - Selektör";
            case Control.WiperMode:
                return $"Sol tık - Silecek: {WiperName(cabin.Wipers)} → {WiperName((cabin.Wipers + 1) % 3)} (tekerlek de çevirir)";
            case Control.Announce:
                return "Sol tık - Mikrofon: yolculara anons (N de yapar)";
            case Control.SunVisor:
                return cabin.Visor ? "Sol tık - Güneşliği kaldır" : "Sol tık - Güneşliği indir (alçak güneşe karşı)";
            case Control.Limiter:
                return cabin.Limiter ? "Sol tık - Hız sınırlayıcıyı kapat" : $"Sol tık - Hız sınırlayıcı ({Vehicle.LimiterKmh:0} km/s)";
            case Control.Kneel:
                return cabin.Kneel ? "Sol tık - Süspansiyonu normale al" : "Sol tık - Süspansiyonu alçalt (durunca 6 cm iner)";
            case Control.AirHorn:
                return "Sol tık - Havalı korna";
            case Control.ReadingLights:
                return cabin.ReadingLights ? "Sol tık - Okuma lambalarını kapat" : "Sol tık - Okuma lambalarını yak";
            case Control.GearSelector:
                return $"Vites {GearName(vehicle.Gear)} - sol tık basılı sürükle: ileri R yönü, geri D yönü";
            default:
                return "Yedek tuş - bağlı değil";
        }
    }

    private string CabinText() => climate != null && !float.IsNaN(climate.CabinTemperature) ? $"{climate.CabinTemperature:0}°C" : "-";

    private static string LightSwitchName(int position) =>
        position == 0 ? "kapalı" : position == 1 ? "park" : position == 2 ? "kısa far" : "otomatik";

    // The passengers' call: every seated passenger wanting a drink or seeing to. A new one rings
    // the chime.
    private void CountCalls()
    {
        if (Time.time < nextCallCount || vehicle.IsCar)
            return;
        nextCallCount = Time.time + 0.5f;
        int count = 0;
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger != null && passenger.IsSeated && (passenger.WantedDrink != DrinkType.None || passenger.NeedsAttention))
                count++;
        }
        if (calls >= 0 && count > calls && chime != null && vehicle.IsOccupied)
        {
            chimeClip ??= BuildChime();
            chime.PlayOneShot(chimeClip, 0.5f);
        }
        calls = count;
    }

    // Who's calling, for the toast: "Koltuk 12 Ayşe Yılmaz: çay".
    private static string CallList()
    {
        var lines = new List<string>();
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger == null || !passenger.IsSeated)
                continue;
            string wants = passenger.NeedsAttention ? passenger.TroubleHint.ToLowerInvariant()
                : passenger.WantedDrink != DrinkType.None ? DrinkTypes.DisplayName(passenger.WantedDrink).ToLowerInvariant() : null;
            if (wants != null)
                lines.Add($"Koltuk {passenger.SeatIndex + 1} {passenger.PassengerName}: {wants}");
        }
        if (lines.Count == 0)
            return "Yolcu çağrısı yok.";
        string text = "Çağıran yolcular - " + string.Join("  |  ", lines.GetRange(0, Mathf.Min(4, lines.Count)));
        return lines.Count > 4 ? text + $"  (+{lines.Count - 4})" : text;
    }

    // The hostess call's ding-dong.
    private static AudioClip BuildChime()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(1.1f * rate);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float ding = t < 0.5f ? Mathf.Sin(2f * Mathf.PI * 988f * t) * Mathf.Exp(-t / 0.35f) : 0f;
            float t2 = t - 0.32f;
            float dong = t2 > 0f ? Mathf.Sin(2f * Mathf.PI * 784f * t2) * Mathf.Exp(-t2 / 0.45f) : 0f;
            samples[i] = (ding + dong) * 0.6f;
        }
        return ProceduralAudio.ToClip("CallChime", samples, 0.6f);
    }

    private static string WiperName(int mode) => mode == 0 ? "kapalı" : mode == 1 ? "otomatik" : "sürekli";
    private static string LightName(Vehicle.CabinLightMode mode) =>
        mode == Vehicle.CabinLightMode.Auto ? "otomatik" : mode == Vehicle.CabinLightMode.On ? "açık" : "kapalı";

    // --- Every peer: the switches follow the bus's state ---

    private void Update()
    {
        if (vehicle == null || switches.Count == 0)
            return;
        CountCalls(); // the call chime rings for whoever is near it
        if (!vehicle.CameraNear)
            return; // the switches' poses and lamps only for someone close enough to see them
        Vehicle.CabinSettings cabin = vehicle.Cabin;
        bool blink = Mathf.Repeat(Time.time, 0.8f) < 0.4f;
        float dt = Time.deltaTime;
        bool drivenHere = vehicle.IsDrivenByLocalPlayer;
        if (!drivenHere)
            keyOn = false; // the key goes back to OFF with the driver gone (the engine does too)
        WorldEnvironment.SetSunVisor(this, drivenHere && cabin.Visor);
        foreach (Switch s in switches)
        {
            float target;
            bool lit;
            string state;
            switch (s.Control)
            {
                case Control.FrontDoor:
                    lit = vehicle.FrontDoorOpen;
                    target = lit ? 1f : -1f;
                    state = lit ? "AÇIK" : "KAPALI";
                    break;
                case Control.RearDoor:
                    bool hasRear = interior == null || interior.HasRearDoor;
                    lit = hasRear && vehicle.RearDoorOpen;
                    target = lit ? 1f : -1f;
                    state = !hasRear ? "YOK" : lit ? "AÇIK" : "KAPALI";
                    break;
                case Control.Handbrake:
                    lit = vehicle.Handbrake;
                    target = lit ? 1f : 0f;
                    state = lit ? "ÇEKİLİ" : "İNİK";
                    break;
                case Control.Hazard:
                    bool hazard = vehicle.CurrentSignal == Vehicle.Signal.Hazard;
                    lit = hazard && blink;
                    target = hazard ? 1f : -1f;
                    state = hazard ? "AÇIK" : "KAPALI";
                    break;
                case Control.Wipers:
                    lit = cabin.Wipers != 0;
                    target = cabin.Wipers - 1f;
                    state = cabin.Wipers == 0 ? "KAPALI" : cabin.Wipers == 1 ? "OTO" : "AÇIK";
                    break;
                case Control.CabinLights:
                    Vehicle.CabinLightMode mode = vehicle.CabinLights;
                    lit = mode != Vehicle.CabinLightMode.Off;
                    target = mode == Vehicle.CabinLightMode.On ? 1f : mode == Vehicle.CabinLightMode.Auto ? 0f : -1f;
                    state = mode == Vehicle.CabinLightMode.On ? "AÇIK" : mode == Vehicle.CabinLightMode.Auto ? "OTO" : "KAPALI";
                    break;
                case Control.Ambient:
                    lit = !cabin.AmbientOff;
                    target = lit ? 1f : -1f;
                    state = lit ? "OTO" : "KAPALI";
                    break;
                case Control.Temperature:
                    lit = cabin.Fan > 0;
                    target = Mathf.InverseLerp(Vehicle.CabinSettings.TempMin, Vehicle.CabinSettings.TempMax, cabin.Temperature);
                    state = $"{cabin.Temperature}°C";
                    break;
                case Control.Fan:
                    lit = cabin.Fan > 0;
                    target = (float)cabin.Fan / Vehicle.CabinSettings.FanMax;
                    state = cabin.Fan == 0 ? "KAPALI" : cabin.Fan.ToString();
                    break;
                case Control.Recirculate:
                    lit = cabin.Recirculate;
                    target = lit ? 1f : 0f;
                    state = lit ? "İÇ" : "DIŞ";
                    break;
                case Control.WindowLeft:
                    lit = cabin.WindowLeft;
                    target = lit ? 1f : -1f;
                    state = lit ? "İNİK" : "KAPALI";
                    break;
                case Control.WindowRight:
                    lit = cabin.WindowRight;
                    target = lit ? 1f : -1f;
                    state = lit ? "İNİK" : "KAPALI";
                    break;
                case Control.RadioPrev:
                case Control.RadioNext:
                    lit = radio != null && radio.IsSpawned && radio.Channel != 0;
                    target = 0f;
                    state = ""; // its own screen shows the station
                    break;
                case Control.RadioPower:
                    lit = radio != null && radio.IsSpawned && radio.Channel != 0;
                    target = lit ? 1f : 0f;
                    state = "";
                    break;
                case Control.EngineStart:
                    lit = vehicle.EngineRunning;
                    target = 0f;
                    state = vehicle.EngineRunning ? "ÇALIŞIYOR" : "KAPALI";
                    break;
                case Control.Lights:
                    lit = cabin.Lights != Vehicle.CabinSettings.LightsOff;
                    target = cabin.Lights / 3f;
                    state = LightSwitchName(cabin.Lights).ToUpperInvariant();
                    break;
                case Control.FogFront:
                    lit = cabin.FogFront && cabin.Lights != Vehicle.CabinSettings.LightsOff;
                    target = cabin.FogFront ? 1f : -1f;
                    state = cabin.FogFront ? "AÇIK" : "KAPALI";
                    break;
                case Control.FogRear:
                    lit = cabin.FogRear && cabin.Lights != Vehicle.CabinSettings.LightsOff;
                    target = cabin.FogRear ? 1f : -1f;
                    state = cabin.FogRear ? "AÇIK" : "KAPALI";
                    break;
                case Control.Defrost:
                    lit = cabin.Defrost;
                    target = lit ? 1f : 0f;
                    state = lit ? "AÇIK" : "";
                    break;
                case Control.Washer:
                    lit = cabin.Washing;
                    target = 0f;
                    state = "";
                    break;
                case Control.Asr:
                    // Its lamp: lit while switched off, flashing while it steps in.
                    lit = cabin.AsrOff || (vehicle.AsrIntervening && blink);
                    target = cabin.AsrOff ? 1f : -1f;
                    state = cabin.AsrOff ? "KAPALI" : "AÇIK";
                    break;
                case Control.Esp:
                    lit = cabin.EspOff || (vehicle.EspIntervening && blink);
                    target = cabin.EspOff ? 1f : -1f;
                    state = cabin.EspOff ? "KAPALI" : "AÇIK";
                    break;
                case Control.PassengerCall:
                    lit = calls > 0;
                    target = 0f;
                    state = calls > 0 ? calls.ToString() : "";
                    break;
                case Control.Volume:
                    lit = radio != null && radio.IsSpawned && radio.Channel != 0;
                    int level = radio != null && radio.IsSpawned ? radio.Volume : 0;
                    target = (float)level / BusRadio.VolumeMax;
                    state = level.ToString();
                    break;
                case Control.KeyStart:
                {
                    bool on = vehicle.EngineSwitchedOn || (keyOn && drivenHere);
                    lit = vehicle.EngineSwitchedOn;
                    target = Time.time < keyStartUntil ? 1f : on ? 0.667f : 0f;
                    state = vehicle.EngineRunning ? "ÇALIŞIYOR" : on ? "KONTAK" : "KAPALI";
                    break;
                }
                case Control.CruiseSet:
                    lit = vehicle.CruiseSpeed > 0f;
                    target = 0f;
                    state = "";
                    break;
                case Control.CruiseUp:
                case Control.CruiseDown:
                    lit = false;
                    target = 0f;
                    state = "";
                    break;
                case Control.SignalUp:
                    lit = vehicle.CurrentSignal == Vehicle.Signal.Right && blink;
                    target = 0f;
                    state = "";
                    break;
                case Control.SignalDown:
                    lit = vehicle.CurrentSignal == Vehicle.Signal.Left && blink;
                    target = 0f;
                    state = "";
                    break;
                case Control.Flash:
                    lit = vehicle.Flashing;
                    target = 0f;
                    state = "";
                    break;
                case Control.WiperMode:
                    lit = cabin.Wipers != 0;
                    target = cabin.Wipers / 2f;
                    state = "";
                    break;
                case Control.Announce:
                    lit = Time.time < announceUntil || CabinVoice.Capturing;
                    target = Time.time < announceUntil ? 1f : 0f;
                    state = "";
                    break;
                case Control.SunVisor:
                    lit = false;
                    target = cabin.Visor ? 1f : 0f;
                    state = "";
                    break;
                case Control.Limiter:
                    lit = cabin.Limiter;
                    target = lit ? 1f : -1f;
                    state = lit ? $"{Vehicle.LimiterKmh:0}" : "KAPALI";
                    break;
                case Control.Kneel:
                    lit = cabin.Kneel;
                    target = lit ? 1f : -1f;
                    state = lit ? "ALÇAK" : "NORMAL";
                    break;
                case Control.AirHorn:
                    lit = vehicle.Horn;
                    target = -1f;
                    state = "";
                    break;
                case Control.ReadingLights:
                    lit = cabin.ReadingLights;
                    target = lit ? 1f : -1f;
                    state = lit ? "AÇIK" : "KAPALI";
                    break;
                case Control.GearSelector:
                {
                    // -1 R (forward), 0 N, +1 D (back); the lamp by the lever's place lit with
                    // the ignition on.
                    int gear = vehicle.Gear;
                    int place = gear < 0 ? 0 : gear == 0 ? 1 : 2;
                    target = place - 1f;
                    lit = false;
                    state = "";
                    for (int k = 0; s.GearLamps != null && k < s.GearLamps.Length; k++)
                    {
                        if (s.GearLamps[k] != null)
                            s.GearLamps[k].sharedMaterial.SetColor("_EmissionColor", GearLampColors[k] * (k == place && vehicle.EngineSwitchedOn ? 3f : 0.04f));
                    }
                    break;
                }
                default:
                    lit = false;
                    target = s.Kind == Kind.Rocker ? -1f : 0f;
                    state = "";
                    break;
            }

            s.Pose = Mathf.MoveTowards(s.Pose, target, dt * (s.Kind == Kind.Knob ? 4f : 10f));
            s.Kick = Mathf.MoveTowards(s.Kick, 0f, dt * 6f);
            PoseSwitch(s);
            if (s.Lamp != null)
                s.Lamp.sharedMaterial.SetColor("_EmissionColor", s.LampColor * (lit ? 3f : 0.04f));
            if (s.State != null && s.ShownState != state)
            {
                s.ShownState = state;
                s.State.text = state;
                s.State.color = lit ? StateOn : StateOff;
            }
        }

        if (display != null)
        {
            string text = $"KABİN {CabinText()}   AYAR {cabin.Temperature}°C   FAN {(cabin.Fan == 0 ? "-" : cabin.Fan.ToString())}{(cabin.Recirculate ? "   İÇ HAVA" : "")}";
            if (!vehicle.EngineRunning)
                text = "KLİMA - MOTOR KAPALI";
            if (text != shownDisplay)
            {
                shownDisplay = text;
                display.text = text;
            }
        }
    }

    // Posed in the panel's frame: 'Facing' is which way its local Z points at the driver (read off
    // each model), so the same motion reads the same however it was exported.
    private static void PoseSwitch(Switch s)
    {
        if (s.Moving == null)
            return;
        float away = -s.Facing; // local Z away from the driver
        switch (s.Kind)
        {
            case Kind.Rocker:
                // On: the top pressed in, away from the driver; the spares rock back a moment.
                float rock = 11f * Mathf.Clamp(s.Pose + s.Kick * 2f, -1f, 1f);
                s.Moving.localRotation = s.MovingRestRotation * Quaternion.Euler(away * rock, 0f, 0f);
                break;
            case Kind.Button:
                // In along its own way (away from the driver on a panel; into a stalk, down into
                // a paddle; the handset lifts).
                s.Moving.localPosition = s.MovingRest + s.PressAxis * (s.PressDepth * Mathf.Max(s.Pose, s.Kick));
                break;
            case Kind.Knob:
            {
                // 270° of travel: lower left (min) round over the top to lower right (max), seen
                // from the driver; a stalk's wiper collar turns 90° about the stalk.
                float angle = s.Control == Control.WiperMode ? Mathf.Lerp(0f, 90f, s.Pose) : Mathf.Lerp(-135f, 135f, s.Pose);
                s.Moving.localRotation = s.MovingRestRotation * Quaternion.AngleAxis(s.Facing * angle, s.KnobAxis);
                break;
            }
            case Kind.Lever:
                if (s.Control == Control.SunVisor)
                {
                    // Stowed along the ceiling; down, it swings about its hinge (X) in front of the glass.
                    s.Moving.localRotation = s.MovingRestRotation * Quaternion.Euler(-105f * s.Pose, 0f, 0f);
                    break;
                }
                // Released it leans away; pulled, back toward the driver.
                s.Moving.localRotation = s.MovingRestRotation * Quaternion.Euler(s.Facing * Mathf.Lerp(-25f, 40f, s.Pose), 0f, 0f);
                break;
            case Kind.Key:
                // Turned clockwise (as the driver sees it) about the lock: 60° to ON, 90° to START.
                s.Moving.localRotation = s.MovingRestRotation * Quaternion.Euler(0f, 0f, -s.Facing * 90f * s.Pose);
                break;
            case Kind.Shifter:
            {
                // R leaning forward, N upright, D back - and a little further while it's pushed
                // toward the next notch.
                float forward = -ShifterTilt * Mathf.Clamp(s.Pose + s.Lean * 0.35f, -1.35f, 1.35f);
                s.Moving.localRotation = Quaternion.AngleAxis(s.ShiftSign * forward, s.ShiftAxis) * s.MovingRestRotation;
                break;
            }
        }
    }

    // --- Building ---

    private void Build()
    {
        if (vehicle == null || switches.Count > 0)
            return;
        clickClip ??= BuildClick();
        Vector3 eye = vehicle.DriverEyePosition;
        if (vehicle.IsCar)
        {
            BuildCarConsole(eye);
            return;
        }
        DashModels models = DashModels.Get();
        if (models == null)
        {
            Debug.LogWarning("[DashPanel] Resources/DashModels yok - panel modelleri bağlanmamış (Muavin > Dash Panel Modellerini Bağla).");
            return;
        }

        // Right console: doors, hazards, wipers, fog lamps, ceiling and ambient lights.
        Transform main = BuildPanel(models.rightPanel, "DashPanel_Right", eye, rightPanelOffset, RightSpecs);
        // Under it the climate (temperature, fan, recirculation, demister, washer) and the radio.
        Transform unit = BuildPanel(models.centerPanel, "DashPanel_Center", eye, centerPanelOffset, CenterSpecs);
        if (unit != null)
            AttachRadio(unit);
        // Left, by the side window toward the door: the handbrake, the windows, ASR / ESP.
        BuildPanel(models.leftPanel, "DashPanel_Left", eye, leftPanelOffset, LeftSpecs);
        // Left of the wheel: the start button, the light switch, the call lamp - on the old
        // buses a turn-key ignition in the button's place.
        bool oldBus = System.Array.IndexOf(OldBodies, vehicle.BodyModel) >= 0;
        if (oldBus && models.drivePanelOld != null)
            BuildPanel(models.drivePanelOld, "DashPanel_Drive", eye, drivePanelOffset, DriveOldSpecs);
        else
            BuildPanel(models.drivePanel, "DashPanel_Drive", eye, drivePanelOffset, DriveSpecs);
        // Over the right console: the limiter, kneeling, the air horn, the reading lamps.
        if (main != null && models.extraPanel != null)
        {
            Bounds mainBounds = RendererBounds(main);
            BuildPanelAt(models.extraPanel, "DashPanel_Extra", eye, main.position + transform.up * (mainBounds.extents.y + 0.07f), ExtraSpecs);
        }
        BuildStalks(eye, models);
        BuildHandset(models);
        BuildVisor(eye, models);
        BuildGearSelector(eye, models);
        BuildOutlinesAndSound(main != null ? main : transform, eye);
    }

    // The stalks either side of the steering column, just behind the wheel's rim: the cruise
    // stalk on the right (its length along the bus's right), the indicator stalk on the left
    // (its flash pad on the side toward the driver). The column runs along the wheel's own up.
    private void BuildStalks(Vector3 eye, DashModels models)
    {
        Transform wheel = vehicle.SteeringWheelTransform;
        if (wheel == null)
            return;
        Vector3 column = wheel.up * -Mathf.Sign(Vector3.Dot(wheel.up, eye - wheel.position));
        Vector3 right = transform.forward; // the bus's right (door) side
        Vector3 up = transform.up;
        Vector3 root = wheel.position + column * 0.11f - up * 0.015f;
        if (models.cruiseStalk != null)
            BuildProp(models.cruiseStalk, "CruiseStalk", root + right * 0.085f, Quaternion.LookRotation(-transform.right, up), CruiseStalkSpecs);
        if (models.indicatorStalk != null)
            BuildProp(models.indicatorStalk, "IndicatorStalk", root - right * 0.085f, Quaternion.LookRotation(transform.right, up), IndicatorStalkSpecs);
    }

    // The announcement microphone on its cradle, on the console's top right of the wheel (the
    // DashConsole anchor the scene setup leaves there, turned to the driver).
    private void BuildHandset(DashModels models)
    {
        Transform anchor = FindDeep(transform, "DashConsole");
        if (anchor == null || models.paHandset == null)
            return;
        BuildProp(models.paHandset, "PaHandset", anchor.position, anchor.rotation, HandsetSpecs);
    }

    // The sun visor's hinge up under the windscreen's top, ahead of the driver's eyes; stowed it
    // lies along the ceiling toward the glass, down it hangs in front of the view.
    private void BuildVisor(Vector3 eye, DashModels models)
    {
        if (models.sunVisor == null)
            return;
        Vector3 hinge = eye - transform.right * 0.5f + transform.up * 0.62f;
        BuildProp(models.sunVisor, "SunVisor", hinge, Quaternion.LookRotation(transform.right, transform.up), VisorSpecs);
    }

    // The D/N/R lever on its gate right of the seat: turned so its R end (the gate's R lamp, from
    // the D one) points to the front, the lever tilting about the gate's crosswise line - its
    // top forward toward R.
    private void BuildGearSelector(Vector3 eye, DashModels models)
    {
        if (models.gearSelector == null)
            return;
        Vector3 front = -transform.right, up = transform.up;
        Vector3 foot = eye + front * gearSelectorOffset.x + up * gearSelectorOffset.y + transform.forward * gearSelectorOffset.z;
        Transform prop = BuildProp(models.gearSelector, "GearSelector", foot, Quaternion.LookRotation(front, up), GearSelectorSpecs);
        Transform lampR = FindDeep(prop, GearLampNames[0]), lampD = FindDeep(prop, GearLampNames[2]);
        if (lampR != null && lampD != null)
        {
            Vector3 run = Vector3.ProjectOnPlane(RendererBounds(lampR).center - RendererBounds(lampD).center, up);
            if (run.sqrMagnitude > 1e-6f)
                prop.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(run, front, up), up) * prop.rotation;
        }
        BuildPedestal(prop, foot, up);
        Switch lever = switches.Find(x => x.Control == Control.GearSelector);
        if (lever == null)
            return;
        Transform parent = lever.Moving.parent;
        lever.ShiftAxis = parent.InverseTransformDirection(Vector3.Cross(up, front)).normalized;
        Vector3 tipped = Quaternion.AngleAxis(20f, lever.ShiftAxis) * parent.InverseTransformDirection(up);
        lever.ShiftSign = Vector3.Dot(tipped, parent.InverseTransformDirection(front)) > 0f ? 1f : -1f;
        lever.GearLamps = new Renderer[GearLampNames.Length];
        for (int k = 0; k < GearLampNames.Length; k++)
        {
            Transform lamp = FindDeep(prop, GearLampNames[k]);
            if (lamp != null && lamp.TryGetComponent(out Renderer renderer))
            {
                renderer.sharedMaterial = LampMaterial(GearLampColors[k]);
                lever.GearLamps[k] = renderer;
            }
        }
    }

    // The pod is a small block made to stand on something: the column it stands on, down to the
    // bus's floor under it, in the pod's own plastic and a little narrower than it.
    private void BuildPedestal(Transform pod, Vector3 foot, Vector3 up)
    {
        float drop = float.MaxValue;
        foreach (RaycastHit hit in Physics.RaycastAll(foot + up * 0.01f, -up, 1.6f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.transform.IsChildOf(transform) && hit.distance < drop)
                drop = hit.distance;
        }
        drop -= 0.01f;
        if (drop == float.MaxValue || drop < 0.02f)
            return;
        Transform body = FindDeep(pod, "GearSelector_Base");
        GameObject column = RuntimeMaterials.Primitive(PrimitiveType.Cube);
        column.name = "GearSelector_Pedestal";
        Destroy(column.GetComponent<Collider>());
        column.transform.SetParent(pod, false);
        column.transform.SetPositionAndRotation(foot - up * (drop * 0.5f - 0.005f), pod.rotation);
        column.transform.localScale = new Vector3(0.1f, drop + 0.01f, 0.17f);
        if (body != null && body.TryGetComponent(out Renderer bodyRenderer) && bodyRenderer.sharedMaterial != null)
            column.GetComponent<Renderer>().sharedMaterial = bodyRenderer.sharedMaterial;
    }

    // A prop set where it's told (no face to find): its switches, bare.
    private Transform BuildProp(GameObject model, string name, Vector3 position, Quaternion rotation, Spec[] specs)
    {
        GameObject instance = Instantiate(model, transform);
        instance.name = name;
        Transform prop = instance.transform;
        foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
            Destroy(collider);
        Vector3 lossy = transform.lossyScale;
        prop.localScale = new Vector3(1f / Mathf.Max(0.0001f, lossy.x), 1f / Mathf.Max(0.0001f, lossy.y), 1f / Mathf.Max(0.0001f, lossy.z));
        prop.SetPositionAndRotation(position, rotation);
        foreach (Spec spec in specs)
            ModelSwitch(prop, spec, 1f, 0f);
        return prop;
    }

    private void BuildOutlinesAndSound(Transform clickFrom, Vector3 eye)
    {
        foreach (Switch s in switches)
        {
            s.Outline = new List<GameObject>();
            foreach (GameObject part in s.OutlineOf ?? new[] { s.Root.gameObject })
            {
                if (part != null)
                    s.Outline.AddRange(OutlineHighlight.Build(part, OutlineHighlight.AimColor, outlineWidth));
            }
        }

        GameObject sound = new GameObject("SwitchClick");
        sound.transform.SetParent(clickFrom, false);
        clicker = sound.AddComponent<AudioSource>();
        clicker.playOnAwake = false;
        clicker.spatialBlend = 1f;
        clicker.minDistance = 0.6f;
        clicker.maxDistance = 8f;
        clicker.dopplerLevel = 0f;

        // The call chime, through the cabin.
        GameObject bell = new GameObject("CallChime");
        bell.transform.SetParent(transform, false);
        bell.transform.position = eye;
        chime = bell.AddComponent<AudioSource>();
        chime.playOnAwake = false;
        chime.spatialBlend = 0.4f;
        chime.minDistance = 4f;
        chime.maxDistance = 30f;
        chime.dopplerLevel = 0f;
    }

    // A car: its console at the model's Point_Console marker (or low, right of the driver).
    private void BuildCarConsole(Vector3 eye)
    {
        Transform mount = FindDeep(transform, "Point_Console");
        Vector3 position = mount != null ? mount.position : eye - transform.right * 0.45f - transform.up * 0.42f + transform.forward * 0.3f;
        Transform console = BuildPanelAt(ClusterModels.ConsoleFor(vehicle.BodyModel), "CarConsole", eye, position, CarSpecs);
        BuildOutlinesAndSound(console != null ? console : transform, eye);
    }

    // One panel: its model, with the switches found in it.
    private Transform BuildPanel(GameObject model, string name, Vector3 eye, Vector3 offset, Spec[] specs)
    {
        Vector3 position = eye + -transform.right * offset.x + transform.up * offset.y + transform.forward * offset.z;
        return BuildPanelAt(model, name, eye, position, specs);
    }

    private Transform BuildPanelAt(GameObject model, string name, Vector3 eye, Vector3 position, Spec[] specs)
    {
        if (model == null)
        {
            Debug.LogWarning($"[DashPanel] {name} modeli yok.");
            return null;
        }
        Transform panel = ModelPanel(model, name, eye, position, out float facing, out float faceZ);
        foreach (Spec spec in specs)
            ModelSwitch(panel, spec, facing, faceZ);
        Transform lcd = specs == CenterSpecs ? FindDeep(panel, "Screen") : null;
        if (lcd != null)
        {
            Vector3 at = panel.InverseTransformPoint(RendererBounds(lcd).center);
            display = Text(panel, "", new Vector2(at.x, at.y), 0.0065f, new Color(0.45f, 1f, 0.6f), facing, faceZ + facing * 0.001f);
        }
        return panel;
    }

    // The model, in world meters (the bus is scaled), its switch face turned to the driver's eye.
    // Which side of it is the face is read off the model: the switches stand proud of it.
    private Transform ModelPanel(GameObject model, string name, Vector3 eye, Vector3 position, out float facing, out float faceZ)
    {
        GameObject instance = Instantiate(model, transform);
        instance.name = name;
        Transform panel = instance.transform;
        foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
            Destroy(collider);
        Vector3 lossy = transform.lossyScale;
        panel.localScale = new Vector3(1f / Mathf.Max(0.0001f, lossy.x), 1f / Mathf.Max(0.0001f, lossy.y), 1f / Mathf.Max(0.0001f, lossy.z));

        // Measured unrotated at the origin: world boxes are then the panel's own.
        panel.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        Bounds housing = new Bounds(Vector3.zero, Vector3.zero);
        Bounds parts = new Bounds(Vector3.zero, Vector3.zero);
        bool anyHousing = false, anyPart = false;
        foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            string part = renderer.name;
            bool moving = part.StartsWith("Rocker_") || part.StartsWith("Button_") || part.StartsWith("Knob_") || part.StartsWith("Lever_");
            if (moving)
            {
                if (anyPart) parts.Encapsulate(renderer.bounds); else parts = renderer.bounds;
                anyPart = true;
            }
            else if (part.StartsWith("DashPanel") || part.StartsWith("Console_"))
            {
                if (anyHousing) housing.Encapsulate(renderer.bounds); else housing = renderer.bounds;
                anyHousing = true;
            }
        }
        facing = !anyPart || !anyHousing || parts.center.z >= housing.center.z ? 1f : -1f;
        faceZ = anyHousing ? (facing > 0f ? housing.max.z : housing.min.z) : 0f;

        // Local Z 'facing' points at the eye.
        Vector3 toEye = (eye - position).normalized;
        panel.SetPositionAndRotation(position, Quaternion.LookRotation(facing * toEye, transform.up));
        return panel;
    }

    private void ModelSwitch(Transform panel, Spec spec, float facing, float faceZ)
    {
        string prefix = spec.Kind == Kind.Rocker ? "Rocker" : spec.Kind == Kind.Button ? "Button" : spec.Kind == Kind.Knob ? "Knob"
            : spec.Kind == Kind.Key ? "Key" : spec.Kind == Kind.Shifter ? "Shifter" : "Lever";
        string node = spec.Node;
        Transform moving = FindDeep(panel, $"{prefix}_{node}");
        if (moving == null)
        {
            Debug.LogWarning($"[DashPanel] {panel.name}: '{prefix}_{spec.Node}' modelde yok.");
            return;
        }
        Transform fixedPart = FindDeep(panel, $"Bezel_{node}") ?? FindDeep(panel, $"Gate_{node}");
        Transform lamp = FindDeep(panel, $"Lamp_{node}") ?? FindDeep(panel, $"Pointer_{node}");

        Vector3 middle = RendererBounds(fixedPart != null ? fixedPart : moving).center;
        Transform aim = new GameObject($"{spec.Control}_{spec.Node}").transform;
        aim.SetParent(panel, false);
        aim.position = middle;
        Vector3 at = panel.InverseTransformPoint(middle);
        Metrics(spec.Kind, out float above, out float below, out float radius);
        float capHeight = 0.0072f;
        bool carConsole = vehicle.IsCar;
        if (carConsole && spec.Kind == Kind.Knob)
        {
            above = below = 0.027f;
            radius = 0.019f;
        }
        else if (spec.Node.StartsWith("Radio") || spec.Node.StartsWith("DriveSpare") || carConsole)
        {
            // The head unit's buttons (and the drive pod's spare) are small and close together.
            above = below = 0.0165f;
            radius = 0.011f;
            capHeight = 0.0052f;
        }
        else if (spec.Control == Control.Volume)
        {
            above = below = 0.027f;
            radius = 0.019f;
        }
        if (spec.Bare)
        {
            // A stalk's paddles and tips, the wiper collar, the handset, the visor: aimed at by
            // their own size, nothing printed around them.
            radius = spec.Control == Control.SunVisor ? 0.12f : spec.Control == Control.Announce ? 0.05f
                : spec.Control == Control.GearSelector ? 0.06f
                : spec.Control == Control.WiperMode ? 0.014f : 0.012f;
        }
        else
            Text(panel, spec.Label, new Vector2(at.x, at.y + above), capHeight, Color.white, facing, faceZ);

        var s = new Switch
        {
            Control = spec.Control,
            Kind = spec.Kind,
            Root = aim,
            Moving = moving,
            MovingRest = moving.localPosition,
            MovingRestRotation = moving.localRotation,
            Facing = facing,
            Radius = radius,
            State = spec.Bare ? null : Text(panel, "", new Vector2(at.x, at.y - below), 0.0058f, StateOff, facing, faceZ),
            OutlineOf = fixedPart != null ? new[] { fixedPart.gameObject, moving.gameObject } : new[] { moving.gameObject },
            PressAxis = new Vector3(0f, 0f, -facing),
        };
        switch (spec.Control)
        {
            case Control.CruiseSet:
                s.PressAxis = Vector3.left; // the tip, into the stalk
                break;
            case Control.Washer when spec.Bare:
                s.PressAxis = Vector3.left;
                break;
            case Control.CruiseUp:
            case Control.SignalUp:
                s.PressAxis = Vector3.down; // the top paddle, down into the stalk
                break;
            case Control.CruiseDown:
            case Control.SignalDown:
                s.PressAxis = Vector3.up;
                break;
            case Control.Flash:
                s.PressAxis = Vector3.back; // the pad on the driver's side, pushed in
                break;
            case Control.Announce:
                s.PressAxis = Vector3.up; // the handset lifted off its cradle
                s.PressDepth = 0.03f;
                break;
            case Control.WiperMode:
                s.KnobAxis = Vector3.right; // the collar turns about the stalk
                break;
        }
        if (lamp != null && lamp.TryGetComponent(out Renderer lampRenderer))
        {
            lampRenderer.sharedMaterial = LampMaterial(spec.Lamp);
            s.Lamp = lampRenderer;
            s.LampColor = spec.Lamp;
        }
        switches.Add(s);
    }

    // The radio in the unit: the scene's radio box (RadioUnit: the speaker, E on foot) moved behind
    // the unit's screen and hidden, the station's name shown on the screen.
    private void AttachRadio(Transform unit)
    {
        Transform screenPart = FindDeep(unit, "Radio_Screen");
        Transform box = FindDeep(transform, "RadioUnit");
        if (screenPart == null)
            return;
        Bounds glass = RendererBounds(screenPart);
        Vector3 toDriver = unit.forward * Mathf.Sign(Vector3.Dot(unit.forward, vehicle.DriverEyePosition - unit.position));
        if (box != null)
        {
            box.SetPositionAndRotation(glass.center - toDriver * 0.03f, Quaternion.LookRotation(toDriver, unit.up));
            foreach (Renderer renderer in box.GetComponentsInChildren<Renderer>(true))
                renderer.enabled = false;
        }
        if (radio == null)
            return;
        Transform holder = new GameObject("RadioScreenText").transform;
        holder.SetParent(unit, false);
        holder.position = glass.center + toDriver * 0.0015f;
        // Text reads from its -Z side: that side to the driver.
        holder.rotation = Quaternion.LookRotation(-toDriver, unit.up);
        TextMesh text = holder.gameObject.AddComponent<TextMesh>();
        text.font = UiTheme.Font;
        text.fontSize = 64;
        text.characterSize = 0.0055f / 4.8f;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = new Color(0.45f, 0.8f, 1f);
        MeshRenderer drawn = holder.GetComponent<MeshRenderer>();
        drawn.sharedMaterial = UiTheme.Text3DMaterial;
        drawn.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        radio.SetDisplay(text);
    }

    private static void Metrics(Kind kind, out float above, out float below, out float radius)
    {
        switch (kind)
        {
            case Kind.Button: above = 0.026f; below = 0.026f; radius = 0.016f; break;
            case Kind.Knob: above = 0.040f; below = 0.042f; radius = 0.026f; break;
            case Kind.Lever: above = 0.062f; below = 0.066f; radius = 0.04f; break;
            case Kind.Key: above = 0.040f; below = 0.042f; radius = 0.024f; break;
            default: above = 0.032f; below = 0.031f; radius = 0.022f; break;
        }
    }

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform part in root.GetComponentsInChildren<Transform>(true))
        {
            if (part.name == name)
                return part;
        }
        return null;
    }

    private static Bounds RendererBounds(Transform root)
    {
        Bounds bounds = new Bounds(root.position, Vector3.zero);
        bool any = false;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer is MeshRenderer && renderer.GetComponent<TextMesh>() != null)
                continue;
            if (any) bounds.Encapsulate(renderer.bounds); else bounds = renderer.bounds;
            any = true;
        }
        return bounds;
    }

    // Its own glowing material (lit and unlit set every frame in Update).
    private static Material LampMaterial(Color color)
    {
        Material glow = new Material(RuntimeMaterials.LitEmission);
        glow.SetColor("_BaseColor", color * 0.35f);
        glow.EnableKeyword("_EMISSION");
        glow.SetColor("_EmissionColor", color * 0.04f);
        return glow;
    }

    // Printed on the panel's face (at faceZ, a hair toward the driver - 'facing' is the panel's
    // local Z toward them): the switch's name over it, its setting under it.
    private static TextMesh Text(Transform panel, string text, Vector2 at, float capHeight, Color color, float facing, float faceZ)
    {
        GameObject label = new GameObject("Print");
        label.transform.SetParent(panel, false);
        label.transform.localPosition = new Vector3(at.x, at.y, faceZ + facing * 0.0018f);
        // Text reads from its -Z side: turned round when the driver is on the panel's +Z side.
        label.transform.localRotation = facing > 0f ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
        TextMesh mesh = label.AddComponent<TextMesh>();
        mesh.font = UiTheme.Font;
        mesh.fontSize = 64;
        mesh.characterSize = capHeight / 4.8f;
        mesh.anchor = TextAnchor.MiddleCenter;
        mesh.alignment = TextAlignment.Center;
        mesh.fontStyle = FontStyle.Bold;
        mesh.color = color;
        mesh.text = text;
        MeshRenderer renderer = label.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = UiTheme.Text3DMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return mesh;
    }

    // A switch's click: a sharp tick and the snap of the spring behind it.
    private static AudioClip BuildClick()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(0.06f * rate);
        float[] samples = new float[length];
        System.Random random = new System.Random(4711);
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float noise = (float)(random.NextDouble() * 2.0 - 1.0);
            float tick = noise * Mathf.Exp(-t / 0.0025f);
            float snap = Mathf.Sin(2f * Mathf.PI * 2900f * t) * Mathf.Exp(-t / 0.006f) * 0.6f;
            float body = Mathf.Sin(2f * Mathf.PI * 650f * t) * Mathf.Exp(-t / 0.012f) * 0.35f;
            samples[i] = tick + snap + body;
        }
        return ProceduralAudio.ToClip("SwitchClick", samples, 0.7f);
    }
}

using UnityEngine;

// Everything an instrument cluster can show (InstrumentCluster), worked out on every peer from
// the bus's synced state: what's synced already (speed, rpm, boost, gear, the tank, the switches)
// and what's simulated here from it - the coolant warming up and cooling down, the oil pressure
// with the revs, the two brake air circuits filled by the compressor and drawn down by braking
// and the doors, the battery voltage, the AdBlue, the odometer and trip, the consumption and
// range; on the electric bus the motor's power (negative: regenerating) and the battery's
// temperature. Display only - none of it changes how the bus drives.
[RequireComponent(typeof(Vehicle))]
public class BusTelemetry : MonoBehaviour
{
    public const float AirMax = 10f, AirWarn = 5.5f;

    // Each body's odometer when the career starts with it: the old ones have done a lot.
    private static readonly (string model, float km)[] StartKm =
    {
        ("Bus_MidiOld", 1284573f), ("Bus_Retro80", 2105880f), ("Bus_CoachOld", 1642310f),
        ("Bus_Midi", 184220f), ("Bus_Coach", 96450f), ("Bus_Electric", 21870f),
        ("Bus_Big", 54300f), ("Bus_SuperLux", 12640f), ("Bus_Flagship", 3180f),
        ("Car_Hatch", 18420f), ("Car_Coupe", 6240f), ("Car_Rally", 1150f),
    };

    private Vehicle vehicle;
    private BusFuel fuel;
    private BusEngine engine;
    private BusClimate climate;
    private BusExteriorLights lights;
    private float lastBrake;
    private bool lastDoors;
    private bool lastHandbrake;
    private float compressorSpeed;
    private float fuelBefore = -1f;
    private float averageSamples;
    private int passengers;
    private float nextCount;

    public float SpeedKmh { get; private set; }
    public float Rpm { get; private set; }
    public float BoostBar { get; private set; }
    public float FuelShare { get; private set; }
    public float CoolantC { get; private set; } = float.NaN;
    public float OilBar { get; private set; }
    public float AirFront { get; private set; } = 6.5f; // bar, circuit 1
    public float AirRear { get; private set; } = 6.2f;  // bar, circuit 2
    public float Volts { get; private set; } = 24.6f;
    public float AdBlue { get; private set; } = 0.86f;  // tank share
    public float OdometerKm { get; private set; }
    public float TripKm { get; private set; }
    public float LitersPer100 { get; private set; }     // now (kWh on the electric bus)
    public float AveragePer100 { get; private set; } = 30f;
    public float RangeKm { get; private set; }
    public float PowerShare { get; private set; }       // electric: -1 full regeneration .. 1 full power
    public float BatteryC { get; private set; } = 22f;  // electric battery
    public int Passengers => passengers;
    public float OutsideC => climate != null && !float.IsNaN(climate.OutsideTemperature) ? climate.OutsideTemperature : 18f;
    public float CabinC => climate != null && !float.IsNaN(climate.CabinTemperature) ? climate.CabinTemperature : 21f;
    public bool Electric => fuel != null && fuel.Electric;
    public bool Charging => fuel != null && fuel.Electric && fuel.Filling;
    public bool HeadlampsOn => lights != null && lights.HeadlampsOn;
    public string GearText => !vehicle.EngineRunning ? "-" : vehicle.Gear == -1 ? "R" : vehicle.Gear == 0 ? "N" : $"{vehicle.GearModeLabel}{vehicle.Gear}";
    public string Clock => WorldEnvironment.Instance != null ? WorldEnvironment.Instance.ClockText : "--:--";
    public float ClockHours => WorldEnvironment.Instance != null ? WorldEnvironment.Instance.Hour : 12f;

    // Warnings worth a lamp.
    public bool LowFuel => FuelShare < 0.12f;
    public bool LowAir => !vehicle.IsCar && vehicle.EngineRunning && Mathf.Min(AirFront, AirRear) < AirWarn; // a car's brakes are hydraulic
    public bool Overheating => CoolantC > 104f;
    public bool EngineFault => engine != null && engine.CurrentFault != BusEngine.Fault.None;
    public bool LowOil => vehicle.IsOccupied && OilBar < 0.8f;
    public bool NotCharging => vehicle.IsOccupied && !vehicle.EngineRunning; // the alternator's lamp, ignition on

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        fuel = GetComponent<BusFuel>();
        engine = GetComponent<BusEngine>();
        climate = GetComponent<BusClimate>();
        lights = GetComponent<BusExteriorLights>();
        foreach ((string model, float km) in StartKm)
        {
            if (model == vehicle.BodyModel)
                OdometerKm = km;
        }
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        bool running = vehicle.EngineRunning;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        SpeedKmh = speed * 3.6f;
        Rpm = running ? vehicle.EngineRpm : 0f;
        BoostBar = running ? vehicle.TurboBoostBar : 0f;
        FuelShare = fuel != null ? fuel.Share : 1f;

        // Distance.
        float km = speed * dt / 1000f;
        OdometerKm += km;
        TripKm += km;

        // Coolant: from the outside air up to ~88 °C once warm (faster under load), a worn
        // engine a little hotter; cools off slowly with the engine off.
        if (float.IsNaN(CoolantC))
            CoolantC = OutsideC + 10f;
        float load = Mathf.Clamp01(vehicle.Accelerator);
        float health = engine != null ? engine.Health : 1f;
        float hot = 88f + 6f * load + 10f * (1f - health);
        CoolantC = running
            ? Mathf.MoveTowards(CoolantC, hot, dt * (0.25f + 0.6f * load + Rpm / 3000f * 0.4f))
            : Mathf.MoveTowards(CoolantC, OutsideC, dt * 0.05f);

        // Oil pressure: with the revs, thinner when hot, low on a sick engine.
        float oilTarget = running ? Mathf.Lerp(1.6f, 5.2f, Mathf.InverseLerp(600f, 2000f, Rpm)) * Mathf.Lerp(1.15f, 0.9f, Mathf.InverseLerp(40f, 95f, CoolantC))
                                    * (engine != null && engine.CurrentFault == BusEngine.Fault.LowPower ? 0.7f : 1f) : 0f;
        OilBar = Mathf.MoveTowards(OilBar, oilTarget, dt * 4f);

        // Air: the compressor (engine on) fills both circuits to 10 bar, cutting in again below
        // 8.5; each brake application, the handbrake and the doors take a bite out of them.
        UpdateAir(running, dt);

        // Battery: charging at 27.8 V running, ~24.6 resting, a dip while starting.
        Volts = Mathf.MoveTowards(Volts, running ? 27.8f : vehicle.IsOccupied ? 24.3f : 24.6f, dt * 2f);

        // AdBlue: a little for every litre burnt (none on the electric bus); topped up with the tank.
        if (fuel != null && !Electric)
        {
            if (fuelBefore >= 0f)
            {
                float used = (fuelBefore - FuelShare) * fuel.Capacity;
                if (used > 0f)
                    AdBlue = Mathf.Max(0f, AdBlue - used * 0.05f / 60f); // 60 L AdBlue, 5% of the diesel
                else if (used < -0.5f)
                    AdBlue = Mathf.MoveTowards(AdBlue, 1f, -used * 0.05f / 60f); // filled at the pump
            }
            fuelBefore = FuelShare;
        }

        // Consumption: the tank's own reading where this machine works the fuel out, else from
        // the engine's load.
        float now = fuel != null && fuel.LitersPer100 >= 0f ? fuel.LitersPer100
            : speed > 2f ? Mathf.Lerp(12f, 60f, load) * (running ? 1f : 0f) : 0f;
        LitersPer100 = Mathf.Lerp(LitersPer100, now, 1f - Mathf.Exp(-dt * 2f));
        if (speed > 5f && running)
        {
            averageSamples = Mathf.Min(averageSamples + dt, 600f);
            AveragePer100 = Mathf.Lerp(AveragePer100, LitersPer100, dt / averageSamples);
        }
        float left = fuel != null ? fuel.Liters : 0f;
        RangeKm = AveragePer100 > 1f ? left / AveragePer100 * 100f : 0f;

        // Electric: the motor's pull, or the brakes giving back.
        float pull = running ? load : 0f;
        float regen = speed > 2f ? vehicle.BrakeAmount + (vehicle.RetarderStage > 0 ? 0.3f : 0f) : 0f;
        PowerShare = Mathf.Lerp(PowerShare, Mathf.Clamp(pull - regen, -1f, 1f), 1f - Mathf.Exp(-dt * 6f));
        BatteryC = Mathf.MoveTowards(BatteryC, Charging ? 34f : running ? 27f + 8f * Mathf.Abs(PowerShare) : OutsideC, dt * 0.05f);

        if (Time.time >= nextCount)
        {
            nextCount = Time.time + 2f;
            passengers = 0;
            foreach (Passenger passenger in Passenger.All)
            {
                if (passenger != null && passenger.IsSeated)
                    passengers++;
            }
        }
    }

    private void UpdateAir(bool running, float dt)
    {
        float lowest = Mathf.Min(AirFront, AirRear);
        if (lowest < 8.5f)
            compressorSpeed = 1f;
        else if (lowest >= AirMax)
            compressorSpeed = 0f;
        float fill = running ? compressorSpeed * dt * Mathf.Lerp(0.15f, 0.45f, Mathf.InverseLerp(600f, 1800f, Rpm)) : 0f;
        float front = AirFront + fill, rear = AirRear + fill * 0.95f;

        // A brake application uses air as the pedal goes down.
        float brake = vehicle.BrakeAmount;
        float pressed = Mathf.Max(0f, brake - lastBrake);
        lastBrake = brake;
        front -= pressed * 0.35f;
        rear -= pressed * 0.4f;
        if (vehicle.DoorsOpen != lastDoors)
        {
            front -= 0.25f;
            lastDoors = vehicle.DoorsOpen;
        }
        if (vehicle.Handbrake != lastHandbrake)
        {
            rear -= 0.3f;
            lastHandbrake = vehicle.Handbrake;
        }
        // A slow leak when standing a long time with the engine off.
        if (!running)
        {
            front -= dt * 0.002f;
            rear -= dt * 0.002f;
        }
        AirFront = Mathf.Clamp(front, 0f, AirMax);
        AirRear = Mathf.Clamp(rear, 0f, AirMax);
    }
}

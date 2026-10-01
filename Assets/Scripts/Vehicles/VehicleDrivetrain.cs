using System;
using UnityEngine;

// Coach diesel + 12-speed automated manual gearbox (ZF TraXon overdrive-style ratios): the
// engine pulls hardest low down (flat torque 1000-1400 rpm) and holds most of it up to rated
// power around 1900 rpm, governor at ~2050 rpm. Tuned with the bus's 8 t mass and the drag in
// Vehicle for 0-50 km/h in ~8 s and a 150 km/h top speed, reached in the overdrive 12th at
// ~1900 rpm; the gears are a little long, so each one pulls for a while before the next.
// Since raised ~20% on request (1320 Nm flat), so it pulls noticeably harder.
//
// Automatic by default (pulls away in a higher gear like a real AMT); Shift/Ctrl shift by
// hand and switch to manual, M goes back to automatic.
//
// Plain serializable class so its settings show up in the Vehicle inspector. Vehicle calls
// Step() every physics step on the driving peer and gets the drive force at the wheels.
[Serializable]
public class VehicleDrivetrain
{
    [Tooltip("Engine torque (Nm) by rpm at full throttle.")]
    [SerializeField] private AnimationCurve torqueCurve = new AnimationCurve(
        new Keyframe(600f, 800f), new Keyframe(800f, 1090f), new Keyframe(1000f, 1320f),
        new Keyframe(1400f, 1320f), new Keyframe(1700f, 1310f), new Keyframe(1900f, 1270f),
        new Keyframe(2000f, 1180f), new Keyframe(2150f, 0f));
    [SerializeField] private float idleRpm = 600f;
    [SerializeField] private float redlineRpm = 2050f; // governor cuts fuel here
    // Engine drag with the throttle closed (engine braking), Nm at idle and at redline.
    [SerializeField] private Vector2 engineBrakeTorque = new Vector2(40f, 120f);
    // How fast the engine speed can change, rpm per second.
    [SerializeField] private float rpmChangeRate = 3000f;
    // Turbo: torque available without boost, and how fast boost builds (per second).
    [SerializeField, Range(0f, 1f)] private float torqueWithoutBoost = 0.5f;
    [SerializeField] private float boostBuildRate = 1.2f;

    [Header("Gearbox")]
    [SerializeField] private float[] forwardRatios =
        { 12.92f, 10.00f, 7.75f, 6.00f, 4.64f, 3.59f, 2.78f, 2.15f, 1.67f, 1.29f, 1.00f, 0.84f };
    [SerializeField] private float reverseRatio = 15.54f;
    [SerializeField] private float finalDrive = 3.0f;
    [SerializeField, Range(0.5f, 1f)] private float efficiency = 0.92f;
    // Automatic mode pulls away in this gear (an empty coach doesn't need the crawler gears).
    [SerializeField] private int autoStartGear = 3;
    // Automatic shift points at light (x) and full (y) throttle.
    [SerializeField] private Vector2 upshiftRpm = new Vector2(1350f, 1900f);
    [SerializeField] private Vector2 downshiftRpm = new Vector2(850f, 1200f);
    // Automated manual: drive is cut while the clutch is open during a shift.
    [SerializeField] private float shiftDuration = 0.6f;

    [Header("Clutch (pulling away)")]
    // Engine speed the clutch holds while slipping at full throttle from a standstill.
    [SerializeField] private float launchRpm = 1100f;

    private float shiftTimer;

    // 1..n forward, -1 reverse.
    public int Gear { get; private set; } = 3;
    public bool Manual { get; private set; }
    public float Rpm { get; private set; }
    public float Boost { get; private set; } // turbo, 0-1
    public bool IsRunning { get; private set; }
    public float RedlineRpm => redlineRpm;
    public float IdleRpm => idleRpm;
    public int GearCount => forwardRatios.Length;
    public bool IsShifting => shiftTimer > 0f;

    public string GearLabel => !IsRunning ? "-" : Gear == -1 ? "R" : Gear.ToString();
    public string ModeLabel => Manual ? "M" : "A";

    private float lastWheelRpm;

    // Driver shifts (Shift/Ctrl). Refused mid-shift, and a downshift that would over-rev the
    // engine is refused like a real AMT does.
    public void ShiftUp()
    {
        Manual = true;
        if (IsShifting || Gear == -1 || Gear >= forwardRatios.Length)
            return;
        Gear++;
        shiftTimer = shiftDuration;
    }

    public void ShiftDown()
    {
        Manual = true;
        if (IsShifting || Gear <= 1)
            return;
        float rpmInLowerGear = lastWheelRpm * forwardRatios[Gear - 2] * finalDrive;
        if (rpmInLowerGear > redlineRpm)
            return;
        Gear--;
        shiftTimer = shiftDuration;
    }

    public void SetAutomatic() => Manual = false;

    // Drive/engine-braking force at the wheels (newtons, + = forward along the bus).
    // accelerator: 0-1 pedal. wantReverse: selects R (or back to a forward gear) when stopped.
    public float Step(float accelerator, bool wantReverse, bool running, float forwardSpeed, float wheelRadius, float dt)
    {
        IsRunning = running;
        if (!running)
        {
            Rpm = Mathf.MoveTowards(Rpm, 0f, idleRpm * 2f * dt);
            Boost = 0f;
            shiftTimer = 0f;
            return 0f;
        }

        float speed = Mathf.Abs(forwardSpeed);
        lastWheelRpm = speed / Mathf.Max(0.05f, wheelRadius) * 60f / (2f * Mathf.PI);
        if (speed < 0.5f)
        {
            if (wantReverse && Gear != -1)
                Gear = -1;
            else if (!wantReverse && Gear == -1 && accelerator > 0f)
                Gear = StartGear;
            else if (!Manual && Gear > StartGear && !IsShifting)
                Gear = StartGear; // AMT preselects the pull-away gear when stopped
        }

        float ratio = CurrentRatio * finalDrive;
        float coupledRpm = lastWheelRpm * ratio;

        if (shiftTimer > 0f)
        {
            // Clutch open while the gearbox changes ratio; the engine falls to the new gear's speed.
            shiftTimer -= dt;
            Rpm = Mathf.MoveTowards(Rpm, Mathf.Max(coupledRpm, idleRpm), rpmChangeRate * dt);
            UpdateBoost(0f, dt);
            return 0f;
        }

        if (!Manual && Gear >= 1 && AutoShift(accelerator, coupledRpm))
            return 0f;

        // Clutch: slips while the wheels are too slow for the engine (pulling away, or a
        // too-high gear picked by hand), holding the engine at idle..launch rpm.
        float slipRpm = Mathf.Lerp(idleRpm, launchRpm, accelerator);
        bool clutchSlipping = coupledRpm < slipRpm;
        float targetRpm = clutchSlipping ? slipRpm : coupledRpm;
        targetRpm = Mathf.Clamp(targetRpm, idleRpm, redlineRpm + 100f);
        Rpm = Mathf.MoveTowards(Rpm, targetRpm, rpmChangeRate * dt);
        UpdateBoost(accelerator, dt);

        float direction = Gear == -1 ? -1f : 1f;
        if (accelerator > 0.01f)
        {
            float torque = accelerator * torqueCurve.Evaluate(Rpm) * Mathf.Lerp(torqueWithoutBoost, 1f, Boost);
            if (Rpm >= redlineRpm)
                torque = 0f; // governor
            return direction * torque * ratio * efficiency / Mathf.Max(0.05f, wheelRadius);
        }

        // Engine braking: only with the clutch closed and the bus actually rolling.
        if (clutchSlipping || speed < 1f)
            return 0f;
        float t = Mathf.InverseLerp(idleRpm, redlineRpm, Rpm);
        float brakeTorque = Mathf.Lerp(engineBrakeTorque.x, engineBrakeTorque.y, t);
        return -Mathf.Sign(forwardSpeed) * brakeTorque * ratio / Mathf.Max(0.05f, wheelRadius);
    }

    private int StartGear => Manual ? Mathf.Clamp(Gear, 1, forwardRatios.Length) : Mathf.Clamp(autoStartGear, 1, forwardRatios.Length);

    private float CurrentRatio => Gear == -1 ? reverseRatio : forwardRatios[Mathf.Clamp(Gear - 1, 0, forwardRatios.Length - 1)];

    // Turbo lag: boost builds under load above ~900 rpm, and bleeds off without it.
    private void UpdateBoost(float accelerator, float dt)
    {
        float target = accelerator > 0.1f && Rpm > 900f ? accelerator : 0.2f * accelerator;
        Boost = Mathf.MoveTowards(Boost, target, boostBuildRate * dt);
    }

    // Up when the engine passes the shift point for this throttle; down when the rpm drops
    // low and the lower gear wouldn't immediately want to shift back up (no hunting).
    // Never below the pull-away gear: it can always pull away (the clutch slips), and
    // dropping lower right after pulling away only wastes time in shift pauses. The driver
    // can still go lower by hand.
    private bool AutoShift(float accelerator, float coupledRpm)
    {
        float up = Mathf.Lerp(upshiftRpm.x, upshiftRpm.y, accelerator);
        if (Gear < forwardRatios.Length && coupledRpm > up)
        {
            Gear++;
            shiftTimer = shiftDuration;
            return true;
        }

        if (Gear > StartGear)
        {
            float down = Mathf.Lerp(downshiftRpm.x, downshiftRpm.y, accelerator);
            float rpmInLowerGear = coupledRpm * forwardRatios[Gear - 2] / forwardRatios[Gear - 1];
            if (coupledRpm < down && rpmInLowerGear < up - 150f)
            {
                Gear--;
                shiftTimer = shiftDuration * 0.8f;
                return true;
            }
        }
        return false;
    }
}

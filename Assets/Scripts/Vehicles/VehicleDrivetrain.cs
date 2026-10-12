using System;
using UnityEngine;

// Coach diesel + 12-speed automated manual gearbox (ZF TraXon overdrive-style ratios).
// The torque curve is shaped like a modern 10-11 l coach engine's (OM470-like): peak torque on
// a plateau at 1100-1400 rpm, then falling so the power stays flat at its peak from 1400 to
// 1800 rpm (~205 kW), the governor drooping it off past 1900 and cutting at ~2050. Scaled to
// the bus's 8 t (the same torque per tonne as the real 2100 Nm engine in a 13 t coach).
//
// The curve is steady-state, at the boost the turbo holds at that rpm. The turbo really
// limits it: below the boost it needs, there isn't the air to burn the fuel, so the torque falls
// toward the naturally-aspirated share. Boost builds with exhaust flow - slowly low down, quickly
// high up (turbo lag) - bleeds off when the throttle closes or during a shift, and the wastegate
// holds it at maxBoostBar from ~1400 rpm.
//
// Automatic by default (pulls away in a higher gear like a real AMT); Shift/Ctrl shift by
// hand and switch to manual, M goes back to automatic. Into neutral and reverse: a bus only by
// the dash's D/N/R lever (Select; its Shift/Ctrl stay in the forward gears, ShiftWithinDrive), a
// car also with Ctrl standing from the pull-away gear, D -> N -> R, and Shift back R -> N -> D
// (the brake pedal never picks reverse). In neutral the engine is free: it revs with the pedal
// and drives nothing.
//
// Plain serializable class so its settings show up in the Vehicle inspector. Vehicle calls
// Step() every physics step on the driving peer and gets the drive force at the wheels.
[Serializable]
public class VehicleDrivetrain
{
    [Tooltip("Engine torque (Nm) by rpm at full throttle.")]
    [SerializeField] private AnimationCurve torqueCurve = new AnimationCurve(
        new Keyframe(600f, 700f), new Keyframe(800f, 1000f), new Keyframe(1000f, 1300f),
        new Keyframe(1100f, 1350f), new Keyframe(1400f, 1350f), new Keyframe(1600f, 1220f),
        new Keyframe(1800f, 1080f), new Keyframe(1900f, 1000f), new Keyframe(2000f, 820f),
        new Keyframe(2150f, 0f));
    [SerializeField] private float idleRpm = 600f;
    [SerializeField] private float redlineRpm = 2050f; // governor cuts fuel here
    // Engine drag with the throttle closed (engine braking), Nm at idle and at redline.
    [SerializeField] private Vector2 engineBrakeTorque = new Vector2(40f, 120f);
    // How fast the engine speed can change, rpm per second.
    [SerializeField] private float rpmChangeRate = 3000f;
    [Header("Turbo")]
    [SerializeField] private float maxBoostBar = 2.5f;
    // Share of maxBoostBar the turbo can hold at full load, by rpm (the wastegate opens at 1).
    [SerializeField] private AnimationCurve boostByRpm = new AnimationCurve(
        new Keyframe(650f, 0f), new Keyframe(1000f, 0.55f), new Keyframe(1200f, 0.88f),
        new Keyframe(1400f, 1f), new Keyframe(2200f, 1f));
    // Torque share the engine makes with no boost at all (naturally aspirated).
    [SerializeField, Range(0f, 1f)] private float torqueWithoutBoost = 0.45f;
    // Spool-up time constant at 800 rpm (x) and from 1600 rpm (y); bleed-off when unloaded.
    [SerializeField] private Vector2 spoolSeconds = new Vector2(1.6f, 0.45f);
    [SerializeField] private float bleedSeconds = 0.8f; // a shift (0.6 s) leaves about half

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
    // The torque handed back gently, as an engine's management does: after a shift it comes in
    // over a moment (torqueRamp, 0..1), and the throttle reaches the engine eased (drive-by-wire,
    // easedThrottle). Stepped straight from nothing to full, the drive jolted the body, which
    // pitched and bobbed on its springs for a second or two after every shift.
    private float torqueRamp = 1f;
    private float easedThrottle;
    private const float ThrottleEaseSeconds = 0.2f;
    // How much of the torque still reaches the wheels while it shifts (0: an automated manual's
    // open clutch, a bus's; a car's automatic hands over from one gear to the next under load),
    // dipping smoothly to that and back - not dropped to nothing and slammed back, which let the
    // squat go all at once and bobbed the body.
    [SerializeField, Range(0f, 1f)] private float shiftTorqueFill = 0f;
    private float TorqueRampSeconds => Mathf.Max(0.15f, shiftDuration * 0.6f);

    // 1..n forward, 0 neutral, -1 reverse.
    public int Gear { get; private set; } = 3;
    public bool Neutral => Gear == 0;
    public bool Manual { get; private set; }
    public float Rpm { get; private set; }
    public float BoostBar { get; private set; } // turbo, gauge pressure
    public float MaxBoostBar => maxBoostBar;
    public float Torque { get; private set; }   // Nm at the crank, last step
    public float CurveTorque => torqueCurve.Evaluate(Rpm); // the most the engine gives at these revs (full throttle, full boost)
    public float PowerKw => Torque * Rpm * 2f * Mathf.PI / 60f / 1000f;
    public bool IsRunning { get; private set; }
    public float RedlineRpm => redlineRpm;
    public float IdleRpm => idleRpm;
    public bool IsShifting => shiftTimer > 0f;
    // The clutch slipping last step (pulling away): the engine isn't locked to the wheels.
    public bool ClutchSlipping { get; private set; }
    // Engine turns per wheel turn while the clutch is closed and in gear (0 otherwise): how much
    // of the engine's inertia the driven wheels carry.
    public float CoupledRatio => !IsRunning || IsShifting || ClutchSlipping || Gear == 0 ? 0f : CurrentRatio * finalDrive;

    public string GearLabel => !IsRunning ? "-" : Gear == -1 ? "R" : Gear == 0 ? "N" : Gear.ToString();
    public string ModeLabel => Manual ? "M" : "A";

    private float lastWheelRpm;

    // Driver shifts (Shift/Ctrl). Refused mid-shift, and a downshift that would over-rev the
    // engine is refused like a real AMT does.
    public void ShiftUp()
    {
        // The selector: out of reverse to neutral, out of neutral into drive (not a manual shift).
        if (Gear == -1)
        {
            Gear = 0;
            return;
        }
        if (Gear == 0)
        {
            Gear = StartGear;
            return;
        }
        Manual = true;
        if (IsShifting || Gear >= forwardRatios.Length)
            return;
        Gear++;
        shiftTimer = shiftDuration;
    }

    public void ShiftDown()
    {
        // The selector, standing still: from the pull-away gear (or first) to neutral, from
        // neutral to reverse. Rolling, reverse is never picked.
        bool standing = lastWheelRpm < StandingWheelRpm;
        if (Gear == 0)
        {
            if (standing)
                Gear = -1;
            return;
        }
        if (Gear == -1)
            return;
        if (standing && (Gear == 1 || (!Manual && Gear <= StartGear)))
        {
            Gear = 0;
            return;
        }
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

    // A bus's Shift/Ctrl: a gear up or down within drive, by hand (manual from then on) - never out
    // of it, not into neutral or reverse (the lever's, Select). A downshift that would over-rev
    // the engine is refused, as an AMT does.
    public void ShiftWithinDrive(int step)
    {
        if (Gear <= 0)
            return;
        Manual = true;
        if (IsShifting)
            return;
        if (step > 0)
        {
            if (Gear >= forwardRatios.Length)
                return;
            Gear++;
        }
        else
        {
            if (Gear <= 1 || lastWheelRpm * forwardRatios[Gear - 2] * finalDrive > redlineRpm)
                return;
            Gear--;
        }
        shiftTimer = shiftDuration;
    }

    // The D/N/R lever (DashPanel): +1 a notch back toward D (R -> N -> D), -1 forward toward R
    // (D -> N -> R). Out of drive to neutral any time; into reverse only standing; into drive
    // in the gear the speed wants (the pull-away gear standing), automatic again. False when
    // the gate doesn't let it go further.
    public bool Select(int step)
    {
        if (step > 0)
        {
            if (Gear == -1)
            {
                Gear = 0;
                return true;
            }
            if (Gear != 0)
                return false;
            Manual = false;
            shiftTimer = 0f;
            int gear = StartGear;
            while (gear < forwardRatios.Length && lastWheelRpm * forwardRatios[gear - 1] * finalDrive > upshiftRpm.x)
                gear++;
            Gear = gear;
            return true;
        }
        if (Gear > 0)
        {
            Manual = false;
            shiftTimer = 0f;
            Gear = 0;
            return true;
        }
        if (Gear == 0 && Standing)
        {
            Gear = -1;
            return true;
        }
        return false;
    }

    public bool Standing => lastWheelRpm < StandingWheelRpm;

    // Wheel rpm under which the vehicle counts as standing (about 0.5 m/s on a bus's wheel).
    private const float StandingWheelRpm = 10f;

    // A car's engine and gearbox (Car): a high-revving turbo petrol engine and a quick-shifting
    // automatic that pulls away in first.
    public void ApplyCar(Car.Profile car)
    {
        float peak = car.PeakTorque;
        torqueCurve = new AnimationCurve(
            new Keyframe(car.IdleRpm, peak * 0.5f), new Keyframe(car.TorqueBand.x, peak), new Keyframe(car.TorqueBand.y, peak),
            new Keyframe(car.RedlineRpm, peak * 0.72f), new Keyframe(car.RedlineRpm + 200f, 0f));
        idleRpm = car.IdleRpm;
        redlineRpm = car.RedlineRpm;
        engineBrakeTorque = new Vector2(25f, 70f);
        rpmChangeRate = 9000f;
        maxBoostBar = car.MaxBoostBar;
        boostByRpm = new AnimationCurve(new Keyframe(car.IdleRpm, 0f), new Keyframe(car.TorqueBand.x * 0.8f, 0.7f),
            new Keyframe(car.TorqueBand.x, 1f), new Keyframe(car.RedlineRpm + 300f, 1f));
        torqueWithoutBoost = 0.55f;
        spoolSeconds = new Vector2(0.7f, 0.2f);
        bleedSeconds = 0.4f;
        forwardRatios = (float[])car.Ratios.Clone();
        reverseRatio = 3.6f;
        finalDrive = car.FinalDrive;
        efficiency = 0.9f;
        autoStartGear = 1;
        upshiftRpm = new Vector2(Mathf.Max(2400f, car.TorqueBand.x), car.RedlineRpm - 250f);
        downshiftRpm = new Vector2(1300f, car.TorqueBand.x + 400f);
        shiftDuration = 0.18f;
        shiftTorqueFill = 0.85f; // a quick dual-clutch hand-over: the drive barely dips through a shift
        launchRpm = Mathf.Min(3200f, car.TorqueBand.x + 600f);
        Gear = 1;
    }

    // Drive/engine-braking force at the wheels (newtons, + = forward along the bus).
    // accelerator: 0-1 pedal. forwardSpeed: the driven wheels' tread speed (the engine turns
    // with them); groundSpeed: how fast the vehicle really goes - the automatic shifts on that,
    // so a wheel spinning on the spot doesn't run the box up through the gears.
    public float Step(float accelerator, bool running, float forwardSpeed, float groundSpeed, float wheelRadius, float dt)
    {
        IsRunning = running;
        if (!running)
        {
            Rpm = Mathf.MoveTowards(Rpm, 0f, idleRpm * 2f * dt);
            BoostBar = Mathf.MoveTowards(BoostBar, 0f, maxBoostBar * dt);
            Torque = 0f;
            shiftTimer = 0f;
            return 0f;
        }

        float speed = Mathf.Abs(forwardSpeed);
        float wheelRpmPerSpeed = 60f / (2f * Mathf.PI * Mathf.Max(0.05f, wheelRadius));
        lastWheelRpm = Mathf.Abs(groundSpeed) * wheelRpmPerSpeed;
        if (Mathf.Abs(groundSpeed) < 0.5f && !Manual && Gear > StartGear && !IsShifting)
            Gear = StartGear; // AMT preselects the pull-away gear when stopped

        if (Gear == 0)
        {
            // Neutral: the clutch out - the engine revs with the pedal, no drive, no engine braking.
            ClutchSlipping = false;
            shiftTimer = 0f;
            Rpm = Mathf.MoveTowards(Rpm, Mathf.Lerp(idleRpm, redlineRpm * 0.95f, accelerator), rpmChangeRate * dt);
            UpdateBoost(accelerator * 0.3f, dt);
            Torque = 0f;
            return 0f;
        }

        float ratio = CurrentRatio * finalDrive;
        float coupledRpm = speed * wheelRpmPerSpeed * ratio;
        float groundRpm = lastWheelRpm * ratio;

        if (shiftTimer > 0f)
        {
            // Changing ratio; the engine falls to the new gear's speed. An automated manual's
            // clutch is open (nothing gets through); a car's automatic keeps some of the drive on,
            // in a smooth dip through the shift.
            float through = shiftDuration > 0f ? 1f - shiftTimer / shiftDuration : 1f; // 0..1 into the shift
            shiftTimer -= dt;
            Rpm = Mathf.MoveTowards(Rpm, Mathf.Max(coupledRpm, idleRpm), rpmChangeRate * dt);
            UpdateBoost(shiftTorqueFill * accelerator, dt);
            float fill = shiftTorqueFill * (1f - 0.5f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(through)));
            torqueRamp = fill;
            easedThrottle = Mathf.MoveTowards(easedThrottle, accelerator, dt / ThrottleEaseSeconds);
            if (fill <= 0f || easedThrottle <= 0.01f || Gear <= 0)
            {
                Torque = 0f;
                return 0f;
            }
            Torque = Mathf.Min(easedThrottle * torqueCurve.Evaluate(Rpm), torqueCurve.Evaluate(Rpm)) * fill;
            return (Gear == -1 ? -1f : 1f) * Torque * ratio * efficiency / Mathf.Max(0.05f, wheelRadius);
        }
        torqueRamp = Mathf.MoveTowards(torqueRamp, 1f, dt / TorqueRampSeconds);
        easedThrottle = Mathf.MoveTowards(easedThrottle, accelerator, dt / ThrottleEaseSeconds);

        if (!Manual && Gear >= 1 && AutoShift(accelerator, groundRpm))
            return 0f;

        // Clutch: slips while the wheels are too slow for the engine (pulling away, or a
        // too-high gear picked by hand), holding the engine at idle..launch rpm.
        float slipRpm = Mathf.Lerp(idleRpm, launchRpm, accelerator);
        bool clutchSlipping = coupledRpm < slipRpm;
        ClutchSlipping = clutchSlipping;
        float targetRpm = clutchSlipping ? slipRpm : coupledRpm;
        targetRpm = Mathf.Clamp(targetRpm, idleRpm, redlineRpm + 100f);
        Rpm = Mathf.MoveTowards(Rpm, targetRpm, rpmChangeRate * dt);
        UpdateBoost(easedThrottle, dt);

        // Driving on while the eased throttle is still open: off the pedal the torque fades over
        // ThrottleEaseSeconds too (cut in one step, a powerful car's whole drive went at once
        // and the body pitched and bobbed), then the engine braking.
        float direction = Gear == -1 ? -1f : 1f;
        if (easedThrottle > 0.01f)
        {
            // The fuel asked for, limited by the air the boost brings in.
            float full = torqueCurve.Evaluate(Rpm);
            float needed = maxBoostBar * boostByRpm.Evaluate(Rpm);
            float air = needed > 0.01f ? Mathf.Clamp01(BoostBar / needed) : 1f;
            float torque = Mathf.Min(easedThrottle * full, full * Mathf.Lerp(torqueWithoutBoost, 1f, air)) * torqueRamp;
            // The governor, eased in over the last 250 rpm: cutting all of it at the redline and
            // all back a step later shook a powerful car on its springs ten times a second.
            torque *= Mathf.Clamp01((redlineRpm + 100f - Rpm) / 250f);
            Torque = torque;
            return direction * torque * ratio * efficiency / Mathf.Max(0.05f, wheelRadius);
        }
        Torque = 0f;

        // Engine braking: only with the clutch closed and the bus actually rolling.
        if (clutchSlipping || speed < 1f)
            return 0f;
        float t = Mathf.InverseLerp(idleRpm, redlineRpm, Rpm);
        float brakeTorque = Mathf.Lerp(engineBrakeTorque.x, engineBrakeTorque.y, t) * torqueRamp;
        return -Mathf.Sign(forwardSpeed) * brakeTorque * ratio / Mathf.Max(0.05f, wheelRadius);
    }

    private int StartGear => Manual ? Mathf.Clamp(Gear, 1, forwardRatios.Length) : Mathf.Clamp(autoStartGear, 1, forwardRatios.Length);

    private float CurrentRatio => Gear == -1 ? reverseRatio : Gear == 0 ? 0f : forwardRatios[Mathf.Clamp(Gear - 1, 0, forwardRatios.Length - 1)];

    // Turbo lag: the boost heads for what the turbo holds at this rpm and load - slowly with
    // little exhaust low down, quickly high up - and bleeds off fast without load.
    private void UpdateBoost(float accelerator, float dt)
    {
        float target = maxBoostBar * boostByRpm.Evaluate(Rpm) * Mathf.Pow(Mathf.Clamp01(accelerator), 1.2f);
        target = Mathf.Max(target, 0.03f * Mathf.InverseLerp(0f, idleRpm, Rpm)); // a whiff at idle
        float seconds = target > BoostBar
            ? Mathf.Lerp(spoolSeconds.x, spoolSeconds.y, Mathf.InverseLerp(800f, 1600f, Rpm))
            : bleedSeconds;
        BoostBar = Mathf.Lerp(BoostBar, target, 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, seconds)));
    }

    // Up when the engine passes the shift point for this throttle; down when the rpm drops
    // low and the lower gear wouldn't immediately want to shift back up (no hunting).
    // Never below the pull-away gear: it can always pull away (the clutch slips), and
    // dropping lower right after pulling away only wastes time in shift pauses. The driver
    // can still go lower by hand.
    //
    // Braking hard, or for a while (BrakeInput, BrakeAssist): as an automatic box does, it holds
    // the gear (no shifting up) and goes down early and quickly - each gear as soon as the next
    // one down won't over-rev - so the engine's braking (stronger the higher it revs) helps the
    // brakes, and the right gear is in when the driver goes back on the gas.
    private bool AutoShift(float accelerator, float coupledRpm)
    {
        float up = Mathf.Lerp(upshiftRpm.x, upshiftRpm.y, accelerator);
        float assist = BrakeAssist;
        bool holding = assist > 0.2f;
        if (Gear < forwardRatios.Length && coupledRpm > (holding ? redlineRpm * 0.95f : up))
        {
            Gear++;
            shiftTimer = shiftDuration;
            return true;
        }

        if (Gear > StartGear)
        {
            float down = Mathf.Lerp(downshiftRpm.x, downshiftRpm.y, accelerator);
            float rpmInLowerGear = coupledRpm * forwardRatios[Gear - 2] / forwardRatios[Gear - 1];
            float ceiling = up - 150f;
            if (holding)
            {
                down = Mathf.Lerp(down, Mathf.Lerp(idleRpm, redlineRpm, 0.6f), assist);
                ceiling = Mathf.Lerp(idleRpm, redlineRpm, 0.85f);
            }
            if (coupledRpm < down && rpmInLowerGear < ceiling)
            {
                Gear--;
                shiftTimer = shiftDuration * Mathf.Lerp(0.8f, 0.45f, assist);
                return true;
            }
        }
        return false;
    }

    // The brake pedal (0-1, Vehicle sets it each step) and how long it's been on.
    public float BrakeInput
    {
        get => brakeInput;
        set
        {
            brakeInput = Mathf.Clamp01(value);
            brakeHeld = brakeInput > 0.12f ? brakeHeld + Time.fixedDeltaTime : 0f;
        }
    }
    private float brakeInput, brakeHeld;

    // 0-1: a hard stop at once (from half the pedal), or a steady brake held over a second or two.
    public float BrakeAssist
    {
        get
        {
            float hard = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.85f, brakeInput));
            float long_ = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, 2.5f, brakeHeld)) * Mathf.InverseLerp(0.12f, 0.35f, brakeInput);
            return Mathf.Max(hard, long_);
        }
    }
}

using UnityEngine;

// Raycast wheel: finds the ground with a ray straight down from its suspension anchor, then
// pushes the hull up with a spring/damper and applies drive, brake and sideways grip forces at
// the tire's contact point. All driving force comes from the wheels touching the ground - the
// hull is never pushed or rotated directly.
//
// The CapsuleCollider is only a bump stop: it lies along the axle, is smaller than the tire,
// and sits clear of the ground while the suspension holds the bus up. A collider sitting in
// the ground at rest makes the physics engine push the hull out every step, which launches it.
//
// Hierarchy: WheelRoot (this, fixed to the hull at the wheel's rest center)
//              -> Steer pivot (moves with suspension, turns with steering) -> wheel mesh
//              -> Collider
public class VehicleWheel : MonoBehaviour
{
    private static readonly RaycastHit[] HitBuffer = new RaycastHit[8];

    [SerializeField] private CapsuleCollider wheelCollider;
    [SerializeField] private Transform steerPivot;
    [SerializeField] private Transform visualMesh;
    [SerializeField] private bool isSteerable;
    [SerializeField] private float radius;
    [SerializeField] private float suspensionTravel = 0.3f;
    [SerializeField] private float springStrength;
    [SerializeField] private float damperStrength;

    private float springLength = -1f;
    private float currentSteer;
    // Kneeling (the dash's rocker, Vehicle): the spring shortened by this much, so the hull sits
    // that much lower at rest.
    public float Kneel { get; set; }
    private float rollingSpeed;
    // The visual spin: an angle, applied to the mesh's rest pose under the steer pivot.
    private float spinAngle;
    private bool restCaptured;
    private Vector3 meshRestPosition;
    private Quaternion meshRestRotation;
    private Vector3 spinAxisLocal;

    public bool IsSteerable => isSteerable;
    public float Radius => radius; // world meters

    // A burst tire (TireSystem): the rim sits lower on the collapsed tire, it grips far less
    // and drags - so the bus sags at that corner and pulls toward it.
    public bool IsFlat { get; private set; }
    public void SetFlat(bool flat) => IsFlat = flat;
    private float RollingRadius => IsFlat ? radius * 0.75f : radius;
    private const float FlatGrip = 0.45f;
    private const float BumpShare = 0.7f, ReboundShare = 1.35f; // of damperStrength, compressing / extending
    // Off the tarmac (the verge, the fields - the route's "Ground" surfaces) a tire grips this much less.
    private const float LooseSurfaceGrip = 0.75f;
    // The route's road models climb in straight stretches with a sharp change of grade every
    // ~240 m where a real road has a vertical curve hundreds of meters long - at 200 km/h such a
    // crest threw a car off the ground (its springs can't drop the wheels 1.4 m/s faster in a
    // few meters). So at speed the ground under a wheel is felt over a stretch ahead and behind
    // as well (EnvelopeSeconds of travel each way, at most EnvelopeMax m), evenly: the grade
    // changes over the whole stretch (28 m at 200 km/h, a crest of ~1 km radius - a light
    // float over the top, the wheels kept down), as a built road's does. Slow, the ray alone
    // (kerbs, ramps, the terminal are felt as they are).
    private const float EnvelopeSeconds = 0.25f, EnvelopeMax = 16f, EnvelopeFrom = 0.5f;
    private static readonly float[] EnvelopeAt = { -1f, -2f / 3f, -1f / 3f, 1f / 3f, 2f / 3f, 1f }; // and the wheel's own ray
    private const float FlatDrag = 2.5f; // m/s² of this wheel's share of the mass
    public bool IsGrounded { get; private set; }
    // How far the spring is squeezed right now (0 = hanging fully extended).
    public float Compression { get; private set; }
    public Vector3 SuspensionAnchor { get; private set; }
    // What the spring and damper pushed the hull with this step, at SuspensionAnchor.
    public Vector3 SuspensionForce { get; private set; }

    // Re-tunes the spring at runtime from a ride frequency (Hz) and damping ratio - lower
    // frequency = softer and bouncier. Travel is derived so the bus still rests exactly at
    // the modeled ride height, and the bump stop shrinks to stay clear of the ground through
    // that travel (a soft spring dips further under braking before the stop would catch it).
    public void ConfigureSuspension(float supportedMass, float frequencyHz, float dampingRatio)
    {
        float omega = 2f * Mathf.PI * Mathf.Max(0.1f, frequencyHz);
        springStrength = supportedMass * omega * omega;
        damperStrength = 2f * dampingRatio * Mathf.Sqrt(springStrength * supportedMass);
        suspensionTravel = Physics.gravity.magnitude / (omega * omega);
        // Only the first time: re-sizing for a new load (passengers boarding) mustn't reset
        // the spring's current length and jolt the bus.
        if (springLength < 0f)
            springLength = suspensionTravel;

        if (wheelCollider != null)
        {
            float bumpRadius = radius * 0.55f;
            float scale = Mathf.Max(0.0001f, wheelCollider.transform.lossyScale.x);
            wheelCollider.radius = bumpRadius / scale;
            wheelCollider.height = Mathf.Min(wheelCollider.height, bumpRadius * 2f / scale);
        }
    }

    public static VehicleWheel Create(Transform parent, Transform wheelMesh, bool steerable, string wheelName,
        Vector3 hullUp, float suspensionTravel, float supportedMass)
    {
        Bounds worldBounds = CalculateWorldBounds(wheelMesh);
        float radius = WorldExtentAlongAxis(worldBounds, hullUp) * 0.5f;
        Vector3 axle = MeasureWorldAxleAxis(worldBounds, wheelMesh, hullUp);
        float thickness = WorldExtentAlongAxis(worldBounds, axle);

        GameObject rootObj = new GameObject(wheelName);
        rootObj.transform.SetParent(parent, true);
        rootObj.transform.position = worldBounds.center;
        rootObj.transform.rotation = parent.rotation;

        GameObject steerObj = new GameObject($"{wheelName}_Steer");
        steerObj.transform.SetParent(rootObj.transform, true);
        steerObj.transform.position = worldBounds.center;
        steerObj.transform.rotation = parent.rotation;

        wheelMesh.SetParent(steerObj.transform, true);

        // local X of this object = the axle, so direction 0 lays the capsule along it.
        GameObject colliderObj = new GameObject($"{wheelName}_Collider");
        colliderObj.transform.SetParent(rootObj.transform, true);
        colliderObj.transform.position = worldBounds.center;
        colliderObj.transform.rotation = Quaternion.LookRotation(Vector3.Cross(axle, hullUp).normalized, hullUp);

        CapsuleCollider capsule = colliderObj.AddComponent<CapsuleCollider>();
        float bumpRadius = radius * 0.8f;
        capsule.direction = 0;
        capsule.radius = bumpRadius / Mathf.Max(0.0001f, colliderObj.transform.lossyScale.x);
        capsule.height = Mathf.Max(thickness, bumpRadius * 2f) / Mathf.Max(0.0001f, colliderObj.transform.lossyScale.x);

        // Spring sized so this wheel carries its share of the weight exactly at the modeled
        // ride height (compression == suspensionTravel), damped to ~60% of critical.
        float gravity = Physics.gravity.magnitude;
        float spring = supportedMass * gravity / suspensionTravel;

        VehicleWheel wheel = rootObj.AddComponent<VehicleWheel>();
        wheel.wheelCollider = capsule;
        wheel.steerPivot = steerObj.transform;
        wheel.visualMesh = wheelMesh;
        wheel.isSteerable = steerable;
        wheel.radius = radius;
        wheel.suspensionTravel = suspensionTravel;
        wheel.springStrength = spring;
        wheel.damperStrength = 2f * 0.6f * Mathf.Sqrt(spring * supportedMass);
        return wheel;
    }

    // Filled in by UpdateContact, consumed by ApplyTireForces the same physics step.
    private Vector3 contactPoint;
    private Vector3 contactForward;
    private Vector3 contactRight;
    private float pendingLateral;

    // Speed of the ground under this tire along its rolling direction.
    public float ForwardSpeed { get; private set; }
    // How much drive/brake force this tire can still take after its sideways grip.
    public float LongitudinalLimit { get; private set; }
    // Set by Vehicle between the two steps while this wheel spins with the traction control off
    // (ASR): what share of its limit it still pulls, and of its sideways grip it keeps. Back to 1
    // every step.
    public float TractionScale { get; set; } = 1f;
    public float LateralScale { get; set; } = 1f;
    // Of its sideways grip, what a tire keeps once it slides (slip angle past ~8°, all of it
    // gone by 20°): 1 grips on as hard (a bus), less lets a slide carry on (a car's drift).
    public float SlideGripShare { get; set; } = 1f;
    private const float PeakSlipAngle = 8f, SlidSlipAngle = 20f;

    // The tire's character (Vehicle sets it per vehicle; the wheel-speed model reads it):
    //   PeakSlipRatio / PeakSlipAngleDeg - where its grip peaks spinning/locking and sideways;
    //   LoadSensitivity - how much its friction falls as it's loaded past its share of the weight
    //     (a pressed tire grips less per kilo: the outer wheels in a bend, the front under braking);
    //   RelaxationLength - how far it rolls to build its sideways force (a tall soft tire further).
    public float PeakSlipRatio { get; set; } = 0.12f;
    public float PeakSlipAngleDeg { get; set; } = 8f;
    public float LoadSensitivity { get; set; } = 0.08f;
    public float RelaxationLength { get; set; } = 0.6f;
    // What it's pressed down with, and sliding sideways at, this step (UpdateContact).
    public float Load { get; private set; }
    public bool OnLooseSurface { get; private set; }
    private float sideSpeed;
    private float nominalLoad;
    private float tireFrictionNow;
    private float lateralSlip;   // tan of the slip angle, relaxed toward the true one as it rolls

    // Step 1 of 2: find the ground, apply the suspension, and work out sideways grip and the
    // traction left for driving. Vehicle then splits engine force across each axle's
    // differential using LongitudinalLimit/ForwardSpeed before calling ApplyTireForces.
    public void UpdateContact(Rigidbody body, Vector3 hullForward, Vector3 hullUp, float steerAngle,
        float lateralGrip, float tireFriction, float massShare, float dt)
    {
        currentSteer = isSteerable ? steerAngle : 0f;
        LongitudinalLimit = 0f;
        pendingLateral = 0f;
        TractionScale = 1f;
        LateralScale = 1f;
        Compression = 0f;
        SuspensionForce = Vector3.zero;

        float maxSpring = suspensionTravel * 2f;
        Vector3 anchor = transform.position + hullUp * suspensionTravel;
        SuspensionAnchor = anchor;

        IsGrounded = FindGround(anchor, -hullUp, maxSpring + RollingRadius, body, out RaycastHit hit);
        if (IsGrounded)
            SmoothGround(ref hit, anchor, hullForward, hullUp, maxSpring + RollingRadius, body);
        if (!IsGrounded)
        {
            lateralSlip = 0f;
            Load = 0f;
            springLength = maxSpring;
            ForwardSpeed = Vector3.Dot(body.GetPointVelocity(transform.position), hullForward);
            rollingSpeed = ForwardSpeed;
            return;
        }

        springLength = Mathf.Clamp(hit.distance - RollingRadius, 0f, maxSpring);
        float compression = maxSpring - springLength;
        Compression = compression;
        // Compression rate straight from the hull's velocity at the anchor - no spikes when a
        // wheel lands after being airborne, unlike differencing spring lengths frame to frame.
        float compressionSpeed = -Vector3.Dot(body.GetPointVelocity(anchor), hullUp);
        // The damper soft as it's pushed in (a bump passes up through it less) and firm as it
        // comes back out (the body doesn't bob on after it) - as real ones are valved.
        float damping = damperStrength * (compressionSpeed > 0f ? BumpShare : ReboundShare);
        float suspensionForce = springStrength * Mathf.Max(0f, compression - Kneel) + damping * compressionSpeed;
        suspensionForce = Mathf.Clamp(suspensionForce, 0f, massShare * Physics.gravity.magnitude * 6f);
        body.AddForceAtPosition(hullUp * suspensionForce, anchor, ForceMode.Force);
        SuspensionForce = hullUp * suspensionForce;

        Vector3 wheelForward = Quaternion.AngleAxis(currentSteer, hullUp) * hullForward;
        wheelForward = Vector3.ProjectOnPlane(wheelForward, hit.normal).normalized;
        Vector3 wheelRight = Vector3.Cross(hit.normal, wheelForward).normalized;

        Vector3 contactVelocity = body.GetPointVelocity(hit.point);
        ForwardSpeed = Vector3.Dot(contactVelocity, wheelForward);
        sideSpeed = Vector3.Dot(contactVelocity, wheelRight);
        rollingSpeed = ForwardSpeed;
        Load = suspensionForce;
        nominalLoad = massShare * Physics.gravity.magnitude;
        // (The route's own ground only - the terminal has a "Ground" of its own, paved.)
        GameObject route = RouteSet.ActiveRoot;
        OnLooseSurface = hit.collider.name.StartsWith("Ground") && route != null && hit.collider.transform.IsChildOf(route.transform);
        if (OnLooseSurface)
            tireFriction *= LooseSurfaceGrip;
        tireFrictionNow = tireFriction;

        // Grip below 1 removes only part of the sideways slip each step: removing all of it at
        // once over-corrects yaw and makes the hull oscillate.
        float lateral = -sideSpeed * massShare / dt * lateralGrip * (IsFlat ? FlatGrip : 1f);

        // Friction circle: a lightly loaded wheel can't grip hard, an unloaded one not at all.
        // Sideways grip gets first claim and drive/brake only the remainder - scaling both
        // down together let full throttle eat the rear wheels' cornering grip, so the bus
        // stopped turning under power.
        float maxTire = tireFriction * suspensionForce * (IsFlat ? FlatGrip : 1f);
        float slipAngle = Mathf.Atan2(Mathf.Abs(sideSpeed), Mathf.Max(Mathf.Abs(ForwardSpeed), 2f)) * Mathf.Rad2Deg;
        float sideMost = maxTire * Mathf.Lerp(1f, SlideGripShare, Mathf.InverseLerp(PeakSlipAngle, SlidSlipAngle, slipAngle));
        pendingLateral = Mathf.Clamp(lateral, -sideMost, sideMost);
        LongitudinalLimit = Mathf.Sqrt(Mathf.Max(0f, maxTire * maxTire - pendingLateral * pendingLateral));

        contactPoint = hit.point;
        contactForward = wheelForward;
        contactRight = wheelRight;
    }

    // Step 2 of 2: driveForce is what this tire's differential handed it; brakes act on each
    // wheel directly, not through the differential.
    // pitchTransfer/rollTransfer (0..1): how much of a real tire's weight transfer to let
    // through. 1 = forces act at the ground, so braking dives the nose and cornering leans
    // the body fully; 0 = forces act at the center of mass's height, no dive or lean at all.
    public void ApplyTireForces(Rigidbody body, Vector3 hullUp, float driveForce, float brakeForce, float massShare, float dt,
        float pitchTransfer, float rollTransfer)
    {
        if (!IsGrounded)
            return;

        float longitudinal = driveForce;
        if (IsFlat)
            brakeForce += FlatDrag * massShare; // the collapsed tire drags
        if (brakeForce > 0f)
        {
            float stopForce = Mathf.Abs(ForwardSpeed) * massShare / dt;
            longitudinal -= Mathf.Sign(ForwardSpeed) * Mathf.Min(brakeForce, stopForce);
        }
        float pull = LongitudinalLimit * TractionScale;
        longitudinal = Mathf.Clamp(longitudinal, -pull, pull);

        // Turning torque comes from the horizontal offset of the contact and is always kept;
        // only the height the force acts at changes, which sets how much dive and lean a
        // tall, heavy bus gets (full ground-level forces would tip it over in hard corners).
        float heightToCenterOfMass = Vector3.Dot(body.worldCenterOfMass - contactPoint, hullUp);
        Vector3 longitudinalPoint = contactPoint + hullUp * heightToCenterOfMass * (1f - Mathf.Clamp01(pitchTransfer));
        Vector3 lateralPoint = contactPoint + hullUp * heightToCenterOfMass * (1f - Mathf.Clamp01(rollTransfer));
        body.AddForceAtPosition(contactForward * longitudinal, longitudinalPoint, ForceMode.Force);
        body.AddForceAtPosition(contactRight * (pendingLateral * LateralScale), lateralPoint, ForceMode.Force);
    }

    // --- The wheel-speed tire model (TireModel.Advanced) ---
    // Each wheel turns at its own speed: the engine (through the gearbox, for a driven wheel) and
    // the brake turn it, the road pulls its tread toward the ground's speed. The tire's forces
    // come from how it slips - spinning or locking against the road (slip ratio) and running at
    // an angle to where it's pointed (slip angle) - through a Magic-Formula-shaped curve (Pacejka):
    // rising almost straight, rounding over to its peak, then falling off to about 80% sliding.
    // Both slips are taken together (a friction ellipse): a tire braking or spinning hard has
    // little left to turn with, and the other way round - so a car's tail steps out under power,
    // a locked wheel slides straight on. Its peak is its friction times its load, the friction
    // falling as the load rises past its share of the weight (load sensitivity); its sideways
    // slip builds over its relaxation length as it rolls, not at once. Worked out in substeps
    // of the physics step together with the hull's motion (Vehicle.SolveTires).
    public const float PeakSlip = 0.12f;
    private float LongitudinalSigma => Mathf.Max(0.03f, RelaxationLength * LongitudinalRelaxationShare);
    private const float CurveShape = 1.4f;    // Pacejka C: sliding keeps sin(C·π/2) ≈ 81% of the peak
    private static readonly float CurveStiffness = Mathf.Tan(Mathf.PI / (2f * CurveShape)); // Pacejka B for a peak at 1

    // The tread's speed (m/s, + forward) and its slip against the ground (+ spinning, - locking).
    public float SurfaceSpeed { get; private set; }
    public float Slip { get; private set; }
    public float SlipAngle => Mathf.Atan(lateralSlip) * Mathf.Rad2Deg;
    private bool surfaceKnown;

    // Starts again rolling with the ground (a new owner, the model switched).
    public void ResetSpin() => surfaceKnown = false;
    public float SurfaceSpeedOr(float ground) => surfaceKnown ? SurfaceSpeed : ground;

    // The force's share of the tire's peak for a combined slip 's' (1: at the peak).
    private static float Curve(float s) => Mathf.Sin(CurveShape * Mathf.Atan(CurveStiffness * s));

    // The tire's peak force now: friction times load, the friction easing off with load.
    private float PeakForce()
    {
        float load = Mathf.Max(0f, Load);
        float over = nominalLoad > 1f ? load / nominalLoad - 1f : 0f;
        float friction = tireFrictionNow * Mathf.Clamp(1f - LoadSensitivity * over, 0.55f, 1.25f);
        return friction * load * (IsFlat ? FlatGrip : 1f);
    }

    // The tire stepped inside the physics step (Vehicle.SolveTires): BeginTireStep once, then
    // TireSubstep every substep with the hull's speed and turn as they stand at that moment,
    // then EndTireStep. Every force follows the slip it causes a millisecond later - nothing is
    // held for a whole physics step, so nothing has to be capped to keep it from overshooting.
    //
    // Sideways the tire is Pacejka's transient (relaxation-length) tire: its deflection, as the
    // tan of a slip angle, is pushed by the contact's sideways speed and let go as it rolls on,
    // so it builds over about one relaxation length rolled. Standing, it's a stiff spring - a
    // car parked across a slope stays put - damped near standstill, where nothing else damps it.
    // Along it's the same: the tread's deflection against the road, pushed by the tread turning
    // faster or slower than the ground goes by and let go as it rolls (a shorter relaxation
    // length) - the slip ratio once it's rolling, a spring holding a braked wheel on a hill
    // standing (no creep). The wheel's own speed and that deflection are solved together each
    // substep: the tire is far stiffer than the wheel is heavy.
    private const float LowSpeedDamping = 0.7f;              // of critical, for the tire's springs at a standstill
    private const float LowSpeedFadeFrom = 1.5f, LowSpeedFadeTo = 5f; // m/s: rolling, the relaxation damps it instead
    private const float MaxDeflectionSlip = 1.5f;            // tan of the furthest the sideways deflection goes (about 56°)
    private const float MaxDeflectionRatio = 3f;             // the furthest the deflection along goes, as a slip ratio
    private const float LongitudinalRelaxationShare = 0.5f;  // of RelaxationLength: a tread stiffer along than across

    private float longitudinalDeflection; // m: the tread's contact patch wound up along the road
    private bool stepGrounded, stepCut;
    private float stepPeakX, stepPeakY, stepTanPeak, stepDampTime, stepDampTimeX, stepDrive, stepBrake, stepSpinMass;
    private bool stepTractionControl, stepAntiLock;
    private Vector3 stepLongitudinalPoint, stepLateralPoint;

    // driveForce: what its differential hands it; brakeForce: its own brake. spinMass: the wheel's
    // (and its driveline's) turning inertia as a mass at the tread (kg). pitchTransfer and
    // rollTransfer as in ApplyTireForces (1: the forces act at the ground).
    public void BeginTireStep(Rigidbody body, Vector3 hullUp, float driveForce, float brakeForce, float massShare, float spinMass,
        bool tractionControl, bool antiLock, float pitchTransfer, float rollTransfer)
    {
        stepCut = false;
        stepGrounded = IsGrounded;
        stepSpinMass = Mathf.Max(10f, spinMass);
        stepDrive = driveForce;
        stepBrake = brakeForce;
        stepTractionControl = tractionControl;
        stepAntiLock = antiLock;
        if (!surfaceKnown)
        {
            SurfaceSpeed = ForwardSpeed;
            longitudinalDeflection = 0f;
            surfaceKnown = true;
        }
        if (!stepGrounded)
        {
            lateralSlip = 0f;
            longitudinalDeflection = 0f;
            Slip = 0f;
            return;
        }
        if (IsFlat)
            stepBrake += FlatDrag * massShare; // the collapsed tire drags
        float peak = PeakForce();
        stepPeakX = peak * TractionScale;
        stepPeakY = peak * LateralScale;
        stepTanPeak = Mathf.Tan(Mathf.Max(1f, PeakSlipAngleDeg) * Mathf.Deg2Rad);
        // The sideways spring standing still: the cornering stiffness (N per unit tan of the slip
        // angle) over the relaxation length, on this wheel's share of the mass.
        float cornering = Mathf.Max(1f, stepPeakY) * CurveShape * CurveStiffness / stepTanPeak;
        stepDampTime = 2f * LowSpeedDamping * Mathf.Sqrt(Mathf.Max(1f, massShare) / (cornering * Mathf.Max(0.05f, RelaxationLength)));
        // Along the same, from its stiffness per unit of slip ratio, as a time.
        float traction = Mathf.Max(1f, stepPeakX) * CurveShape * CurveStiffness / Mathf.Max(0.02f, PeakSlipRatio);
        stepDampTimeX = 2f * LowSpeedDamping * Mathf.Sqrt(Mathf.Max(1f, massShare) * LongitudinalSigma / traction);
        float heightToCenterOfMass = Vector3.Dot(body.worldCenterOfMass - contactPoint, hullUp);
        stepLongitudinalPoint = contactPoint + hullUp * heightToCenterOfMass * (1f - Mathf.Clamp01(pitchTransfer));
        stepLateralPoint = contactPoint + hullUp * heightToCenterOfMass * (1f - Mathf.Clamp01(rollTransfer));
    }

    // One substep of 'h' seconds with the hull moving at 'velocity' and turning at 'angular'
    // (its center of mass at 'centerOfMass'): the tire's force on the hull and its torque about
    // that center.
    public void TireSubstep(Vector3 velocity, Vector3 angular, Vector3 centerOfMass, float h, out Vector3 force, out Vector3 torque)
    {
        force = Vector3.zero;
        torque = Vector3.zero;
        if (!stepGrounded)
        {
            // In the air: the engine spins it, the brake stops it.
            SurfaceSpeed += stepDrive / stepSpinMass * h;
            SurfaceSpeed = Mathf.MoveTowards(SurfaceSpeed, 0f, stepBrake / stepSpinMass * h);
            return;
        }

        Vector3 contactVelocity = velocity + Vector3.Cross(angular, contactPoint - centerOfMass);
        float ground = Vector3.Dot(contactVelocity, contactForward);
        float side = Vector3.Dot(contactVelocity, contactRight);
        stepGround = ground;
        stepSide = side;
        float rolling = Mathf.Abs(ground);

        // Sideways: the deflection, solved implicitly (stable at any speed), damped at a walk.
        float sigma = Mathf.Max(0.05f, RelaxationLength);
        lateralSlip = (lateralSlip + h * side / sigma) / (1f + h * rolling / sigma);
        lateralSlip = Mathf.Clamp(lateralSlip, -MaxDeflectionSlip, MaxDeflectionSlip);
        float fade = 1f - Mathf.InverseLerp(LowSpeedFadeFrom, LowSpeedFadeTo, rolling);
        float slipY = (lateralSlip + side * stepDampTime * fade) / stepTanPeak;

        // Along: the deflection after this substep is 'carried' + 'along' x the tread's speed then
        // (solved implicitly), so the slip ratio is a straight line in the tread's speed - and
        // the wheel's speed, pulled by the road's force through that line, is solved with it.
        float peakRatio = Mathf.Max(0.02f, PeakSlipRatio);
        float sigmaX = LongitudinalSigma;
        float letGo = 1f + h * rolling / sigmaX;
        float carried = (longitudinalDeflection - h * ground) / letGo;
        float along = h / letGo;
        float dampX = stepDampTimeX * fade;
        float tread = SurfaceSpeed;
        float RatioAt(float treadSpeed) => (carried + along * treadSpeed + dampX * (treadSpeed - ground)) / sigmaX;
        float ratio = RatioAt(tread);
        // Traction control: a driven wheel spinning past the peak gets less from the engine.
        float drive = stepDrive;
        if (stepTractionControl && ratio * drive > 0f && Mathf.Abs(ratio) > peakRatio * 1.5f)
        {
            drive *= 0.3f;
            stepCut = true;
        }
        // Anti-lock: a braked wheel locking up has its brake let off for a moment.
        float brake = stepBrake;
        if (stepAntiLock && ratio * ground < 0f && Mathf.Abs(ratio) > peakRatio * 1.5f && rolling > 2f)
            brake *= 0.25f;
        float roadPull = LongitudinalForce(ratio / peakRatio, slipY, stepPeakX);
        float combined = Mathf.Sqrt((ratio / peakRatio) * (ratio / peakRatio) + slipY * slipY);
        // How much harder the road pulls per m/s more of tread (none past the peak).
        float stiffness = combined <= 1f ? stepPeakX * CurveShape * CurveStiffness / peakRatio * (along + dampX) / sigmaX : 0f;
        float inertia = stepSpinMass + h * stiffness;
        float next = tread + h * (drive - roadPull) / inertia;
        // The brake turns against the tread: it can stop it, not turn it back.
        float stopping = h * brake / inertia;
        next = Mathf.Abs(next) <= stopping ? 0f : next - Mathf.Sign(next) * stopping;
        SurfaceSpeed = next;
        longitudinalDeflection = Mathf.Clamp(carried + along * next, -MaxDeflectionRatio * sigmaX, MaxDeflectionRatio * sigmaX);
        Slip = Mathf.Clamp(RatioAt(next), -MaxDeflectionRatio, MaxDeflectionRatio);
        float slipX = Slip / peakRatio;

        // Both through the curve together (the friction ellipse): Curve(s)/s, its slope at 0.
        float total = Mathf.Sqrt(slipX * slipX + slipY * slipY);
        float share = total > 1e-5f ? Curve(total) / total : CurveShape * CurveStiffness;
        Vector3 longitudinal = contactForward * (stepPeakX * share * slipX);
        Vector3 lateral = contactRight * (-stepPeakY * share * slipY);
        force = longitudinal + lateral;
        torque = Vector3.Cross(stepLongitudinalPoint - centerOfMass, longitudinal) + Vector3.Cross(stepLateralPoint - centerOfMass, lateral);
    }

    // After the substeps: the tread's speed for the visual spin. Whether traction control cut
    // the engine.
    public bool EndTireStep()
    {
        rollingSpeed = SurfaceSpeed;
        // Sliding: spinning or locked past the peak (a wheel spun up standing still counts), or
        // running at an angle past the sideways peak while it's going somewhere.
        float along = Mathf.InverseLerp(PeakSlipRatio * 1.2f, PeakSlipRatio * 3.5f, Mathf.Abs(Slip))
            * Mathf.InverseLerp(0.8f, 4f, Mathf.Max(Mathf.Abs(SurfaceSpeed), Mathf.Abs(stepGround)));
        float across = Mathf.InverseLerp(PeakSlipAngleDeg * 0.75f, PeakSlipAngleDeg * 2f, Mathf.Abs(SlipAngle))
            * Mathf.InverseLerp(2f, 6f, Mathf.Abs(stepGround) + Mathf.Abs(stepSide));
        Slide = stepGrounded ? Mathf.Max(along, across) : 0f;
        // For the tire's sound (TireSoundMixer): how far past its grip it's working (the slip
        // ratio and slip angle together, each over its peak - 1 is the peak), how fast the
        // contact patch is rubbing over the road, and how hard it's pressed down against its share.
        if (stepGrounded)
        {
            float slipX = Slip / Mathf.Max(0.02f, PeakSlipRatio);
            float slipY = lateralSlip / Mathf.Max(0.02f, stepTanPeak);
            CombinedSlip = Mathf.Sqrt(slipX * slipX + slipY * slipY);
            float rub = SurfaceSpeed - stepGround;
            SlipSpeed = Mathf.Sqrt(rub * rub + stepSide * stepSide);
            LoadShare = nominalLoad > 1f ? Load / nominalLoad : 1f;
        }
        else
        {
            CombinedSlip = SlipSpeed = 0f;
            LoadShare = 0f;
        }
        return stepCut;
    }

    public float CombinedSlip { get; private set; }
    public float SlipSpeed { get; private set; }  // m/s
    public float LoadShare { get; private set; }  // 1: its share of the weight

    // How hard the tire is sliding on the road this step: 0 gripping, 1 squealing flat out
    // (BusSkid's sound and marks).
    public float Slide { get; private set; }
    private float stepGround, stepSide; // the contact's speed along and across, last substep

    // The tire's pull along its rolling direction for a combined slip (both normalized to their
    // peaks): its share of the ellipse that's along, of the curve's force.
    private static float LongitudinalForce(float slipX, float slipY, float peak)
    {
        float total = Mathf.Sqrt(slipX * slipX + slipY * slipY);
        return total > 1e-4f ? peak * Curve(total) * slipX / total : 0f;
    }

    // On a peer that doesn't drive the bus: rolling and steered as the driver's machine says.
    public void SetRemoteState(float forwardSpeed, float steerAngle)
    {
        springLength = suspensionTravel;
        currentSteer = isSteerable ? steerAngle : 0f;
        rollingSpeed = forwardSpeed;
        surfaceKnown = false;
    }

    public void UpdateVisual(Vector3 hullForward, Vector3 hullUp, float dt)
    {
        if (steerPivot == null || visualMesh == null)
            return;

        if (springLength < 0f)
            springLength = suspensionTravel;

        steerPivot.position = transform.position + hullUp * (suspensionTravel - springLength);
        if (isSteerable)
            steerPivot.localRotation = Quaternion.Euler(0f, currentSteer, 0f);

        // Rolling forward at v spins around up x forward at v/r, about the wheel's visual center
        // (the steer pivot - the mesh's own pivot sits far away in this model). Set from the
        // rest pose and a running angle each time, in the pivot's own space: turning it a bit
        // more every step about an axis worked out in world space (the body's simulated
        // rotation, while the mesh hangs off the interpolated one) piled up a tilt, and the
        // wheel wobbled, the faster the worse.
        if (!restCaptured)
        {
            restCaptured = true;
            meshRestPosition = visualMesh.localPosition;
            meshRestRotation = visualMesh.localRotation;
            // The axle in the wheel's root (the bus's axes) - the pivot's own, before steering -
            // from the bus as drawn, not its physics body: on a machine where the bus came over
            // the network, the body's rotation could still be stale at this first look, and the
            // wheel then spun about a slightly skewed axis - it wobbled on the driver's screen.
            Vehicle bus = GetComponentInParent<Vehicle>();
            spinAxisLocal = bus != null
                ? transform.InverseTransformDirection(bus.transform.forward).normalized // the bus's lateral axis (front is -X)
                : transform.InverseTransformDirection(Vector3.Cross(hullUp, hullForward)).normalized;
        }
        spinAngle = Mathf.Repeat(spinAngle + rollingSpeed / Mathf.Max(0.01f, radius) * Mathf.Rad2Deg * dt, 360f);
        Quaternion spin = Quaternion.AngleAxis(spinAngle, spinAxisLocal);
        visualMesh.SetLocalPositionAndRotation(spin * meshRestPosition, spin * meshRestRotation);
    }

    // The ground's distance along the ray averaged over the stretch around the wheel at speed
    // (see EnvelopeSeconds). On an even grade the rays either side cancel out; a sample that
    // lands on something else (a kerb, a car, the drop past a bridge's end) counts as the
    // wheel's own.
    private static void SmoothGround(ref RaycastHit hit, Vector3 anchor, Vector3 hullForward, Vector3 hullUp, float length, Rigidbody body)
    {
        float reach = Mathf.Min(Mathf.Abs(Vector3.Dot(body.GetPointVelocity(anchor), hullForward)) * EnvelopeSeconds, EnvelopeMax);
        if (reach < EnvelopeFrom)
            return;
        float sum = hit.distance;
        for (int i = 0; i < EnvelopeAt.Length; i++)
        {
            float offset = EnvelopeAt[i] * reach;
            float tolerance = 0.05f + 0.04f * Mathf.Abs(offset); // a grade change of 4% across it
            float distance = hit.distance;
            if (FindGround(anchor + hullForward * offset, -hullUp, length + tolerance, body, out RaycastHit side)
                && Mathf.Abs(side.distance - hit.distance) <= tolerance && Vector3.Dot(side.normal, hit.normal) > 0.995f)
                distance = side.distance;
            sum += distance;
        }
        float smoothed = sum / (EnvelopeAt.Length + 1);
        hit.point += -hullUp * (smoothed - hit.distance);
        hit.distance = smoothed;
    }

    private static bool FindGround(Vector3 origin, Vector3 direction, float distance, Rigidbody self, out RaycastHit best)
    {
        int count = Physics.RaycastNonAlloc(origin, direction, HitBuffer, distance, ~0, QueryTriggerInteraction.Ignore);
        best = default;
        float bestDistance = float.MaxValue;
        bool found = false;

        for (int i = 0; i < count; i++)
        {
            Collider hitCollider = HitBuffer[i].collider;
            if (hitCollider.attachedRigidbody == self || hitCollider.transform.IsChildOf(self.transform))
                continue;

            if (HitBuffer[i].distance < bestDistance)
            {
                bestDistance = HitBuffer[i].distance;
                best = HitBuffer[i];
                found = true;
            }
        }

        return found;
    }

    // A wheel is a thin disc, so of the two horizontal candidates the mesh is thinnest along
    // is its axle.
    private static Vector3 MeasureWorldAxleAxis(Bounds worldBounds, Transform wheelMesh, Vector3 hullUp)
    {
        Vector3 candidateA = Vector3.ProjectOnPlane(wheelMesh.right, hullUp).normalized;
        Vector3 candidateB = Vector3.ProjectOnPlane(wheelMesh.forward, hullUp).normalized;
        return WorldExtentAlongAxis(worldBounds, candidateA) < WorldExtentAlongAxis(worldBounds, candidateB) ? candidateA : candidateB;
    }

    private static float WorldExtentAlongAxis(Bounds worldBounds, Vector3 axis)
    {
        Vector3 center = worldBounds.center;
        Vector3 extents = worldBounds.extents;
        float min = float.MaxValue;
        float max = float.MinValue;

        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
        for (int z = -1; z <= 1; z += 2)
        {
            float projection = Vector3.Dot(center + new Vector3(extents.x * x, extents.y * y, extents.z * z), axis);
            min = Mathf.Min(min, projection);
            max = Mathf.Max(max, projection);
        }

        return max - min;
    }

    private static Bounds CalculateWorldBounds(Transform wheelMesh)
    {
        Renderer[] renderers = wheelMesh.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return new Bounds(wheelMesh.position, Vector3.one * 0.5f);

        Bounds worldBounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            worldBounds.Encapsulate(renderers[i].bounds);

        return worldBounds;
    }
}

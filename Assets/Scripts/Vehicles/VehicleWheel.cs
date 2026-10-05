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
    private const float FlatDrag = 2.5f; // m/s² of this wheel's share of the mass
    public bool IsGrounded { get; private set; }
    // How far the spring is squeezed right now (0 = hanging fully extended).
    public float Compression { get; private set; }
    public Vector3 SuspensionAnchor { get; private set; }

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

        float maxSpring = suspensionTravel * 2f;
        Vector3 anchor = transform.position + hullUp * suspensionTravel;
        SuspensionAnchor = anchor;

        IsGrounded = FindGround(anchor, -hullUp, maxSpring + RollingRadius, body, out RaycastHit hit);
        if (!IsGrounded)
        {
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
        float suspensionForce = springStrength * Mathf.Max(0f, compression - Kneel) + damperStrength * compressionSpeed;
        suspensionForce = Mathf.Clamp(suspensionForce, 0f, massShare * Physics.gravity.magnitude * 6f);
        body.AddForceAtPosition(hullUp * suspensionForce, anchor, ForceMode.Force);

        Vector3 wheelForward = Quaternion.AngleAxis(currentSteer, hullUp) * hullForward;
        wheelForward = Vector3.ProjectOnPlane(wheelForward, hit.normal).normalized;
        Vector3 wheelRight = Vector3.Cross(hit.normal, wheelForward).normalized;

        Vector3 contactVelocity = body.GetPointVelocity(hit.point);
        ForwardSpeed = Vector3.Dot(contactVelocity, wheelForward);
        float sideSpeed = Vector3.Dot(contactVelocity, wheelRight);
        rollingSpeed = ForwardSpeed;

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
    // the brake turn it, the road pulls its tread toward the ground's speed. The pull comes from
    // the slip between the two - rising to its peak at PeakSlip and falling off to SlideGrip of
    // it once the tire is sliding (spinning up, or locked) - so a wheel given more than its grip
    // spins, a hard-braked one locks (the anti-lock lets it go again), and a sliding tire loses
    // most of its sideways grip too. Worked out in substeps, the road's pull taken at the end of
    // each (semi-implicit): the tire is far stiffer than the wheel is heavy.
    public const float PeakSlip = 0.12f;
    private const float SlideGrip = 0.72f;
    private const float SlipReference = 2f; // m/s: slips are measured against at least this speed
    private const int SpinSubsteps = 6;

    // The tread's speed (m/s, + forward) and its slip against the ground (+ spinning, - locking).
    public float SurfaceSpeed { get; private set; }
    public float Slip { get; private set; }
    private bool surfaceKnown;

    // Starts again rolling with the ground (a new owner, the model switched).
    public void ResetSpin() => surfaceKnown = false;
    public float SurfaceSpeedOr(float ground) => surfaceKnown ? SurfaceSpeed : ground;

    // The road's pull as a share of the tire's limit, signed like the slip.
    private static float GripCurve(float slip)
    {
        float amount = Mathf.Abs(slip);
        float share = amount <= PeakSlip ? amount / PeakSlip : Mathf.Lerp(1f, SlideGrip, Mathf.InverseLerp(PeakSlip, 0.6f, amount));
        return Mathf.Sign(slip) * share;
    }

    // Step 2 of 2 in the wheel-speed model. spinMass: the wheel's (and its driveline's) turning
    // inertia as a mass at the tread (kg). Returns whether the traction control cut the engine.
    public bool ApplyTireForcesWithSpin(Rigidbody body, Vector3 hullUp, float driveForce, float brakeForce, float massShare, float dt,
        float pitchTransfer, float rollTransfer, float spinMass, bool tractionControl, bool antiLock)
    {
        spinMass = Mathf.Max(10f, spinMass);
        if (!surfaceKnown)
        {
            SurfaceSpeed = ForwardSpeed;
            surfaceKnown = true;
        }
        if (!IsGrounded)
        {
            // In the air: the engine spins it, the brake stops it.
            SurfaceSpeed += driveForce / spinMass * dt;
            SurfaceSpeed = Mathf.MoveTowards(SurfaceSpeed, 0f, brakeForce / spinMass * dt);
            Slip = 0f;
            rollingSpeed = SurfaceSpeed;
            return false;
        }

        if (IsFlat)
            brakeForce += FlatDrag * massShare; // the collapsed tire drags
        float limit = LongitudinalLimit * TractionScale;
        float ground = ForwardSpeed;
        float h = dt / SpinSubsteps;
        float pull = 0f;
        bool cut = false;
        for (int i = 0; i < SpinSubsteps; i++)
        {
            float tread = SurfaceSpeed;
            float reference = Mathf.Max(Mathf.Max(Mathf.Abs(ground), Mathf.Abs(tread)), SlipReference);
            float slip = (tread - ground) / reference;

            // Traction control: a driven wheel spinning past the peak gets less from the engine.
            float drive = driveForce;
            if (tractionControl && slip * drive > 0f && Mathf.Abs(slip) > PeakSlip * 1.5f)
            {
                drive *= 0.3f;
                cut = true;
            }
            // Anti-lock: a braked wheel locking up has its brake let off for a moment.
            float brake = brakeForce;
            if (antiLock && slip * ground < 0f && Mathf.Abs(slip) > PeakSlip * 1.5f && Mathf.Abs(ground) > 2f)
                brake *= 0.25f;

            float roadPull = limit * GripCurve(slip);
            float stiffness = Mathf.Abs(slip) <= PeakSlip ? limit / (PeakSlip * reference) : 0f;
            float inertia = spinMass + h * stiffness;
            float next = tread + h * (drive - roadPull) / inertia;
            // The brake turns against the tread: it can stop it, not turn it back.
            float stopping = h * brake / inertia;
            next = Mathf.Abs(next) <= stopping ? 0f : next - Mathf.Sign(next) * stopping;
            SurfaceSpeed = next;

            float after = (next - ground) / Mathf.Max(Mathf.Max(Mathf.Abs(ground), Mathf.Abs(next)), SlipReference);
            pull += limit * GripCurve(after);
            Slip = after;
        }

        float longitudinal = pull / SpinSubsteps;
        // Never more in one physics step than brings the ground's speed to the tread's (the
        // hull moves only after the step - more would overshoot and shake the bus).
        float most = Mathf.Abs(SurfaceSpeed - ground) * massShare / dt;
        longitudinal = Mathf.Clamp(longitudinal, -most, most);

        // A sliding tire (spinning or locked) keeps little of its sideways grip.
        LateralScale *= Mathf.Lerp(1f, 0.4f, Mathf.InverseLerp(0.2f, 0.7f, Mathf.Abs(Slip)));
        rollingSpeed = SurfaceSpeed;

        float heightToCenterOfMass = Vector3.Dot(body.worldCenterOfMass - contactPoint, hullUp);
        Vector3 longitudinalPoint = contactPoint + hullUp * heightToCenterOfMass * (1f - Mathf.Clamp01(pitchTransfer));
        Vector3 lateralPoint = contactPoint + hullUp * heightToCenterOfMass * (1f - Mathf.Clamp01(rollTransfer));
        body.AddForceAtPosition(contactForward * longitudinal, longitudinalPoint, ForceMode.Force);
        body.AddForceAtPosition(contactRight * (pendingLateral * LateralScale), lateralPoint, ForceMode.Force);
        return cut;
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

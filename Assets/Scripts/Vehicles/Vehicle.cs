using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

// Simple arcade driving (Rigidbody + manual accel/turn, no WheelCollider), matching the
// project's existing lightweight movement style (PlayerController doesn't use physics-based
// movement either). Enter/exit and driver authority mirror PickupInteractable's
// held/ownership pattern: a NetworkVariable<ulong> tracks the driver, ownership transfers to
// them so their input authoritatively drives the Rigidbody locally and NetworkTransform
// replicates the result to everyone else.
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NetworkTransform))]
public class Vehicle : Interactable
{
    public const ulong UnoccupiedSentinel = ulong.MaxValue;

    [Header("Driving")]
    [SerializeField] private float motorForce = 3000f;
    [SerializeField] private float brakeForce = 4000f;
    [SerializeField] private float maxSpeed = 12f;
    [SerializeField] private float maxSteerAngle = 35f;
    [SerializeField] private float steerSpeed = 90f;
    // Offset applied on top of the hull collider's own center (not the Rigidbody's
    // transform origin, which sits far from the visible hull - see Awake). Only the height
    // needs pulling down toward the wheels/floor for stability; x/z default to the hull's
    // own center since the vehicle should balance about its visual middle.
    [SerializeField] private Vector3 centerOfMassOffset = new Vector3(0f, -1.2f, 0f);

    [Header("Seating")]
    [SerializeField] private Transform driverSeat;
    [SerializeField] private Transform exitPoint;

    [Header("Wheels (steerable front wheel(s) turn; all wheels spin)")]
    [SerializeField] private VehicleWheel[] steerableWheels;
    [SerializeField] private VehicleWheel[] allWheels;

    private readonly NetworkVariable<ulong> driverClientId = new NetworkVariable<ulong>(
        UnoccupiedSentinel,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private Rigidbody body;
    private InputSystem_Actions inputActions;
    private PlayerController currentDriverController;
    private Vector2 driveInput;
    private float currentSteerAngle;

    public bool IsOccupied => driverClientId.Value != UnoccupiedSentinel;
    public bool IsDrivenByLocalPlayer => IsOccupied && NetworkManager.Singleton != null && driverClientId.Value == NetworkManager.Singleton.LocalClientId;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();

        // The Rigidbody's transform origin sits at the model's raw import pivot, which is
        // nowhere near the visible hull (the hull's BoxCollider is centered several meters
        // away from local (0,0,0) - see PlayerSceneSetup.SetupBusModel). Defaulting
        // centerOfMass to (0,0,0) - or any small offset from it - put the effective mass
        // point far outside the physical bus body, a huge lever arm that tipped the bus
        // over the instant physics started simulating it. Anchoring to the collider's own
        // center first, then applying the (mostly vertical) offset on top, keeps the mass
        // point inside the hull regardless of where the import pivot happened to land.
        BoxCollider hullCollider = GetComponent<BoxCollider>();
        Vector3 hullCenter = hullCollider != null ? hullCollider.center : Vector3.zero;
        body.centerOfMass = hullCenter + centerOfMassOffset;

        inputActions = new InputSystem_Actions();
    }

    public override void OnNetworkSpawn()
    {
        driverClientId.OnValueChanged += HandleDriverChanged;
        ApplyDriverState(driverClientId.Value);
    }

    public override void OnNetworkDespawn()
    {
        driverClientId.OnValueChanged -= HandleDriverChanged;
        DisableLocalDrivingInput();
    }

    protected override void OnOwnershipChanged(ulong previous, ulong current)
    {
        base.OnOwnershipChanged(previous, current);
        ApplyPhysicsAuthority();
    }

    // Same key both drives and exits - E while unoccupied enters, E while already the
    // driver of this vehicle exits, matching the request that one button does both.
    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player == null)
            return;

        if (!IsOccupied)
        {
            RequestEnterServerRpc();
            return;
        }

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager != null && driverClientId.Value == networkManager.LocalClientId)
            RequestExitServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void RequestEnterServerRpc(RpcParams rpcParams = default)
    {
        if (IsOccupied)
            return;

        ulong requesterId = rpcParams.Receive.SenderClientId;
        NetworkObject.ChangeOwnership(requesterId);
        driverClientId.Value = requesterId;
    }

    [Rpc(SendTo.Server)]
    private void RequestExitServerRpc(RpcParams rpcParams = default)
    {
        if (driverClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        driverClientId.Value = UnoccupiedSentinel;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }

    private void HandleDriverChanged(ulong previous, ulong current)
    {
        ApplyDriverState(current);
    }

    private void ApplyDriverState(ulong driver)
    {
        ApplyPhysicsAuthority();

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return;

        PlayerController localPlayer = networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
        if (localPlayer == null)
            return;

        bool localIsDriver = driver == networkManager.LocalClientId;

        if (localIsDriver)
        {
            currentDriverController = localPlayer;
            localPlayer.EnterVehicle(this, driverSeat);
            EnableLocalDrivingInput();
        }
        else if (currentDriverController == localPlayer)
        {
            // This client just lost driver status (exited or was reassigned) - hand the
            // player back their normal movement at the exit point.
            currentDriverController = null;
            DisableLocalDrivingInput();
            localPlayer.ExitVehicle(exitPoint != null ? exitPoint.position : transform.position);
        }
    }

    private void EnableLocalDrivingInput()
    {
        inputActions.Player.Enable();
        inputActions.Player.Move.performed += OnDriveInput;
        inputActions.Player.Move.canceled += OnDriveInput;
        inputActions.Player.Interact.performed += OnExitPressed;
    }

    private void DisableLocalDrivingInput()
    {
        inputActions.Player.Move.performed -= OnDriveInput;
        inputActions.Player.Move.canceled -= OnDriveInput;
        inputActions.Player.Interact.performed -= OnExitPressed;
        inputActions.Player.Disable();
        driveInput = Vector2.zero;
    }

    private void OnDriveInput(InputAction.CallbackContext context)
    {
        driveInput = context.ReadValue<Vector2>();
    }

    private void OnExitPressed(InputAction.CallbackContext context)
    {
        RequestExitServerRpc();
    }

    private void ApplyPhysicsAuthority()
    {
        if (body == null)
            return;

        // Only the driver's own client simulates the vehicle's Rigidbody - everyone else
        // (including the server, if the driver isn't the host) gets it kinematic and just
        // reads the NetworkTransform-replicated result, same split PickupInteractable uses.
        body.isKinematic = !IsOwner;
    }

    private void FixedUpdate()
    {
        if (!IsOwner || !IsOccupied)
            return;

        float targetSteerAngle = driveInput.x * maxSteerAngle;
        currentSteerAngle = Mathf.MoveTowards(currentSteerAngle, targetSteerAngle, steerSpeed * Time.fixedDeltaTime);

        Vector3 forward = -transform.right; // bus model's visual front faces local -X (wheels spread along X, but the front of the mesh points this way - confirmed by reported forward/back feeling reversed at +X)
        float forwardSpeed = Vector3.Dot(body.linearVelocity, forward);

        if (Mathf.Abs(driveInput.y) > 0.01f)
        {
            float desiredSpeed = driveInput.y * maxSpeed;
            if (Mathf.Sign(desiredSpeed) != Mathf.Sign(forwardSpeed) && Mathf.Abs(forwardSpeed) > 0.1f)
                body.AddForce(-forward * Mathf.Sign(forwardSpeed) * brakeForce * Time.fixedDeltaTime, ForceMode.Acceleration);
            else if (Mathf.Abs(forwardSpeed) < maxSpeed)
                body.AddForce(forward * driveInput.y * motorForce * Time.fixedDeltaTime, ForceMode.Acceleration);
        }
        else if (Mathf.Abs(forwardSpeed) > 0.05f)
        {
            body.AddForce(-forward * Mathf.Sign(forwardSpeed) * brakeForce * 0.3f * Time.fixedDeltaTime, ForceMode.Acceleration);
        }

        // Steering only takes effect while rolling, like a real vehicle - and scales down
        // at speed so it doesn't spin in place at low speed then snap wildly at high speed.
        //
        // Rotating around the vehicle's own up axis (not a raw local Y-Euler pre/post-
        // multiplied onto body.rotation) keeps the turn direction tied to the actual
        // "forward" vector above instead of Unity's local +Z/+X convention, which doesn't
        // match this model (its visual front is local -X, not local +Z) and was turning
        // the bus the wrong way for a given steering input.
        if (Mathf.Abs(forwardSpeed) > 0.1f)
        {
            // Confirmed backwards in testing after the first sign attempt (A/left steered
            // right and vice versa) - flipped here rather than re-deriving the geometry
            // analytically again, since that reasoning was wrong twice already.
            float turnDirection = Mathf.Sign(forwardSpeed);
            float turnRate = (currentSteerAngle / maxSteerAngle) * turnDirection * 40f;
            body.MoveRotation(Quaternion.AngleAxis(turnRate * Time.fixedDeltaTime, transform.up) * body.rotation);
        }

        UpdateWheelVisuals(forwardSpeed);
    }

    private void UpdateWheelVisuals(float forwardSpeed)
    {
        if (steerableWheels != null)
        {
            foreach (VehicleWheel wheel in steerableWheels)
            {
                if (wheel != null)
                    wheel.SetSteerAngle(currentSteerAngle);
            }
        }

        if (allWheels != null)
        {
            float distanceDelta = forwardSpeed * Time.fixedDeltaTime;
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel != null)
                    wheel.Spin(distanceDelta);
            }
        }
    }
}

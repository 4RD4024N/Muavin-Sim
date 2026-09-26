using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[RequireComponent(typeof(CharacterController))]
public class PlayerController : NetworkBehaviour
{
    private enum CameraMode
    {
        Fps,
        Tps,
        LockedTps,
    }

    [SerializeField] private float moveSpeed = 5f;
    [SerializeField] private float sprintSpeed = 8f;
    [SerializeField] private float crouchSpeed = 2.5f;
    [SerializeField] private float rotationSpeed = 10f;
    [SerializeField] private float gravity = -9.81f;
    [SerializeField] private float jumpHeight = 1.2f;
    [SerializeField] private float crouchHeight = 1f;
    [SerializeField] private float interactRange = 3f;
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Transform visualBody;
    [SerializeField] private GameObject cameraRigRoot;
    [SerializeField] private GameObject interactionPromptRoot;
    [SerializeField] private Text interactionPromptText;

    [Header("Pickup / Throw (E to pick up, hold G to charge a throw, tap G to drop)")]
    [SerializeField] private Transform holdPoint;
    [SerializeField] private float minThrowForce = 4f;
    [SerializeField] private float maxThrowForce = 18f;
    [SerializeField] private float maxChargeTime = 3f;
    [SerializeField] private float chargeFillDuration = 1.5f;
    [SerializeField] private float maxThrowCooldown = 3f;
    [SerializeField] private float tapDropThreshold = 0.15f;
    [SerializeField] private float maxChargeBarShake = 8f;
    [SerializeField] private GameObject throwChargeBarRoot;
    [SerializeField] private Image throwChargeBarFill;
    [SerializeField] private RectTransform throwChargeBarRect;

    [Header("Camera Views (V to cycle: FPS -> TPS -> Locked TPS)")]
    [SerializeField] private CameraMode cameraMode = CameraMode.LockedTps;
    [SerializeField] private float mouseSensitivity = 3f;
    [SerializeField] private float minPitch = -60f;
    [SerializeField] private float maxPitch = 75f;
    [SerializeField] private Vector3 fpsCameraLocalPosition = new Vector3(0f, 0f, 0.15f);
    [SerializeField] private Vector3 tpsCameraLocalPosition = new Vector3(0f, 0.4f, -6f);
    [SerializeField] private Vector3 lockedTpsCameraLocalPosition = new Vector3(0f, 2f, -6f);
    [SerializeField] private Vector3 lockedTpsCameraLocalEuler = new Vector3(15f, 0f, 0f);

    // The walking-player TPS offsets above are far too close for a vehicle the size of the
    // bus - applied at the driver seat they'd sit the camera almost inside the hull. Driving
    // gets its own locked TPS-style offset (pulled back and up) so the whole vehicle is
    // actually visible, restoring the player's own camera mode on exit.
    [Header("Vehicle Driving Camera (locked TPS view, scaled for vehicle size)")]
    [SerializeField] private Vector3 vehicleCameraLocalPosition = new Vector3(0f, 4f, -12f);
    [SerializeField] private Vector3 vehicleCameraLocalEuler = new Vector3(18f, 0f, 0f);

    private readonly NetworkVariable<bool> netIsCrouching = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);

    private CharacterController controller;
    private NetworkTransform networkTransform;
    private InputSystem_Actions inputActions;
    private Renderer[] visualBodyRenderers;
    private Vector3 verticalVelocity;
    private Vector2 moveInput;
    private Vector2 lookInput;
    private bool sprintHeld;
    private bool jumpQueued;
    private bool isCrouching;
    private float standingHeight;
    private Vector3 standingCenter;
    private float standingCameraRigLocalY;
    private Interactable currentInteractable;
    private float yaw;
    private float pitch = 15f;

    [Header("Baggage Placement (left click to place while holding a bag)")]
    [SerializeField] private float placementRange = 4f;

    private PickupInteractable heldPickup;
    private BaggagePickup heldBaggage;
    private int baggageRotationSteps;
    private BaggageCompartment aimedCompartment;
    private Vector3Int aimedOrigin;
    private bool aimedPlacementValid;
    private bool dropButtonHeld;
    private bool throwCommitted;
    private float chargeTime;
    private float committedCooldownRemaining;
    private Vector2 chargeBarRestPosition;

    private Vehicle drivingVehicle;
    private bool uiFocusLocked;

    public float MouseSensitivity
    {
        get => mouseSensitivity;
        set => mouseSensitivity = Mathf.Clamp(value, 0.1f, 20f);
    }

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        networkTransform = GetComponent<NetworkTransform>();
        inputActions = new InputSystem_Actions();

        standingHeight = controller.height;
        standingCenter = controller.center;
        if (cameraRigRoot != null)
            standingCameraRigLocalY = cameraRigRoot.transform.localPosition.y;
        if (visualBody != null)
            visualBodyRenderers = visualBody.GetComponentsInChildren<Renderer>(true);

        if (throwChargeBarRect != null)
            chargeBarRestPosition = throwChargeBarRect.anchoredPosition;

        yaw = transform.eulerAngles.y;
    }

    public override void OnNetworkSpawn()
    {
        netIsCrouching.OnValueChanged += HandleCrouchChanged;
        HandleCrouchChanged(netIsCrouching.Value, netIsCrouching.Value);

        if (!IsOwner)
        {
            if (cameraRigRoot != null)
                cameraRigRoot.SetActive(false);
            if (interactionPromptRoot != null)
                interactionPromptRoot.SetActive(false);
            if (throwChargeBarRoot != null)
                throwChargeBarRoot.SetActive(false);
            return;
        }

        if (cameraRigRoot != null)
            cameraRigRoot.SetActive(true);

        ApplyCameraMode();

        inputActions.Player.Enable();
        inputActions.Player.Move.performed += OnMove;
        inputActions.Player.Move.canceled += OnMove;
        inputActions.Player.Look.performed += OnLook;
        inputActions.Player.Look.canceled += OnLook;
        inputActions.Player.Sprint.performed += ctx => sprintHeld = true;
        inputActions.Player.Sprint.canceled += ctx => sprintHeld = false;
        inputActions.Player.Jump.performed += ctx => jumpQueued = true;
        inputActions.Player.Crouch.performed += OnCrouch;
        inputActions.Player.Interact.performed += OnInteract;
        inputActions.Player.ChangeCameraView.performed += OnChangeCameraView;
        inputActions.Player.Drop.started += OnDropStarted;
        inputActions.Player.Drop.canceled += OnDropCanceled;
        inputActions.Player.Attack.performed += OnPlaceBaggage;
        inputActions.Player.Retrieve.performed += OnRetrieveBaggage;
        inputActions.Player.RotateBaggageCW.performed += OnRotateBaggageCW;
        inputActions.Player.RotateBaggageCCW.performed += OnRotateBaggageCCW;

        if (throwChargeBarRoot != null)
            throwChargeBarRoot.SetActive(false);
    }

    public override void OnNetworkDespawn()
    {
        netIsCrouching.OnValueChanged -= HandleCrouchChanged;

        if (!IsOwner)
            return;

        inputActions.Player.Move.performed -= OnMove;
        inputActions.Player.Move.canceled -= OnMove;
        inputActions.Player.Look.performed -= OnLook;
        inputActions.Player.Look.canceled -= OnLook;
        inputActions.Player.Crouch.performed -= OnCrouch;
        inputActions.Player.Interact.performed -= OnInteract;
        inputActions.Player.ChangeCameraView.performed -= OnChangeCameraView;
        inputActions.Player.Drop.started -= OnDropStarted;
        inputActions.Player.Drop.canceled -= OnDropCanceled;
        inputActions.Player.Attack.performed -= OnPlaceBaggage;
        inputActions.Player.Retrieve.performed -= OnRetrieveBaggage;
        inputActions.Player.RotateBaggageCW.performed -= OnRotateBaggageCW;
        inputActions.Player.RotateBaggageCCW.performed -= OnRotateBaggageCCW;
        inputActions.Player.Disable();
    }

    private void OnCrouch(InputAction.CallbackContext context)
    {
        netIsCrouching.Value = !netIsCrouching.Value;
    }

    private void HandleCrouchChanged(bool previous, bool current)
    {
        isCrouching = current;

        float targetHeight = isCrouching ? crouchHeight : standingHeight;
        controller.height = targetHeight;
        controller.center = new Vector3(standingCenter.x, targetHeight * 0.5f, standingCenter.z);

        if (visualBody != null)
        {
            // visualBody's pivot sits at ground level (feet), so scaling it vertically
            // shortens the whole rig toward the ground without distorting proportions
            // or needing per-limb bending.
            float heightRatio = targetHeight / standingHeight;
            visualBody.localScale = new Vector3(1f, heightRatio, 1f);
        }

        if (cameraRigRoot != null)
        {
            // Drop the camera by the same amount the collider shrinks, so crouching
            // actually lowers the view instead of leaving it floating at standing height.
            Vector3 rigLocalPosition = cameraRigRoot.transform.localPosition;
            rigLocalPosition.y = standingCameraRigLocalY - (standingHeight - targetHeight);
            cameraRigRoot.transform.localPosition = rigLocalPosition;
        }
    }

    private void OnInteract(InputAction.CallbackContext context)
    {
        // Holding a coded bag and looking at the passenger it belongs to delivers it
        // instead of opening their ticket - checked here (not inside
        // PassengerTicketHolder.Interact) because it depends on what's in the player's
        // hands, which only PlayerController knows.
        if (currentInteractable is PassengerTicketHolder ticketHolder &&
            heldPickup != null && heldBaggage != null && heldBaggage.DeliveryCode != 0 &&
            ticketHolder.Ticket.FindUndeliveredSlot(heldBaggage.DeliveryCode) >= 0)
        {
            heldPickup.RequestDeliver(new NetworkObjectReference(ticketHolder.NetworkObject), heldBaggage.DeliveryCode);
            return;
        }

        if (currentInteractable != null)
            currentInteractable.Interact(gameObject);
        else if (heldPickup != null)
            heldPickup.Use(gameObject);
    }

    public Transform HoldPoint => holdPoint;

    // Only requests the pickup here - PickupInteractable owns the actual attach/
    // detach and physics state once the server confirms who's holding it, so every
    // client (including this one) reacts through the same networked state change.
    public void BeginPickUp(PickupInteractable pickup)
    {
        if (pickup == null || heldPickup != null)
            return;

        pickup.RequestPickUp();
    }

    public void NotifyHoldingPickup(PickupInteractable pickup)
    {
        heldPickup = pickup;
        heldBaggage = pickup != null ? pickup.GetComponent<BaggagePickup>() : null;
        baggageRotationSteps = 0;

        // No-ops for a fresh (never-placed) pickup - only matters when this is a bag being
        // taken back out of a compartment via Retrieve (R), which needs to free its grid
        // cells now that it's no longer sitting there.
        if (heldBaggage != null && heldBaggage.IsPlacedInCompartment)
            heldBaggage.MarkRetrieved();
    }

    public void NotifyReleasedPickup(PickupInteractable pickup)
    {
        if (heldPickup != pickup)
            return;

        heldPickup = null;
        heldBaggage = null;
        ClearAimedCompartment();
    }

    // PageUp/PageDown spin the held bag 90 degrees at a time around the vertical axis
    // while it's in hand, so a long item can be turned to fit a narrower gap before placing.
    private void OnRotateBaggageCW(InputAction.CallbackContext context) => RotateHeldBaggage(1);

    private void OnRotateBaggageCCW(InputAction.CallbackContext context) => RotateHeldBaggage(-1);

    private void RotateHeldBaggage(int steps)
    {
        if (heldPickup == null || heldBaggage == null)
            return;

        baggageRotationSteps = ((baggageRotationSteps + steps) % 4 + 4) % 4;
        heldPickup.transform.localRotation = HeldBaggageRotation;
    }

    private Quaternion HeldBaggageRotation => Quaternion.Euler(0f, baggageRotationSteps * 90f, 0f);

    // The footprint used for grid fit checks and placement - swapped on odd rotation steps
    // since a 90-degree turn exchanges the item's x/y grid extents.
    private Vector3Int HeldBaggageFootprint
    {
        get
        {
            Vector3Int size = heldBaggage.Data.gridSize;
            return baggageRotationSteps % 2 == 0 ? size : new Vector3Int(size.y, size.x, size.z);
        }
    }

    private void OnDropStarted(InputAction.CallbackContext context)
    {
        if (heldPickup == null || throwCommitted)
            return;

        dropButtonHeld = true;
        chargeTime = 0f;
    }

    private void OnDropCanceled(InputAction.CallbackContext context)
    {
        dropButtonHeld = false;

        if (heldPickup == null)
            return;

        if (throwCommitted)
        {
            // Releasing during the post-max "last chance" cooldown ends it early
            // and throws right away, instead of waiting out the full window.
            throwCommitted = false;
            committedCooldownRemaining = 0f;
            ExecuteThrow(maxThrowForce);
            return;
        }

        ResolveChargeRelease();
    }

    private void ResolveChargeRelease()
    {
        float releasedChargeTime = chargeTime;
        chargeTime = 0f;
        HideChargeBar();

        if (releasedChargeTime < tapDropThreshold)
        {
            DropHeldObject();
            return;
        }

        float powerFraction = Mathf.Clamp01(releasedChargeTime / maxChargeTime);
        ExecuteThrow(Mathf.Lerp(minThrowForce, maxThrowForce, powerFraction));
    }

    private void UpdateThrowCharge(float deltaTime)
    {
        if (heldPickup == null)
        {
            dropButtonHeld = false;
            throwCommitted = false;
            chargeTime = 0f;
            HideChargeBar();
            return;
        }

        if (throwCommitted)
        {
            committedCooldownRemaining -= deltaTime;
            UpdateChargeBarVisual(1f, 1f);
            if (committedCooldownRemaining <= 0f)
            {
                throwCommitted = false;
                ExecuteThrow(maxThrowForce);
            }
            return;
        }

        if (!dropButtonHeld)
        {
            HideChargeBar();
            return;
        }

        chargeTime += deltaTime;
        if (chargeTime >= maxChargeTime)
        {
            chargeTime = maxChargeTime;
            dropButtonHeld = false;
            throwCommitted = true;
            committedCooldownRemaining = maxThrowCooldown;
            UpdateChargeBarVisual(1f, 1f);
            return;
        }

        float fillFraction = Mathf.Clamp01(chargeTime / chargeFillDuration);
        float redPhase = chargeFillDuration >= maxChargeTime
            ? 0f
            : Mathf.Clamp01((chargeTime - chargeFillDuration) / (maxChargeTime - chargeFillDuration));
        UpdateChargeBarVisual(fillFraction, redPhase);
    }

    private void UpdateChargeBarVisual(float fillAmount, float redPhase)
    {
        if (throwChargeBarRoot != null && !throwChargeBarRoot.activeSelf)
            throwChargeBarRoot.SetActive(true);

        if (throwChargeBarFill != null)
        {
            throwChargeBarFill.fillAmount = fillAmount;
            throwChargeBarFill.color = Color.Lerp(Color.green, Color.red, redPhase);
        }

        if (throwChargeBarRect != null)
        {
            Vector2 shakeOffset = redPhase > 0f
                ? Random.insideUnitCircle * maxChargeBarShake * redPhase
                : Vector2.zero;
            throwChargeBarRect.anchoredPosition = chargeBarRestPosition + shakeOffset;
        }
    }

    private void HideChargeBar()
    {
        if (throwChargeBarRoot != null)
            throwChargeBarRoot.SetActive(false);
        if (throwChargeBarRect != null)
            throwChargeBarRect.anchoredPosition = chargeBarRestPosition;
    }

    // Only asks PickupInteractable to release - it runs the actual physics server-side
    // (via a ServerRpc) so every client sees the identical drop/throw trajectory
    // instead of each one simulating its own local guess.
    private void DropHeldObject()
    {
        if (heldPickup == null)
            return;

        Vector3 dropDirection = cameraTransform != null ? cameraTransform.forward : transform.forward;
        heldPickup.RequestRelease(dropDirection * 1.5f);
    }

    private void ExecuteThrow(float force)
    {
        if (heldPickup == null)
            return;

        Vector3 throwDirection = cameraTransform != null ? cameraTransform.forward : transform.forward;
        heldPickup.RequestRelease(throwDirection * force);
    }

    public void ResetPosition()
    {
        if (!IsOwner)
            return;

        Vector3 resetPosition = new Vector3(0f, 2f, 0f);

        controller.enabled = false;
        if (networkTransform != null)
            networkTransform.Teleport(resetPosition, transform.rotation, transform.localScale);
        else
            transform.position = resetPosition;
        verticalVelocity = Vector3.zero;
        controller.enabled = true;
    }

    // Parks the player in the driver seat and hands driving input to the Vehicle, which
    // binds its own copy of Move/Interact - Interact is disabled here so E doesn't fire
    // both this component's OnInteract and the Vehicle's own exit handler on the same
    // press. Look stays enabled (and Update() keeps applying free-look every frame while
    // driving) so the driver can still look around with the mouse.
    //
    // Parents to the vehicle's own root transform, not the seat child directly - Netcode's
    // NetworkObject.OnTransformParentChanged requires the *immediate* parent to carry a
    // NetworkObject component (it does not search up the hierarchy for one), and the seat
    // is a plain child Transform without its own NetworkObject.
    public void EnterVehicle(Vehicle vehicle, Transform seat)
    {
        if (!IsOwner || drivingVehicle != null || vehicle == null)
            return;

        drivingVehicle = vehicle;
        verticalVelocity = Vector3.zero;
        moveInput = Vector2.zero;

        controller.enabled = false;
        transform.SetParent(vehicle.transform, true);
        if (seat != null)
            transform.SetPositionAndRotation(seat.position, seat.rotation);

        inputActions.Player.Interact.Disable();

        // The player's own FPS/TPS/LockedTps offsets are tuned for a walking human and
        // would sit the camera almost inside the bus's hull at the driver seat, so driving
        // gets its own locked, pulled-back base offset instead (restored on exit). Free-look
        // still rotates cameraRigRoot on top of this base position every frame in Update().
        yaw = transform.eulerAngles.y;
        pitch = 15f;
        if (cameraRigRoot != null)
            cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        if (cameraTransform != null)
        {
            cameraTransform.localPosition = vehicleCameraLocalPosition;
            cameraTransform.localRotation = Quaternion.Euler(vehicleCameraLocalEuler);
        }

        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(false);
    }

    public void ExitVehicle(Vector3 exitWorldPosition)
    {
        if (!IsOwner || drivingVehicle == null)
            return;

        drivingVehicle = null;

        transform.SetParent(null, true);
        transform.position = exitWorldPosition;
        controller.enabled = true;

        inputActions.Player.Enable();

        // Resync free-look yaw/pitch to the player's actual facing (same reasoning as
        // OnChangeCameraView's LockedTps->free-look transition) before restoring whichever
        // camera mode was active before driving, so there's no snap on the first frame out.
        yaw = transform.eulerAngles.y;
        pitch = 15f;
        ApplyCameraMode();

        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(false);
    }

    // Used by full-screen UI (TicketMenu) that wants the mouse to only drive the on-screen
    // panel instead of also spinning the player's camera underneath it - lighter than
    // EnterVehicle/ExitVehicle's full state swap since nothing about the player's position
    // or camera mode needs to change, just movement/look input needs to stop for a moment.
    public void SetUiFocusLocked(bool locked)
    {
        if (!IsOwner || uiFocusLocked == locked)
            return;

        uiFocusLocked = locked;
        moveInput = Vector2.zero;

        if (locked)
            inputActions.Player.Disable();
        else
            inputActions.Player.Enable();
    }

    private void OnMove(InputAction.CallbackContext context)
    {
        moveInput = context.ReadValue<Vector2>();
    }

    private void OnLook(InputAction.CallbackContext context)
    {
        lookInput = context.ReadValue<Vector2>();
    }

    private void OnChangeCameraView(InputAction.CallbackContext context)
    {
        CameraMode previousMode = cameraMode;
        cameraMode = cameraMode switch
        {
            CameraMode.Fps => CameraMode.Tps,
            CameraMode.Tps => CameraMode.LockedTps,
            _ => CameraMode.Fps,
        };

        if (previousMode == CameraMode.LockedTps)
        {
            // The rig's rotation just followed the player automatically while locked,
            // so the free-look yaw/pitch are stale - resync them to avoid a camera snap.
            yaw = transform.eulerAngles.y;
            pitch = 15f;
        }

        ApplyCameraMode();
    }

    private void ApplyCameraMode()
    {
        if (cameraTransform != null)
        {
            switch (cameraMode)
            {
                case CameraMode.Fps:
                    cameraTransform.localPosition = fpsCameraLocalPosition;
                    cameraTransform.localRotation = Quaternion.identity;
                    break;
                case CameraMode.Tps:
                    cameraTransform.localPosition = tpsCameraLocalPosition;
                    cameraTransform.localRotation = Quaternion.identity;
                    break;
                case CameraMode.LockedTps:
                    cameraTransform.localPosition = lockedTpsCameraLocalPosition;
                    cameraTransform.localRotation = Quaternion.Euler(lockedTpsCameraLocalEuler);
                    break;
            }
        }

        if (cameraMode == CameraMode.LockedTps && cameraRigRoot != null)
            cameraRigRoot.transform.localRotation = Quaternion.identity;

        if (visualBodyRenderers != null)
        {
            bool visible = cameraMode != CameraMode.Fps;
            foreach (Renderer renderer in visualBodyRenderers)
            {
                if (renderer != null)
                    renderer.enabled = visible;
            }
        }
    }

    private void Update()
    {
        if (!IsOwner)
            return;

        // A full-screen UI (TicketMenu) wants exclusive use of the mouse - freeze
        // completely rather than falling through to the movement/look code below, which
        // would otherwise keep reading whatever moveInput/lookInput was captured right
        // before the input map got disabled.
        if (uiFocusLocked)
            return;

        // Movement/CharacterController is disabled while driving (the controller itself is
        // disabled while parked in the driver seat - calling Move on it would throw), but
        // the driver can still look around freely, same free-look math as Fps/Tps just
        // applied on top of the vehicle's fixed base camera position instead of walking.
        if (drivingVehicle != null)
        {
            yaw += lookInput.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - lookInput.y * mouseSensitivity, minPitch, maxPitch);

            if (cameraRigRoot != null)
                cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            return;
        }

        bool freeLook = cameraMode == CameraMode.Fps || cameraMode == CameraMode.Tps;
        if (freeLook)
        {
            yaw += lookInput.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - lookInput.y * mouseSensitivity, minPitch, maxPitch);

            if (cameraRigRoot != null)
                cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        bool isGrounded = controller.isGrounded;
        if (isGrounded && verticalVelocity.y < 0f)
            verticalVelocity.y = -2f;

        Vector3 inputDirection = new Vector3(moveInput.x, 0f, moveInput.y);
        inputDirection = Vector3.ClampMagnitude(inputDirection, 1f);

        Vector3 moveDirection = Vector3.zero;
        if (inputDirection.sqrMagnitude > 0.0001f)
        {
            Vector3 forward = cameraTransform != null ? cameraTransform.forward : Vector3.forward;
            Vector3 right = cameraTransform != null ? cameraTransform.right : Vector3.right;
            forward.y = 0f;
            right.y = 0f;
            forward.Normalize();
            right.Normalize();

            moveDirection = forward * inputDirection.z + right * inputDirection.x;
        }

        if (cameraMode == CameraMode.Fps)
        {
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }
        else if (moveDirection.sqrMagnitude > 0.0001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(moveDirection);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, rotationSpeed * Time.deltaTime);
        }

        float currentSpeed = isCrouching ? crouchSpeed : (sprintHeld ? sprintSpeed : moveSpeed);
        controller.Move(moveDirection * currentSpeed * Time.deltaTime);

        if (jumpQueued && isGrounded)
        {
            verticalVelocity.y = Mathf.Sqrt(jumpHeight * -2f * gravity);
        }
        jumpQueued = false;

        verticalVelocity.y += gravity * Time.deltaTime;
        controller.Move(verticalVelocity * Time.deltaTime);

        UpdateInteractionTarget();
        UpdateThrowCharge(Time.deltaTime);
        UpdateBaggagePlacementPreview();
    }

    // While holding a piece of baggage, aim resolves against BaggageCompartment colliders
    // (not the Interactable raycast above, which only cares about pickup/toggle prompts)
    // so the player can see the whole grid and exactly which cells the bag would occupy
    // before committing with Attack (left click).
    private void UpdateBaggagePlacementPreview()
    {
        if (heldBaggage == null || heldBaggage.Data == null)
        {
            ClearAimedCompartment();
            return;
        }

        BaggageCompartment hitCompartment = null;
        Vector3 hitPoint = default;

        if (cameraTransform != null &&
            Physics.Raycast(cameraTransform.position, cameraTransform.forward, out RaycastHit hitInfo, placementRange, ~0, QueryTriggerInteraction.Collide))
        {
            hitCompartment = hitInfo.collider.GetComponentInParent<BaggageCompartment>();
            hitPoint = hitInfo.point;
        }

        if (hitCompartment == null)
        {
            ClearAimedCompartment();
            return;
        }

        Vector3Int itemSize = HeldBaggageFootprint;
        Vector3Int column = hitCompartment.WorldToColumnOrigin(hitPoint, itemSize);
        bool valid = hitCompartment.TryGetPlacement(column, itemSize, out Vector3Int origin);

        if (!valid)
            origin = hitCompartment.ClampColumnAsOrigin(column, itemSize);

        if (aimedCompartment != null && aimedCompartment != hitCompartment)
            aimedCompartment.HidePreview();

        aimedCompartment = hitCompartment;
        aimedOrigin = origin;
        aimedPlacementValid = valid;
        aimedCompartment.ShowPreview(origin, itemSize, valid);
    }

    private void ClearAimedCompartment()
    {
        if (aimedCompartment != null)
            aimedCompartment.HidePreview();

        aimedCompartment = null;
        aimedPlacementValid = false;
    }

    private void OnPlaceBaggage(InputAction.CallbackContext context)
    {
        if (heldPickup == null || heldBaggage == null || heldBaggage.Data == null)
            return;

        if (aimedCompartment == null || !aimedPlacementValid)
            return;

        Vector3Int itemSize = HeldBaggageFootprint;
        Vector3 worldPosition = aimedCompartment.GridToWorld(aimedOrigin, itemSize);
        Quaternion worldRotation = aimedCompartment.transform.rotation * HeldBaggageRotation;

        aimedCompartment.PlaceHeldInstance(heldBaggage.Data, itemSize, aimedOrigin, heldPickup.gameObject, worldRotation);
        heldPickup.RequestPlace(worldPosition, worldRotation);

        NotifyReleasedPickup(heldPickup);
    }

    // R retrieves a placed bag back into hand - separate from E (Interact), which only
    // ever picks up bags that were never placed, so the two never fight over the same key.
    private void OnRetrieveBaggage(InputAction.CallbackContext context)
    {
        if (heldPickup != null)
            return;

        PickupInteractable target = currentInteractable as PickupInteractable;
        if (target == null || !target.IsPlaced)
            return;

        target.RequestRetrieve();
    }

    private void UpdateInteractionTarget()
    {
        Interactable hitInteractable = null;

        // Ignore triggers here - BaggageCompartment's AimCollider is a trigger spanning
        // the whole grid volume (used only by the placement-preview raycast below, which
        // opts into triggers explicitly), and with this project's global "Queries Hit
        // Triggers" setting on, a default raycast would hit that outer trigger shell
        // before ever reaching a placed bag's own collider behind it - making bags already
        // sitting in a compartment untargetable for E/R.
        if (cameraTransform != null &&
            Physics.Raycast(cameraTransform.position, cameraTransform.forward, out RaycastHit hitInfo, interactRange, ~0, QueryTriggerInteraction.Ignore))
        {
            hitInteractable = hitInfo.collider.GetComponentInParent<Interactable>();
        }

        if (hitInteractable == currentInteractable)
            return;

        currentInteractable = hitInteractable;

        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(currentInteractable != null);

        if (currentInteractable != null && interactionPromptText != null)
        {
            PickupInteractable pickupTarget = currentInteractable as PickupInteractable;
            interactionPromptText.text = pickupTarget != null && pickupTarget.IsPlaced
                ? "Press R to retrieve"
                : currentInteractable.Prompt;
        }
    }
}

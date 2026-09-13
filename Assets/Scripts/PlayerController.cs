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

    [Header("Camera Views (V to cycle: FPS -> TPS -> Locked TPS)")]
    [SerializeField] private CameraMode cameraMode = CameraMode.LockedTps;
    [SerializeField] private float mouseSensitivity = 3f;
    [SerializeField] private float minPitch = -60f;
    [SerializeField] private float maxPitch = 75f;
    [SerializeField] private Vector3 fpsCameraLocalPosition = new Vector3(0f, 0f, 0.15f);
    [SerializeField] private Vector3 tpsCameraLocalPosition = new Vector3(0f, 0.4f, -6f);
    [SerializeField] private Vector3 lockedTpsCameraLocalPosition = new Vector3(0f, 2f, -6f);
    [SerializeField] private Vector3 lockedTpsCameraLocalEuler = new Vector3(15f, 0f, 0f);

    private readonly NetworkVariable<bool> netIsCrouching = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);

    private CharacterController controller;
    private NetworkTransform networkTransform;
    private InputSystem_Actions inputActions;
    private Renderer visualBodyRenderer;
    private Vector3 verticalVelocity;
    private Vector2 moveInput;
    private Vector2 lookInput;
    private bool sprintHeld;
    private bool jumpQueued;
    private bool isCrouching;
    private float standingHeight;
    private Vector3 standingCenter;
    private Vector3 standingBodyScale;
    private Interactable currentInteractable;
    private float yaw;
    private float pitch = 15f;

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
        if (visualBody != null)
        {
            standingBodyScale = visualBody.localScale;
            visualBodyRenderer = visualBody.GetComponent<Renderer>();
        }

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
            float heightRatio = targetHeight / standingHeight;
            visualBody.localScale = new Vector3(standingBodyScale.x, standingBodyScale.y * heightRatio, standingBodyScale.z);
            visualBody.localPosition = new Vector3(visualBody.localPosition.x, targetHeight * 0.5f, visualBody.localPosition.z);
        }
    }

    private void OnInteract(InputAction.CallbackContext context)
    {
        if (currentInteractable != null)
            currentInteractable.Interact(gameObject);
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

        if (visualBodyRenderer != null)
            visualBodyRenderer.enabled = cameraMode != CameraMode.Fps;
    }

    private void Update()
    {
        if (!IsOwner)
            return;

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
    }

    private void UpdateInteractionTarget()
    {
        Interactable hitInteractable = null;

        if (cameraTransform != null &&
            Physics.Raycast(cameraTransform.position, cameraTransform.forward, out RaycastHit hitInfo, interactRange))
        {
            hitInteractable = hitInfo.collider.GetComponentInParent<Interactable>();
        }

        if (hitInteractable == currentInteractable)
            return;

        currentInteractable = hitInteractable;

        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(currentInteractable != null);

        if (currentInteractable != null && interactionPromptText != null)
            interactionPromptText.text = currentInteractable.Prompt;
    }
}

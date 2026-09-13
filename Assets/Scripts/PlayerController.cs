using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[RequireComponent(typeof(CharacterController))]
public class PlayerController : MonoBehaviour
{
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
    [SerializeField] private GameObject interactionPromptRoot;
    [SerializeField] private Text interactionPromptText;

    private CharacterController controller;
    private InputSystem_Actions inputActions;
    private Vector3 verticalVelocity;
    private Vector2 moveInput;
    private bool sprintHeld;
    private bool jumpQueued;
    private bool isCrouching;
    private float standingHeight;
    private Vector3 standingCenter;
    private Vector3 standingBodyScale;
    private Interactable currentInteractable;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        inputActions = new InputSystem_Actions();

        if (cameraTransform == null && Camera.main != null)
            cameraTransform = Camera.main.transform;

        standingHeight = controller.height;
        standingCenter = controller.center;
        if (visualBody != null)
            standingBodyScale = visualBody.localScale;
    }

    private void OnEnable()
    {
        inputActions.Player.Enable();
        inputActions.Player.Move.performed += OnMove;
        inputActions.Player.Move.canceled += OnMove;
        inputActions.Player.Sprint.performed += ctx => sprintHeld = true;
        inputActions.Player.Sprint.canceled += ctx => sprintHeld = false;
        inputActions.Player.Jump.performed += ctx => jumpQueued = true;
        inputActions.Player.Crouch.performed += OnCrouch;
        inputActions.Player.Interact.performed += OnInteract;
    }

    private void OnDisable()
    {
        inputActions.Player.Move.performed -= OnMove;
        inputActions.Player.Move.canceled -= OnMove;
        inputActions.Player.Crouch.performed -= OnCrouch;
        inputActions.Player.Interact.performed -= OnInteract;
        inputActions.Player.Disable();
    }

    private void OnInteract(InputAction.CallbackContext context)
    {
        if (currentInteractable != null)
            currentInteractable.Interact(gameObject);
    }

    private void OnCrouch(InputAction.CallbackContext context)
    {
        isCrouching = !isCrouching;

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

    private void OnMove(InputAction.CallbackContext context)
    {
        moveInput = context.ReadValue<Vector2>();
    }

    private void Update()
    {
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

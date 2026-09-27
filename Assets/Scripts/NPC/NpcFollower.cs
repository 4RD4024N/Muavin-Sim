using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// Passengers wait where they were placed (next to the baggage area) until every bag on their
// ticket has been delivered, then walk to the bus door and take a seat (Passenger) once the
// bus is standing still. Server-authoritative: only the
// server moves NPCs and NetworkTransform replicates the result, the same split used for the
// bus and pickups.
[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(NetworkTransform))]
public class NpcFollower : MonoBehaviour
{
    [SerializeField] private float moveSpeed = 3.5f;
    [SerializeField] private float rotationSpeed = 8f;
    [SerializeField] private float gravity = -9.81f;
    [SerializeField] private float boardingArriveDistance = 1f;
    [SerializeField] private Transform boardingPoint;

    // Only lets passengers on while the bus is (nearly) standing still.
    [SerializeField] private float maxBoardingBusSpeed = 1.5f;

    private CharacterController controller;
    private PassengerTicketHolder ticketHolder;
    private Passenger passenger;
    private BusInterior bus;
    private Vector3 verticalVelocity;
    private bool isBoarding;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        ticketHolder = GetComponent<PassengerTicketHolder>();
        passenger = GetComponent<Passenger>();
        if (boardingPoint != null)
            bus = boardingPoint.GetComponentInParent<BusInterior>();
    }

    private void OnEnable()
    {
        if (ticketHolder != null)
            ticketHolder.TicketChanged += HandleTicketChanged;
    }

    private void OnDisable()
    {
        if (ticketHolder != null)
            ticketHolder.TicketChanged -= HandleTicketChanged;
    }

    // Fires on every peer from the replicated ticket, but isBoarding is only read in the
    // server-only FixedUpdate below, so flipping it on clients has no effect.
    private void HandleTicketChanged()
    {
        if (!isBoarding && ticketHolder != null && ticketHolder.AllBagsDelivered)
            isBoarding = true;
    }

    private void FixedUpdate()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsServer)
            return;

        // Seated passengers ride along (Passenger snaps them to their seat).
        if (passenger != null && passenger.IsSeated)
            return;

        if (!isBoarding || boardingPoint == null)
        {
            MoveAndFace(Vector3.zero);
            return;
        }

        Vector3 toBoarding = boardingPoint.position - transform.position;
        toBoarding.y = 0f;

        if (toBoarding.magnitude <= boardingArriveDistance)
        {
            // Wait at the door while the bus is moving.
            if (bus != null && bus.Speed > maxBoardingBusSpeed)
            {
                MoveAndFace(Vector3.zero);
                return;
            }

            if (passenger != null && passenger.TryBoard(bus))
                return;

            // Bus full (or no seats in this model): leave, as before real boarding existed.
            // In-scene NetworkObject: deactivate rather than destroy.
            GetComponent<NetworkObject>()?.Despawn(false);
            return;
        }

        MoveAndFace(toBoarding.normalized);
    }

    private void MoveAndFace(Vector3 moveDirection)
    {
        if (!controller.enabled)
            return;

        if (controller.isGrounded && verticalVelocity.y < 0f)
            verticalVelocity.y = -2f;
        verticalVelocity.y += gravity * Time.fixedDeltaTime;

        if (moveDirection.sqrMagnitude > 0.0001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(moveDirection);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, rotationSpeed * Time.fixedDeltaTime);
        }

        Vector3 motion = moveDirection * moveSpeed + Vector3.up * verticalVelocity.y;
        controller.Move(motion * Time.fixedDeltaTime);
    }
}

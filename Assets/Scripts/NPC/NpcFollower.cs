using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// A passenger's movement through the trip. They wait next to the baggage area until every
// bag on their ticket has been delivered, walk around the bus to its door, and - once the bus
// stands still with its doors open - climb the stairs, walk the aisle and sit in their ticket
// seat. TripManager then sends them off at the rest stop (they wander near it and come back
// when the break is over, some a little late) and at the destination (they leave).
//
// Outside they walk with their CharacterController. Inside they follow the bus's boarding
// path in the bus's own space (so a bus that moves carries them along), with the controller
// off - the path is clear by construction, and the capsule is too wide for the steep stairs.
//
// Server-authoritative: only the server moves NPCs and NetworkTransform replicates the
// result, the same split used for the bus and pickups.
[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(NetworkTransform))]
public class NpcFollower : MonoBehaviour
{
    [SerializeField] private float moveSpeed = 3.5f;
    [SerializeField] private float strollSpeed = 1.2f;
    [SerializeField] private float insideSpeed = 1.3f;
    [SerializeField] private float rotationSpeed = 8f;
    [SerializeField] private float gravity = -9.81f;
    [SerializeField] private float boardingArriveDistance = 0.5f;
    [SerializeField] private Transform boardingPoint; // on the bus; finds its BusInterior

    // Only lets passengers on while the bus is (nearly) standing still.
    [SerializeField] private float maxBoardingBusSpeed = 1.5f;
    // How far from the hull the walk around the bus keeps.
    [SerializeField] private float clearanceAroundBus = 1.2f;

    public enum State { Waiting, WalkingToDoor, Boarding, Seated, Alighting, AtRest, Leaving, LeftBehind }

    private CharacterController controller;
    private PassengerTicketHolder ticketHolder;
    private Passenger passenger;
    private BusInterior bus;
    private Vehicle vehicle;
    private Vector3 verticalVelocity;

    private List<Vector3> route = new List<Vector3>();
    private float nextRouteTime;
    private List<Vector3> insidePath;
    private int insideIndex;
    private int claimedSeat = -1;

    // After getting off: where to go, and (rest stop) when to head back.
    private State afterAlighting;
    private Vector3 strollTarget;
    private float returnTime;

    public State CurrentState { get; private set; } = State.Waiting;
    // On the bus or getting on/off it - what the conductor's head count sees.
    public bool IsAboard => CurrentState == State.Seated || CurrentState == State.Boarding;
    public bool IsLeftBehind => CurrentState == State.LeftBehind;
    public bool HasDeparted => CurrentState == State.Leaving;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        ticketHolder = GetComponent<PassengerTicketHolder>();
        passenger = GetComponent<Passenger>();
        if (boardingPoint != null)
        {
            bus = boardingPoint.GetComponentInParent<BusInterior>();
            vehicle = boardingPoint.GetComponentInParent<Vehicle>();
        }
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

    // Fires on every peer from the replicated ticket, but the state is only acted on in the
    // server-only FixedUpdate below, so flipping it on clients has no effect.
    private void HandleTicketChanged()
    {
        if (CurrentState == State.Waiting && ticketHolder != null && ticketHolder.AllBagsDelivered)
            CurrentState = State.WalkingToDoor;
    }

    // --- Trip commands (server) ---

    // Rest stop: get off, stroll near 'strollCenter', head back to the bus at 'backAt'.
    public void BeginRestStop(Vector3 strollCenter, float backAt)
    {
        if (CurrentState != State.Seated)
            return;
        Vector2 offset = Random.insideUnitCircle * 4f;
        strollTarget = strollCenter + new Vector3(offset.x, 0f, offset.y);
        returnTime = backAt;
        StartAlighting(State.AtRest);
    }

    // Destination: get off and walk away from the bus.
    public void BeginLeaving(Vector3 walkTo)
    {
        if (CurrentState != State.Seated)
            return;
        strollTarget = walkTo;
        StartAlighting(State.Leaving);
    }

    // The bus left without them.
    public void MarkLeftBehind()
    {
        // Still inside (on board, or just getting off) - not left anywhere.
        if (IsAboard || CurrentState == State.Alighting)
            return;
        CurrentState = State.LeftBehind;
        controller.enabled = true;
    }

    private void StartAlighting(State next)
    {
        if (passenger != null)
            passenger.Stand();
        afterAlighting = next;
        insidePath = bus.AlightingPathLocal(claimedSeat);
        insideIndex = 0;
        controller.enabled = false;
        CurrentState = State.Alighting;
    }

    private void FixedUpdate()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsServer)
            return;

        switch (CurrentState)
        {
            case State.Waiting:
            case State.LeftBehind:
                MoveAndFace(Vector3.zero, moveSpeed);
                break;
            case State.WalkingToDoor:
                WalkToDoor();
                break;
            case State.Boarding:
                if (FollowInsidePath())
                {
                    if (passenger != null)
                        passenger.Sit(bus, claimedSeat);
                    CurrentState = State.Seated;
                }
                break;
            case State.Alighting:
                if (FollowInsidePath())
                {
                    controller.enabled = true;
                    CurrentState = afterAlighting;
                }
                break;
            case State.AtRest:
                Stroll();
                if (Time.time >= returnTime)
                    CurrentState = State.WalkingToDoor;
                break;
            case State.Leaving:
                Stroll();
                break;
        }
    }

    private void Stroll()
    {
        Vector3 toTarget = strollTarget - transform.position;
        toTarget.y = 0f;
        MoveAndFace(toTarget.magnitude > 0.5f ? toTarget.normalized : Vector3.zero, strollSpeed);
    }

    private void WalkToDoor()
    {
        if (bus == null)
        {
            MoveAndFace(Vector3.zero, moveSpeed);
            return;
        }

        Vector3 door = bus.DoorOutsideWorld;
        Vector3 toDoor = door - transform.position;
        toDoor.y = 0f;

        if (toDoor.magnitude <= boardingArriveDistance)
        {
            // Wait at the door while the bus is moving or its doors are shut.
            bool doorsOpen = vehicle == null || vehicle.DoorsOpen;
            if (bus.Speed > maxBoardingBusSpeed || !doorsOpen)
            {
                MoveAndFace(Vector3.zero, moveSpeed);
                return;
            }
            StartBoarding();
            return;
        }

        // Re-plan now and then: the bus may have moved, and they may have been pushed.
        if (Time.time >= nextRouteTime || route.Count == 0)
        {
            route = bus.RouteAround(transform.position, door, clearanceAroundBus);
            nextRouteTime = Time.time + 0.5f;
        }

        Vector3 toTarget = route[0] - transform.position;
        toTarget.y = 0f;
        if (toTarget.magnitude < 0.4f && route.Count > 1)
        {
            route.RemoveAt(0);
            toTarget = route[0] - transform.position;
            toTarget.y = 0f;
        }
        MoveAndFace(toTarget.normalized, moveSpeed);
    }

    private void StartBoarding()
    {
        // First boarding claims the ticket's seat; coming back from a break keeps it.
        if (claimedSeat < 0)
        {
            int ticketSeat = passenger != null ? passenger.TicketSeat : -1;
            claimedSeat = bus.ClaimSeat(ticketSeat);
        }
        if (claimedSeat < 0)
        {
            // Bus full: leave, as before real boarding existed.
            // In-scene NetworkObject: deactivate rather than destroy.
            GetComponent<NetworkObject>()?.Despawn(false);
            return;
        }

        insidePath = bus.BoardingPathLocal(claimedSeat);
        insideIndex = 0;
        controller.enabled = false;
        CurrentState = State.Boarding;
    }

    // Kinematic walk along a path in the bus's local space. True once at the end.
    private bool FollowInsidePath()
    {
        if (insidePath == null || insideIndex >= insidePath.Count)
            return true;

        Vector3 target = bus.transform.TransformPoint(insidePath[insideIndex]);
        Vector3 heading = target - transform.position;
        heading.y = 0f;
        transform.position = Vector3.MoveTowards(transform.position, target, insideSpeed * Time.fixedDeltaTime);
        if (heading.sqrMagnitude > 0.0004f)
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(heading), rotationSpeed * Time.fixedDeltaTime);

        if ((transform.position - target).sqrMagnitude < 0.0025f)
            insideIndex++;
        return insideIndex >= insidePath.Count;
    }

    private void MoveAndFace(Vector3 moveDirection, float speed)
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

        Vector3 motion = moveDirection * speed + Vector3.up * verticalVelocity.y;
        controller.Move(motion * Time.fixedDeltaTime);
    }
}

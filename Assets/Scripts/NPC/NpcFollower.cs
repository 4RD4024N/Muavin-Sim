using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// A passenger's movement through the trip. At the terminal they wait by their bags until
// every one is loaded into the bus's luggage bay, walk around the bus to its door, and - once
// the bus stands still with its doors open - climb the stairs, walk the aisle and sit in their
// ticket seat. TripManager then sends them off at the rest stop (they wander near it and come
// back when the break is over, some a little late) and at the destination, where they wait
// beside the bus for their bags, then walk off and go back to the hidden pool.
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

    public enum State { Inactive, Waiting, WalkingToDoor, Boarding, Seated, Alighting, AtRest, WaitingForBags, Leaving, LeftBehind }

    // How long they walk away at the destination before going back to the pool.
    [SerializeField] private float leavingSeconds = 12f;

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
    private Vector3 walkAwayTarget;
    private float returnTime;
    private float leaveUntil;
    private Vector3 parkPosition;
    // Waiting at a roadside stop: they only start for the door once the bus has pulled in there
    // and opened it (not walk off down the road after it).
    private bool waitForBus;
    private const float PickupReach = 18f;

    public State CurrentState { get; private set; } = State.Inactive;
    public bool IsActive => CurrentState != State.Inactive;
    // On the bus or getting on/off it - what the conductor's head count sees.
    public bool IsAboard => CurrentState == State.Seated || CurrentState == State.Boarding;
    public bool IsLeftBehind => CurrentState == State.LeftBehind;
    public bool HasDeparted => CurrentState == State.Leaving;

    // The world's origin moved (WorldOrigin), on the server: someone out in the world moves
    // with it, and where they're headed too. The pool's hidden spot stays put.
    private void OnWorldShifted(Vector3 delta)
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsServer || !IsActive)
            return;
        Teleport(transform.position + delta, transform.rotation);
        for (int i = 0; i < route.Count; i++)
            route[i] += delta;
        strollTarget += delta;
        walkAwayTarget += delta;
        lastProgressPosition += delta;
    }

    private void Awake()
    {
        parkPosition = transform.position;
        controller = GetComponent<CharacterController>();
        CharacterContacts.Register(controller);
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
        WorldOrigin.Shifted += OnWorldShifted;
        if (ticketHolder != null)
            ticketHolder.TicketChanged += HandleTicketChanged;
    }

    private void OnDisable()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        if (ticketHolder != null)
            ticketHolder.TicketChanged -= HandleTicketChanged;
    }

    // Fires on every peer from the replicated ticket, but the state is only acted on in the
    // server-only FixedUpdate below, so flipping it on clients has no effect.
    // The bus they board: the one in service now (it's swapped for another between trips).
    private void RefreshBus()
    {
        if (bus != null && bus.isActiveAndEnabled)
            return;
        bus = BusInterior.All.Count > 0 ? BusInterior.All[0] : null;
        vehicle = bus != null ? bus.GetComponentInParent<Vehicle>() : null;
    }

    private void HandleTicketChanged()
    {
        if (CurrentState == State.Waiting && ticketHolder != null && ticketHolder.AllBagsDelivered)
            CurrentState = State.WalkingToDoor;
    }

    // --- Trip commands (server) ---

    // Rest stop: get off, stroll to within 'spread' of 'strollCenter', head back to the bus at
    // 'backAt'.
    public void BeginRestStop(Vector3 strollCenter, float backAt, float spread = 4f)
    {
        if (CurrentState != State.Seated)
            return;
        Vector2 offset = Random.insideUnitCircle * spread;
        strollTarget = strollCenter + new Vector3(offset.x, 0f, offset.y);
        returnTime = backAt;
        StartAlighting(State.AtRest);
    }

    // Destination: get off, wait at 'waitSpot' for any bags, then walk off toward 'walkTo'.
    public void BeginLeaving(Vector3 waitSpot, Vector3 walkTo)
    {
        if (CurrentState != State.Seated)
            return;
        strollTarget = waitSpot;
        walkAwayTarget = walkTo;
        bool hasBags = ticketHolder != null && ticketHolder.Ticket.bagCount > 0;
        StartAlighting(hasBags ? State.WaitingForBags : State.Leaving);
        leaveUntil = float.MaxValue;
    }

    // Server: off the bus now and over to 'to' (no bags waited for), then gone - the patient
    // taken to the ambulance's stretcher (TripManager).
    public void BeginLeavingNow(Vector3 to)
    {
        if (CurrentState != State.Seated)
            return;
        strollTarget = to;
        walkAwayTarget = to;
        StartAlighting(State.Leaving);
        leaveUntil = float.MaxValue;
    }

    // Server: onto the trip, standing at 'position' by their bags.
    public void ServerActivate(Vector3 position, Quaternion facing)
    {
        claimedSeat = -1;
        route.Clear();
        insidePath = null;
        verticalVelocity = Vector3.zero;
        Teleport(position, facing);
        controller.enabled = true;
        waitForBus = false;
        CurrentState = State.Waiting;
    }

    // Server: waiting at a roadside stop for the bus to stop there (TripManager).
    public void ServerActivateForPickup(Vector3 position, Quaternion facing)
    {
        ServerActivate(position, facing);
        waitForBus = true;
    }

    // Server: the bus at the stop beside them, standing, doors open.
    private bool BusHereForPickup()
    {
        if (bus == null || vehicle == null || !vehicle.PassengerDoorOpen || bus.Speed > 0.5f)
            return false;
        Vector3 toDoor = bus.DoorOutsideWorld - transform.position;
        toDoor.y = 0f;
        return toDoor.magnitude < PickupReach;
    }

    // Server: the bus swapped for another on the road with them in it - in 'seat' of the new one.
    public void ServerReseat(BusInterior newBus, int seat)
    {
        bus = newBus;
        vehicle = newBus != null ? newBus.GetComponentInParent<Vehicle>() : null;
        claimedSeat = seat;
        passenger?.ServerMoveSeat(newBus, seat);
    }

    public int ClaimedSeat => claimedSeat;

    // Server: off to 'to' during the break, and not back until found (ServerComeBack).
    public void ServerWanderOff(Vector3 to)
    {
        if (CurrentState != State.AtRest)
            return;
        strollTarget = to;
        returnTime = float.MaxValue;
    }

    // Server: found after wandering off at the rest stop - back to the bus now.
    public void ServerComeBack()
    {
        if (CurrentState == State.AtRest)
            returnTime = Time.time;
    }

    // Server: back to the hidden pool.
    public void ServerDeactivate()
    {
        CurrentState = State.Inactive;
        controller.enabled = false;
        Teleport(parkPosition, Quaternion.identity);
        if (passenger != null)
            passenger.ServerEndTrip();
    }

    private void Teleport(Vector3 position, Quaternion rotation)
    {
        bool wasEnabled = controller.enabled;
        controller.enabled = false;
        NetworkTransform networkTransform = GetComponent<NetworkTransform>();
        if (networkTransform != null && networkTransform.IsSpawned)
            networkTransform.Teleport(position, rotation, transform.localScale);
        else
            transform.SetPositionAndRotation(position, rotation);
        controller.enabled = wasEnabled;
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
        CharacterContacts.Keep(controller);
        RefreshBus();
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsServer)
            return;

        switch (CurrentState)
        {
            case State.Inactive:
                break;
            case State.Waiting:
                MoveAndFace(Vector3.zero, moveSpeed);
                if (waitForBus)
                {
                    if (!BusHereForPickup())
                        break;
                    waitForBus = false;
                }
                // Every bag in the bay (or none to begin with): off to the door.
                if (ticketHolder == null || ticketHolder.AllBagsDelivered)
                    CurrentState = State.WalkingToDoor;
                break;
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
            case State.WaitingForBags:
                Stroll();
                if (ticketHolder == null || ticketHolder.AllBagsDelivered)
                    StartWalkingAway();
                break;
            case State.Leaving:
                if (leaveUntil == float.MaxValue)
                    StartWalkingAway();
                Stroll();
                if (Time.time >= leaveUntil)
                    ServerDeactivate();
                break;
        }
    }

    private void StartWalkingAway()
    {
        strollTarget = walkAwayTarget;
        leaveUntil = Time.time + leavingSeconds;
        CurrentState = State.Leaving;
    }

    private void Stroll()
    {
        Vector3 toTarget = strollTarget - transform.position;
        toTarget.y = 0f;
        MoveAndFace(AvoidObstacles(toTarget.magnitude > 0.5f ? toTarget.normalized : Vector3.zero), strollSpeed);
    }

    private void WalkToDoor()
    {
        if (bus == null)
        {
            MoveAndFace(Vector3.zero, moveSpeed);
            return;
        }

        // A bag of theirs was taken back out of the bay: they wait until it's in again.
        if (ticketHolder != null && !ticketHolder.AllBagsDelivered)
        {
            CurrentState = State.Waiting;
            return;
        }

        Vector3 door = bus.DoorOutsideWorld;
        Vector3 toDoor = door - transform.position;
        toDoor.y = 0f;

        if (toDoor.magnitude <= boardingArriveDistance)
        {
            // Wait at the door while the bus is moving or its doors are shut.
            bool doorsOpen = vehicle == null || vehicle.PassengerDoorOpen;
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
        MoveAndFace(AvoidObstacles(toTarget.normalized), moveSpeed);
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
            // Bus full: they give up on this trip.
            ServerDeactivate();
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

    // Walking into something (a planter, a bag on the ground, another passenger) - no progress
    // for a moment - they step aside for a bit, then carry on toward where they were going.
    private Vector3 lastProgressPosition;
    private float nextProgressCheck;
    private float sidestepUntil;
    private Vector3 sidestep;

    private Vector3 AvoidObstacles(Vector3 desired)
    {
        if (desired.sqrMagnitude < 0.0001f)
        {
            lastProgressPosition = transform.position;
            nextProgressCheck = Time.time + 0.6f;
            return desired;
        }
        if (Time.time < sidestepUntil)
            return (sidestep + desired * 0.3f).normalized;

        if (Time.time >= nextProgressCheck)
        {
            Vector3 moved = transform.position - lastProgressPosition;
            moved.y = 0f;
            if (moved.magnitude < 0.25f)
            {
                Vector3 side = Vector3.Cross(Vector3.up, desired).normalized;
                sidestep = Random.value < 0.5f ? side : -side;
                sidestepUntil = Time.time + 0.8f;
            }
            lastProgressPosition = transform.position;
            nextProgressCheck = Time.time + 0.6f;
        }
        return desired;
    }

    // Standing still on the ground (waiting at the stop): the controller's sweep for gravity
    // only now and then - every step it cost a physics query per waiting passenger for nothing.
    private const int IdleMoveEvery = 10;
    private int idleSteps;

    private void MoveAndFace(Vector3 moveDirection, float speed)
    {
        if (!controller.enabled)
            return;
        if (moveDirection.sqrMagnitude <= 0.0001f && controller.isGrounded)
        {
            if (++idleSteps % IdleMoveEvery != 0)
                return;
        }
        else
            idleSteps = 0;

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

using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// Steering-based follow, not NavMesh/pathfinding - matches the project's existing simple
// arcade movement style (PlayerController also just drives a CharacterController directly,
// no agent/pathing system). Server-authoritative: the server picks whichever connected
// player is nearest to this NPC and walks it toward them every FixedUpdate, then
// NetworkTransform replicates the result to every client, the same split used for the bus
// (Vehicle.cs) and pickups (PickupInteractable.cs) - only here the server itself is always
// the "driver" since no single player owns an NPC.
//
// Once PassengerTicketHolder reports every bag delivered, this switches from following
// players to walking straight at boardingPoint and despawns on arrival - real boarding
// (parenting to the bus, riding along) isn't implemented yet, so "arrived at the bus" is
// currently the end of this passenger's story.
[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(NetworkTransform))]
public class NpcFollower : MonoBehaviour
{
    [SerializeField] private float moveSpeed = 3.5f;
    [SerializeField] private float rotationSpeed = 8f;
    [SerializeField] private float stopDistance = 2f;
    [SerializeField] private float resumeDistance = 2.5f;
    [SerializeField] private float gravity = -9.81f;
    [SerializeField] private float separationRadius = 1.2f;
    [SerializeField] private float separationStrength = 3f;
    [SerializeField] private float maxFollowRange = 60f;
    [SerializeField] private float boardingArriveDistance = 1f;
    [SerializeField] private Transform boardingPoint;

    private CharacterController controller;
    private PassengerTicketHolder ticketHolder;
    private Vector3 verticalVelocity;
    private bool isFollowing;
    private bool isBoarding;

    // Every active NpcFollower registers itself here so siblings can steer apart from each
    // other (separation) without needing a physics query every frame - just three of them,
    // so an O(n) scan against this list is cheaper than an overlap sphere.
    private static readonly List<NpcFollower> Active = new List<NpcFollower>();

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        ticketHolder = GetComponent<PassengerTicketHolder>();
    }

    private void OnEnable()
    {
        Active.Add(this);
        if (ticketHolder != null)
            ticketHolder.TicketChanged += HandleTicketChanged;
    }

    private void OnDisable()
    {
        Active.Remove(this);
        if (ticketHolder != null)
            ticketHolder.TicketChanged -= HandleTicketChanged;
    }

    // Runs on every client (TicketChanged fires from replicated NetworkVariable updates),
    // but isBoarding is only ever read in FixedUpdate's server-only branch below, so a
    // client flipping this flag locally has no gameplay effect - it's harmless bookkeeping
    // on non-server peers.
    private void HandleTicketChanged()
    {
        if (!isBoarding && ticketHolder != null && ticketHolder.AllBagsDelivered)
            isBoarding = true;
    }

    private void FixedUpdate()
    {
        // Only the server simulates NPC movement (mirrors Vehicle/PickupInteractable's
        // owner-authoritative split, except here the server is always the sole authority
        // since no player owns an NPC) - clients just read the NetworkTransform result.
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsServer)
            return;

        if (isBoarding)
        {
            FixedUpdateBoarding();
            return;
        }

        Transform target = FindNearestPlayer();
        Vector3 moveDirection = Vector3.zero;

        if (target != null)
        {
            Vector3 toTarget = target.position - transform.position;
            toTarget.y = 0f;
            float distance = toTarget.magnitude;

            // Hysteresis (stop at stopDistance, don't resume until resumeDistance) stops
            // the NPC from jittering in and out of "arrived" right at the follow radius.
            if (distance > (isFollowing ? stopDistance : resumeDistance) && distance <= maxFollowRange)
            {
                isFollowing = true;
                moveDirection = toTarget.normalized;
            }
            else if (distance <= stopDistance)
            {
                isFollowing = false;
            }
        }

        moveDirection += Separation() * separationStrength;
        moveDirection = Vector3.ClampMagnitude(moveDirection, 1f);

        MoveAndFace(moveDirection);
    }

    private void FixedUpdateBoarding()
    {
        if (boardingPoint == null)
        {
            // No door/stairs point was found when the scene was built - just stop wandering
            // rather than walk toward a null target.
            MoveAndFace(Vector3.zero);
            return;
        }

        Vector3 toBoarding = boardingPoint.position - transform.position;
        toBoarding.y = 0f;

        if (toBoarding.magnitude <= boardingArriveDistance)
        {
            // No real boarding/riding-along yet - this is the explicitly agreed placeholder
            // until the bus can actually carry passengers. false = deactivate rather than
            // Destroy() - this NPC is a pre-placed in-scene NetworkObject, and Netcode warns
            // against destroying those (Despawn(false) is its recommended alternative).
            GetComponent<NetworkObject>()?.Despawn(false);
            return;
        }

        MoveAndFace(toBoarding.normalized);
    }

    private void MoveAndFace(Vector3 moveDirection)
    {
        bool isGrounded = controller.isGrounded;
        if (isGrounded && verticalVelocity.y < 0f)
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

    // Nearest-connected-player search: cheap enough at this scale (a handful of NPCs, a
    // handful of players) that no spatial partitioning is needed.
    private Transform FindNearestPlayer()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null)
            return null;

        Transform nearest = null;
        float nearestSqrDistance = float.MaxValue;

        foreach (ulong clientId in networkManager.ConnectedClientsIds)
        {
            if (!networkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client) || client.PlayerObject == null)
                continue;

            float sqrDistance = (client.PlayerObject.transform.position - transform.position).sqrMagnitude;
            if (sqrDistance < nearestSqrDistance)
            {
                nearestSqrDistance = sqrDistance;
                nearest = client.PlayerObject.transform;
            }
        }

        return nearest;
    }

    private Vector3 Separation()
    {
        Vector3 push = Vector3.zero;
        foreach (NpcFollower other in Active)
        {
            if (other == this)
                continue;

            Vector3 away = transform.position - other.transform.position;
            away.y = 0f;
            float distance = away.magnitude;
            if (distance > 0.0001f && distance < separationRadius)
                push += away.normalized * (1f - distance / separationRadius);
        }

        return push;
    }
}

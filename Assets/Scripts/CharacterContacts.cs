using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

// People's capsules (CharacterControllers, moved by hand) never push the physics world: their
// contacts with the bus in the simulation are dropped (the bus's colliders and the capsules are
// flagged for contact modification). A capsule caught on the moving bus - the driver just up
// from the wheel - jolted it as if the brakes were slammed. Their own moves still collide as
// before (sweeps, not simulation contacts), so they walk on the bus and bump into its walls.
public static class CharacterContacts
{
    private static readonly HashSet<EntityId> characters = new HashSet<EntityId>();
    private static readonly object guard = new object();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Init()
    {
        lock (guard)
            characters.Clear();
        Physics.ContactModifyEvent -= Modify;
        Physics.ContactModifyEvent += Modify;
    }

    // The flag doesn't survive the capsule being switched off and on (driving, sitting): kept on.
    public static void Keep(Collider capsule)
    {
        if (capsule != null && capsule.enabled && !capsule.hasModifiableContacts)
            capsule.hasModifiableContacts = true;
    }

    public static void Register(Collider capsule)
    {
        if (capsule == null)
            return;
        capsule.hasModifiableContacts = true;
        lock (guard)
            characters.Add(capsule.GetEntityId());
    }

    // Physics thread: every contact a character's capsule takes part in is ignored.
    private static void Modify(PhysicsScene scene, NativeArray<ModifiableContactPair> pairs)
    {
        lock (guard)
        {
            for (int p = 0; p < pairs.Length; p++)
            {
                ModifiableContactPair pair = pairs[p];
                if (!characters.Contains(pair.colliderEntityId) && !characters.Contains(pair.otherColliderEntityId))
                    continue;
                for (int c = 0; c < pair.contactCount; c++)
                    pair.IgnoreContact(c);
            }
        }
    }
}

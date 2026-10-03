using System.Collections.Generic;
using UnityEngine;

// A person's figure going limp (a hard hit - PlayerController.KnockDown): the rigged figure's
// bones (HumanRigged.glb: Hips, Spine, Chest, Head, the arms and legs) get a body, a collider
// and a joint to the bone above, made the first time it's needed. While down the Animator is
// off and physics has the bones; on Recover they go back to the animation. The colliders are
// off the rest of the time, so nothing aims at them or bumps into them.
public class Ragdoll : MonoBehaviour
{
    // Bone, the bone it hangs from, collider radius (m), share of the body's mass.
    private static readonly (string bone, string parent, float radius, float mass)[] Parts =
    {
        ("Hips", null, 0.14f, 0.16f),
        ("Spine", "Hips", 0.13f, 0.12f),
        ("Chest", "Spine", 0.15f, 0.16f),
        ("Head", "Chest", 0.11f, 0.08f),
        ("UpperArm.L", "Chest", 0.05f, 0.03f),
        ("LowerArm.L", "UpperArm.L", 0.045f, 0.025f),
        ("UpperArm.R", "Chest", 0.05f, 0.03f),
        ("LowerArm.R", "UpperArm.R", 0.045f, 0.025f),
        ("UpperLeg.L", "Hips", 0.08f, 0.1f),
        ("LowerLeg.L", "UpperLeg.L", 0.06f, 0.06f),
        ("UpperLeg.R", "Hips", 0.08f, 0.1f),
        ("LowerLeg.R", "UpperLeg.R", 0.06f, 0.06f),
    };

    [SerializeField] private float totalMass = 70f;

    private Animator animator;
    private readonly List<Rigidbody> bodies = new List<Rigidbody>();
    private readonly List<Collider> colliders = new List<Collider>();
    private readonly Dictionary<Transform, (Vector3 position, Quaternion rotation)> rest =
        new Dictionary<Transform, (Vector3, Quaternion)>();
    private bool built;

    public bool Active { get; private set; }
    public Transform Hips { get; private set; }

    // Goes limp moving at 'velocity', the hit's 'push' (a velocity change) on the bone nearest
    // 'point'. 'ignore': the person's own capsule, never hit by their own limbs.
    public void Fall(Vector3 velocity, Vector3 push, Vector3 point, Collider ignore)
    {
        if (!Build())
            return;
        Active = true;
        if (animator != null)
            animator.enabled = false;
        Rigidbody nearest = bodies[0];
        float best = float.MaxValue;
        foreach (Rigidbody body in bodies)
        {
            float d = (body.position - point).sqrMagnitude;
            if (d < best)
            {
                best = d;
                nearest = body;
            }
        }
        foreach (Collider part in colliders)
        {
            part.enabled = true;
            if (ignore != null)
                Physics.IgnoreCollision(part, ignore);
        }
        foreach (Rigidbody body in bodies)
        {
            body.isKinematic = false;
            body.linearVelocity = velocity;
            body.angularVelocity = Vector3.zero;
        }
        nearest.AddForce(push, ForceMode.VelocityChange);
        bodies[0].AddForce(push * 0.5f, ForceMode.VelocityChange); // the whole body goes, not only the limb
    }

    public void Recover()
    {
        if (!built || !Active)
            return;
        Active = false;
        foreach (Rigidbody body in bodies)
            body.isKinematic = true;
        foreach (Collider part in colliders)
            part.enabled = false;
        foreach (var bone in rest)
            bone.Key.SetLocalPositionAndRotation(bone.Value.position, bone.Value.rotation);
        if (animator != null)
            animator.enabled = true;
    }

    private bool Build()
    {
        if (built)
            return bodies.Count > 0;
        built = true;
        animator = GetComponentInChildren<Animator>(true);
        var bones = new Dictionary<string, Transform>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (!bones.ContainsKey(t.name))
                bones[t.name] = t;
        }
        var byBone = new Dictionary<string, Rigidbody>();
        foreach (var (name, parent, radius, share) in Parts)
        {
            if (!bones.TryGetValue(name, out Transform bone))
                continue;
            rest[bone] = (bone.localPosition, bone.localRotation);
            Rigidbody body = bone.gameObject.AddComponent<Rigidbody>();
            body.mass = totalMass * share;
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.linearDamping = 0.05f;
            body.angularDamping = 0.8f;

            Collider part;
            Transform child = FirstChildBone(bone, bones);
            if (child == null)
            {
                SphereCollider sphere = bone.gameObject.AddComponent<SphereCollider>();
                sphere.radius = radius / Mathf.Max(0.001f, bone.lossyScale.x);
                sphere.center = name == "Head" ? Vector3.up * sphere.radius * 0.6f : Vector3.zero;
                part = sphere;
            }
            else
            {
                // Along the bone, to where the next one starts.
                Vector3 toChild = child.localPosition;
                CapsuleCollider capsule = bone.gameObject.AddComponent<CapsuleCollider>();
                Vector3 axis = new Vector3(Mathf.Abs(toChild.x), Mathf.Abs(toChild.y), Mathf.Abs(toChild.z));
                capsule.direction = axis.x > axis.y && axis.x > axis.z ? 0 : axis.y > axis.z ? 1 : 2;
                float scale = Mathf.Max(0.001f, bone.lossyScale.x);
                capsule.radius = radius / scale;
                capsule.height = Mathf.Max(toChild.magnitude, capsule.radius * 2f);
                capsule.center = toChild * 0.5f;
                part = capsule;
            }
            part.enabled = false;
            colliders.Add(part);
            bodies.Add(body);
            byBone[name] = body;

            if (parent != null && byBone.TryGetValue(parent, out Rigidbody above))
            {
                CharacterJoint joint = bone.gameObject.AddComponent<CharacterJoint>();
                joint.connectedBody = above;
                joint.enablePreprocessing = false;
                bool knee = name.StartsWith("LowerLeg"), elbow = name.StartsWith("LowerArm");
                joint.lowTwistLimit = new SoftJointLimit { limit = knee || elbow ? -5f : -30f };
                joint.highTwistLimit = new SoftJointLimit { limit = knee ? 120f : elbow ? 130f : 30f };
                joint.swing1Limit = new SoftJointLimit { limit = knee || elbow ? 10f : name == "Head" ? 40f : 50f };
                joint.swing2Limit = new SoftJointLimit { limit = knee || elbow ? 10f : 30f };
            }
            else if (name == "Hips")
            {
                Hips = bone;
            }
        }
        // The limbs don't knock against each other at the joints.
        for (int i = 0; i < colliders.Count; i++)
            for (int j = i + 1; j < colliders.Count; j++)
                Physics.IgnoreCollision(colliders[i], colliders[j]);
        return bodies.Count > 0;
    }

    // Where each limb's capsule reaches to (the next bone down it); the hips and head are balls.
    private static readonly Dictionary<string, string> Reaches = new Dictionary<string, string>
    {
        { "Spine", "Chest" }, { "Chest", "Neck" },
        { "UpperArm.L", "LowerArm.L" }, { "LowerArm.L", "Hand.L" },
        { "UpperArm.R", "LowerArm.R" }, { "LowerArm.R", "Hand.R" },
        { "UpperLeg.L", "LowerLeg.L" }, { "LowerLeg.L", "Foot.L" },
        { "UpperLeg.R", "LowerLeg.R" }, { "LowerLeg.R", "Foot.R" },
    };

    private static Transform FirstChildBone(Transform bone, Dictionary<string, Transform> bones)
    {
        return Reaches.TryGetValue(bone.name, out string next) && bones.TryGetValue(next, out Transform child) && child.parent == bone
            ? child : null;
    }
}

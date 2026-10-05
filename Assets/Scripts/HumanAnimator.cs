using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

// Plays the rigged person's clips (Assets/Models/people/HumanRigged.glb) from how they move,
// crossfading between them: idle, walk and run by speed (played at the pace they move), a turn
// on the spot, jump and fall from the vertical speed, crouching (still or walking), sitting -
// and, on top, the arms held out in front while carrying something (an upper-body layer).
// Movement is measured in the space of whatever the figure stands in (the bus, once inside),
// so riding along isn't walking. The clips are generic ones bound to this figure's bones; a
// playable graph mixes them on the model's Animator (no controller asset needed).
[DisallowMultipleComponent]
public class HumanAnimator : MonoBehaviour
{
    public enum Clip { Idle, Walk, Run, TurnLeft, TurnRight, Jump, Fall, CrouchIdle, CrouchWalk, Sit }

    [SerializeField] private Animator animator;
    [SerializeField] private Transform movementRoot;
    [SerializeField] private AnimationClip[] clips = new AnimationClip[10]; // indexed by Clip
    [SerializeField] private AnimationClip carryClip;
    // Bones the carry pose drives (name contains any of these) - the arms and shoulders.
    [SerializeField] private string[] carryBones = { "Shoulder", "UpperArm", "LowerArm", "Hand", "Arm" };
    // Ground speed each locomotion clip was authored at (m/s), to play it in step.
    [SerializeField] private float walkClipSpeed = 1.4f;
    [SerializeField] private float runClipSpeed = 4f;
    [SerializeField] private float crouchClipSpeed = 0.8f;
    [SerializeField] private Vector2 walkToRun = new Vector2(2.2f, 3.2f);
    [SerializeField] private float movingSpeed = 0.15f;
    [SerializeField] private float turnRate = 60f; // deg/s on the spot before turning plays
    [SerializeField] private float fadeSeconds = 0.2f;

    private PlayableGraph graph;
    private AnimationMixerPlayable mixer;
    private AnimationLayerMixerPlayable layers;
    private AnimationClipPlayable[] playables;
    private float[] weights;
    private float carryWeight;

    private bool seated, crouching, carrying;
    private Transform space;
    private Vector3 lastPosition;
    private float lastYaw;
    private bool hasLast;
    private float speed, verticalSpeed, yawRate, fallingFor;
    private bool inJump;

    // Animated as often as it's worth from this machine's camera: every frame up close, every
    // second frame from 20 m, every fourth past 60 m or off the screen - the graph evaluated by
    // hand with the time gathered since (each figure on its own beat, so they don't all land on
    // the same frame). PassengerLife's head turns go on top only on the frames it was posed.
    private const float NearDistance = 20f, FarDistance = 60f;
    private int beat;
    private float gathered;
    private Renderer body;
    public bool PosedThisFrame { get; private set; } = true;

    public void SetSeated(bool value) => seated = value;
    public void SetCrouching(bool value) => crouching = value;
    public void SetCarrying(bool value) => carrying = value;

    private void OnEnable()
    {
        if (animator == null || movementRoot == null)
            return;
        animator.applyRootMotion = false;
        animator.runtimeAnimatorController = null;

        int count = System.Enum.GetValues(typeof(Clip)).Length;
        graph = PlayableGraph.Create($"Human {name}");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        beat = Random.Range(0, 4);
        body = animator.GetComponentInChildren<SkinnedMeshRenderer>();
        mixer = AnimationMixerPlayable.Create(graph, count);
        playables = new AnimationClipPlayable[count];
        weights = new float[count];
        for (int i = 0; i < count; i++)
        {
            AnimationClip clip = i < clips.Length ? clips[i] : null;
            if (clip == null)
                continue;
            playables[i] = AnimationClipPlayable.Create(graph, clip);
            graph.Connect(playables[i], 0, mixer, i);
        }
        weights[(int)Clip.Idle] = 1f;

        layers = AnimationLayerMixerPlayable.Create(graph, 2);
        graph.Connect(mixer, 0, layers, 0);
        layers.SetInputWeight(0, 1f);
        if (carryClip != null)
        {
            AnimationClipPlayable carry = AnimationClipPlayable.Create(graph, carryClip);
            graph.Connect(carry, 0, layers, 1);
            layers.SetLayerMaskFromAvatarMask(1, CarryMask());
        }

        AnimationPlayableOutput output = AnimationPlayableOutput.Create(graph, "Human", animator);
        output.SetSourcePlayable(layers);
        ApplyWeights();
        graph.Play();
        hasLast = false;
    }

    private void OnDisable()
    {
        if (graph.IsValid())
            graph.Destroy();
    }

    // Only the arm bones (and everything below them).
    private AvatarMask CarryMask()
    {
        var mask = new AvatarMask();
        Transform root = animator.transform;
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        mask.transformCount = all.Length;
        for (int i = 0; i < all.Length; i++)
        {
            mask.SetTransformPath(i, AnimationUtilityPath(root, all[i]));
            bool arm = false;
            for (Transform t = all[i]; t != null && t != root && !arm; t = t.parent)
            {
                foreach (string bone in carryBones)
                    arm |= t.name.Contains(bone);
            }
            mask.SetTransformActive(i, arm);
        }
        return mask;
    }

    private static string AnimationUtilityPath(Transform root, Transform t)
    {
        if (t == root)
            return "";
        string path = t.name;
        for (Transform p = t.parent; p != null && p != root; p = p.parent)
            path = p.name + "/" + path;
        return path;
    }

    private void Update()
    {
        PosedThisFrame = !graph.IsValid(); // no clips: whatever poses it, every frame
        if (!graph.IsValid())
            return;
        gathered += Time.deltaTime;
        if (gathered <= 0f)
            return;
        int every = PoseEvery();
        if (every > 1 && (Time.frameCount + beat) % every != 0)
            return;
        float dt = Mathf.Min(gathered, 0.25f);
        gathered = 0f;

        Measure(dt);
        Clip target = Choose(dt);

        // Crossfade toward the chosen clip.
        float step = dt / Mathf.Max(0.01f, fadeSeconds);
        for (int i = 0; i < weights.Length; i++)
        {
            float wanted = i == (int)target ? 1f : 0f;
            if (target == Clip.Walk || target == Clip.Run)
            {
                // Walk and run blend by speed.
                float run = Mathf.InverseLerp(walkToRun.x, walkToRun.y, speed);
                wanted = i == (int)Clip.Walk ? 1f - run : i == (int)Clip.Run ? run : 0f;
            }
            weights[i] = Mathf.MoveTowards(weights[i], wanted, step);
        }
        carryWeight = Mathf.MoveTowards(carryWeight, carrying && !seated ? 1f : 0f, step);

        // Locomotion in step with the ground speed.
        SetSpeed(Clip.Walk, speed / walkClipSpeed);
        SetSpeed(Clip.Run, speed / runClipSpeed);
        SetSpeed(Clip.CrouchWalk, speed / crouchClipSpeed);
        ApplyWeights();
        graph.Evaluate(dt);
        PosedThisFrame = true;
    }

    // How many frames apart this figure is posed (1: every frame).
    private int PoseEvery()
    {
        Camera view = Camera.main;
        if (view == null)
            return 1;
        if (body != null && !body.isVisible)
            return 4;
        float distance2 = (view.transform.position - movementRoot.position).sqrMagnitude;
        return distance2 < NearDistance * NearDistance ? 1 : distance2 < FarDistance * FarDistance ? 2 : 4;
    }

    private void SetSpeed(Clip clip, float rate)
    {
        AnimationClipPlayable playable = playables[(int)clip];
        if (playable.IsValid())
            playable.SetSpeed(Mathf.Clamp(rate, 0.5f, 2f));
    }

    private void ApplyWeights()
    {
        float sum = 0f;
        for (int i = 0; i < weights.Length; i++)
        {
            if (playables[i].IsValid())
                sum += weights[i];
        }
        for (int i = 0; i < weights.Length; i++)
            mixer.SetInputWeight(i, playables[i].IsValid() && sum > 0f ? weights[i] / sum : 0f);
        if (layers.GetInputCount() > 1)
            layers.SetInputWeight(1, carryWeight);
    }

    // Speed over the ground, vertical speed and turning, in the space the figure stands in.
    private void Measure(float dt)
    {
        Transform parent = movementRoot.parent;
        Vector3 position = parent != null ? parent.InverseTransformPoint(movementRoot.position) : movementRoot.position;
        if (parent != null)
            position = Vector3.Scale(position, parent.lossyScale);
        float yaw = (parent != null ? Quaternion.Inverse(parent.rotation) * movementRoot.rotation : movementRoot.rotation).eulerAngles.y;
        if (!hasLast || parent != space)
        {
            space = parent;
            lastPosition = position;
            lastYaw = yaw;
            hasLast = true;
            return;
        }

        Vector3 delta = position - lastPosition;
        float smoothing = 1f - Mathf.Exp(-10f * dt);
        speed = Mathf.Lerp(speed, new Vector2(delta.x, delta.z).magnitude / dt, smoothing);
        verticalSpeed = Mathf.Lerp(verticalSpeed, delta.y / dt, smoothing);
        yawRate = Mathf.Lerp(yawRate, Mathf.DeltaAngle(lastYaw, yaw) / dt, smoothing);
        lastPosition = position;
        lastYaw = yaw;
    }

    private Clip Choose(float dt)
    {
        if (seated)
        {
            inJump = false;
            return Clip.Sit;
        }

        // Up fast: a jump, played once from the start; coming down for a while: falling.
        if (verticalSpeed > 1.2f && !inJump)
        {
            inJump = true;
            Restart(Clip.Jump);
        }
        fallingFor = verticalSpeed < -1.5f ? fallingFor + dt : 0f;
        if (inJump)
        {
            AnimationClipPlayable jump = playables[(int)Clip.Jump];
            bool done = !jump.IsValid() || jump.GetTime() >= jump.GetAnimationClip().length;
            if (done && jump.IsValid())
            {
                // Imported clips loop: hold the jump's last frame instead.
                jump.SetTime(jump.GetAnimationClip().length);
                jump.SetSpeed(0);
            }
            if (Mathf.Abs(verticalSpeed) < 0.3f && done)
                inJump = false;
            else if (jump.IsValid())
                return done && fallingFor > 0f ? Clip.Fall : Clip.Jump;
        }
        if (fallingFor > 0.25f)
            return Clip.Fall;

        if (crouching)
            return speed > movingSpeed ? Clip.CrouchWalk : Clip.CrouchIdle;
        if (speed > movingSpeed)
            return Clip.Walk; // walk/run blended by speed
        if (Mathf.Abs(yawRate) > turnRate)
            return yawRate > 0f ? Clip.TurnRight : Clip.TurnLeft;
        return Clip.Idle;
    }

    private void Restart(Clip clip)
    {
        AnimationClipPlayable playable = playables[(int)clip];
        if (!playable.IsValid())
            return;
        playable.SetTime(0);
        playable.SetSpeed(1); // played once (Choose holds the last frame)
    }
}

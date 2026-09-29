using UnityEngine;

// Walk cycle and sitting for the segmented humanoid (Human.glb's pivots): limbs swing from
// their joints in proportion to how fast the figure moves (easing back to rest when it stops),
// the trailing leg bends at the knee, and sitting down/standing up folds the thighs forward and
// the shins down, hands to the lap, over a short transition instead of snapping. A figure
// without knees shortens its legs to sit instead.
public class HumanoidLimbAnimator : MonoBehaviour
{
    [SerializeField] private Transform movementRoot;
    [SerializeField] private Transform leftShoulder;
    [SerializeField] private Transform rightShoulder;
    [SerializeField] private Transform leftHip;
    [SerializeField] private Transform rightHip;
    [SerializeField] private Transform leftKnee;
    [SerializeField] private Transform rightKnee;
    [SerializeField] private float kneeBendPerSwing = 1.2f; // knee bend per degree the leg swings back
    [SerializeField] private float seatedArmAngle = 25f;    // arms forward, hands on the lap
    [SerializeField] private float swingSpeed = 6f;
    [SerializeField] private float maxSwingAngle = 35f;
    [SerializeField] private float speedForFullSwing = 6f;
    [SerializeField] private float sitSeconds = 0.45f;

    private Vector3 lastPosition;
    private float phase;
    private bool hasLastPosition;
    private float swingAmount;
    private bool seated;
    private float seatedAmount; // 0 standing .. 1 seated

    private void OnEnable()
    {
        hasLastPosition = false;
        phase = 0f;
    }

    public void SetSeated(bool value) => seated = value;

    private void Update()
    {
        float dt = Time.deltaTime;
        if (movementRoot == null || dt <= 0f)
            return;

        seatedAmount = Mathf.MoveTowards(seatedAmount, seated ? 1f : 0f, dt / Mathf.Max(0.05f, sitSeconds));
        float sit = Mathf.SmoothStep(0f, 1f, seatedAmount);

        Vector3 currentPosition = movementRoot.position;
        float horizontalSpeed = 0f;
        if (hasLastPosition)
        {
            Vector3 delta = currentPosition - lastPosition;
            delta.y = 0f;
            horizontalSpeed = delta.magnitude / dt;
        }
        lastPosition = currentPosition;
        hasLastPosition = true;

        // Seated passengers ride a moving bus - that's not walking.
        float targetSwing = sit > 0.01f ? 0f : Mathf.Clamp01(horizontalSpeed / speedForFullSwing);
        swingAmount = Mathf.Lerp(swingAmount, targetSwing, 1f - Mathf.Exp(-10f * dt));
        phase += dt * swingSpeed * Mathf.Max(swingAmount, 0.05f);
        float angle = Mathf.Sin(phase) * maxSwingAngle * swingAmount;

        float seatedArms = -seatedArmAngle * sit;
        if (leftShoulder != null)
            leftShoulder.localRotation = Quaternion.Euler(Mathf.Lerp(-angle, 0f, sit) + seatedArms, 0f, 0f);
        if (rightShoulder != null)
            rightShoulder.localRotation = Quaternion.Euler(Mathf.Lerp(angle, 0f, sit) + seatedArms, 0f, 0f);

        // Knees: the leg swinging back bends (positive hip angle = leg behind); seated, the shin
        // hangs straight down from the thigh folded forward.
        bool hasKnees = leftKnee != null && rightKnee != null;
        if (hasKnees)
        {
            leftKnee.localRotation = Quaternion.Euler(Mathf.Lerp(Mathf.Max(0f, angle) * kneeBendPerSwing, 90f, sit), 0f, 0f);
            rightKnee.localRotation = Quaternion.Euler(Mathf.Lerp(Mathf.Max(0f, -angle) * kneeBendPerSwing, 90f, sit), 0f, 0f);
        }

        // Legs: walking swing blended into the seated pose (folded forward; without knees also
        // shortened so the feet don't poke through the seat in front).
        Vector3 legScale = hasKnees ? Vector3.one : Vector3.Lerp(Vector3.one, new Vector3(1f, 0.55f, 1f), sit);
        if (leftHip != null)
        {
            leftHip.localRotation = Quaternion.Euler(Mathf.Lerp(angle, -90f, sit), 0f, 0f);
            leftHip.localScale = legScale;
        }
        if (rightHip != null)
        {
            rightHip.localRotation = Quaternion.Euler(Mathf.Lerp(-angle, -90f, sit), 0f, 0f);
            rightHip.localScale = legScale;
        }
    }
}

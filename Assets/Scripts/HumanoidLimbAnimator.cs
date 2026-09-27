using UnityEngine;

public class HumanoidLimbAnimator : MonoBehaviour
{
    [SerializeField] private Transform movementRoot;
    [SerializeField] private Transform leftShoulder;
    [SerializeField] private Transform rightShoulder;
    [SerializeField] private Transform leftHip;
    [SerializeField] private Transform rightHip;
    [SerializeField] private float swingSpeed = 6f;
    [SerializeField] private float maxSwingAngle = 35f;
    [SerializeField] private float speedForFullSwing = 6f;

    private Vector3 lastPosition;
    private float phase;
    private bool hasLastPosition;
    private bool seated;

    private void OnEnable()
    {
        hasLastPosition = false;
        phase = 0f;
    }

    // Seated: legs swing forward from the hips (shortened so they don't poke through the
    // seat ahead), arms rest. The walk cycle stays off while seated.
    public void SetSeated(bool value)
    {
        seated = value;
        Vector3 legScale = value ? new Vector3(1f, 0.55f, 1f) : Vector3.one;
        Quaternion legRotation = value ? Quaternion.Euler(-90f, 0f, 0f) : Quaternion.identity;

        if (leftHip != null)
        {
            leftHip.localRotation = legRotation;
            leftHip.localScale = legScale;
        }
        if (rightHip != null)
        {
            rightHip.localRotation = legRotation;
            rightHip.localScale = legScale;
        }
        if (leftShoulder != null)
            leftShoulder.localRotation = Quaternion.identity;
        if (rightShoulder != null)
            rightShoulder.localRotation = Quaternion.identity;
    }

    private void Update()
    {
        if (movementRoot == null || seated)
            return;

        Vector3 currentPosition = movementRoot.position;
        if (!hasLastPosition)
        {
            lastPosition = currentPosition;
            hasLastPosition = true;
            return;
        }

        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;

        Vector3 delta = currentPosition - lastPosition;
        delta.y = 0f;
        float horizontalSpeed = delta.magnitude / dt;
        lastPosition = currentPosition;

        float swingAmount = Mathf.Clamp01(horizontalSpeed / speedForFullSwing);
        phase += dt * swingSpeed * Mathf.Max(swingAmount, 0.05f);

        float angle = Mathf.Sin(phase) * maxSwingAngle * swingAmount;

        if (leftShoulder != null)
            leftShoulder.localRotation = Quaternion.Euler(-angle, 0f, 0f);
        if (rightShoulder != null)
            rightShoulder.localRotation = Quaternion.Euler(angle, 0f, 0f);
        if (leftHip != null)
            leftHip.localRotation = Quaternion.Euler(angle, 0f, 0f);
        if (rightHip != null)
            rightHip.localRotation = Quaternion.Euler(-angle, 0f, 0f);
    }
}

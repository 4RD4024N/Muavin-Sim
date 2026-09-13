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

    private void OnEnable()
    {
        hasLastPosition = false;
        phase = 0f;
    }

    private void Update()
    {
        if (movementRoot == null)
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

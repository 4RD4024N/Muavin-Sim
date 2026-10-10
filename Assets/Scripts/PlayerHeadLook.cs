using UnityEngine;

// A player's figure turns its head (and a little of its neck) to where the player looks - left,
// right, up and down - on every peer: the look comes from PlayerController (the owner's camera,
// synced). Put on top of the animation only on the frames HumanAnimator posed the figure, like
// PassengerLife's head turns (an unposed frame keeps last frame's bones - turning them again
// would wind the head round).
public class PlayerHeadLook : MonoBehaviour
{
    private PlayerController player;
    private HumanAnimator clips;
    private Transform figure, neck, head;
    private Vector2 shown;

    public void Init(PlayerController owner, HumanAnimator animator)
    {
        player = owner;
        clips = animator;
        figure = animator != null ? animator.transform : transform;
        foreach (Transform t in figure.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Neck")
                neck = t;
            else if (t.name == "Head")
                head = t;
        }
        enabled = head != null;
    }

    private void LateUpdate()
    {
        if (player == null || head == null)
            return;
        shown = Vector2.Lerp(shown, player.HeadLook, 1f - Mathf.Exp(-10f * Time.deltaTime));
        if (clips != null && !clips.PosedThisFrame)
            return;
        Vector3 up = figure.up, right = figure.right;
        if (neck != null)
        {
            Turn(neck, up, shown.x * 0.35f);
            Turn(neck, right, shown.y * 0.35f);
        }
        float share = neck != null ? 0.65f : 1f;
        Turn(head, up, shown.x * share);
        Turn(head, right, shown.y * share);
    }

    private static void Turn(Transform bone, Vector3 axis, float degrees)
    {
        if (bone != null && degrees != 0f)
            bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
    }
}

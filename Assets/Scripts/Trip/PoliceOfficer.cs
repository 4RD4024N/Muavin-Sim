using UnityEngine;

// The officer at a police checkpoint (TripManager), on every peer on its own: waits by the
// patrol car; once the bus has pulled up and stopped, walks over to the front door, says his
// lines in a bubble over his head while the papers are checked, and when the checkpoint is
// done (Leave) wishes a good trip, walks back to the car and is gone once the bus is away.
// A copy of the scene's officer figure (the rigged person, dressed by HumanAppearance), moved
// here; HumanAnimator walks it from how it moves.
public class PoliceOfficer : MonoBehaviour
{
    private const float WalkSpeed = 1.35f;

    private static readonly string[] Lines =
    {
        "İyi günler. Ehliyet, ruhsat lütfen.",
        "Takograf kaydına da bir bakalım...",
        "Hız kaydı da burada, bir dakika.",
    };

    private Vector3 post;          // by the car
    private Quaternion postFacing;
    private TextMesh bubble;
    private float bubbleUntil;
    private bool leaving;
    private bool atDoor;
    private int line = -1;
    private float nextLineAt;
    private float goneAt;

    private void OnEnable() => WorldOrigin.Shifted += OnWorldShifted;
    private void OnDisable() => WorldOrigin.Shifted -= OnWorldShifted;

    // The world's origin moved (WorldOrigin): the post by the car too, and the officer once
    // he's on his own (by the car he moves with it).
    private void OnWorldShifted(Vector3 delta)
    {
        post += delta;
        if (transform.parent == null)
            transform.position += delta;
    }

    public void Place(Vector3 position, Quaternion facing)
    {
        post = position;
        postFacing = facing;
        transform.SetPositionAndRotation(position, facing);
        bubble = CreateBubble(transform);
        HumanAppearance appearance = GetComponentInChildren<HumanAppearance>(true);
        if (appearance != null)
            appearance.ApplyPolice(Mathf.RoundToInt(position.x * 13f + position.z * 7f));
    }

    // The checkpoint is done: a last word, back to the car, and away once the bus has left.
    public void Leave()
    {
        leaving = true;
        transform.SetParent(null, true);
        if (atDoor)
            Say("İyi yolculuklar!", 3f);
        goneAt = Time.time + 40f;
    }

    private void Say(string text, float seconds)
    {
        bubble.text = text;
        bubbleUntil = Time.time + seconds;
    }

    private void Update()
    {
        BusInterior bus = BusInterior.All.Count > 0 ? BusInterior.All[0] : null;
        Vehicle vehicle = bus != null ? bus.GetComponent<Vehicle>() : null;
        Vector3 target = post;
        if (!leaving && bus != null && vehicle != null)
        {
            // Pulled up and stopped nearby: to the front door, a step out from the body.
            Vector3 door = bus.FrontDoorWorld + bus.DoorSideWorld * 0.9f;
            bool stopped = Mathf.Abs(vehicle.ForwardSpeed) < 0.5f && Flat(door - post).magnitude < 16f;
            if (stopped)
                target = door;
        }
        Vector3 to = Flat(target - transform.position);
        float distance = to.magnitude;
        bool walking = distance > 0.15f;
        if (walking)
        {
            Vector3 step = to / distance * Mathf.Min(distance, WalkSpeed * Time.deltaTime);
            Vector3 next = transform.position + step;
            if (Physics.Raycast(next + Vector3.up * 1.5f, Vector3.down, out RaycastHit ground, 3f, ~0, QueryTriggerInteraction.Ignore)
                && ground.collider.GetComponentInParent<Vehicle>() == null)
                next.y = ground.point.y;
            transform.position = next;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to, Vector3.up), 240f * Time.deltaTime);
            atDoor = false;
        }
        else if (target != post && bus != null)
        {
            // At the door: facing it, saying his lines.
            Vector3 face = Flat(bus.FrontDoorWorld - transform.position);
            if (face.sqrMagnitude > 0.01f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(face, Vector3.up), 240f * Time.deltaTime);
            if (!atDoor)
            {
                atDoor = true;
                line = -1;
                nextLineAt = Time.time + 0.3f;
            }
            if (Time.time >= nextLineAt && line < Lines.Length - 1)
            {
                line++;
                Say(Lines[line], 2.6f);
                nextLineAt = Time.time + 3f;
            }
        }
        else
        {
            transform.rotation = Quaternion.RotateTowards(transform.rotation, postFacing, 120f * Time.deltaTime);
        }

        bubble.gameObject.SetActive(Time.time < bubbleUntil);
        Camera view = Camera.main;
        if (bubble.gameObject.activeSelf && view != null)
            bubble.transform.rotation = Quaternion.LookRotation(bubble.transform.position - view.transform.position, Vector3.up);

        if (leaving && !walking && (bus == null || Flat(bus.transform.position - transform.position).magnitude > 60f || Time.time > goneAt))
            Destroy(gameObject);
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private static TextMesh CreateBubble(Transform parent)
    {
        GameObject obj = new GameObject("OfficerSpeech");
        obj.transform.SetParent(parent, false);
        obj.transform.localPosition = new Vector3(0f, 2.15f, 0f);
        TextMesh text = obj.AddComponent<TextMesh>();
        text.font = UiTheme.Font;
        text.fontSize = 48;
        text.characterSize = 0.035f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.color = Color.white;
        obj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        obj.SetActive(false);
        return text;
    }
}

using UnityEngine;

// Small life on top of a passenger's clips (HumanAnimator's rigged figure), each peer on its
// own - nothing in it matters to the game:
//   seated  - now looking about, now head down over a phone in their lap (its screen lit) or
//             reading a book or the paper, now
//             dozing off (more at night); breathing; leaning with the bus - into the seat
//             back pulling away, forward braking, out of the corners
//   waiting - (standing still, the queue at the door) glancing around, shifting their weight
// Bones are turned about the figure's own axes after the animator has posed them (LateUpdate),
// so it doesn't depend on how the rig's bones are oriented.
public class PassengerLife : MonoBehaviour
{
    private enum Mood { Looking, Phone, Reading, Dozing }

    private Passenger passenger;
    // Someone seated who isn't a passenger (RestStopCrowd): seated life, no bus to lean with.
    public bool ForceSeated { get; set; }
    private Transform figure;
    private HumanAnimator clips; // only on the frames it posed the figure (far ones skip some)
    private float gathered;
    private Transform hips, spine, chest, neck, head, handL, handR;
    private BusInterior bus;
    // What's in their hands (PropKit): the phone or the reading, and maybe a shopping bag
    // carried while they walk and wait.
    private Transform held;
    private string heldKind;
    private readonly System.Collections.Generic.List<(Material material, int property)> screen = new System.Collections.Generic.List<(Material, int)>();
    private string readingKind = "Prop_Book";
    private bool carriesBag;
    private Transform bag;
    private Transform bagGrip;

    private Mood mood;
    private float moodUntil;
    private float lookUntil;
    private Vector2 look;        // yaw, pitch the head turns to (degrees)
    private Vector2 shownLook;
    private float phoneAmount;   // 0..1, head down and the phone up
    private float dozeAmount;
    private float dozeRoll;
    private float breathPhase;
    private float shiftPhase;

    // The lean the ride causes (sprung).
    private Vector2 lean, leanVelocity; // x sideways, y forward (degrees)

    private Transform lastParent;
    private Vector3 lastLocal;
    private float walkSpeed;

    private void Start()
    {
        passenger = GetComponent<Passenger>();
        Animator animator = GetComponentInChildren<Animator>(true);
        if (animator == null)
        {
            enabled = false;
            return;
        }
        figure = animator.transform;
        clips = GetComponentInChildren<HumanAnimator>(true);
        foreach (Transform t in figure.GetComponentsInChildren<Transform>(true))
        {
            switch (t.name)
            {
                case "Hips": hips = t; break;
                case "Spine": spine = t; break;
                case "Chest": chest = t; break;
                case "Neck": neck = t; break;
                case "Head": head = t; break;
                case "Hand.L": handL = t; break;
                case "Hand.R": handR = t; break;
            }
        }
        if (head == null || chest == null)
        {
            enabled = false;
            return;
        }
        breathPhase = Random.value * 10f;
        carriesBag = Random.value < 0.3f;
        shiftPhase = Random.value * 10f;
        PickMood();
    }

    // An announcement: they look up toward the front for a moment.
    public void Attend()
    {
        if (passenger == null || !passenger.IsSeated)
            return;
        look = new Vector2(Random.Range(-8f, 8f), Random.Range(2f, 6f));
        lookUntil = Time.time + Random.Range(2.5f, 4f);
        if (mood != Mood.Dozing || Random.value < 0.5f)
            moodUntil = Mathf.Min(moodUntil, Time.time + 3f); // the phone down a moment
        phoneAmount = Mathf.Min(phoneAmount, 0.4f);
    }

    private void PickMood()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        float night = world != null ? world.Darkness : 0f;
        float roll = Random.value;
        float dozeChance = 0.12f + night * 0.35f;
        mood = roll < dozeChance ? Mood.Dozing
            : roll < dozeChance + 0.3f ? Mood.Phone
            : roll < dozeChance + 0.45f ? Mood.Reading
            : Mood.Looking;
        readingKind = Random.value < 0.6f ? "Prop_Book" : "Prop_Newspaper";
        moodUntil = Time.time + mood switch
        {
            Mood.Dozing => Random.Range(20f, 60f),
            Mood.Phone => Random.Range(10f, 35f),
            Mood.Reading => Random.Range(20f, 50f),
            _ => Random.Range(8f, 20f),
        };
        dozeRoll = Random.Range(-14f, 14f);
    }

    private void LateUpdate()
    {
        if (figure == null)
            return;
        gathered += Time.deltaTime;
        if (clips != null && !clips.PosedThisFrame)
            return; // turned on top of last frame's pose they'd add up
        float dt = gathered;
        gathered = 0f;
        if (dt <= 0f)
            return;
        // Out of the trip (parked in the pool, hidden): nothing in their hands either.
        if (passenger != null && !passenger.InTrip)
        {
            if (held != null)
            {
                Destroy(held.gameObject);
                held = null;
                heldKind = null;
            }
            if (bag != null && bag.gameObject.activeSelf)
                bag.gameObject.SetActive(false);
            return;
        }
        bool seated = ForceSeated || (passenger != null && passenger.IsSeated);
        MeasureWalking(dt);
        bool waiting = !seated && walkSpeed < 0.2f;

        if (Time.time >= moodUntil)
            PickMood();
        Mood now = seated ? mood : Mood.Looking;

        // Where the head goes.
        if (Time.time >= lookUntil)
        {
            lookUntil = Time.time + Random.Range(1.5f, 5f);
            bool glance = Random.value < 0.35f;
            look = glance ? new Vector2(Random.Range(-55f, 55f), Random.Range(-8f, 6f)) : new Vector2(Random.Range(-12f, 12f), Random.Range(-4f, 4f));
        }
        bool handsBusy = now == Mood.Phone || now == Mood.Reading;
        phoneAmount = Mathf.MoveTowards(phoneAmount, handsBusy ? 1f : 0f, dt * 1.2f);
        dozeAmount = Mathf.MoveTowards(dozeAmount, now == Mood.Dozing ? 1f : 0f, dt * (now == Mood.Dozing ? 0.25f : 1.5f));
        float awake = (1f - phoneAmount) * (1f - dozeAmount);
        Vector2 lookTarget = (seated || waiting) ? look * awake : Vector2.zero;
        shownLook = Vector2.Lerp(shownLook, lookTarget, 1f - Mathf.Exp(-3f * dt));

        Vector3 up = figure.up, right = figure.right, forward = figure.forward;

        // Breathing: slower and deeper asleep.
        breathPhase += dt * Mathf.Lerp(1.6f, 1.05f, dozeAmount);
        float breath = Mathf.Sin(breathPhase) * Mathf.Lerp(1.2f, 2f, dozeAmount);
        Turn(chest, right, -breath * 0.6f);

        // Leaning with the bus (seated only).
        Vector2 leanTarget = seated && !ForceSeated ? RideLean(dt) : Vector2.zero;
        lean = Vector2.SmoothDamp(lean, leanTarget, ref leanVelocity, 0.25f, Mathf.Infinity, dt);
        if (spine != null)
        {
            Turn(spine, forward, -lean.x * 0.5f);
            Turn(spine, right, lean.y * 0.5f);
        }
        Turn(chest, forward, -lean.x * 0.5f);
        Turn(chest, right, lean.y * 0.5f);

        // Waiting: the weight shifting from foot to foot now and then.
        if (waiting && hips != null)
        {
            shiftPhase += dt * 0.35f;
            float shift = Mathf.Sin(shiftPhase) * 3f;
            Turn(hips, forward, shift);
            Turn(chest, forward, -shift * 0.7f);
        }

        // The head: looking about, down at the phone, or nodding off (falling to one side, now
        // and then jerking back up a little).
        float nod = dozeAmount * (24f + Mathf.Sin(Time.time * 0.21f + shiftPhase) * 4f);
        float headPitch = -shownLook.y + phoneAmount * (mood == Mood.Reading && readingKind == "Prop_Newspaper" ? 12f : 26f) + nod;
        float headRoll = dozeAmount * dozeRoll;
        if (neck != null)
        {
            Turn(neck, up, shownLook.x * 0.4f);
            Turn(neck, right, headPitch * 0.4f);
        }
        Turn(head, up, shownLook.x * (neck != null ? 0.6f : 1f));
        Turn(head, right, headPitch * (neck != null ? 0.6f : 1f));
        Turn(head, forward, headRoll - lean.x * 0.6f);

        UpdateHeld(seated);
        UpdateBag(seated);
    }

    private static void Turn(Transform bone, Vector3 axis, float degrees)
    {
        if (bone != null && degrees != 0f)
            bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
    }

    // Measured against what they stand in (the bus, once in it).
    private void MeasureWalking(float dt)
    {
        Transform parent = transform.parent;
        Vector3 local = parent != null ? parent.InverseTransformPoint(transform.position) : transform.position;
        if (parent != lastParent)
        {
            lastParent = parent;
            lastLocal = local;
            return;
        }
        Vector3 moved = local - lastLocal;
        moved.y = 0f;
        lastLocal = local;
        walkSpeed = Mathf.Lerp(walkSpeed, moved.magnitude / dt, 1f - Mathf.Exp(-6f * dt));
    }

    // Degrees: x out of the corner (to the outside), y forward when braking, back pulling away
    // - from the bus's smoothed ride acceleration (BusInterior).
    private Vector2 RideLean(float dt)
    {
        if (bus == null || !bus.isActiveAndEnabled) // gone, or the parked bus after a swap
        {
            bus = Vehicle.OnServiceBus<BusInterior>();
            if (bus == null)
                return Vector2.zero;
        }
        float sideways = Mathf.Clamp(bus.RideLateral * 1.6f, -9f, 9f);
        float forwardLean = Mathf.Clamp(-bus.RideLongitudinal * 1.8f, -6f, 9f);
        return new Vector2(sideways, forwardLean);
    }

    // The phone or the reading: held between the hands, in the lap (the phone, the book) or up
    // in front of the chest (the paper), turned to the face; the phone's screen glows.
    private void UpdateHeld(bool seated)
    {
        string want = seated && phoneAmount > 0.05f && handL != null && handR != null
            ? (mood == Mood.Reading ? readingKind : mood == Mood.Phone ? "Prop_Phone" : heldKind)
            : null;
        if (want != heldKind && held != null)
        {
            Destroy(held.gameObject);
            held = null;
        }
        if (want == null)
        {
            heldKind = null;
            return;
        }
        if (held == null)
        {
            held = BuildHeld(want);
            heldKind = want;
        }
        bool paper = want == "Prop_Newspaper";
        Vector3 between = (handL.position + handR.position) * 0.5f
            + figure.up * ((paper ? 0.16f : 0.04f) + 0.1f * phoneAmount) + figure.forward * (paper ? 0.12f : 0.03f);
        Vector3 toFace = (head.position - between).normalized;
        // Flat side (+Y) to the face, the long side (+Z) away from them.
        held.SetPositionAndRotation(between, Quaternion.LookRotation(Vector3.Cross(figure.right, toFace), toFace));
        held.localScale = Vector3.one * Mathf.SmoothStep(0.3f, 1f, phoneAmount);
        if (screen.Count > 0)
        {
            float glow = 0.6f + Mathf.PerlinNoise(Time.time * 0.7f, shiftPhase) * 0.5f;
            foreach ((Material material, int property) in screen)
                material.SetColor(property, new Color(0.35f, 0.45f, 0.6f) * glow);
        }
    }

    // Walking and waiting, some carry a shopping bag hanging from the right hand.
    private void UpdateBag(bool seated)
    {
        bool show = carriesBag && !seated && handR != null;
        if (!show)
        {
            if (bag != null && bag.gameObject.activeSelf)
                bag.gameObject.SetActive(false);
            return;
        }
        if (bag == null)
        {
            GameObject made = PropKit.Spawn("Prop_PlasticBag", transform);
            if (made == null)
            {
                carriesBag = false;
                return;
            }
            bag = made.transform;
            bagGrip = FindIn(bag, "Point_Grip");
        }
        if (!bag.gameObject.activeSelf)
            bag.gameObject.SetActive(true);
        bag.rotation = Quaternion.LookRotation(figure.right, Vector3.up);
        Vector3 grip = bagGrip != null ? bagGrip.position - bag.position : Vector3.up * 0.15f;
        bag.position = handR.position - grip;
    }

    private static Transform FindIn(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }

    private Transform BuildHeld(string kind)
    {
        screen.Clear();
        GameObject made = PropKit.Spawn(kind, transform);
        if (made == null)
            return BuildPhone();
        foreach (Renderer r in made.GetComponentsInChildren<Renderer>())
        {
            foreach (Material material in r.materials)
            {
                if (material == null || !material.name.StartsWith("Prop_PhoneScreen"))
                    continue;
                if (material.HasProperty("emissiveFactor"))
                    screen.Add((material, Shader.PropertyToID("emissiveFactor")));
                if (material.HasProperty("_EmissionColor"))
                {
                    material.EnableKeyword("_EMISSION");
                    screen.Add((material, Shader.PropertyToID("_EmissionColor")));
                }
            }
        }
        return made.transform;
    }

    // Without the props model: a plain phone of two shapes.
    private Transform BuildPhone()
    {
        GameObject root = new GameObject("Phone");
        root.transform.SetParent(transform, false);
        GameObject body = RuntimeMaterials.Primitive(PrimitiveType.Cube);
        Destroy(body.GetComponent<Collider>());
        body.transform.SetParent(root.transform, false);
        body.transform.localScale = new Vector3(0.072f, 0.008f, 0.15f); // flat, screen facing +Y
        Renderer bodyRenderer = body.GetComponent<Renderer>();
        bodyRenderer.material.SetColor("_BaseColor", new Color(0.05f, 0.05f, 0.06f));
        bodyRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        GameObject glass = RuntimeMaterials.Primitive(PrimitiveType.Quad);
        Destroy(glass.GetComponent<Collider>());
        glass.transform.SetParent(root.transform, false);
        glass.transform.localPosition = new Vector3(0f, 0.0045f, 0f);
        glass.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        glass.transform.localScale = new Vector3(0.064f, 0.135f, 1f);
        Renderer screenRenderer = glass.GetComponent<Renderer>();
        Material lit = new Material(RuntimeMaterials.LitEmission);
        lit.SetColor("_BaseColor", new Color(0.05f, 0.06f, 0.08f));
        screenRenderer.sharedMaterial = lit;
        screenRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        screen.Add((lit, Shader.PropertyToID("_EmissionColor")));
        return root.transform;
    }
}

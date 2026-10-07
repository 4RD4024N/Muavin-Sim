using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

// Pouring cologne into a passenger's cupped hands (E with the cologne at a seated passenger who
// wants some, or is offered it): on this player's screen only, a 3D view over the dimmed world
// - the two hands held out below, the bottle above. The mouse moves the bottle's spout over
// them (and higher or lower), the left button held tips it and the cologne runs out drop by
// drop. The bus's ride moves everything: a bend or a brake sways the hands and the bottle each
// their own way and carries the falling drops off sideways (BusInterior's ride acceleration),
// the road jolts them. Drops landing in the palms count; the rest is spilt. Once the hands are
// full (or E stops it early) the cologne's handed over, as good as little was spilt
// (PlayerController -> Passenger.TryServe's quality). Esc puts it away untouched.
//
// Built once, far below the world, seen through an overlay camera only while open (like the
// depot's view). Models from Resources/ColognePour (CuppedHands, ColognePourBottle) when
// there, primitives otherwise.
public class ColognePour : MonoBehaviour
{
    public static bool Visible => instance != null && instance.open;
    private static ColognePour instance;

    private static readonly Vector3 StageOrigin = new Vector3(80f, -3000f, 0f);
    private static readonly Vector3 HandsAt = new Vector3(0f, 0f, 0.32f);
    private const float CameraHeight = 0.52f, CameraPitch = 58f;
    private const int FullHands = 26;          // drops for a full palmful
    private const float BowlRadius = 0.056f;   // the palms' dish, as caught
    private const float RideCarry = 0.7f;      // how much of the ride's pull the falling drops feel (a game, not a lab)
    private const float MaxTilt = 125f, PourFrom = 92f;
    private const float DropsPerSecond = 22f;
    private const float CloseDistance = 3.2f;

    private class Drop
    {
        public Transform transform;
        public Vector3 position, velocity;
        public bool live;
    }

    private bool open;
    private int openedFrame;
    private PlayerController player;
    private Passenger passenger;
    private Camera playerCamera;

    private GameObject stage;
    private Camera stageCamera;
    private Transform hands, bowl, bottle, spout, pool;
    private Vector3 bowlRest, bottleSpoutLocal;
    private readonly List<Drop> drops = new List<Drop>();
    private Mesh dropMesh;
    private Material dropMaterial;
    private ParticleSystem splash;
    private Canvas canvas;
    private Text status, hint;

    // The game's state while open.
    private float tilt, pourCarry;
    private int caught, spilt;
    private Vector3 spoutAt, spoutSway, spoutSwayVelocity, handsSway, handsSwayVelocity;
    private Vector2 rideBefore;
    private float finishAt = -1f;

    public static void Open(PlayerController who, Passenger whom)
    {
        if (who == null || !who.IsOwner || whom == null)
            return;
        if (instance == null)
        {
            GameObject root = new GameObject("ColognePour");
            DontDestroyOnLoad(root);
            instance = root.AddComponent<ColognePour>();
        }
        instance.Show(who, whom);
    }

    public static void Close()
    {
        if (instance != null)
            instance.Hide();
    }

    private void Show(PlayerController who, Passenger whom)
    {
        player = who;
        passenger = whom;
        if (stage == null)
            BuildStage();
        playerCamera = who.ViewCamera != null ? who.ViewCamera : Camera.main;
        if (playerCamera == null)
            return;
        stage.SetActive(true);
        canvas.gameObject.SetActive(true);
        stageCamera.enabled = true;
        UniversalAdditionalCameraData baseData = playerCamera.GetUniversalAdditionalCameraData();
        if (baseData != null && !baseData.cameraStack.Contains(stageCamera))
            baseData.cameraStack.Add(stageCamera);
        open = true;
        openedFrame = Time.frameCount;
        tilt = 0f;
        pourCarry = 0f;
        caught = spilt = 0;
        finishAt = -1f;
        spoutSway = spoutSwayVelocity = handsSway = handsSwayVelocity = Vector3.zero;
        spoutAt = HandsAt + new Vector3(0f, 0.2f, 0f);
        foreach (Drop drop in drops)
            Retire(drop);
        UpdatePool();
        player.SetHandVisualHidden(true);
    }

    // Shut, with the cologne handed over (as good as 'quality') or not ('quality' < 0).
    private void Hide(float quality = -1f)
    {
        if (!open)
            return;
        open = false;
        if (playerCamera != null)
            playerCamera.GetUniversalAdditionalCameraData()?.cameraStack.Remove(stageCamera);
        if (stageCamera != null)
            stageCamera.enabled = false;
        if (stage != null)
            stage.SetActive(false);
        if (canvas != null)
            canvas.gameObject.SetActive(false);
        if (player != null)
        {
            player.SetHandVisualHidden(false);
            if (quality >= 0f && passenger != null)
                player.RequestPourCologne(passenger, quality);
        }
        player = null;
        passenger = null;
    }

    private void OnDestroy()
    {
        Hide();
        if (instance == this)
            instance = null;
    }

    // --- Building (once) ---

    private void BuildStage()
    {
        stage = new GameObject("CologneStage");
        stage.transform.SetParent(transform, false);
        stage.transform.position = StageOrigin;

        GameObject cameraObject = new GameObject("CologneCamera");
        cameraObject.transform.SetParent(stage.transform, false);
        cameraObject.transform.localPosition = new Vector3(0f, CameraHeight, 0f);
        cameraObject.transform.localRotation = Quaternion.Euler(CameraPitch, 0f, 0f);
        stageCamera = cameraObject.AddComponent<Camera>();
        stageCamera.nearClipPlane = 0.03f;
        stageCamera.farClipPlane = 4f;
        stageCamera.fieldOfView = 50f;
        stageCamera.enabled = false;
        UniversalAdditionalCameraData data = stageCamera.GetUniversalAdditionalCameraData();
        data.renderType = CameraRenderType.Overlay;
        data.renderShadows = false;
        data.renderPostProcessing = false;

        // The world behind, dimmed, and a hint of the passenger's lap under the hands.
        GameObject backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(backdrop.GetComponent<Collider>());
        backdrop.name = "Backdrop";
        backdrop.transform.SetParent(cameraObject.transform, false);
        backdrop.transform.localPosition = new Vector3(0f, 0f, 3.2f);
        backdrop.transform.localScale = new Vector3(12f, 7f, 1f);
        Material dim = RuntimeMaterials.UnlitTransparent != null ? new Material(RuntimeMaterials.UnlitTransparent) : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        Color shade = new Color(0.02f, 0.02f, 0.03f, 0.62f);
        dim.SetColor("_BaseColor", shade);
        dim.color = shade;
        backdrop.GetComponent<Renderer>().sharedMaterial = dim;
        TrayVisual.Part(stage.transform, HandsAt + new Vector3(0f, -0.14f, 0.05f), new Vector3(0.7f, 0.06f, 0.45f), new Color(0.2f, 0.24f, 0.32f));

        GameObject lampObject = new GameObject("Lamp");
        lampObject.transform.SetParent(stage.transform, false);
        lampObject.transform.localPosition = new Vector3(0.1f, 0.8f, 0.15f);
        Light lamp = lampObject.AddComponent<Light>();
        lamp.type = LightType.Point;
        lamp.range = 3f;
        lamp.intensity = 1.1f;
        lamp.shadows = LightShadows.None;

        BuildHands();
        BuildBottle();

        dropMesh = BuildDropMesh();
        dropMaterial = RuntimeMaterials.UnlitTransparent != null ? new Material(RuntimeMaterials.UnlitTransparent) : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        Color cologne = new Color(0.85f, 0.95f, 0.55f, 0.85f);
        dropMaterial.SetColor("_BaseColor", cologne);
        dropMaterial.color = cologne;

        GameObject splashObject = new GameObject("Splash");
        splashObject.transform.SetParent(stage.transform, false);
        splash = splashObject.AddComponent<ParticleSystem>();
        splash.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = splash.main;
        main.playOnAwake = false;
        main.loop = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.15f, 0.35f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 0.6f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.004f, 0.009f);
        main.startColor = cologne;
        main.gravityModifier = 0.6f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var emission = splash.emission;
        emission.rateOverTime = 0f;
        var shape = splash.shape;
        shape.shapeType = ParticleSystemShapeType.Hemisphere;
        shape.radius = 0.01f;
        splashObject.transform.rotation = Quaternion.LookRotation(Vector3.up);
        Material puff = BusSpray.BuildMaterial();
        if (puff != null)
            splashObject.GetComponent<ParticleSystemRenderer>().sharedMaterial = puff;

        BuildCanvas();
        stage.SetActive(false);
    }

    private void BuildHands()
    {
        GameObject root = new GameObject("Hands");
        root.transform.SetParent(stage.transform, false);
        root.transform.localPosition = HandsAt;
        hands = root.transform;
        GameObject model = Resources.Load<GameObject>("ColognePour/CuppedHands");
        if (model != null)
        {
            GameObject placed = Instantiate(model, root.transform, false);
            placed.name = "CuppedHands";
            // Forearms towards the camera (the cuffs nearer than the fingertips).
            Transform cuffs = FindDeep(placed.transform, "Cuffs");
            if (cuffs != null && cuffs.TryGetComponent(out Renderer cuffRenderer))
            {
                Vector3 toCuffs = root.transform.InverseTransformPoint(cuffRenderer.bounds.center);
                toCuffs.y = 0f;
                if (toCuffs.sqrMagnitude > 1e-6f)
                    placed.transform.localRotation = Quaternion.FromToRotation(toCuffs.normalized, Vector3.back) * placed.transform.localRotation;
            }
            Transform marker = FindDeep(placed.transform, "Point_Bowl");
            bowl = marker != null ? marker : MakeBowl(root.transform, new Vector3(0f, 0.02f, 0f));
        }
        else
        {
            Color skin = new Color(0.79f, 0.6f, 0.48f);
            foreach (float side in new[] { -1f, 1f })
            {
                TrayVisual.Part(root.transform, new Vector3(side * 0.045f, 0.018f, 0f), new Vector3(0.085f, 0.03f, 0.13f), skin, PrimitiveType.Sphere);
                TrayVisual.Part(root.transform, new Vector3(side * 0.075f, 0.03f, 0.03f), new Vector3(0.025f, 0.03f, 0.06f), skin, PrimitiveType.Sphere);
                TrayVisual.Part(root.transform, new Vector3(side * 0.05f, 0.01f, -0.1f), new Vector3(0.05f, 0.045f, 0.12f), skin, PrimitiveType.Cylinder)
                    .transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            }
            bowl = MakeBowl(root.transform, new Vector3(0f, 0.022f, 0f));
        }
        // The cologne gathering in the palms.
        GameObject pooled = TrayVisual.Part(bowl, new Vector3(0f, 0.008f, 0f), Vector3.one, new Color(0.7f, 0.88f, 0.25f), PrimitiveType.Sphere);
        pooled.name = "Pool";
        pool = pooled.transform;
        bowlRest = hands.InverseTransformPoint(bowl.position);
    }

    private static Transform MakeBowl(Transform parent, Vector3 local)
    {
        Transform marker = new GameObject("Point_Bowl").transform;
        marker.SetParent(parent, false);
        marker.localPosition = local;
        return marker;
    }

    private void BuildBottle()
    {
        GameObject root = new GameObject("Bottle");
        root.transform.SetParent(stage.transform, false);
        bottle = root.transform;
        GameObject model = Resources.Load<GameObject>("ColognePour/ColognePourBottle");
        if (model != null)
        {
            GameObject placed = Instantiate(model, root.transform, false);
            placed.name = "PourBottle";
            spout = FindDeep(placed.transform, "Point_Spout");
        }
        if (spout == null)
        {
            if (model == null)
            {
                TrayVisual.Part(root.transform, new Vector3(0f, 0.08f, 0f), new Vector3(0.07f, 0.16f, 0.045f), new Color(0.85f, 0.93f, 0.6f));
                TrayVisual.Part(root.transform, new Vector3(0f, 0.18f, 0f), new Vector3(0.022f, 0.02f, 0.022f), new Color(0.95f, 0.95f, 0.93f), PrimitiveType.Cylinder);
            }
            spout = new GameObject("Point_Spout").transform;
            spout.SetParent(root.transform, false);
            spout.localPosition = new Vector3(0f, 0.2f, 0f);
        }
        bottleSpoutLocal = root.transform.InverseTransformPoint(spout.position);
        foreach (Collider collider in root.GetComponentsInChildren<Collider>(true))
            Destroy(collider);
    }

    private void BuildCanvas()
    {
        GameObject canvasObject = new GameObject("CologneCanvas");
        canvasObject.transform.SetParent(transform, false);
        canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 40;
        CanvasScaler scaler = canvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        status = ScreenText(canvasObject.transform, "Status", new Vector2(0.5f, 1f), new Vector2(0f, -70f), 34, FontStyle.Bold);
        hint = ScreenText(canvasObject.transform, "Hint", new Vector2(0.5f, 0f), new Vector2(0f, 60f), 26, FontStyle.Normal);
        hint.text = "Fare: şişeyi gezdir   ·   Sol tık basılı: dök   ·   E: bitir, ikram et   ·   Esc: vazgeç";
        canvasObject.SetActive(false);
    }

    private static Text ScreenText(Transform parent, string name, Vector2 anchor, Vector2 offset, int size, FontStyle style)
    {
        GameObject textObject = new GameObject(name);
        textObject.transform.SetParent(parent, false);
        RectTransform rect = textObject.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = new Vector2(0.5f, anchor.y);
        rect.anchoredPosition = offset;
        rect.sizeDelta = new Vector2(1700f, 60f);
        Text text = textObject.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.raycastTarget = false;
        Outline outline = textObject.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.8f);
        outline.effectDistance = new Vector2(2f, -2f);
        return text;
    }

    private static Mesh BuildDropMesh()
    {
        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Mesh mesh = sphere.GetComponent<MeshFilter>().sharedMesh;
        Destroy(sphere);
        return mesh;
    }

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }

    // --- While open ---

    private void Update()
    {
        if (!open)
            return;
        if (player == null || passenger == null || !player.IsSpawned || ShouldClose())
        {
            Hide();
            return;
        }
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && Time.frameCount > openedFrame)
        {
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                Hide();
                return;
            }
            if (keyboard.eKey.wasPressedThisFrame)
            {
                Hide(caught + spilt > 0 ? Quality() : -1f);
                return;
            }
        }
        if (finishAt > 0f && Time.time >= finishAt)
        {
            Hide(Quality());
            return;
        }

        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        Vector2 ride = Ride();
        Sway(dt, ride);
        Steer(dt);
        Pour(dt, ride);
        FlyDrops(dt, ride);

        int percent = Mathf.RoundToInt(100f * Mathf.Min(1f, caught / (float)FullHands));
        status.text = $"KOLONYA   ·   Avuç %{percent}   ·   Dökülen {spilt}";
    }

    private bool ShouldClose()
    {
        if (player.KnockedDown || player.IsDriving || player.HeldDrink != DrinkType.Cologne)
            return true;
        if (!passenger.IsSeated || (player.transform.position - passenger.transform.position).sqrMagnitude > CloseDistance * CloseDistance)
            return true;
        return MainMenu.Visible || SettingsMenu.AnyOpen || TripHud.ReportOpen || TicketMenu.Visible;
    }

    // The bus's ride (m/s²): x across, y along - zero off the bus.
    private Vector2 Ride()
    {
        // The passenger's bus (they're surely in it, seated).
        BusInterior interior = BusInterior.FindContaining(passenger.transform.position + Vector3.up * 0.5f)
                               ?? BusInterior.FindContaining(player.transform.position + Vector3.up * 0.1f);
        return interior != null ? new Vector2(interior.RideLateral, interior.RideLongitudinal) : Vector2.zero;
    }

    // The hands and the bottle hand each swing on their own spring with the ride (the bottle,
    // further from anything to brace on, more), and both shake on the road.
    private void Sway(float dt, Vector2 ride)
    {
        Vector2 jolt = (ride - rideBefore) / Mathf.Max(dt, 0.001f);
        rideBefore = ride;
        float t = Time.time;
        float rough = 0.0015f + 0.0006f * Mathf.Min(ride.magnitude, 4f);
        Vector3 shake = new Vector3(Mathf.PerlinNoise(t * 7f, 1.3f) - 0.5f, Mathf.PerlinNoise(t * 9f, 4.1f) - 0.5f, Mathf.PerlinNoise(t * 6f, 7.7f) - 0.5f) * rough * 2f;

        Vector3 handsPush = new Vector3(-ride.x, 0f, -ride.y) * 0.008f + new Vector3(0f, -Mathf.Clamp(jolt.magnitude, 0f, 30f) * 0.0002f, 0f);
        Spring(ref handsSway, ref handsSwayVelocity, handsPush, 60f, 9f, dt);
        hands.localPosition = HandsAt + handsSway + shake;

        Vector3 bottlePush = new Vector3(-ride.x, 0f, -ride.y) * 0.014f;
        Spring(ref spoutSway, ref spoutSwayVelocity, bottlePush, 35f, 6f, dt);
    }

    private static void Spring(ref Vector3 value, ref Vector3 velocity, Vector3 target, float stiffness, float damping, float dt)
    {
        Vector3 force = (target - value) * stiffness - velocity * damping;
        velocity += force * dt;
        value += velocity * dt;
    }

    // The mouse places the spout over the hands (side to side, and how high); the left button
    // tips the bottle.
    private void Steer(float dt)
    {
        Mouse mouse = Mouse.current;
        Vector2 at = mouse != null ? mouse.position.ReadValue() : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        float u = Mathf.Clamp01(at.x / Mathf.Max(1f, Screen.width)), v = Mathf.Clamp01(at.y / Mathf.Max(1f, Screen.height));
        Vector3 wanted = HandsAt + new Vector3(Mathf.Lerp(-0.2f, 0.2f, u), Mathf.Lerp(0.18f, 0.36f, v), 0f);
        spoutAt = Vector3.Lerp(spoutAt, wanted, 1f - Mathf.Exp(-dt * 14f));
        bool pouring = mouse != null && mouse.leftButton.isPressed && finishAt < 0f;
        tilt = Mathf.MoveTowards(tilt, pouring ? MaxTilt : 0f, (pouring ? 260f : 400f) * dt);

        // Turned about its spout, which stays where it's held: the bottle swings round it.
        Quaternion turn = Quaternion.Euler(0f, 0f, tilt);
        Vector3 spoutWorld = spoutAt + spoutSway;
        bottle.localRotation = turn;
        bottle.localPosition = spoutWorld - turn * bottleSpoutLocal;
    }

    private void Pour(float dt, Vector2 ride)
    {
        if (tilt < PourFrom || finishAt > 0f)
            return;
        float rate = DropsPerSecond * Mathf.InverseLerp(PourFrom, MaxTilt, tilt);
        pourCarry += rate * dt;
        Vector3 from = stage.transform.InverseTransformPoint(spout.position);
        Vector3 outward = stage.transform.InverseTransformDirection(spout.up);
        while (pourCarry >= 1f)
        {
            pourCarry -= 1f;
            Drop drop = Spawn();
            drop.position = from;
            drop.velocity = outward * 0.25f + spoutSwayVelocity + Random.insideUnitSphere * 0.03f;
        }
    }

    // Falling under gravity, pushed by the ride (in the bus, a bend throws everything loose
    // the other way); caught in the palms' dish or spilt past them.
    private void FlyDrops(float dt, Vector2 ride)
    {
        Vector3 accel = new Vector3(-ride.x * RideCarry, -9.81f, -ride.y * RideCarry);
        Vector3 bowlAt = stage.transform.InverseTransformPoint(bowl.position);
        foreach (Drop drop in drops)
        {
            if (!drop.live)
                continue;
            Vector3 before = drop.position;
            drop.velocity += accel * dt;
            drop.position += drop.velocity * dt;
            if (before.y >= bowlAt.y && drop.position.y < bowlAt.y)
            {
                Vector2 off = new Vector2(drop.position.x - bowlAt.x, drop.position.z - bowlAt.z);
                if (off.magnitude <= BowlRadius)
                {
                    caught++;
                    Retire(drop);
                    UpdatePool();
                    if (caught >= FullHands && finishAt < 0f)
                        finishAt = Time.time + 0.6f;
                    continue;
                }
            }
            if (drop.position.y < bowlAt.y - 0.13f)
            {
                spilt++;
                splash.transform.position = stage.transform.TransformPoint(drop.position);
                splash.Emit(4);
                Retire(drop);
                continue;
            }
            drop.transform.localPosition = drop.position;
        }
    }

    private Drop Spawn()
    {
        Drop drop = drops.Find(d => !d.live);
        if (drop == null)
        {
            GameObject dropObject = new GameObject("Drop");
            dropObject.transform.SetParent(stage.transform, false);
            dropObject.transform.localScale = Vector3.one * 0.008f;
            dropObject.AddComponent<MeshFilter>().sharedMesh = dropMesh;
            MeshRenderer renderer = dropObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = dropMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            drop = new Drop { transform = dropObject.transform };
            drops.Add(drop);
        }
        drop.live = true;
        drop.transform.gameObject.SetActive(true);
        return drop;
    }

    private static void Retire(Drop drop)
    {
        drop.live = false;
        if (drop.transform != null)
            drop.transform.gameObject.SetActive(false);
    }

    // The cologne in the palms: a thin pool widening as it fills.
    private void UpdatePool()
    {
        if (pool == null)
            return;
        float fill = Mathf.Clamp01(caught / (float)FullHands);
        pool.gameObject.SetActive(fill > 0f);
        float size = Mathf.Lerp(0.03f, 0.1f, fill);
        Vector3 lossy = pool.parent.lossyScale;
        pool.localScale = new Vector3(size / Mathf.Max(0.0001f, lossy.x), 0.01f / Mathf.Max(0.0001f, lossy.y), size * 0.85f / Mathf.Max(0.0001f, lossy.z));
    }

    // How well it went: how much of what was poured landed in the hands, and how full they got.
    private float Quality()
    {
        float poured = caught + spilt;
        float aim = poured > 0f ? caught / poured : 0f;
        float amount = Mathf.Clamp01(caught / (float)FullHands);
        return Mathf.Clamp01(Mathf.Pow(aim, 1.2f) * Mathf.Lerp(0.4f, 1f, amount));
    }
}

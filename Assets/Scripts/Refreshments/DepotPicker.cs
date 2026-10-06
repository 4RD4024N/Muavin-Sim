using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

// The refreshment depot opened (E at RefreshmentDepot): on this player's screen only, a 3D view
// into the compartment over the dimmed world - an open cardboard box for each kind with its name
// and what's left written on it, the items standing in it, and the tray the player holds below.
// A click on an item in a box puts one on the tray; a click on one on the tray puts it back in
// its box (the server keeps the counts - RefreshmentStock, PlayerController's tray). E closes
// it: whatever is on the tray stays in the player's hands, to carry up to the galley counter and
// set out there one by one (RefreshmentDispenser, E). While it's open the game has the mouse
// (UiFocus): the head doesn't turn and the player doesn't walk.
//
// Built the first time it's opened, far below the world where nothing else is, and seen by an
// overlay camera stacked on the player's only while open - the world isn't drawn twice, and the
// stage costs nothing while it's shut. The boxes and the tray are the models in
// Resources/DepotPicker (DepotCarton, ServiceTray) when they're there, primitives otherwise.
public class DepotPicker : MonoBehaviour
{
    public static bool Visible => instance != null && instance.open;

    private static DepotPicker instance;

    private static readonly Vector3 StageOrigin = new Vector3(0f, -3000f, 0f);
    private const float CameraHeight = 0.62f, CameraPitch = 48f;
    private const float BoxWidth = 0.2f, BoxDepth = 0.17f, BoxHeight = 0.11f, BoxPitch = 0.225f, BoxRowZ = 0.72f;
    private static readonly Vector3 TrayPlace = new Vector3(0f, 0.1f, 0.24f); // low in the view, under the boxes' labels
    private const float FlightSeconds = 0.2f;
    private const float CloseDistance = 3f;

    private class Box
    {
        public DrinkType drink;
        public Transform root;
        public readonly List<GameObject> items = new List<GameObject>();
        public readonly List<Bounds> itemBounds = new List<Bounds>(); // world, built once
        public TextMesh count;
        public int shown = -1;
    }

    private class Flight
    {
        public GameObject item;
        public Vector3 from, to;
        public float time;
    }

    private bool open;
    private int openedFrame;
    private PlayerController player;
    private Vector3 depotPosition;
    private Camera playerCamera;

    private GameObject stage;
    private Camera stageCamera;
    private GameObject tray;
    private readonly List<Box> boxes = new List<Box>();
    private readonly List<Bounds> trayBounds = new List<Bounds>();
    private readonly List<DrinkType> trayShown = new List<DrinkType>();
    private readonly List<Flight> flights = new List<Flight>();
    private GameObject hovered;
    private Vector3 hoveredScale;
    private Canvas canvas;
    private Text hint, status;
    private int awaiting;       // clicks sent, not yet answered (the tray hasn't changed since)
    private float awaitingSince;

    private static GameObject cartonModel;
    private static bool cartonLooked;

    // Opens the depot for 'who' (the local player) standing at 'depot'.
    public static void Open(PlayerController who, Transform depot)
    {
        if (who == null || !who.IsOwner)
            return;
        if (instance == null)
        {
            GameObject root = new GameObject("DepotPicker");
            DontDestroyOnLoad(root);
            instance = root.AddComponent<DepotPicker>();
        }
        instance.Show(who, depot != null ? depot.position : who.transform.position);
    }

    public static void Close()
    {
        if (instance != null)
            instance.Hide();
    }

    private void Show(PlayerController who, Vector3 depot)
    {
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null || !stock.IsSpawned)
            return;
        player = who;
        depotPosition = depot;
        if (stage == null)
            BuildStage(stock);
        playerCamera = who.ViewCamera != null ? who.ViewCamera : Camera.main;
        if (playerCamera == null)
            return;
        stage.SetActive(true);
        canvas.gameObject.SetActive(true);
        stageCamera.enabled = true;
        UpdateFieldOfView();
        UniversalAdditionalCameraData baseData = playerCamera.GetUniversalAdditionalCameraData();
        if (baseData != null && !baseData.cameraStack.Contains(stageCamera))
            baseData.cameraStack.Add(stageCamera);
        open = true;
        openedFrame = Time.frameCount;
        awaiting = 0;
        player.TrayChanged += OnTrayChanged;
        player.SetHandVisualHidden(true);
        RefreshBoxes(stock, force: true);
        OnTrayChanged();
    }

    private void Hide()
    {
        if (!open)
            return;
        open = false;
        ClearHover();
        foreach (Flight flight in flights)
        {
            if (flight.item != null)
                Destroy(flight.item);
        }
        flights.Clear();
        if (playerCamera != null)
        {
            UniversalAdditionalCameraData baseData = playerCamera.GetUniversalAdditionalCameraData();
            baseData?.cameraStack.Remove(stageCamera);
        }
        if (stageCamera != null)
            stageCamera.enabled = false;
        if (stage != null)
            stage.SetActive(false);
        if (canvas != null)
            canvas.gameObject.SetActive(false);
        if (player != null)
        {
            player.TrayChanged -= OnTrayChanged;
            player.SetHandVisualHidden(false);
            if (player.TrayCount > 0)
                TripHud.Toast($"Tepside {player.TrayCount} ürün - yukarıdaki ikram tezgâhında yerlerine koy (E).", WorldIcons.Kind.Drink);
        }
        player = null;
    }

    private void OnDestroy()
    {
        Hide();
        if (instance == this)
            instance = null;
    }

    // --- Building (once) ---

    private void BuildStage(RefreshmentStock stock)
    {
        stage = new GameObject("DepotStage");
        stage.transform.SetParent(transform, false);
        stage.transform.position = StageOrigin;

        GameObject cameraObject = new GameObject("DepotCamera");
        cameraObject.transform.SetParent(stage.transform, false);
        cameraObject.transform.localPosition = new Vector3(0f, CameraHeight, 0f);
        cameraObject.transform.localRotation = Quaternion.Euler(CameraPitch, 0f, 0f);
        stageCamera = cameraObject.AddComponent<Camera>();
        stageCamera.nearClipPlane = 0.05f;
        stageCamera.farClipPlane = 4f;
        stageCamera.enabled = false;
        UniversalAdditionalCameraData data = stageCamera.GetUniversalAdditionalCameraData();
        data.renderType = CameraRenderType.Overlay;
        data.renderShadows = false;
        data.renderPostProcessing = false;

        // The world behind, dimmed: a dark see-through sheet filling the view past the boxes.
        GameObject backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(backdrop.GetComponent<Collider>());
        backdrop.name = "Backdrop";
        backdrop.transform.SetParent(cameraObject.transform, false);
        backdrop.transform.localPosition = new Vector3(0f, 0f, 3.2f);
        backdrop.transform.localScale = new Vector3(12f, 7f, 1f);
        Renderer sheet = backdrop.GetComponent<Renderer>();
        Material dim = RuntimeMaterials.UnlitTransparent != null ? new Material(RuntimeMaterials.UnlitTransparent) : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        Color shade = new Color(0.02f, 0.02f, 0.03f, 0.72f);
        dim.SetColor("_BaseColor", shade);
        dim.color = shade;
        sheet.sharedMaterial = dim;
        sheet.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        // The compartment's floor under the boxes, and a lamp over them (whatever the hour).
        TrayVisual.Part(stage.transform, new Vector3(0f, -0.01f, BoxRowZ), new Vector3(1.6f, 0.02f, 0.5f), new Color(0.32f, 0.27f, 0.22f));
        GameObject lampObject = new GameObject("Lamp");
        lampObject.transform.SetParent(stage.transform, false);
        lampObject.transform.localPosition = new Vector3(0f, 0.9f, 0.25f);
        Light lamp = lampObject.AddComponent<Light>();
        lamp.type = LightType.Point;
        lamp.range = 3f;
        lamp.intensity = 2.2f;
        lamp.color = new Color(1f, 0.96f, 0.9f);
        lamp.shadows = LightShadows.None;

        int kinds = stock.ItemKinds;
        for (int k = 0; k < kinds; k++)
        {
            DrinkType drink = stock.ItemAt(k);
            Vector3 at = new Vector3((k - (kinds - 1) * 0.5f) * BoxPitch, 0f, BoxRowZ);
            boxes.Add(BuildBox(drink, at, stock.DepotCapacity(drink)));
        }

        tray = TrayVisual.Build(stage.transform);
        tray.transform.localPosition = TrayPlace;

        BuildCanvas();
        stage.SetActive(false);
    }

    private Box BuildBox(DrinkType drink, Vector3 at, int capacity)
    {
        Box box = new Box { drink = drink };
        GameObject root = new GameObject($"Box_{drink}");
        root.transform.SetParent(stage.transform, false);
        root.transform.localPosition = at;
        box.root = root.transform;

        GameObject model = Carton();
        if (model != null)
        {
            GameObject carton = Instantiate(model, root.transform, false);
            carton.name = "Carton";
            // Its low front wall turned to the camera (-Z): the model's Point_Front marks it.
            Transform front = FindDeep(carton.transform, "Point_Front");
            if (front != null)
            {
                Vector3 toFront = root.transform.InverseTransformPoint(front.position);
                toFront.y = 0f;
                if (toFront.sqrMagnitude > 1e-6f)
                    carton.transform.localRotation = Quaternion.FromToRotation(toFront.normalized, Vector3.back) * carton.transform.localRotation;
            }
            TrayVisual.FitFootprint(root.transform, carton.transform, BoxWidth, BoxDepth);
            foreach (Collider collider in carton.GetComponentsInChildren<Collider>(true))
                Destroy(collider);
        }
        else
        {
            // An open cardboard box: a bottom, four sides, the front flap folded down.
            Color card = new Color(0.66f, 0.5f, 0.32f), inside = new Color(0.55f, 0.41f, 0.26f);
            TrayVisual.Part(root.transform, new Vector3(0f, 0.004f, 0f), new Vector3(BoxWidth, 0.008f, BoxDepth), inside);
            TrayVisual.Part(root.transform, new Vector3(0f, BoxHeight * 0.5f, BoxDepth * 0.5f), new Vector3(BoxWidth, BoxHeight, 0.006f), card);
            TrayVisual.Part(root.transform, new Vector3(0f, BoxHeight * 0.32f, -BoxDepth * 0.5f), new Vector3(BoxWidth, BoxHeight * 0.64f, 0.006f), card);
            TrayVisual.Part(root.transform, new Vector3(BoxWidth * 0.5f, BoxHeight * 0.5f, 0f), new Vector3(0.006f, BoxHeight, BoxDepth), card);
            TrayVisual.Part(root.transform, new Vector3(-BoxWidth * 0.5f, BoxHeight * 0.5f, 0f), new Vector3(0.006f, BoxHeight, BoxDepth), card);
            // A strip of tape across the back flap's edge, in the item's colour.
            TrayVisual.Part(root.transform, new Vector3(0f, BoxHeight - 0.004f, BoxDepth * 0.5f - 0.004f), new Vector3(BoxWidth * 0.9f, 0.01f, 0.01f), DrinkTypes.DisplayColor(drink));
        }

        // The items, in a grid inside (as many as the box holds; only the ones left are shown).
        int columns = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(capacity * BoxWidth / BoxDepth)));
        int rows = Mathf.Max(1, Mathf.CeilToInt((float)capacity / columns));
        float cellX = (BoxWidth - 0.02f) / columns, cellZ = (BoxDepth - 0.02f) / rows;
        float footprint = Mathf.Min(cellX, cellZ) * 0.92f;
        for (int i = 0; i < capacity; i++)
        {
            int column = i % columns, row = i / columns;
            GameObject item = TrayVisual.CreateItem(drink, root.transform, BoxHeight * 0.95f, footprint);
            // Front rows first: what's taken leaves from the back.
            item.transform.localPosition = new Vector3((column - (columns - 1) * 0.5f) * cellX, 0.008f, (row - (rows - 1) * 0.5f) * cellZ);
            box.items.Add(item);
            box.itemBounds.Add(WorldBounds(item));
        }

        // Its name and what's left, on the front flap, turned up to the camera.
        Quaternion facing = Quaternion.Euler(CameraPitch, 0f, 0f);
        string name = DrinkTypes.DisplayName(drink).ToUpper(new CultureInfo("tr-TR"));
        TextMesh label = Label(root.transform, "Label", name, new Vector3(0f, BoxHeight * 0.64f + 0.03f, -BoxDepth * 0.5f - 0.03f), facing, 0.024f, Color.white);
        label.fontStyle = FontStyle.Bold;
        box.count = Label(root.transform, "Count", "", new Vector3(0f, BoxHeight * 0.64f + 0.004f, -BoxDepth * 0.5f - 0.05f), facing, 0.016f, new Color(1f, 0.85f, 0.45f));
        return box;
    }

    private static TextMesh Label(Transform parent, string name, string text, Vector3 local, Quaternion rotation, float size, Color color)
    {
        GameObject textObject = new GameObject(name);
        textObject.transform.SetParent(parent, false);
        textObject.transform.localPosition = local;
        textObject.transform.localRotation = rotation;
        TextMesh mesh = textObject.AddComponent<TextMesh>();
        mesh.font = UiTheme.Font;
        mesh.fontSize = 64;
        mesh.characterSize = size / (mesh.fontSize * 0.1f);
        mesh.anchor = TextAnchor.MiddleCenter;
        mesh.alignment = TextAlignment.Center;
        mesh.color = color;
        mesh.text = text;
        textObject.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        return mesh;
    }

    private void BuildCanvas()
    {
        GameObject canvasObject = new GameObject("DepotPickerCanvas");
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
        rect.sizeDelta = new Vector2(1600f, 60f);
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

    private static GameObject Carton()
    {
        if (!cartonLooked)
        {
            cartonLooked = true;
            cartonModel = Resources.Load<GameObject>("DepotPicker/DepotCarton");
        }
        return cartonModel;
    }

    private static Transform FindDeep(Transform parent, string name)
    {
        foreach (Transform child in parent.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == name)
                return child;
        }
        return null;
    }

    private static Bounds WorldBounds(GameObject item)
    {
        Renderer[] renderers = item.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds(item.transform.position, Vector3.one * 0.02f);
        foreach (Renderer renderer in renderers)
            bounds.Encapsulate(renderer.bounds);
        return bounds;
    }

    // --- While open ---

    private void Update()
    {
        if (!open)
            return;
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (player == null || stock == null || !stock.IsSpawned || !player.IsSpawned || ShouldClose())
        {
            Hide();
            return;
        }
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && Time.frameCount > openedFrame && (keyboard.eKey.wasPressedThisFrame || keyboard.escapeKey.wasPressedThisFrame))
        {
            Hide();
            return;
        }
        if (awaiting > 0 && Time.time - awaitingSince > 1.5f)
            awaiting = 0; // an answer that never came (refused): free the clicks again

        UpdateFieldOfView();
        RefreshBoxes(stock, force: false);
        UpdateFlights();
        HoverAndClick(stock);
    }

    private bool ShouldClose()
    {
        if (player.KnockedDown || player.IsDriving)
            return true;
        DrinkType held = player.HeldDrink;
        if (held != DrinkType.None && held != DrinkType.Tray)
            return true;
        if ((player.transform.position - depotPosition).sqrMagnitude > CloseDistance * CloseDistance)
            return true;
        // Another menu came up over it (the pause menu, the report).
        return MainMenu.Visible || SettingsMenu.AnyOpen || TripHud.ReportOpen || TicketMenu.Visible;
    }

    // Wide enough that the row of boxes fits a narrow screen too.
    private void UpdateFieldOfView()
    {
        float aspect = playerCamera != null ? playerCamera.aspect : 16f / 9f;
        float halfWidth = (boxes.Count * BoxPitch) * 0.5f + 0.1f;
        float distance = Mathf.Sqrt(CameraHeight * CameraHeight + BoxRowZ * BoxRowZ);
        float vertical = 2f * Mathf.Atan(halfWidth / distance / Mathf.Max(0.5f, aspect)) * Mathf.Rad2Deg;
        stageCamera.fieldOfView = Mathf.Clamp(Mathf.Max(52f, vertical), 52f, 80f);
    }

    private void RefreshBoxes(RefreshmentStock stock, bool force)
    {
        foreach (Box box in boxes)
        {
            int left = Mathf.Min(stock.DepotCount(box.drink), box.items.Count);
            if (!force && left == box.shown)
                continue;
            box.shown = left;
            for (int i = 0; i < box.items.Count; i++)
            {
                // The front rows stay longest: shown are the last 'left' of the grid.
                bool visible = i >= box.items.Count - left;
                if (box.items[i].activeSelf != visible)
                    box.items[i].SetActive(visible);
            }
            box.count.text = left > 0 ? $"{left} / {stock.DepotCapacity(box.drink)}" : "BOŞ";
        }
    }

    private void OnTrayChanged()
    {
        if (player == null || tray == null)
            return;
        awaiting = 0;
        trayShown.Clear();
        for (int i = 0; i < player.TrayCount; i++)
            trayShown.Add(player.TrayItem(i));
        TrayVisual.Fill(tray, trayShown);
        ClearHover();
        // Its items' bounds, once they've been placed (next frame's transforms are the same).
        trayBounds.Clear();
        Transform holder = tray.transform.Find("Items");
        if (holder != null)
        {
            for (int i = 0; i < holder.childCount; i++)
                trayBounds.Add(WorldBounds(holder.GetChild(i).gameObject));
        }
    }

    private void HoverAndClick(RefreshmentStock stock)
    {
        Mouse mouse = Mouse.current;
        if (mouse == null)
            return;
        Ray ray = stageCamera.ScreenPointToRay(mouse.position.ReadValue());
        GameObject target = null;
        Box fromBox = null;
        int trayIndex = -1;
        float nearest = float.MaxValue;

        // The tray first (it's in front), then the items left in the boxes.
        Transform holder = tray.transform.Find("Items");
        for (int i = 0; holder != null && i < trayBounds.Count && i < holder.childCount; i++)
        {
            Bounds bounds = trayBounds[i];
            bounds.Expand(0.01f);
            if (bounds.IntersectRay(ray, out float distance) && distance < nearest)
            {
                nearest = distance;
                target = holder.GetChild(i).gameObject;
                trayIndex = i;
            }
        }
        if (target == null)
        {
            foreach (Box box in boxes)
            {
                for (int i = 0; i < box.items.Count; i++)
                {
                    if (!box.items[i].activeSelf)
                        continue;
                    if (box.itemBounds[i].IntersectRay(ray, out float distance) && distance < nearest)
                    {
                        nearest = distance;
                        target = box.items[i];
                        fromBox = box;
                    }
                }
            }
        }
        SetHover(target);

        int onTray = player.TrayCount + awaiting;
        status.text = $"İKRAM DEPOSU   ·   Tepsi {Mathf.Min(onTray, PlayerController.TrayCapacity)} / {PlayerController.TrayCapacity}";
        bool emptyHovered = trayIndex >= 0 && DrinkTypes.IsEmpty((byte)trayShown[trayIndex]);
        if (emptyHovered)
            hint.text = $"{DrinkTypes.EmptyName(DrinkTypes.Of((byte)trayShown[trayIndex]))} - tezgâhtaki çöp kapağına at      ·      E: kapat";
        else if (trayIndex >= 0)
            hint.text = $"{DrinkTypes.DisplayName(trayShown[trayIndex])} - sol tık: kutusuna geri koy      ·      E: kapat";
        else if (fromBox != null)
            hint.text = onTray >= PlayerController.TrayCapacity
                ? "Tepsi dolu - önce tezgâha götür      ·      E: kapat"
                : $"{DrinkTypes.DisplayName(fromBox.drink)} - sol tık: tepsiye koy      ·      E: kapat";
        else
            hint.text = "Kutudaki ürüne tıkla: tepsiye koy   ·   Tepsidekine tıkla: geri koy   ·   E: kapat, tepsi elinde kalır";

        if (!mouse.leftButton.wasPressedThisFrame || target == null || emptyHovered)
            return;
        if (trayIndex >= 0)
        {
            DrinkType drink = trayShown[trayIndex];
            Box home = boxes.Find(b => b.drink == drink);
            if (home != null && stock.DepotCount(drink) >= stock.DepotCapacity(drink))
            {
                TripHud.Toast($"{DrinkTypes.DisplayName(drink)} kutusu dolu.");
                return;
            }
            Fly(target, home != null ? home.root.position + Vector3.up * 0.05f : target.transform.position);
            Send();
            player.RequestTrayReturn(drink);
        }
        else if (fromBox != null)
        {
            if (onTray >= PlayerController.TrayCapacity)
            {
                TripHud.Toast("Tepsi dolu - önce tezgâha götür.");
                return;
            }
            Fly(target, tray.transform.TransformPoint(TrayVisual.SlotPosition(onTray)));
            Send();
            player.RequestTrayPick(fromBox.drink);
        }
    }

    private void Send()
    {
        awaiting++;
        awaitingSince = Time.time;
    }

    private void SetHover(GameObject target)
    {
        if (target == hovered)
            return;
        ClearHover();
        if (target == null)
            return;
        hovered = target;
        hoveredScale = target.transform.localScale;
        target.transform.localScale = hoveredScale * 1.18f;
    }

    private void ClearHover()
    {
        if (hovered != null)
            hovered.transform.localScale = hoveredScale;
        hovered = null;
    }

    // A copy of the clicked item flying to where it goes (the counts follow from the server).
    private void Fly(GameObject item, Vector3 to)
    {
        GameObject copy = Instantiate(item, stage.transform);
        copy.transform.SetPositionAndRotation(item.transform.position, item.transform.rotation);
        copy.transform.localScale = hovered == item ? hoveredScale : item.transform.localScale;
        flights.Add(new Flight { item = copy, from = item.transform.position, to = to });
    }

    private void UpdateFlights()
    {
        for (int i = flights.Count - 1; i >= 0; i--)
        {
            Flight flight = flights[i];
            flight.time += Time.deltaTime;
            float t = Mathf.Clamp01(flight.time / FlightSeconds);
            if (flight.item == null || t >= 1f)
            {
                if (flight.item != null)
                    Destroy(flight.item);
                flights.RemoveAt(i);
                continue;
            }
            float eased = t * t * (3f - 2f * t);
            Vector3 position = Vector3.Lerp(flight.from, flight.to, eased) + Vector3.up * (Mathf.Sin(t * Mathf.PI) * 0.06f);
            flight.item.transform.position = position;
        }
    }
}

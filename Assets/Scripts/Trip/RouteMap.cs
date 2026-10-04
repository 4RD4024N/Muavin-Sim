using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// The route on a map, on every peer, from the fixed route's own line (RoadGenerator):
//   Tab - a round minimap in the bottom-left corner, turning with the view (the way you look is
//         up): the road around you, the stop ahead, an incident, the other players.
//   O   - the whole route on a big map: the terminal, the rest stop and the destination of this
//         trip, the stop showing now, an incident, the bus and every player.
// The minimap's on/off is kept (per machine). Built at startup.
public class RouteMap : MonoBehaviour
{
    private const string MinimapKey = "Settings.Minimap";
    private const int MiniSize = 256;          // texture pixels
    private const float MiniRange = 650f;      // meters from the middle to the edge
    private const float SampleStep = 20f;      // meters between route points
    private const int BigSize = 1024;

    private static RouteMap instance;

    private Canvas canvas;
    private GameObject miniRoot, bigRoot;
    private RawImage miniImage, bigImage;
    private Texture2D miniTexture, bigTexture;
    private Color32[] miniPixels;
    private RectTransform bigFrame;
    private Text bigTitle, bigLegend;
    private readonly List<RectTransform> bigMarkers = new List<RectTransform>();
    private readonly List<Text> bigLabels = new List<Text>();

    // The route as points (x, z) every SampleStep meters, and its box.
    private RoadGenerator sampledRoad;
    private int sampledVersion = int.MinValue; // RouteSet.Version: another route, drawn again
    private Vector2[] route = new Vector2[0];
    private Vector2 routeMin, routeMax;
    private float nextMiniDraw;

    public static bool Minimap
    {
        get => PlayerPrefs.GetInt(MinimapKey, 1) == 1;
        set
        {
            PlayerPrefs.SetInt(MinimapKey, value ? 1 : 0);
            SaveVault.Commit(soon: true);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject host = new GameObject("RouteMap");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<RouteMap>();
    }

    private void Awake()
    {
        canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 4; // under the menus
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        // The minimap: a round window, a frame and the bus's arrow fixed in the middle.
        miniRoot = Panel(transform, "Minimap", new Vector2(0f, 0f), new Vector2(28f, 28f), new Vector2(280f, 280f), new Color(0.05f, 0.06f, 0.08f, 0.82f), true);
        miniTexture = new Texture2D(MiniSize, MiniSize, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        miniPixels = new Color32[MiniSize * MiniSize];
        miniImage = Image(miniRoot.transform, "Map", Vector2.zero, new Vector2(264f, 264f));
        miniImage.texture = miniTexture;
        RectTransform arrow = Arrow(miniRoot.transform, new Color(1f, 0.82f, 0.25f), 22f);
        arrow.anchoredPosition = Vector2.zero;
        Text hint = Label(miniRoot.transform, "Tab: harita   O: büyük harita", 15, TextAnchor.LowerCenter, new Vector2(0f, 152f), new Vector2(280f, 22f));
        hint.color = new Color(1f, 1f, 1f, 0.6f);

        // The big map: the whole route, framed, with markers and their names.
        bigRoot = Panel(transform, "BigMap", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1040f, 1000f), new Color(0.04f, 0.05f, 0.07f, 0.94f), false);
        bigTitle = Label(bigRoot.transform, "", 30, TextAnchor.UpperCenter, new Vector2(0f, 470f), new Vector2(1000f, 44f));
        bigTitle.fontStyle = FontStyle.Bold;
        bigImage = Image(bigRoot.transform, "Map", new Vector2(0f, -10f), new Vector2(880f, 880f));
        bigFrame = (RectTransform)bigImage.transform;
        bigLegend = Label(bigRoot.transform, "", 17, TextAnchor.LowerCenter, new Vector2(0f, -478f), new Vector2(1000f, 30f));
        bigLegend.color = new Color(1f, 1f, 1f, 0.75f);
        bigLegend.supportRichText = true;
        bigLegend.text = "<color=#5BD16B>●</color> Kalkış otogarı   <color=#5AA8F0>●</color> Mola   <color=#F05A4B>●</color> Varış   <color=#F2D24B>●</color> Sıradaki durak   "
                       + "<color=#FF9A2E>▲</color> Kaza / arıza   <color=#FFD040>▲</color> Otobüs   <color=#FFFFFF>●</color> Oyuncu      O: kapat";

        miniRoot.SetActive(false);
        bigRoot.SetActive(false);
    }

    private void Update()
    {
        bool inGame = InGame();
        if (inGame && !UiFocus.GameInputBlocked && Keyboard.current != null)
        {
            if (Keyboard.current.tabKey.wasPressedThisFrame)
                Minimap = !Minimap;
            if (Keyboard.current.oKey.wasPressedThisFrame)
                bigRoot.SetActive(!bigRoot.activeSelf);
        }

        bool haveRoute = inGame && SampleRoute();
        if (!haveRoute || MainMenu.Visible || SettingsMenu.AnyOpen)
        {
            if (miniRoot.activeSelf)
                miniRoot.SetActive(false);
            if (bigRoot.activeSelf && (!inGame || MainMenu.Visible))
                bigRoot.SetActive(false);
            return;
        }

        bool showMini = Minimap && !bigRoot.activeSelf;
        if (miniRoot.activeSelf != showMini)
            miniRoot.SetActive(showMini);
        if (showMini && Time.unscaledTime >= nextMiniDraw)
        {
            nextMiniDraw = Time.unscaledTime + 0.1f;
            DrawMinimap();
        }
        if (bigRoot.activeSelf)
            UpdateBigMap();
    }

    private static bool InGame()
    {
        NetworkManager network = NetworkManager.Singleton;
        return network != null && network.IsListening && network.LocalClient != null && network.LocalClient.PlayerObject != null;
    }

    // The fixed route as points in route space (the map doesn't move when the world's origin
    // does - WorldOrigin), once per road (another route, or a new one after the title).
    private bool SampleRoute()
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || !road.IsFixedRoute)
            return false;
        if (road == sampledRoad && sampledVersion == RouteSet.Version && route.Length > 1)
            return true;
        sampledRoad = road;
        sampledVersion = RouteSet.Version;
        var points = new List<Vector2>();
        for (float d = 0f; d <= road.RouteLength; d += SampleStep)
        {
            if (road.SampleRoute(d, out Vector3 point, out _))
            {
                point = WorldOrigin.ToRoute(point);
                points.Add(new Vector2(point.x, point.z));
            }
        }
        route = points.ToArray();
        if (route.Length < 2)
            return false;
        routeMin = routeMax = route[0];
        foreach (Vector2 p in route)
        {
            routeMin = Vector2.Min(routeMin, p);
            routeMax = Vector2.Max(routeMax, p);
        }
        DrawBigTexture();
        return true;
    }

    // --- The minimap ---

    private void DrawMinimap()
    {
        Camera view = Camera.main;
        Transform me = NetworkManager.Singleton.LocalClient.PlayerObject.transform;
        Vector3 here = WorldOrigin.ToRoute(me.position);
        Vector2 center = new Vector2(here.x, here.z);
        Vector3 look = view != null ? Vector3.ProjectOnPlane(view.transform.forward, Vector3.up) : me.forward;
        float heading = Mathf.Atan2(look.x, look.z); // radians, clockwise from north (+Z)
        float cos = Mathf.Cos(heading), sin = Mathf.Sin(heading);
        float scale = MiniSize * 0.5f / MiniRange;

        Vector2 ToPixel(Vector2 world)
        {
            Vector2 d = world - center;
            // Turned so the way you look is up.
            float x = d.x * cos - d.y * sin;
            float y = d.x * sin + d.y * cos;
            return new Vector2(MiniSize * 0.5f + x * scale, MiniSize * 0.5f + y * scale);
        }

        Color32 clear = new Color32(0, 0, 0, 0);
        Color32 ground = new Color32(26, 30, 36, 235);
        float radius = MiniSize * 0.5f - 1f;
        for (int y = 0; y < MiniSize; y++)
        {
            for (int x = 0; x < MiniSize; x++)
            {
                float dx = x - MiniSize * 0.5f, dy = y - MiniSize * 0.5f;
                miniPixels[y * MiniSize + x] = dx * dx + dy * dy <= radius * radius ? ground : clear;
            }
        }

        // The road near you: only the route points within reach (plus one each side).
        Color32 road = new Color32(150, 156, 166, 255);
        float reach = MiniRange * 1.5f;
        for (int i = 1; i < route.Length; i++)
        {
            if ((route[i] - center).sqrMagnitude > reach * reach && (route[i - 1] - center).sqrMagnitude > reach * reach)
                continue;
            Line(ToPixel(route[i - 1]), ToPixel(route[i]), 3, road, radius);
        }

        TripManager trip = TripManager.Instance;
        if (trip != null && trip.IsSpawned)
        {
            if (trip.CurrentStop != TripManager.StopKind.None)
            {
                Vector3 stop = WorldOrigin.ToRoute(trip.StopPositionWorld);
                Disc(ToPixel(new Vector2(stop.x, stop.z)), 6, new Color32(242, 210, 75, 255), radius);
            }
            if (TryIncident(trip, out Vector3 incident))
            {
                incident = WorldOrigin.ToRoute(incident);
                Disc(ToPixel(new Vector2(incident.x, incident.z)), 6, new Color32(255, 154, 46, 255), radius);
            }
        }
        foreach (PlayerNetInfo player in PlayerNetInfo.All)
        {
            if (player == null || player.IsOwner)
                continue;
            Vector3 p = WorldOrigin.ToRoute(player.transform.position);
            Disc(ToPixel(new Vector2(p.x, p.z)), 4, new Color32(255, 255, 255, 255), radius);
        }
        miniTexture.SetPixels32(miniPixels);
        miniTexture.Apply(false);
    }

    private void Line(Vector2 a, Vector2 b, int width, Color32 color, float radius)
    {
        float length = Vector2.Distance(a, b);
        int steps = Mathf.Max(1, Mathf.CeilToInt(length));
        for (int s = 0; s <= steps; s++)
            Disc(Vector2.Lerp(a, b, s / (float)steps), width * 0.5f, color, radius);
    }

    private void Disc(Vector2 at, float size, Color32 color, float radius)
    {
        int r = Mathf.CeilToInt(size);
        for (int y = -r; y <= r; y++)
        {
            for (int x = -r; x <= r; x++)
            {
                if (x * x + y * y > size * size)
                    continue;
                int px = Mathf.RoundToInt(at.x) + x, py = Mathf.RoundToInt(at.y) + y;
                if (px < 0 || py < 0 || px >= MiniSize || py >= MiniSize)
                    continue;
                float dx = px - MiniSize * 0.5f, dy = py - MiniSize * 0.5f;
                if (dx * dx + dy * dy > radius * radius)
                    continue;
                miniPixels[py * MiniSize + px] = color;
            }
        }
    }

    private static bool TryIncident(TripManager trip, out Vector3 at)
    {
        at = default;
        RoadGenerator road = RoadGenerator.Instance;
        if (trip.CurrentIncident == TripManager.Incident.None || road == null
            || !road.SampleRoute(trip.IncidentRouteDistance, out Vector3 center, out Vector3 direction))
            return false;
        at = center + Vector3.Cross(Vector3.up, direction) * trip.IncidentLateral;
        return true;
    }

    // --- The big map ---

    // The route drawn once into the big map's texture, fitted with a margin, north up.
    private void DrawBigTexture()
    {
        if (bigTexture == null)
            bigTexture = new Texture2D(BigSize, BigSize, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color32[BigSize * BigSize];
        Color32 ground = new Color32(22, 26, 32, 255);
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = ground;
        Color32 road = new Color32(170, 176, 186, 255);
        for (int i = 1; i < route.Length; i++)
        {
            Vector2 a = BigPixel(route[i - 1]), b = BigPixel(route[i]);
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b)));
            for (int s = 0; s <= steps; s++)
            {
                Vector2 p = Vector2.Lerp(a, b, s / (float)steps);
                for (int y = -2; y <= 2; y++)
                {
                    for (int x = -2; x <= 2; x++)
                    {
                        int px = Mathf.RoundToInt(p.x) + x, py = Mathf.RoundToInt(p.y) + y;
                        if (px >= 0 && py >= 0 && px < BigSize && py < BigSize && x * x + y * y <= 5)
                            pixels[py * BigSize + px] = road;
                    }
                }
            }
        }
        bigTexture.SetPixels32(pixels);
        bigTexture.Apply(false);
        bigImage.texture = bigTexture;
    }

    // Route (x, z) to the big texture's pixels: the route's box fitted square, 6% margin, north
    // up - the route models come in turned half round (+X west, +Z south), so both are flipped.
    private Vector2 BigPixel(Vector2 world)
    {
        Vector2 size = routeMax - routeMin;
        float span = Mathf.Max(size.x, size.y) * 1.12f;
        Vector2 middle = (routeMin + routeMax) * 0.5f;
        Vector2 uv = (middle - world) / Mathf.Max(1f, span) + new Vector2(0.5f, 0.5f);
        return uv * BigSize;
    }

    private Vector2 BigPanel(Vector3 world)
    {
        Vector2 pixel = BigPixel(new Vector2(world.x, world.z));
        return (pixel / BigSize - new Vector2(0.5f, 0.5f)) * bigFrame.sizeDelta;
    }

    private void UpdateBigMap()
    {
        TripManager trip = TripManager.Instance;
        RoadGenerator road = RoadGenerator.Instance;
        int used = 0;
        bigTitle.text = trip != null && trip.IsSpawned ? $"{trip.OriginName} → {trip.DestinationName}" : "Güzergâh";

        void Mark(Vector3 world, Color color, float size, string label, bool arrow = false, float heading = 0f)
        {
            while (bigMarkers.Count <= used)
            {
                bigMarkers.Add(Dot(bigFrame));
                Text text = Label(bigFrame, "", 18, TextAnchor.LowerCenter, Vector2.zero, new Vector2(260f, 26f));
                text.fontStyle = FontStyle.Bold;
                bigLabels.Add(text);
            }
            RectTransform marker = bigMarkers[used];
            marker.gameObject.SetActive(true);
            marker.anchoredPosition = BigPanel(WorldOrigin.ToRoute(world));
            marker.sizeDelta = Vector2.one * size;
            marker.localRotation = arrow ? Quaternion.Euler(0f, 0f, -heading) : Quaternion.identity;
            Image image = marker.GetComponent<Image>();
            image.sprite = arrow ? ArrowSprite() : UiTheme.FieldSprite;
            image.color = color;
            Text name = bigLabels[used];
            name.gameObject.SetActive(!string.IsNullOrEmpty(label));
            name.text = label;
            name.rectTransform.anchoredPosition = marker.anchoredPosition + new Vector2(0f, size * 0.6f + 4f);
            used++;
        }

        if (trip != null && trip.IsSpawned && road != null)
        {
            if (trip.OriginRouteDistance >= 0f && road.SampleRoute(trip.OriginRouteDistance, out Vector3 origin, out _))
                Mark(origin, new Color(0.36f, 0.82f, 0.42f), 22f, trip.OriginName);
            if (trip.RestStopRouteDistance >= 0f && road.SampleRoute(trip.RestStopRouteDistance, out Vector3 rest, out _))
                Mark(rest, new Color(0.35f, 0.66f, 0.94f), 20f, "Mola tesisi");
            if (trip.DestinationRouteDistance >= 0f && road.SampleRoute(trip.DestinationRouteDistance, out Vector3 destination, out _))
                Mark(destination, new Color(0.94f, 0.35f, 0.29f), 22f, trip.DestinationName);
            if (trip.CurrentStop != TripManager.StopKind.None)
                Mark(trip.StopPositionWorld, new Color(0.95f, 0.82f, 0.29f), 16f, "");
            if (TryIncident(trip, out Vector3 incident))
                Mark(incident, new Color(1f, 0.6f, 0.18f), 22f, trip.CurrentIncident == TripManager.Incident.Crash ? "Kaza" : "Arıza", true, 0f);
        }
        foreach (Vehicle bus in Vehicle.All)
        {
            if (bus == null || !bus.isActiveAndEnabled)
                continue;
            Vector3 forward = bus.FrontRotation * Vector3.forward;
            // The bus big and amber, a car small and blue.
            Mark(bus.transform.position, bus.IsCar ? new Color(0.35f, 0.7f, 1f) : new Color(1f, 0.82f, 0.25f), bus.IsCar ? 18f : 30f, "", true, Mathf.Atan2(-forward.x, -forward.z) * Mathf.Rad2Deg); // the map's turned half round
        }
        foreach (PlayerNetInfo player in PlayerNetInfo.All)
        {
            if (player != null)
                Mark(player.transform.position, Color.white, 12f, player.IsOwner ? "Sen" : player.PlayerName);
        }
        for (int i = used; i < bigMarkers.Count; i++)
        {
            bigMarkers[i].gameObject.SetActive(false);
            bigLabels[i].gameObject.SetActive(false);
        }
    }

    // --- UI pieces ---

    private static GameObject Panel(Transform parent, string name, Vector2 anchor, Vector2 position, Vector2 size, Color color, bool round)
    {
        var panel = new GameObject(name, typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = panel.GetComponent<Image>();
        image.sprite = round ? CircleSprite() : UiTheme.PanelSprite;
        image.type = round ? UnityEngine.UI.Image.Type.Simple : UnityEngine.UI.Image.Type.Sliced;
        image.color = color;
        image.raycastTarget = false;
        return panel;
    }

    private static RawImage Image(Transform parent, string name, Vector2 position, Vector2 size)
    {
        var holder = new GameObject(name, typeof(RectTransform), typeof(RawImage));
        holder.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)holder.transform;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        RawImage image = holder.GetComponent<RawImage>();
        image.raycastTarget = false;
        return image;
    }

    private static Text Label(Transform parent, string value, int size, TextAnchor anchor, Vector2 position, Vector2 box)
    {
        var holder = new GameObject("Label", typeof(RectTransform), typeof(Text));
        holder.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)holder.transform;
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = holder.GetComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.alignment = anchor;
        text.color = UiTheme.TextPrimary;
        text.text = value;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        var shadow = holder.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
        return text;
    }

    private static RectTransform Dot(Transform parent)
    {
        var holder = new GameObject("Marker", typeof(RectTransform), typeof(Image));
        holder.transform.SetParent(parent, false);
        holder.GetComponent<Image>().raycastTarget = false;
        return (RectTransform)holder.transform;
    }

    private static RectTransform Arrow(Transform parent, Color color, float size)
    {
        RectTransform arrow = Dot(parent);
        arrow.sizeDelta = Vector2.one * size;
        Image image = arrow.GetComponent<Image>();
        image.sprite = ArrowSprite();
        image.color = color;
        return arrow;
    }

    private static Sprite circle, arrowSprite;

    private static Sprite CircleSprite()
    {
        if (circle != null)
            return circle;
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(size * 0.5f, size * 0.5f));
                byte alpha = (byte)(Mathf.Clamp01(size * 0.5f - d) * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply();
        circle = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        return circle;
    }

    // A pointer, tip up.
    private static Sprite ArrowSprite()
    {
        if (arrowSprite != null)
            return arrowSprite;
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color32[size * size];
        Vector2 tip = new Vector2(32f, 60f), left = new Vector2(8f, 6f), right = new Vector2(56f, 6f), notch = new Vector2(32f, 18f);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                bool inside = InTriangle(p, tip, left, notch) || InTriangle(p, tip, notch, right);
                pixels[y * size + x] = inside ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply();
        arrowSprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        return arrowSprite;
    }

    private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float Side(Vector2 p1, Vector2 p2, Vector2 p3) => (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);
        float d1 = Side(p, a, b), d2 = Side(p, b, c), d3 = Side(p, c, a);
        bool negative = d1 < 0f || d2 < 0f || d3 < 0f, positive = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(negative && positive);
    }
}

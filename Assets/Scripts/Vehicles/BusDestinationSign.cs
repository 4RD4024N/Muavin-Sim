using System.Globalization;
using UnityEngine;

// The bus's orange LED route displays (the model's Sign_Destination*_Face, text at
// Point_DestinationFront / Point_DestinationSide): the front shows where the trip goes -
// "ANKARA - MAMAK" - and the side by the door takes turns between that, the trip's number and
// the clock. Read off TripManager on every peer; the panels glow faintly behind the dots.
public class BusDestinationSign : MonoBehaviour
{
    private static readonly CultureInfo Turkish = new CultureInfo("tr-TR");
    private static readonly Color Led = new Color(1f, 0.58f, 0.12f);

    private TextMesh front, side;
    private float frontWidth, sideWidth;
    private float frontSize, sideSize;
    private string lastFront, lastSide;
    private float refresh;

    private void Start()
    {
        front = Build("Point_DestinationFront", "Sign_DestinationFront_Face", out frontWidth, out frontSize);
        side = Build("Point_DestinationSide", "Sign_DestinationSide_Face", out sideWidth, out sideSize);
        if (front == null && side == null)
            enabled = false;
    }

    private TextMesh Build(string pointName, string faceName, out float width, out float size)
    {
        width = 0f;
        size = 0f;
        Transform point = Find(pointName);
        Transform face = Find(faceName);
        if (point == null)
            return null;

        // The panel's own glow, faint, and how wide/tall the text may be.
        float height = 0.15f;
        width = 1f;
        if (face != null && face.TryGetComponent(out Renderer panel))
        {
            Bounds b = panel.bounds;
            Vector3 extent = b.size;
            // The panel's size along the text's across and up (its world box, projected).
            width = Across(extent, point.right) * 0.92f;
            height = Across(extent, point.up);
            Material glow = panel.material;
            if (glow.HasProperty("_EmissionColor"))
            {
                glow.EnableKeyword("_EMISSION");
                glow.SetColor("_EmissionColor", Led * 0.06f);
            }
        }

        GameObject textObject = new GameObject("LedText");
        textObject.transform.SetParent(point, false);
        textObject.transform.SetPositionAndRotation(point.position + point.forward * 0.002f, Quaternion.LookRotation(-point.forward, point.up));
        TextMesh text = textObject.AddComponent<TextMesh>();
        text.font = UiTheme.Font;
        text.fontSize = 64;
        text.fontStyle = FontStyle.Bold;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = Led;
        // Fitted once laid out (Fit): letters about two thirds of the panel's height.
        size = height * 0.66f;
        text.characterSize = 0.01f;
        textObject.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        return text;
    }

    private static float Across(Vector3 box, Vector3 axis) =>
        Mathf.Abs(box.x * axis.x) + Mathf.Abs(box.y * axis.y) + Mathf.Abs(box.z * axis.z);

    private Transform Find(string name)
    {
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }

    private void Update()
    {
        refresh -= Time.deltaTime;
        if (refresh > 0f)
            return;
        refresh = 0.5f;

        TripManager trip = TripManager.Instance;
        string route = "MUAVİN SİM";
        int number = 0;
        if (trip != null && trip.IsSpawned && trip.DestinationCity.Length > 0)
        {
            string origin = trip.OriginName.Replace(" Otogarı", "");
            route = $"{origin.ToUpper(Turkish)} - {trip.DestinationCity.ToUpper(Turkish)}";
            number = trip.TripNumber;
        }
        Set(front, route, frontWidth, frontSize, ref lastFront);

        // The side: the route, then the trip, then the time, three seconds each.
        int slot = Mathf.FloorToInt(Time.time / 3f) % 3;
        string sideText = route;
        if (slot == 1 && number > 0)
            sideText = $"SEFER {number}";
        else if (slot == 2 && WorldEnvironment.Instance != null)
        {
            float hour = WorldEnvironment.Instance.Hour;
            sideText = $"{Mathf.FloorToInt(hour) % 24:00}:{Mathf.FloorToInt(hour % 1f * 60f):00}";
        }
        Set(side, sideText, sideWidth, sideSize, ref lastSide);
    }

    // The text; its size is fitted to the panel a frame later, once it's been laid out.
    private void Set(TextMesh text, string value, float width, float size, ref string last)
    {
        if (text == null || value == last)
            return;
        last = value;
        text.text = value;
        if (text == front) fitFront = 2;
        else fitSide = 2;
    }

    private int fitFront, fitSide;

    private void LateUpdate()
    {
        Fit(front, frontWidth, frontSize, ref fitFront);
        Fit(side, sideWidth, sideSize, ref fitSide);
    }

    // As tall as 'height' allows (the panel's), narrower than 'width' if the text is long.
    private static void Fit(TextMesh text, float width, float height, ref int pending)
    {
        if (text == null || pending == 0)
            return;
        if (--pending > 0)
            return;
        Bounds drawn = text.GetComponent<MeshRenderer>().localBounds;
        float scale = text.transform.lossyScale.x;
        float w = drawn.size.x * scale, h = drawn.size.y * scale;
        if (w <= 0f || h <= 0f)
            return;
        float factor = Mathf.Min(height / h, width / w);
        text.characterSize *= factor;
    }
}

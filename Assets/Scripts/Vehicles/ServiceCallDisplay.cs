using System.Collections.Generic;
using UnityEngine;

// The conductor's call board: the screen under the ceiling at the front of the cabin, facing
// the seats, listing who's waiting to be served - the seat's number, an arrow, what they asked
// for ("26 → Çay") - the one who's waited longest at the top. Read off the passengers' shared
// state on every peer, so the whole crew sees the same board. Six rows on the screen; with
// more waiting the list scrolls: it holds at the top, steps down a row at a time to the end,
// holds there, then slides back up - a bar down the screen's right edge shows how much of the
// list is on the screen and where. Dark while nobody wants anything, and on a bus not in
// service. Its rows and the bar are built by the scene setup
// (PlayerSceneSetup.SetupServiceCallDisplay).
[RequireComponent(typeof(Vehicle))]
public class ServiceCallDisplay : MonoBehaviour
{
    public const int Rows = 6;               // on the screen at once
    public const float RowPitch = 0.034f;    // between the rows' middles, metres
    public const float LetterSize = 0.032f;  // the font's em, metres
    private const float HoldSeconds = 3f;    // at the top of the list, and at its end
    private const float StepSeconds = 1.6f;  // a row at a time on the way down
    private const float StepSmoothing = 0.07f;
    private const float ReturnSpeed = 12f;   // rows a second, sliding back up
    public static readonly Color Led = new Color(1f, 0.58f, 0.12f);

    // A row each - Rows + 1 of them: the one past the last slides in from under the screen's
    // bottom edge as the list steps up. The seat's number (ending at its column), the arrow,
    // what's wanted.
    [SerializeField] private TextMesh[] seats = new TextMesh[0];
    [SerializeField] private MeshRenderer[] arrows = new MeshRenderer[0];
    [SerializeField] private TextMesh[] wants = new TextMesh[0];
    // The scroll bar down the screen's right edge: its track (the whole list) and the thumb
    // (the part on the screen) - unit bar meshes, sized by their scale.
    [SerializeField] private MeshRenderer scrollTrack;
    [SerializeField] private MeshRenderer scrollThumb;

    private Vehicle vehicle;
    private float refresh;
    private readonly List<Passenger> waiting = new List<Passenger>();
    private int rowObjects;
    private int visibleRows;
    private float pitch = RowPitch;
    private Vector3[] seatRest = new Vector3[0];
    private Vector3[] arrowRest = new Vector3[0];
    private Vector3[] wantRest = new Vector3[0];
    private float[] rowAlpha = new float[0];
    private float scroll;         // rows the list has moved up, from the top
    private float scrollTarget;   // the row it's stepping to
    private float scrollVelocity;
    private float phase;          // seconds into the current hold or step
    private bool returning;       // sliding back to the top
    private MaterialPropertyBlock block;
    private static Mesh arrowMesh;
    private static Mesh barMesh;
    private static Material ledMaterial;
    private static Material trackMaterial;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        block = new MaterialPropertyBlock();
        rowObjects = Mathf.Min(seats.Length, Mathf.Min(arrows.Length, wants.Length));
        visibleRows = Mathf.Min(Rows, rowObjects);
        seatRest = new Vector3[rowObjects];
        arrowRest = new Vector3[rowObjects];
        wantRest = new Vector3[rowObjects];
        rowAlpha = new float[rowObjects];
        for (int i = 0; i < rowObjects; i++)
        {
            seatRest[i] = seats[i] != null ? seats[i].transform.localPosition : Vector3.zero;
            arrowRest[i] = arrows[i] != null ? arrows[i].transform.localPosition : Vector3.zero;
            wantRest[i] = wants[i] != null ? wants[i].transform.localPosition : Vector3.zero;
            rowAlpha[i] = -1f;
        }
        if (rowObjects >= 2 && seats[0] != null && seats[1] != null)
            pitch = Mathf.Max(0.001f, seatRest[0].y - seatRest[1].y);

        foreach (MeshRenderer arrow in arrows)
        {
            if (arrow == null)
                continue;
            if (arrow.TryGetComponent(out MeshFilter filter))
                filter.sharedMesh = ArrowMesh;
            arrow.sharedMaterial = LedMaterial;
            arrow.enabled = false;
        }
        foreach (TextMesh text in seats)
            Prepare(text);
        foreach (TextMesh text in wants)
            Prepare(text);
        PrepareBar(scrollTrack, TrackMaterial);
        PrepareBar(scrollThumb, LedMaterial);
    }

    private static void Prepare(TextMesh text)
    {
        if (text == null)
            return;
        text.text = "";
        text.color = Led;
        if (text.TryGetComponent(out MeshRenderer renderer))
            renderer.sharedMaterial = UiTheme.Text3DMaterial;
    }

    private static void PrepareBar(MeshRenderer bar, Material material)
    {
        if (bar == null)
            return;
        if (bar.TryGetComponent(out MeshFilter filter))
            filter.sharedMesh = BarMesh;
        bar.sharedMaterial = material;
        bar.enabled = false;
    }

    // The arrow (the game's font has none): a bar and a head, 5 cm long, pointing +X, facing
    // -Z like the TextMesh text beside it (the board is read from its -Z side).
    private static Mesh ArrowMesh
    {
        get
        {
            if (arrowMesh != null)
                return arrowMesh;
            arrowMesh = new Mesh { name = "CallArrow" };
            arrowMesh.vertices = new[]
            {
                new Vector3(-0.025f, -0.0035f, 0f), new Vector3(-0.025f, 0.0035f, 0f),
                new Vector3(0.004f, 0.0035f, 0f), new Vector3(0.004f, -0.0035f, 0f),
                new Vector3(0f, -0.012f, 0f), new Vector3(0f, 0.012f, 0f), new Vector3(0.025f, 0f, 0f),
            };
            arrowMesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 };
            arrowMesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            arrowMesh.RecalculateBounds();
            return arrowMesh;
        }
    }

    // A unit square about its middle, facing -Z like the arrow; the scroll bar's track and
    // thumb are this scaled to their size.
    private static Mesh BarMesh
    {
        get
        {
            if (barMesh != null)
                return barMesh;
            barMesh = new Mesh { name = "CallBar" };
            barMesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
            };
            barMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            barMesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            barMesh.RecalculateBounds();
            return barMesh;
        }
    }

    // Alpha-blended, so a row's arrow can fade with its text at the screen's edges.
    private static Material LedMaterial
    {
        get
        {
            if (ledMaterial != null)
                return ledMaterial;
            ledMaterial = NewUnlit("CallDisplay_Led", Led);
            return ledMaterial;
        }
    }

    private static Material TrackMaterial
    {
        get
        {
            if (trackMaterial != null)
                return trackMaterial;
            trackMaterial = NewUnlit("CallDisplay_Track", new Color(Led.r * 0.28f, Led.g * 0.28f, Led.b * 0.28f, 1f));
            return trackMaterial;
        }
    }

    private static Material NewUnlit(string name, Color color)
    {
        Material source = RuntimeMaterials.UnlitTransparent ?? RuntimeMaterials.Unlit;
        Material material = source != null ? new Material(source) : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        material.name = name;
        material.color = color;
        return material;
    }

    private void Update()
    {
        refresh -= Time.deltaTime;
        if (refresh <= 0f)
        {
            refresh = 0.25f;
            Gather();
        }
        Scroll(Time.deltaTime);
        Layout();
    }

    private void Gather()
    {
        waiting.Clear();
        if (vehicle != null && Vehicle.ServiceBus == vehicle)
        {
            foreach (Passenger passenger in Passenger.All)
            {
                if (passenger != null && passenger.InTrip && passenger.IsSeated && passenger.WantedDrink != DrinkType.None)
                    waiting.Add(passenger);
            }
        }
        // Longest waiting first: the least of their patience left.
        waiting.Sort((a, b) => a.RequestSecondsLeft.CompareTo(b.RequestSecondsLeft));
    }

    // Where the list stands: at rest while it fits; otherwise a hold at the top, a step down
    // every StepSeconds until the last row is on the screen, a hold, and a slide back up.
    private void Scroll(float dt)
    {
        int max = waiting.Count - visibleRows;
        if (max <= 0)
        {
            scroll = scrollTarget = 0f;
            scrollVelocity = 0f;
            phase = 0f;
            returning = false;
            return;
        }
        if (scrollTarget > max)
            scrollTarget = max;
        if (scroll > max)
            scroll = max;
        phase += dt;
        if (returning)
        {
            scroll = Mathf.MoveTowards(scroll, 0f, ReturnSpeed * dt);
            if (scroll <= 0f)
            {
                returning = false;
                scrollTarget = 0f;
                scrollVelocity = 0f;
                phase = 0f;
            }
            return;
        }
        bool atEnd = scrollTarget >= max;
        float wait = scrollTarget <= 0f || atEnd ? HoldSeconds : StepSeconds;
        if (phase >= wait)
        {
            phase = 0f;
            if (atEnd)
                returning = true;
            else
                scrollTarget += 1f;
        }
        scroll = Mathf.SmoothDamp(scroll, scrollTarget, ref scrollVelocity, StepSmoothing);
        if (Mathf.Abs(scroll - scrollTarget) < 0.002f)
        {
            scroll = scrollTarget;
            scrollVelocity = 0f;
        }
    }

    // The rows at their heights for the scroll (a fraction of a row between steps slides them
    // all), fading out past the top row's height and in under the bottom row's; the bar when
    // the list is longer than the screen.
    private void Layout()
    {
        int count = waiting.Count;
        int first = Mathf.FloorToInt(scroll);
        float frac = scroll - first;
        float top = rowObjects > 0 ? seatRest[0].y : 0f;
        float bottom = visibleRows > 0 ? seatRest[visibleRows - 1].y : top;
        for (int i = 0; i < rowObjects; i++)
        {
            int index = first + i;
            float y = top - (i - frac) * pitch;
            float alpha = 1f;
            if (y > top)
                alpha = 1f - (y - top) / pitch;
            else if (y < bottom)
                alpha = 1f - (bottom - y) / pitch;
            alpha = Mathf.Clamp01(alpha);
            bool lit = index < count && alpha > 0.001f;
            float shown = lit ? alpha : 0f;
            Show(seats[i], lit ? (waiting[index].SeatIndex + 1).ToString() : "");
            Show(wants[i], lit ? DrinkTypes.DisplayName(waiting[index].WantedDrink) : "");
            if (arrows[i] != null && arrows[i].enabled != lit)
                arrows[i].enabled = lit;
            if (lit)
            {
                float dy = y - seatRest[i].y;
                Place(seats[i], seatRest[i], dy);
                Place(arrows[i], arrowRest[i], dy);
                Place(wants[i], wantRest[i], dy);
            }
            if (Mathf.Abs(rowAlpha[i] - shown) > 0.002f)
            {
                rowAlpha[i] = shown;
                Color color = new Color(Led.r, Led.g, Led.b, shown);
                if (seats[i] != null)
                    seats[i].color = color;
                if (wants[i] != null)
                    wants[i].color = color;
                if (arrows[i] != null)
                {
                    block.SetColor(BaseColorId, color);
                    block.SetColor(ColorId, color);
                    arrows[i].SetPropertyBlock(block);
                }
            }
        }

        bool bar = count > visibleRows && scrollTrack != null && scrollThumb != null;
        if (scrollTrack != null && scrollTrack.enabled != bar)
            scrollTrack.enabled = bar;
        if (scrollThumb != null && scrollThumb.enabled != bar)
            scrollThumb.enabled = bar;
        if (!bar)
            return;
        Transform track = scrollTrack.transform;
        Transform thumb = scrollThumb.transform;
        float trackHeight = track.localScale.y;
        float trackTop = track.localPosition.y + trackHeight * 0.5f;
        float thumbHeight = Mathf.Max(0.012f, trackHeight * visibleRows / count);
        float along = Mathf.Clamp01(scroll / (count - visibleRows));
        Vector3 scale = thumb.localScale;
        scale.y = thumbHeight;
        thumb.localScale = scale;
        Vector3 position = thumb.localPosition;
        position.y = trackTop - thumbHeight * 0.5f - along * (trackHeight - thumbHeight);
        thumb.localPosition = position;
    }

    private static void Place(Component part, Vector3 rest, float dy)
    {
        if (part == null)
            return;
        Vector3 position = rest;
        position.y += dy;
        if (part.transform.localPosition != position)
            part.transform.localPosition = position;
    }

    private static void Show(TextMesh text, string value)
    {
        if (text != null && text.text != value)
            text.text = value;
    }
}

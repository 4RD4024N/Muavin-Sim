using UnityEngine;

// How the galley's kettle and coffee machine look, on every peer, from RefreshmentStock's
// shared state: steam over the kettle while it boils and brews (a wisp while the tea is fresh),
// a short status over each ("Kaynıyor 25", "Taze çay · 9", "Bayat"), turned to whoever looks and
// shown only close by, and the finished cup standing under the machine's spout. Added by
// RefreshmentStock when it spawns; finds the kettle (TeaKettle) and the machine (the coffee
// stand's "CoffeeMachine", its "Point_Cup") built by the scene setup.
public class GalleyAppliances : MonoBehaviour
{
    private const float ShowWithin = 4.5f;

    private RefreshmentStock stock;
    private Transform kettle, machine, cupPoint;
    private TextMesh kettleText, machineText;
    private ParticleSystem kettleSteam, coffeeSteam;
    private GameObject readyCup;
    private float refresh;
    private bool looked;

    private void Awake() => stock = GetComponent<RefreshmentStock>();

    private void Find()
    {
        looked = true;
        TeaKettle kettleUse = GetComponentInChildren<TeaKettle>(true);
        if (kettleUse != null)
        {
            kettle = kettleUse.transform;
            kettleText = StatusText(kettle, new Vector3(0f, 0.28f, 0f));
            kettleSteam = Steam(kettle, new Vector3(0f, 0.2f, 0f));
        }
        foreach (Transform child in GetComponentsInChildren<Transform>(true))
        {
            if (child.name == "CoffeeMachine")
                machine = child;
            else if (child.name == "Point_Cup")
                cupPoint = child;
        }
        if (machine != null)
        {
            Bounds bounds = Bounds(machine);
            machineText = StatusText(machine, machine.InverseTransformPoint(bounds.center + Vector3.up * (bounds.extents.y + 0.06f)));
            Vector3 spout = cupPoint != null ? cupPoint.position : bounds.center - Vector3.up * bounds.extents.y; // the scene setup always marks Point_Cup
            readyCup = new GameObject("ReadyCup");
            readyCup.transform.SetParent(machine, false);
            readyCup.transform.position = spout;
            TrayVisual.CreateItem(DrinkType.Coffee, readyCup.transform, 0.085f, 0.09f, asStock: false);
            coffeeSteam = Steam(readyCup.transform, new Vector3(0f, 0.09f, 0f));
            readyCup.SetActive(false);
        }
    }

    private void Update()
    {
        if (stock == null || !stock.IsSpawned)
            return;
        if (!looked)
            Find();
        refresh -= Time.deltaTime;
        if (refresh > 0f)
        {
            FaceCamera();
            return;
        }
        refresh = 0.25f;

        Camera camera = Camera.main;
        Vector3 eye = camera != null ? camera.transform.position : transform.position;

        if (kettle != null)
        {
            RefreshmentStock.KettlePhase phase = stock.Kettle;
            bool fresh = stock.TeaFresh;
            string status = phase switch
            {
                RefreshmentStock.KettlePhase.Empty => "Çaydanlık boş",
                RefreshmentStock.KettlePhase.Boiling => $"Kaynıyor {stock.KettleSecondsLeft:0}",
                RefreshmentStock.KettlePhase.HotWater => "Su kaynadı - demle",
                RefreshmentStock.KettlePhase.Brewing => $"Demleniyor {stock.KettleSecondsLeft:0}",
                _ => fresh ? $"Taze çay · {stock.TeaGlassesLeft}" : $"Bayat · {stock.TeaGlassesLeft}",
            };
            Show(kettleText, status, (kettle.position - eye).sqrMagnitude < ShowWithin * ShowWithin,
                phase == RefreshmentStock.KettlePhase.Ready && !fresh ? new Color(1f, 0.55f, 0.4f) : new Color(1f, 0.92f, 0.7f));
            float steam = phase == RefreshmentStock.KettlePhase.Boiling || phase == RefreshmentStock.KettlePhase.HotWater ? 14f
                : phase == RefreshmentStock.KettlePhase.Brewing ? 8f
                : phase == RefreshmentStock.KettlePhase.Ready && fresh ? 3f : 0f;
            SetSteam(kettleSteam, steam);
        }

        if (machine != null)
        {
            RefreshmentStock.CoffeePhase phase = stock.Coffee;
            int capsules = stock.CounterCount(DrinkType.Coffee);
            string status = phase switch
            {
                RefreshmentStock.CoffeePhase.Brewing => $"Hazırlanıyor {stock.CoffeeSecondsLeft:0}",
                RefreshmentStock.CoffeePhase.Ready => "Kahve hazır",
                _ => capsules > 0 ? $"Kapsül {capsules}" : "Kapsül yok",
            };
            Show(machineText, status, (machine.position - eye).sqrMagnitude < ShowWithin * ShowWithin,
                capsules == 0 && phase == RefreshmentStock.CoffeePhase.Idle ? new Color(1f, 0.55f, 0.4f) : new Color(1f, 0.92f, 0.7f));
            bool ready = phase == RefreshmentStock.CoffeePhase.Ready;
            if (readyCup != null && readyCup.activeSelf != ready)
                readyCup.SetActive(ready);
            SetSteam(coffeeSteam, phase == RefreshmentStock.CoffeePhase.Ready ? 5f : 0f);
        }
        FaceCamera();
    }

    // The status texts turned to the camera (readable from the aisle).
    private void FaceCamera()
    {
        Camera camera = Camera.main;
        if (camera == null)
            return;
        foreach (TextMesh text in new[] { kettleText, machineText })
        {
            if (text != null && text.gameObject.activeSelf)
                text.transform.rotation = Quaternion.LookRotation(text.transform.position - camera.transform.position, Vector3.up);
        }
    }

    private static void Show(TextMesh text, string value, bool near, Color color)
    {
        if (text == null)
            return;
        if (text.gameObject.activeSelf != near)
            text.gameObject.SetActive(near);
        if (text.text != value)
            text.text = value;
        if (text.color != color)
            text.color = color;
    }

    private static void SetSteam(ParticleSystem steam, float rate)
    {
        if (steam == null)
            return;
        var emission = steam.emission;
        if (!Mathf.Approximately(emission.rateOverTime.constant, rate))
            emission.rateOverTime = rate;
    }

    private static TextMesh StatusText(Transform parent, Vector3 local)
    {
        GameObject textObject = new GameObject("Status");
        textObject.transform.SetParent(parent, false);
        textObject.transform.localPosition = local;
        Vector3 lossy = parent.lossyScale;
        textObject.transform.localScale = new Vector3(1f / Mathf.Max(0.0001f, lossy.x), 1f / Mathf.Max(0.0001f, lossy.y), 1f / Mathf.Max(0.0001f, lossy.z));
        TextMesh text = textObject.AddComponent<TextMesh>();
        text.font = UiTheme.Font;
        text.fontSize = 48;
        text.characterSize = 0.032f / (text.fontSize * 0.1f);
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.fontStyle = FontStyle.Bold;
        textObject.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        textObject.SetActive(false);
        return text;
    }

    // Soft white wisps rising and spreading, in the bus's space (they ride along with it).
    private static ParticleSystem Steam(Transform parent, Vector3 local)
    {
        GameObject host = new GameObject("Steam");
        host.transform.SetParent(parent, false);
        host.transform.localPosition = local;
        host.transform.rotation = Quaternion.LookRotation(Vector3.up);
        ParticleSystem steam = host.AddComponent<ParticleSystem>();
        steam.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = steam.main;
        main.loop = true;
        main.startLifetime = 1.6f;
        main.startSpeed = 0.18f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.04f, 0.08f);
        main.startColor = new Color(1f, 1f, 1f, 0.22f);
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        main.maxParticles = 40;
        var emission = steam.emission;
        emission.rateOverTime = 0f;
        var shape = steam.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 12f;
        shape.radius = 0.015f;
        var size = steam.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 2.2f));
        var color = steam.colorOverLifetime;
        color.enabled = true;
        Gradient fade = new Gradient();
        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) });
        color.color = fade;
        ParticleSystemRenderer renderer = host.GetComponent<ParticleSystemRenderer>();
        Material material = BusSpray.BuildMaterial(); // the soft puff the cigarette smoke uses too
        if (material != null)
            renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        steam.Play();
        return steam;
    }

    private static Bounds Bounds(Transform root)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds(root.position, Vector3.one * 0.1f);
        bool any = false;
        foreach (Renderer renderer in renderers)
        {
            if (!any)
            {
                bounds = renderer.bounds;
                any = true;
            }
            else
                bounds.Encapsulate(renderer.bounds);
        }
        return bounds;
    }
}

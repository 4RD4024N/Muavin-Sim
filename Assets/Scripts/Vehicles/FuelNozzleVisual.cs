using UnityEngine;

// The pump's nozzle and hose as every peer sees them (BusFuel keeps where the nozzle is): in the
// holder's hand - in front of the camera for the one holding it, at the hand height of their
// figure for the others - or in the bus's filler, with the hose sagging back to the pump. Hidden
// while it's on the pump (the pump's own resting nozzle shows then); the bus's filler flap and
// cap are off while it's in. The model (Assets/Models/equipments/FuelNozzle.glb: Point_HoseAttach
// where the hose goes in, Point_Spout at the tip) or a few placeholder shapes. An electric bus
// gets the charger's plug instead (ChargeConnector.glb: Point_CableAttach, Point_Plug) on a
// thicker cable.
[RequireComponent(typeof(BusFuel))]
public class FuelNozzleVisual : MonoBehaviour
{
    [SerializeField] private GameObject nozzleModel;
    [SerializeField] private GameObject connectorModel;
    [SerializeField] private float cableWidth = 0.05f;
    [SerializeField] private int hoseSegments = 18;
    [SerializeField] private float hoseWidth = 0.035f;

    private BusFuel fuel;
    private Transform nozzle;
    private Transform hoseAttach;
    private Transform spout;
    private LineRenderer hose;
    private Transform handProxy; // another player's hand
    private GameObject[] fillerCovers = new GameObject[0]; // the model's FuelFlap and FuelCap, open while the nozzle is in
    private bool builtElectric;

    private void Start()
    {
        fuel = GetComponent<BusFuel>();
        var covers = new System.Collections.Generic.List<GameObject>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "FuelFlap" || t.name == "FuelCap")
                covers.Add(t.gameObject);
        }
        fillerCovers = covers.ToArray();
        BuildHandle();

        GameObject hoseObject = new GameObject("FuelHose");
        hoseObject.transform.SetParent(transform, false);
        hose = hoseObject.AddComponent<LineRenderer>();
        hose.useWorldSpace = true;
        hose.positionCount = hoseSegments;
        hose.widthMultiplier = hoseWidth;
        hose.numCapVertices = 2;
        hose.numCornerVertices = 2;
        hose.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        Material rubber = new Material(RuntimeMaterials.Lit);
        rubber.SetColor("_BaseColor", new Color(0.06f, 0.06f, 0.07f));
        rubber.SetFloat("_Smoothness", 0.35f);
        hose.sharedMaterial = rubber;
        hose.widthMultiplier = builtElectric ? cableWidth : hoseWidth;
        Show(false);
    }

    // The pump's nozzle, or the charger's plug for an electric bus (rebuilt if the bus's kind
    // shows up only after Start).
    private void BuildHandle()
    {
        if (nozzle != null)
            Destroy(nozzle.gameObject);
        builtElectric = fuel.Electric;
        nozzle = builtElectric ? BuildConnector() : BuildNozzle();
        hoseAttach = FindChild(nozzle, builtElectric ? "Point_CableAttach" : "Point_HoseAttach");
        spout = FindChild(nozzle, builtElectric ? "Point_Plug" : "Point_Spout");
        if (hose != null)
            hose.widthMultiplier = builtElectric ? cableWidth : hoseWidth;
    }

    private Transform BuildConnector()
    {
        if (connectorModel != null)
        {
            GameObject model = Instantiate(connectorModel, transform);
            model.name = "ChargeConnector";
            foreach (Collider c in model.GetComponentsInChildren<Collider>())
                Destroy(c);
            return model.transform;
        }
        // Placeholder: a grip, a head and the plug face, pointing along +Z; the cable goes in at
        // the back of the grip.
        GameObject root = new GameObject("ChargeConnector");
        root.transform.SetParent(transform, false);
        Part(root.transform, PrimitiveType.Cube, new Vector3(0f, -0.07f, -0.04f), new Vector3(0.045f, 0.13f, 0.05f), new Color(0.08f, 0.08f, 0.09f));
        Part(root.transform, PrimitiveType.Cube, new Vector3(0f, 0f, 0.03f), new Vector3(0.08f, 0.08f, 0.14f), new Color(0.1f, 0.1f, 0.11f));
        GameObject face = Part(root.transform, PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.11f), new Vector3(0.07f, 0.02f, 0.07f), new Color(0.1f, 0.6f, 0.3f));
        face.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        new GameObject("Point_CableAttach").transform.SetParent(root.transform, false);
        root.transform.Find("Point_CableAttach").localPosition = new Vector3(0f, -0.13f, -0.06f);
        new GameObject("Point_Plug").transform.SetParent(root.transform, false);
        root.transform.Find("Point_Plug").localPosition = new Vector3(0f, 0f, 0.13f);
        return root.transform;
    }

    private Transform BuildNozzle()
    {
        if (nozzleModel != null)
        {
            GameObject model = Instantiate(nozzleModel, transform);
            model.name = "FuelNozzle";
            foreach (Collider c in model.GetComponentsInChildren<Collider>())
                Destroy(c);
            return model.transform;
        }
        // Placeholder: a grip, a body and a spout, pointing along +Z; the hose goes in at the back.
        GameObject root = new GameObject("FuelNozzle");
        root.transform.SetParent(transform, false);
        Part(root.transform, PrimitiveType.Cube, new Vector3(0f, -0.06f, -0.02f), new Vector3(0.035f, 0.12f, 0.045f), new Color(0.1f, 0.4f, 0.12f));
        Part(root.transform, PrimitiveType.Cube, new Vector3(0f, 0f, 0.02f), new Vector3(0.05f, 0.06f, 0.16f), new Color(0.08f, 0.08f, 0.09f));
        GameObject tube = Part(root.transform, PrimitiveType.Cylinder, new Vector3(0f, -0.01f, 0.16f), new Vector3(0.022f, 0.07f, 0.022f), new Color(0.6f, 0.6f, 0.62f));
        tube.transform.localRotation = Quaternion.Euler(80f, 0f, 0f);
        new GameObject("Point_HoseAttach").transform.SetParent(root.transform, false);
        root.transform.Find("Point_HoseAttach").localPosition = new Vector3(0f, -0.1f, -0.05f);
        new GameObject("Point_Spout").transform.SetParent(root.transform, false);
        root.transform.Find("Point_Spout").localPosition = new Vector3(0f, -0.02f, 0.23f);
        return root.transform;
    }

    private static GameObject Part(Transform parent, PrimitiveType shape, Vector3 position, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.SetColor("_BaseColor", color);
        part.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return part.gameObject;
    }

    private static Transform FindChild(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }

    private void Show(bool shown)
    {
        if (nozzle.gameObject.activeSelf != shown)
            nozzle.gameObject.SetActive(shown);
        hose.enabled = shown;
    }

    private void LateUpdate()
    {
        if (fuel == null || nozzle == null)
            return;
        if (fuel.IsSpawned && fuel.Electric != builtElectric)
            BuildHandle();
        BusFuel.NozzleState state = fuel.Nozzle;
        foreach (GameObject cover in fillerCovers)
        {
            bool closed = state != BusFuel.NozzleState.InTank;
            if (cover.activeSelf != closed)
                cover.SetActive(closed);
        }
        if (state == BusFuel.NozzleState.AtPump || fuel.HoseAnchor == Vector3.zero)
        {
            Show(false);
            return;
        }
        Show(true);

        if (state == BusFuel.NozzleState.InTank)
        {
            // In the filler: the spout in, pointing into the bus (a plug goes in straight).
            Transform inlet = fuel.Inlet;
            Quaternion into = Quaternion.LookRotation(-inlet.forward, Vector3.up) * Quaternion.Euler(builtElectric ? 0f : -20f, 0f, 0f);
            nozzle.SetPositionAndRotation(inlet.position, into);
            if (spout != null)
                nozzle.position = inlet.position - (spout.position - nozzle.position);
        }
        else
        {
            Transform hand = HolderHand(out Quaternion facing);
            if (hand != null)
                nozzle.SetPositionAndRotation(hand.position, facing);
        }

        // The hose: from the pump to the nozzle's back, sagging the more slack it has.
        Vector3 a = fuel.HoseAnchor;
        Vector3 b = hoseAttach != null ? hoseAttach.position : nozzle.position;
        float slack = Mathf.Max(0f, fuel.HoseLength - Vector3.Distance(a, b));
        Vector3 mid = (a + b) * 0.5f + Vector3.down * (0.25f + slack * 0.35f);
        mid.y = Mathf.Max(mid.y, Mathf.Min(a.y, b.y) - 1.2f); // lying on the ground at most
        for (int i = 0; i < hoseSegments; i++)
        {
            float t = i / (hoseSegments - 1f);
            Vector3 p = (1 - t) * (1 - t) * a + 2 * (1 - t) * t * mid + t * t * b;
            hose.SetPosition(i, p);
        }
    }

    // The holder's hand: their hold point if they're this peer's player, else in front of
    // their figure at hand height.
    private Transform HolderHand(out Quaternion facing)
    {
        facing = Quaternion.identity;
        Unity.Netcode.NetworkManager manager = Unity.Netcode.NetworkManager.Singleton;
        if (manager == null)
            return null;
        if (fuel.HeldByLocalPlayer && manager.LocalClient?.PlayerObject != null)
        {
            PlayerController local = manager.LocalClient.PlayerObject.GetComponent<PlayerController>();
            if (local != null && local.HoldPoint != null)
            {
                facing = local.HoldPoint.rotation;
                return local.HoldPoint;
            }
        }
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (player.OwnerClientId != fuel.NozzleHolder)
                continue;
            if (handProxy == null)
                handProxy = new GameObject("NozzleHand").transform;
            Transform body = player.transform;
            handProxy.position = body.position + Vector3.up * 1.0f + body.forward * 0.35f + body.right * 0.18f;
            facing = Quaternion.LookRotation(body.forward, Vector3.up);
            return handProxy;
        }
        return null;
    }
}

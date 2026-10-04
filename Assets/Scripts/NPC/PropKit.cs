using System.Collections.Generic;
using UnityEngine;

// Small things people hold (Assets/Models/equipments/PassengerProps.glb: Prop_Phone, Prop_Book,
// Prop_Newspaper, Prop_PlasticBag, each with a Point_Grip where the hand goes), and the props of
// the passengers' troubles (PassengerEventProps.glb: Prop_Baby, Prop_Wallet, Prop_Stretcher),
// kept once, inactive, to copy from (PassengerLife, Passenger, TripManager). Placed in the scene
// by the scene builder.
public class PropKit : MonoBehaviour
{
    [SerializeField] private GameObject passengerProps;
    [SerializeField] private GameObject eventProps;

    public static PropKit Instance { get; private set; }

    private readonly Dictionary<string, GameObject> props = new Dictionary<string, GameObject>();

    private void Awake()
    {
        Instance = this;
        foreach (GameObject model in new[] { passengerProps, eventProps })
        {
            if (model == null)
                continue;
            GameObject kit = Instantiate(model, transform);
            kit.name = model.name + "Kit";
            foreach (Transform child in kit.transform)
                props[child.name] = child.gameObject;
            foreach (Collider c in kit.GetComponentsInChildren<Collider>(true))
                Destroy(c);
            kit.SetActive(false);
        }
    }

    public static bool Has(string name) => Instance != null && Instance.props.ContainsKey(name);

    // A copy of the prop (active), or null without the model.
    public static GameObject Spawn(string name, Transform parent)
    {
        if (Instance == null || !Instance.props.TryGetValue(name, out GameObject template))
            return null;
        GameObject copy = Instantiate(template, parent);
        copy.name = name;
        copy.SetActive(true);
        foreach (Renderer r in copy.GetComponentsInChildren<Renderer>())
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return copy;
    }
}

using System.Collections.Generic;
using UnityEngine;

// Small things people hold (Assets/Models/equipments/PassengerProps.glb: Prop_Phone, Prop_Book,
// Prop_Newspaper, Prop_PlasticBag, each with a Point_Grip where the hand goes), kept once,
// inactive, to copy from (PassengerLife). Placed in the scene by the scene builder.
public class PropKit : MonoBehaviour
{
    [SerializeField] private GameObject passengerProps;

    public static PropKit Instance { get; private set; }

    private readonly Dictionary<string, GameObject> props = new Dictionary<string, GameObject>();

    private void Awake()
    {
        Instance = this;
        if (passengerProps == null)
            return;
        GameObject kit = Instantiate(passengerProps, transform);
        kit.name = "PassengerPropsKit";
        foreach (Transform child in kit.transform)
            props[child.name] = child.gameObject;
        foreach (Collider c in kit.GetComponentsInChildren<Collider>(true))
            Destroy(c);
        kit.SetActive(false);
    }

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

using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

// N: the conductor speaks to the passengers over the bus's PA (TripManager picks the words for
// the moment - welcome, the drinks, the break, arriving). From inside the bus or at the wheel.
public class CabinAnnouncer : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("CabinAnnouncer");
        DontDestroyOnLoad(root);
        root.AddComponent<CabinAnnouncer>();
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard.nKey.wasPressedThisFrame || MainMenu.Visible || SettingsMenu.AnyOpen)
            return;
        if (UnityEngine.EventSystems.EventSystem.current != null
            && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject != null
            && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.GetComponent<UnityEngine.UI.InputField>() != null)
            return; // typing
        NetworkManager network = NetworkManager.Singleton;
        TripManager trip = TripManager.Instance;
        if (network == null || !network.IsListening || trip == null || !trip.IsSpawned || network.LocalClient?.PlayerObject == null)
            return;
        Vector3 at = network.LocalClient.PlayerObject.transform.position + Vector3.up;
        if (BusInterior.FindContaining(at) == null)
        {
            TripHud.Toast("Anons için otobüsün içinde ol.", WorldIcons.Kind.Info);
            return;
        }
        trip.RequestCabinAnnouncement();
    }
}

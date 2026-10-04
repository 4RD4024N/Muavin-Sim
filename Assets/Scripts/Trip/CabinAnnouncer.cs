using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

// N: the conductor speaks to the passengers over the bus's PA. Held with a microphone plugged in,
// it's their own voice (CabinVoice), heard by everyone in and around the bus, with the chime
// before it; without one, TripManager picks the words for the moment (welcome, the drinks, the
// break, arriving) and shows them. Either way the passengers take notice. From inside the bus
// or at the wheel.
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
        if (keyboard == null)
            return;
        // Let go (or a menu took the keys): the microphone goes off.
        if (CabinVoice.Capturing && (!keyboard.nKey.isPressed || UiFocus.GameInputBlocked))
        {
            CabinVoice.StopTalking();
            return;
        }
        if (!keyboard.nKey.wasPressedThisFrame || UiFocus.GameInputBlocked)
            return;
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
        if (CabinVoice.Available && CabinVoice.StartTalking())
        {
            TripHud.Toast("Mikrofon açık - konuş, N'yi bırakınca kapanır.", WorldIcons.Kind.Info);
            trip.RequestCabinAnnouncement(voice: true);
            return;
        }
        trip.RequestCabinAnnouncement();
    }
}

using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Who has the keyboard and mouse: the game (walking, driving, the hotkeys) or a menu / a text
// field. Every game key, click and the mouse look ask here, so a T typed into a name doesn't
// open the skill tree and moving the mouse over a menu doesn't turn the player's head. It also
// keeps the cursor right for whatever is up - free over any menu, locked in the game - however
// the menus open over and close under one another.
public class UiFocus : MonoBehaviour
{
    // A text field has the keyboard: no key is a game key.
    public static bool Typing
    {
        get
        {
            EventSystem events = EventSystem.current;
            GameObject selected = events != null ? events.currentSelectedGameObject : null;
            return selected != null && selected.TryGetComponent(out InputField field) && field.isFocused;
        }
    }

    // A menu that takes the mouse is up (the title screen and lobby, ESC/developer panels, the
    // garage, the skill tree, a passenger's ticket, the trip report).
    public static bool MenuOpen => MainMenu.Visible || LoadingScreen.Visible || SettingsMenu.AnyOpen || GarageMenu.Visible
                                   || SkillTreeMenu.Visible || TicketMenu.Visible || TripHud.ReportOpen || LiveryEditor.Visible
                                   || DepotPicker.Visible || ColognePour.Visible || StartLinePicker.Visible;

    // The game doesn't listen to keys, clicks or the mouse.
    public static bool GameInputBlocked => Typing || MenuOpen;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("UiFocus");
        DontDestroyOnLoad(root);
        root.AddComponent<UiFocus>();
    }

    private void LateUpdate()
    {
        NetworkManager network = NetworkManager.Singleton;
        bool inGame = network != null && network.IsListening;
        bool free = !inGame || MenuOpen;
        CursorLockMode wanted = free ? CursorLockMode.None : CursorLockMode.Locked;
        if (Cursor.lockState != wanted)
            Cursor.lockState = wanted;
        if (Cursor.visible != free)
            Cursor.visible = free;
    }
}

using UnityEngine;

// The dash's switch panel models (Assets/Models/busses/dashboard), for DashPanel at run time:
// kept in Resources/DashModels, filled in by the editor (DashModelsSetup).
public class DashModels : ScriptableObject
{
    public GameObject rightPanel;   // DashPanel_Right.glb
    public GameObject leftPanel;    // DashPanel_Left.glb
    public GameObject centerPanel;  // DashPanel_Center.glb: the climate unit with the radio on top
    public GameObject drivePanel;   // DashPanel_Drive.glb: the start button, the light switch, the call lamp

    private static DashModels loaded;
    private static bool tried;

    public static DashModels Get()
    {
        if (!tried)
        {
            tried = true;
            loaded = Resources.Load<DashModels>("DashModels");
        }
        return loaded;
    }
}

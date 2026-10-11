using UnityEngine;

// The dash's switch panel models (Assets/Models/busses/dashboard), for DashPanel at run time:
// kept in Resources/DashModels, filled in by the editor (DashModelsSetup).
public class DashModels : ScriptableObject
{
    public GameObject rightPanel;   // DashPanel_Right.glb
    public GameObject leftPanel;    // DashPanel_Left.glb
    public GameObject centerPanel;  // DashPanel_Center.glb: the climate unit with the radio on top
    public GameObject drivePanel;   // DashPanel_Drive.glb: the start button, the light switch, the call lamp
    public GameObject drivePanelOld; // DashPanel_Drive_Old.glb: the old buses' pod, a turn-key ignition
    public GameObject extraPanel;    // DashPanel_Extra.glb: limiter, kneeling, air horn, reading lamps
    public GameObject cruiseStalk;   // CruiseStalk.glb: on the column, right
    public GameObject indicatorStalk; // IndicatorStalk.glb: on the column, left
    public GameObject paHandset;     // PaHandset.glb: the announcement mic on the console
    public GameObject sunVisor;      // SunVisor.glb: over the windscreen
    public GameObject gearSelector;  // GearSelector.glb: the D/N/R lever right of the seat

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

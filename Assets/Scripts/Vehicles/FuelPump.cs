using UnityEngine;

// A diesel pump at a terminal or a rest stop: E takes its nozzle off (BusFuel - then to the
// bus's filler), and hangs it back. The hose comes out at hoseAnchor (the model's
// Point_HoseAnchor, or a spot on the placeholder pump); the model's own resting nozzle (an
// object named Nozzle*) is hidden while it's out. Built with the stop's visuals on every peer
// (TripManager). With charger set it's the electric buses' charger beside it instead: the same,
// with a plug on a cable (Point_CableAnchor, a resting Connector*), and its screen showing the
// charge.
public class FuelPump : Interactable
{
    [SerializeField] private Transform hoseAnchor;
    [SerializeField] private GameObject restingNozzle;
    [SerializeField] private bool charger;
    [SerializeField] private TextMesh screen;

    private BusFuel fuel;
    private string shown;

    public bool IsCharger => charger;
    public Vector3 AnchorPosition => hoseAnchor != null ? hoseAnchor.position : transform.TransformPoint(new Vector3(1f, 1.1f, -0.3f));

    public void Configure(Transform anchor, GameObject resting, bool isCharger = false, TextMesh screenText = null)
    {
        hoseAnchor = anchor;
        restingNozzle = resting;
        charger = isCharger;
        screen = screenText;
    }

    public override void Interact(GameObject interactor)
    {
        if (fuel == null || !fuel.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            fuel = Vehicle.OnServiceBus<BusFuel>();
        fuel?.PumpServerRpc(WorldOrigin.ToRoute(AnchorPosition), charger);
    }

    private void Update()
    {
        if (restingNozzle == null && screen == null)
            return;
        if (fuel == null || !fuel.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            fuel = Vehicle.OnServiceBus<BusFuel>();
        // Only the bus's own kind of handle is ever out: the other one stays home.
        bool ours = fuel != null && fuel.IsSpawned && fuel.Electric == charger;
        bool home = !ours || fuel.Nozzle == BusFuel.NozzleState.AtPump;
        if (restingNozzle != null && restingNozzle.activeSelf != home)
            restingNozzle.SetActive(home);
        if (screen != null)
        {
            string text = !ours || fuel.Nozzle != BusFuel.NozzleState.InTank ? "HAZIR"
                : fuel.Filling ? $"%{fuel.Share * 100f:0}\n{fuel.SecondsToFill:0} sn"
                : "DOLU";
            if (text != shown)
            {
                shown = text;
                screen.text = text;
            }
        }
    }
}

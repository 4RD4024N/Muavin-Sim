using UnityEngine;

// A diesel pump at a terminal or a rest stop: E takes its nozzle off (BusFuel - then to the
// bus's filler), and hangs it back. The hose comes out at hoseAnchor (the model's
// Point_HoseAnchor, or a spot on the placeholder pump); the model's own resting nozzle (an
// object named Nozzle*) is hidden while it's out. Built with the stop's visuals on every peer
// (TripManager).
public class FuelPump : Interactable
{
    [SerializeField] private Transform hoseAnchor;
    [SerializeField] private GameObject restingNozzle;

    private BusFuel fuel;

    public Vector3 AnchorPosition => hoseAnchor != null ? hoseAnchor.position : transform.TransformPoint(new Vector3(1f, 1.1f, -0.3f));

    public void Configure(Transform anchor, GameObject resting)
    {
        hoseAnchor = anchor;
        restingNozzle = resting;
    }

    public override void Interact(GameObject interactor)
    {
        if (fuel == null || !fuel.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            fuel = FindAnyObjectByType<BusFuel>();
        fuel?.PumpServerRpc(AnchorPosition);
    }

    private void Update()
    {
        if (restingNozzle == null)
            return;
        if (fuel == null || !fuel.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            fuel = FindAnyObjectByType<BusFuel>();
        bool home = fuel == null || fuel.Nozzle == BusFuel.NozzleState.AtPump;
        if (restingNozzle.activeSelf != home)
            restingNozzle.SetActive(home);
    }
}

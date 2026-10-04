using UnityEngine;

// A seller at a stop (TripManager builds them with the stop): the terminal's tea stall sells a
// glass of tea to carry to a passenger like one from the galley, the simit cart a simit for the
// conductor, and the rest stop's fountain gives a drink of water. Paid on the trip report.
public class VendorStall : Interactable
{
    public enum Goods : byte { Tea, Simit, Fountain }

    [SerializeField] private Goods goods;

    public Goods Sells => goods;

    public void Configure(Goods sells) => goods = sells;

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestFromVendor(goods);
    }
}

using System.Collections.Generic;
using UnityEngine;

// The buses this career owns and the one in service (saved with the career, SaveVault). A new
// career starts with the worn-out midibus and some cash; better buses are bought at the
// terminal's bus dealer (GarageMenu) once the level allows, and old ones sold back for 60%.
// In a shared game the host's fleet runs the trips (Vehicle.BusModel).
public static class Fleet
{
    private const string OwnedKey = "Fleet.Owned";
    private const string ActiveKey = "Fleet.Active";
    public const float ResaleShare = 0.6f;

    public static event System.Action Changed;

    public static IReadOnlyList<string> Owned
    {
        get
        {
            var owned = new List<string>();
            foreach (string id in PlayerPrefs.GetString(OwnedKey, "").Split(','))
            {
                if (!string.IsNullOrEmpty(id) && BusCatalog.IndexOf(id) >= 0 && !owned.Contains(id))
                    owned.Add(id);
            }
            if (owned.Count == 0)
                owned.Add(BusCatalog.All[0].id); // everyone has at least the old midibus
            return owned;
        }
    }

    public static bool Owns(int index) => index >= 0 && index < BusCatalog.All.Length && Contains(Owned, BusCatalog.All[index].id);

    private static bool Contains(IReadOnlyList<string> list, string id)
    {
        foreach (string s in list)
        {
            if (s == id)
                return true;
        }
        return false;
    }

    // The bus in service (an owned one).
    public static int Active
    {
        get
        {
            int index = BusCatalog.IndexOf(PlayerPrefs.GetString(ActiveKey, BusCatalog.All[0].id));
            return Owns(index) ? index : 0;
        }
    }

    public static bool CanBuy(int index, out string why)
    {
        BusCatalog.Spec spec = BusCatalog.Get(index);
        why = null;
        if (Owns(index))
            why = "Bu otobüs zaten filonda.";
        else if (CareerProgress.Level < spec.unlockLevel)
            why = $"Seviye {spec.unlockLevel} gerekli.";
        else if (CareerProgress.Money < spec.price)
            why = $"Kasada {spec.price - CareerProgress.Money} TL eksik.";
        return why == null;
    }

    public static bool Buy(int index)
    {
        if (!CanBuy(index, out _))
            return false;
        BusCatalog.Spec spec = BusCatalog.Get(index);
        CareerProgress.Spend(spec.price);
        var owned = new List<string>(Owned) { spec.id };
        PlayerPrefs.SetString(OwnedKey, string.Join(",", owned));
        PlayerPrefs.SetString(ActiveKey, spec.id); // straight into service
        SaveVault.Commit();
        Changed?.Invoke();
        return true;
    }

    // Sold back for 60% of its price - less the more worn it is (Company); not the one in
    // service, not the last one.
    public static int ResaleValue(int index) =>
        Mathf.RoundToInt(BusCatalog.Get(index).price * ResaleShare * Company.ResaleFactor(BusCatalog.Get(index).id) / 100f) * 100;

    public static bool CanSell(int index, out string why)
    {
        why = null;
        if (!Owns(index))
            why = "Bu otobüs senin değil.";
        else if (index == Active)
            why = "Seferdeki otobüs satılamaz - önce başka birini seç.";
        else if (OnTheRoad(index))
            why = "Bu otobüs şu an yolda - seferi bitirmeden satılamaz.";
        else if (Owned.Count <= 1)
            why = "Son otobüsünü satamazsın.";
        return why == null;
    }

    // The host's bus driving a trip now: another one put into service mid-trip only takes
    // over at the next trip, so this one is still out there until the trip's done (the host's
    // fleet - a client's own buses aren't on the road).
    private static bool OnTheRoad(int index)
    {
        Unity.Netcode.NetworkManager network = Unity.Netcode.NetworkManager.Singleton;
        TripManager trip = TripManager.Instance;
        Vehicle bus = Vehicle.ServiceBus;
        return network != null && network.IsServer && trip != null && trip.CurrentPhase != TripManager.Phase.Finished
               && bus != null && bus.Spec.id == BusCatalog.Get(index).id;
    }

    public static bool Sell(int index)
    {
        if (!CanSell(index, out _))
            return false;
        var owned = new List<string>(Owned);
        owned.Remove(BusCatalog.Get(index).id);
        PlayerPrefs.SetString(OwnedKey, string.Join(",", owned));
        CareerProgress.Spend(-ResaleValue(index));
        Company.Forget(BusCatalog.Get(index).id); // its wear and its line go with it
        SaveVault.Commit();
        Changed?.Invoke();
        return true;
    }

    public static void Use(int index)
    {
        if (!Owns(index))
            return;
        PlayerPrefs.SetString(ActiveKey, BusCatalog.Get(index).id);
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // Dev tools (P): this bus into the fleet and into service, free.
    public static void DevGrant(int index)
    {
        if (index < 0 || index >= BusCatalog.All.Length)
            return;
        var owned = new List<string>(Owned);
        string id = BusCatalog.All[index].id;
        if (!owned.Contains(id))
            owned.Add(id);
        PlayerPrefs.SetString(OwnedKey, string.Join(",", owned));
        PlayerPrefs.SetString(ActiveKey, id);
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // A fresh career: the old midibus only.
    public static void Reset()
    {
        PlayerPrefs.SetString(OwnedKey, BusCatalog.All[0].id);
        PlayerPrefs.SetString(ActiveKey, BusCatalog.All[0].id);
        SaveVault.Commit();
        Changed?.Invoke();
    }
}

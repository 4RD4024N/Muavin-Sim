using Unity.Netcode;
using UnityEngine;

// The refreshments on board, in two places:
//   - the galley counter: a few of each, really standing there (CounterShelf shows them) -
//     every one handed out is one fewer on the counter;
//   - the depot: the store in the little compartment by the middle door (RefreshmentDepot).
//     Its main box gives a crate that, unpacked at the galley, tops every item on the counter
//     back up to what fits there - taken out of the depot.
// The depot is restocked from the rest stop's market (MarketStand): a supply box emptied
// into the depot fills it back up, the units added charged to the trip (TripManager's supply
// costs). Everything carries over from trip to trip; the bus sets off full once, at the start.
[RequireComponent(typeof(Vehicle))]
public class RefreshmentStock : NetworkBehaviour
{
    [System.Serializable]
    public struct Item
    {
        public DrinkType drink;
        public int capacity;        // in the depot
        public int counterCapacity; // standing on the galley counter
        public int unitPrice;       // TL at the rest stop market
    }

    public static RefreshmentStock Instance { get; private set; }

    [SerializeField] private Item[] items =
    {
        new Item { drink = DrinkType.Tea, capacity = 10, counterCapacity = 3, unitPrice = 4 },
        new Item { drink = DrinkType.Water, capacity = 8, counterCapacity = 3, unitPrice = 6 },
        new Item { drink = DrinkType.Cologne, capacity = 12, counterCapacity = 3, unitPrice = 2 },
        new Item { drink = DrinkType.Cake, capacity = 6, counterCapacity = 3, unitPrice = 12 },
        new Item { drink = DrinkType.Juice, capacity = 6, counterCapacity = 3, unitPrice = 10 },
        new Item { drink = DrinkType.Soda, capacity = 6, counterCapacity = 3, unitPrice = 10 },
        new Item { drink = DrinkType.Coffee, capacity = 10, counterCapacity = 4, unitPrice = 8 },
    };
    [SerializeField] private int lowStockWarning = 2;

    // Same order as items.
    private NetworkList<byte> depot;
    private NetworkList<byte> counter;

    // --- The galley's tea kettle (çaydanlık) and coffee machine (server-written) ---
    // The kettle: put water on to boil, brew the tea in the pot on top, pour glasses from it
    // while it lasts - fresh for a while, then stale (it still pours, but passengers mind).
    public enum KettlePhase : byte { Empty, Boiling, HotWater, Brewing, Ready }
    public enum CoffeePhase : byte { Idle, Brewing, Ready }
    public const float BoilSeconds = 40f, BrewSeconds = 45f, FreshSeconds = 12f * 60f, CoffeeSeconds = 9f;
    public const int GlassesPerBrew = 12;
    public const float StaleQuality = 0.45f;

    private readonly NetworkVariable<byte> kettle = new NetworkVariable<byte>((byte)KettlePhase.Ready);
    private readonly NetworkVariable<double> kettleUntil = new NetworkVariable<double>();
    private readonly NetworkVariable<byte> teaLeft = new NetworkVariable<byte>(GlassesPerBrew);
    private readonly NetworkVariable<double> teaBrewedAt = new NetworkVariable<double>();
    private readonly NetworkVariable<byte> coffee = new NetworkVariable<byte>((byte)CoffeePhase.Idle);
    private readonly NetworkVariable<double> coffeeUntil = new NetworkVariable<double>();

    private double Now => NetworkManager != null ? NetworkManager.ServerTime.Time : Time.timeAsDouble;

    public KettlePhase Kettle => (KettlePhase)kettle.Value;
    public int TeaGlassesLeft => teaLeft.Value;
    public bool TeaFresh => Kettle == KettlePhase.Ready && Now - teaBrewedAt.Value < FreshSeconds;
    public float KettleSecondsLeft => Mathf.Max(0f, (float)(kettleUntil.Value - Now));
    public float TeaFreshSecondsLeft => Mathf.Max(0f, (float)(teaBrewedAt.Value + FreshSeconds - Now));
    public CoffeePhase Coffee => (CoffeePhase)coffee.Value;
    public float CoffeeSecondsLeft => Mathf.Max(0f, (float)(coffeeUntil.Value - Now));

    // The kinds kept, with their sizes and prices; a bus saved before a kind was added gets it
    // here (Awake), so an old scene still carries everything.
    private static readonly Item[] Defaults =
    {
        new Item { drink = DrinkType.Tea, capacity = 10, counterCapacity = 3, unitPrice = 4 },
        new Item { drink = DrinkType.Water, capacity = 8, counterCapacity = 3, unitPrice = 6 },
        new Item { drink = DrinkType.Cologne, capacity = 12, counterCapacity = 3, unitPrice = 2 },
        new Item { drink = DrinkType.Cake, capacity = 6, counterCapacity = 3, unitPrice = 12 },
        new Item { drink = DrinkType.Juice, capacity = 6, counterCapacity = 3, unitPrice = 10 },
        new Item { drink = DrinkType.Soda, capacity = 6, counterCapacity = 3, unitPrice = 10 },
        new Item { drink = DrinkType.Coffee, capacity = 10, counterCapacity = 4, unitPrice = 8 },
    };

    private void Awake()
    {
        depot = new NetworkList<byte>();
        counter = new NetworkList<byte>();
        Instance = this;
        var all = new System.Collections.Generic.List<Item>(items);
        foreach (Item item in Defaults)
        {
            if (all.FindIndex(i => i.drink == item.drink) < 0)
                all.Add(item);
        }
        items = all.ToArray();
    }

    public override void OnNetworkSpawn()
    {
        // The kettle's and the machine's look (steam, the status, the cup) on every peer.
        if (!TryGetComponent(out GalleyAppliances _))
            gameObject.AddComponent<GalleyAppliances>();
        if (IsServer)
            teaBrewedAt.Value = Now; // a pot brewed before the bus came in
        if (!IsServer || depot.Count > 0)
            return;
        foreach (Item item in items)
        {
            depot.Add((byte)Mathf.Clamp(item.capacity, 0, 255));
            counter.Add((byte)Mathf.Clamp(item.counterCapacity, 0, 255));
        }
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        base.OnDestroy();
    }

    private int IndexOf(DrinkType drink)
    {
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].drink == drink)
                return i;
        }
        return -1;
    }

    // Items without a stock entry never run out.
    public bool Tracks(DrinkType drink) => IndexOf(drink) >= 0;

    public int CounterCount(DrinkType drink)
    {
        int i = IndexOf(drink);
        return i >= 0 && i < counter.Count ? counter[i] : 0;
    }

    public int DepotCount(DrinkType drink)
    {
        int i = IndexOf(drink);
        return i >= 0 && i < depot.Count ? depot[i] : 0;
    }

    // What the depot holds at most / the counter has room for, of 'drink'.
    public int DepotCapacity(DrinkType drink)
    {
        int i = IndexOf(drink);
        return i >= 0 ? items[i].capacity : 0;
    }

    public int CounterCapacity(DrinkType drink)
    {
        int i = IndexOf(drink);
        return i >= 0 ? items[i].counterCapacity : 0;
    }

    // The kinds kept in the depot, in its boxes' order.
    public int ItemKinds => items.Length;
    public DrinkType ItemAt(int index) => index >= 0 && index < items.Length ? items[index].drink : DrinkType.None;

    // Server: one taken out of its box in the depot onto a tray (DepotPicker). False when the
    // box is empty.
    public bool ServerTakeFromDepot(DrinkType drink)
    {
        int i = IndexOf(drink);
        if (!IsServer || i < 0 || i >= depot.Count || depot[i] == 0)
            return false;
        depot[i] = (byte)(depot[i] - 1);
        return true;
    }

    // Server: one put back into its box in the depot (off a tray). False when it's full.
    public bool ServerReturnToDepot(DrinkType drink)
    {
        int i = IndexOf(drink);
        if (!IsServer || i < 0 || i >= depot.Count || depot[i] >= items[i].capacity)
            return false;
        depot[i] = (byte)(depot[i] + 1);
        return true;
    }

    // Units a crate from the depot would put on the counter now.
    public int CounterRefillUnits
    {
        get
        {
            int units = 0;
            for (int i = 0; i < items.Length && i < counter.Count; i++)
                units += Mathf.Min(Mathf.Max(0, items[i].counterCapacity - counter[i]), depot[i]);
            return units;
        }
    }

    // Every item stands on the counter as many as fit.
    public bool CounterFull
    {
        get
        {
            for (int i = 0; i < items.Length && i < counter.Count; i++)
            {
                if (counter[i] < items[i].counterCapacity)
                    return false;
            }
            return true;
        }
    }

    // Units the depot is short of full (what a market supply box brings).
    public int MissingUnits
    {
        get
        {
            int missing = 0;
            for (int i = 0; i < items.Length && i < depot.Count; i++)
                missing += Mathf.Max(0, items[i].capacity - depot[i]);
            return missing;
        }
    }

    // Share of the full depot on board (0-1).
    public float FillShare
    {
        get
        {
            int have = 0, full = 0;
            for (int i = 0; i < items.Length && i < depot.Count; i++)
            {
                have += depot[i];
                full += items[i].capacity;
            }
            return full > 0 ? (float)have / full : 1f;
        }
    }

    // Server: one taken off the galley counter. False when there's none standing there.
    public bool ServerTake(DrinkType drink)
    {
        int i = IndexOf(drink);
        if (!IsServer || i < 0 || i >= counter.Count)
            return true;
        if (counter[i] == 0)
            return false;

        counter[i] = (byte)(counter[i] - 1);
        if (counter[i] == 0)
            ToastClientRpc($"Tezgâhta {DrinkTypes.DisplayName(drink).ToLowerInvariant()} kalmadı - orta kapıdaki ikram deposundan tepsiyle getir.");
        return true;
    }

    // Room on the counter for one more (one taken and not handed out, carried back).
    public bool CounterHasRoom(DrinkType drink)
    {
        int i = IndexOf(drink);
        return i >= 0 && i < counter.Count && counter[i] < items[i].counterCapacity;
    }

    // Server: one put back where it stood on the galley counter. False when there's no room.
    public bool ServerPutBack(DrinkType drink)
    {
        int i = IndexOf(drink);
        if (!IsServer || i < 0 || i >= counter.Count || counter[i] >= items[i].counterCapacity)
            return false;
        counter[i] = (byte)(counter[i] + 1);
        return true;
    }

    // Server: a crate from the depot unpacked at the galley - each item topped back up to what
    // fits on the counter, as far as the depot has it. The units moved.
    public int ServerRefillCounter()
    {
        if (!IsServer)
            return 0;
        int moved = 0;
        string runningLow = "";
        for (int i = 0; i < items.Length && i < counter.Count; i++)
        {
            int move = Mathf.Min(Mathf.Max(0, items[i].counterCapacity - counter[i]), depot[i]);
            if (move == 0)
                continue;
            counter[i] = (byte)(counter[i] + move);
            depot[i] = (byte)(depot[i] - move);
            moved += move;
            if (depot[i] <= lowStockWarning)
                runningLow += (runningLow.Length > 0 ? ", " : "") + DrinkTypes.DisplayName(items[i].drink).ToLowerInvariant();
        }
        if (runningLow.Length > 0)
            ToastClientRpc($"Depoda azaldı: {runningLow} - mola tesisindeki marketten ikram kolisi al.");
        return moved;
    }

    // Server: a market supply box emptied into the depot - everything back to full there. The
    // units added, and their cost.
    public int ServerRestock(out int cost)
    {
        cost = 0;
        int added = 0;
        if (!IsServer)
            return 0;
        for (int i = 0; i < items.Length && i < depot.Count; i++)
        {
            int add = Mathf.Max(0, items[i].capacity - depot[i]);
            added += add;
            cost += add * items[i].unitPrice;
            depot[i] = (byte)items[i].capacity;
        }
        return added;
    }

    // Server: the boiling and brewing run their course.
    private void Update()
    {
        if (!IsServer || !IsSpawned)
            return;
        double now = Now;
        if (Kettle == KettlePhase.Boiling && now >= kettleUntil.Value)
            kettle.Value = (byte)KettlePhase.HotWater;
        else if (Kettle == KettlePhase.Brewing && now >= kettleUntil.Value)
        {
            kettle.Value = (byte)KettlePhase.Ready;
            teaLeft.Value = GlassesPerBrew;
            teaBrewedAt.Value = now;
        }
        if (Coffee == CoffeePhase.Brewing && now >= coffeeUntil.Value)
            coffee.Value = (byte)CoffeePhase.Ready;
    }

    // Server: E at the kettle - water on to boil, the tea brewed, a stale pot thrown out and
    // fresh water put on. What happened, for the one who did it.
    public string ServerUseKettle()
    {
        if (!IsServer)
            return null;
        double now = Now;
        switch (Kettle)
        {
            case KettlePhase.Empty:
                kettle.Value = (byte)KettlePhase.Boiling;
                kettleUntil.Value = now + BoilSeconds;
                return "Çaydanlığa su kondu - kaynıyor.";
            case KettlePhase.Boiling:
                return $"Su kaynıyor - {KettleSecondsLeft:0} sn.";
            case KettlePhase.HotWater:
                kettle.Value = (byte)KettlePhase.Brewing;
                kettleUntil.Value = now + BrewSeconds;
                return "Çay demlenmeye kondu.";
            case KettlePhase.Brewing:
                return $"Çay demleniyor - {KettleSecondsLeft:0} sn.";
            default:
                if (TeaFresh && teaLeft.Value > 0)
                    return $"Çay taze - {teaLeft.Value} bardaklık var.";
                // Stale (or out): thrown out, fresh water on.
                kettle.Value = (byte)KettlePhase.Boiling;
                kettleUntil.Value = now + BoilSeconds;
                teaLeft.Value = 0;
                return "Bayat çay döküldü, taze su kaynıyor.";
        }
    }

    // Server: a glass of tea poured from the pot. False (and why) when there's none to pour;
    // 'quality' is 1 for fresh tea, less for stale.
    public bool ServerPourTea(out float quality, out string refusal)
    {
        quality = 1f;
        refusal = null;
        if (!IsServer)
            return true;
        if (Kettle != KettlePhase.Ready || teaLeft.Value == 0)
        {
            refusal = Kettle switch
            {
                KettlePhase.Boiling => $"Çay yok - su kaynıyor ({KettleSecondsLeft:0} sn), sonra demle.",
                KettlePhase.HotWater => "Çay yok - su kaynadı, çaydanlıkta E ile demle.",
                KettlePhase.Brewing => $"Çay demleniyor - {KettleSecondsLeft:0} sn.",
                _ => "Çaydanlık boş - E ile su koy, kaynat, demle.",
            };
            return false;
        }
        quality = TeaFresh ? 1f : StaleQuality;
        teaLeft.Value = (byte)(teaLeft.Value - 1);
        if (teaLeft.Value == 0)
        {
            kettle.Value = (byte)KettlePhase.Empty;
            ToastClientRpc("Çaydanlıktaki çay bitti - yeniden demle.");
        }
        return true;
    }

    // Server: E at the coffee machine with empty hands - a cup made from a capsule (taken off
    // the counter's stock), or the one waiting taken. 'took' when it's in hand now.
    public string ServerUseCoffee(out bool took)
    {
        took = false;
        if (!IsServer)
            return null;
        switch (Coffee)
        {
            case CoffeePhase.Ready:
                coffee.Value = (byte)CoffeePhase.Idle;
                took = true;
                return null;
            case CoffeePhase.Brewing:
                return $"Kahve hazırlanıyor - {CoffeeSecondsLeft:0} sn.";
            default:
                if (!ServerTake(DrinkType.Coffee))
                    return "Makinede kapsül yok - depodan tepsiyle kahve kapsülü getir.";
                coffee.Value = (byte)CoffeePhase.Brewing;
                coffeeUntil.Value = Now + CoffeeSeconds;
                return "Kahve hazırlanıyor...";
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);
}

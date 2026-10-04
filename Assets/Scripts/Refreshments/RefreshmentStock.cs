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
    };
    [SerializeField] private int lowStockWarning = 2;

    // Same order as items.
    private NetworkList<byte> depot;
    private NetworkList<byte> counter;

    private void Awake()
    {
        depot = new NetworkList<byte>();
        counter = new NetworkList<byte>();
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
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
            ToastClientRpc($"Tezgâhta {DrinkTypes.DisplayName(drink).ToLowerInvariant()} kalmadı - orta kapıdaki ikram deposundan kasa getir.");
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

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);
}

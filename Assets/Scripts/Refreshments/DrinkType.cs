using UnityEngine;

// What the conductor can carry to a passenger (one at a time). Cologne and the snacks aren't
// drinks, but they are served exactly the same way - taken from their stand and handed to
// whoever asked.
public enum DrinkType : byte
{
    None = 0,
    Tea = 1,
    Water = 2,
    Cologne = 3,
    Cake = 4,
    Juice = 5,
    Soda = 6,
    // The rest stop market's supply box, carried to the galley to restock it - not served.
    Supplies = 7,
    // A crate from the bus's refreshment depot, carried to the galley to top the counter up.
    CounterRefill = 8,
    // A serving tray loaded at the depot (DepotPicker), its items set out on the galley counter
    // one by one (what's on it: PlayerController's tray list).
    Tray = 9,
    // Made at the galley's coffee machine from a capsule (the counter's stock of it).
    Coffee = 10,
    // The rest stop wash kit's long-handled brush (WashKit), for the windscreen - not served.
    Brush = 11,
    // A bin bag the conductor collects the passengers' rubbish into (empties, litter at their
    // feet), emptied into the galley's bin.
    TrashBag = 12,
    // The rest stop wash kit's bucket (carried to the fountain to be filled, back to the kit),
    // its car shampoo (poured into the bucket) and its hose (sprays the bus) - not served.
    Bucket = 13,
    Shampoo = 14,
    Hose = 15,
}

public static class DrinkTypes
{
    public static readonly DrinkType[] Requestable =
        { DrinkType.Tea, DrinkType.Water, DrinkType.Cologne, DrinkType.Cake, DrinkType.Juice, DrinkType.Soda, DrinkType.Coffee };

    // An empty left behind (a drunk glass, a bottle, a wrapper) is its item's code with this
    // bit set - on a passenger's armrest and on a tray collecting them (Passenger, TrayVisual).
    public const byte EmptyFlag = 0x80;
    public static bool IsEmpty(byte code) => (code & EmptyFlag) != 0;
    public static DrinkType Of(byte code) => (DrinkType)(code & ~EmptyFlag & 0xFF);

    // What's left once it's had: cologne is poured on the hands and handed straight back.
    public static bool LeavesEmpty(DrinkType drink) => IsServable(drink) && drink != DrinkType.Cologne;

    public static string EmptyName(DrinkType drink) => drink switch
    {
        DrinkType.Tea => "boş çay bardağı",
        DrinkType.Coffee => "boş kahve fincanı",
        DrinkType.Cake => "kek ambalajı",
        DrinkType.Juice => "boş meyve suyu kutusu",
        _ => "boş şişe",
    };

    public static string DisplayName(DrinkType drink) => drink switch
    {
        DrinkType.Tea => "Çay",
        DrinkType.Water => "Su",
        DrinkType.Cologne => "Kolonya",
        DrinkType.Cake => "Kek",
        DrinkType.Juice => "Meyve suyu",
        DrinkType.Soda => "Soda",
        DrinkType.Supplies => "İkram kolisi",
        DrinkType.CounterRefill => "İkram kasası",
        DrinkType.Tray => "Tepsi",
        DrinkType.Coffee => "Kahve",
        DrinkType.Brush => "Fırça",
        DrinkType.TrashBag => "Çöp poşeti",
        DrinkType.Bucket => "Kova",
        DrinkType.Shampoo => "Şampuan",
        DrinkType.Hose => "Hortum",
        _ => "",
    };

    public static Color DisplayColor(DrinkType drink) => drink switch
    {
        DrinkType.Tea => new Color(0.45f, 0.07f, 0.02f), // "tavşan kanı": deep red brewed tea
        DrinkType.Water => new Color(0.55f, 0.8f, 1f),
        DrinkType.Cologne => new Color(0.75f, 0.95f, 0.6f),
        DrinkType.Cake => new Color(0.8f, 0.2f, 0.15f),
        DrinkType.Juice => new Color(1f, 0.6f, 0.1f),
        DrinkType.Soda => new Color(0.2f, 0.6f, 0.3f),
        DrinkType.Supplies => new Color(0.72f, 0.55f, 0.35f),
        DrinkType.CounterRefill => new Color(0.2f, 0.35f, 0.65f),
        DrinkType.Tray => new Color(0.75f, 0.77f, 0.8f),
        DrinkType.Coffee => new Color(0.24f, 0.13f, 0.06f),
        _ => Color.white,
    };

    // Only tea sloshes out of its open glass; water comes in a sealed bottle, and the rest
    // are bottled or packaged too.
    public static bool CanSpill(DrinkType drink) => drink == DrinkType.Tea || drink == DrinkType.Coffee;

    // Something a passenger can be handed (not the supply box or depot crate, not empty hands).
    public static bool IsServable(DrinkType drink) =>
        drink != DrinkType.None && drink != DrinkType.Supplies && drink != DrinkType.CounterRefill && drink != DrinkType.Tray
        && drink != DrinkType.Brush && drink != DrinkType.TrashBag && !IsWashGear(drink);

    // The wash kit's pieces carried about (the brush has its own handling as well).
    public static bool IsWashGear(DrinkType drink) => drink == DrinkType.Bucket || drink == DrinkType.Shampoo || drink == DrinkType.Hose;
}

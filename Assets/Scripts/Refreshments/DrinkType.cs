using UnityEngine;

// What the conductor can carry to a passenger (one at a time). Cologne isn't a drink, but it
// is served exactly the same way - taken from its stand and handed to whoever asked.
public enum DrinkType : byte
{
    None = 0,
    Tea = 1,
    Water = 2,
    Cologne = 3,
}

public static class DrinkTypes
{
    public static readonly DrinkType[] Requestable = { DrinkType.Tea, DrinkType.Water, DrinkType.Cologne };

    public static string DisplayName(DrinkType drink) => drink switch
    {
        DrinkType.Tea => "Çay",
        DrinkType.Water => "Su",
        DrinkType.Cologne => "Kolonya",
        _ => "",
    };

    public static Color DisplayColor(DrinkType drink) => drink switch
    {
        DrinkType.Tea => new Color(0.55f, 0.27f, 0.07f),
        DrinkType.Water => new Color(0.55f, 0.8f, 1f),
        DrinkType.Cologne => new Color(0.75f, 0.95f, 0.6f),
        _ => Color.white,
    };

    // Liquids slosh out of the cup; cologne comes in a capped bottle.
    public static bool CanSpill(DrinkType drink) => drink == DrinkType.Tea || drink == DrinkType.Water;
}

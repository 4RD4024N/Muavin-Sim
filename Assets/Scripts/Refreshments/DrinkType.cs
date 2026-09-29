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
}

public static class DrinkTypes
{
    public static readonly DrinkType[] Requestable =
        { DrinkType.Tea, DrinkType.Water, DrinkType.Cologne, DrinkType.Cake, DrinkType.Juice, DrinkType.Soda };

    public static string DisplayName(DrinkType drink) => drink switch
    {
        DrinkType.Tea => "Çay",
        DrinkType.Water => "Su",
        DrinkType.Cologne => "Kolonya",
        DrinkType.Cake => "Kek",
        DrinkType.Juice => "Meyve suyu",
        DrinkType.Soda => "Soda",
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
        _ => Color.white,
    };

    // Only tea sloshes out of its open glass; water comes in a sealed bottle, and the rest
    // are bottled or packaged too.
    public static bool CanSpill(DrinkType drink) => drink == DrinkType.Tea;
}

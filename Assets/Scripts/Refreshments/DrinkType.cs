using UnityEngine;

public enum DrinkType : byte
{
    None = 0,
    Tea = 1,
    Water = 2,
}

public static class DrinkTypes
{
    public static string DisplayName(DrinkType drink) => drink switch
    {
        DrinkType.Tea => "Çay",
        DrinkType.Water => "Su",
        _ => "",
    };

    public static Color DisplayColor(DrinkType drink) => drink switch
    {
        DrinkType.Tea => new Color(0.55f, 0.27f, 0.07f),
        DrinkType.Water => new Color(0.55f, 0.8f, 1f),
        _ => Color.white,
    };
}

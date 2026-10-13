using UnityEngine;

// The conductor's uniform: the vest, the tie and the shirt (HumanAppearance), picked on the
// company screen (CompanyMenu), saved with the profile and shown to everyone (PlayerNetInfo).
// The classic one from the start; the others earned - by level, by trips, by a line's high
// opinion of the company, by a perfect trip.
public static class Uniforms
{
    public struct Uniform
    {
        public string name;
        public Color shirt, vest, tie;
        public bool keepModelColors; // the model's own vest and tie (the classic)
    }

    public static readonly Uniform[] All =
    {
        new Uniform { name = "Klasik", shirt = new Color(0.92f, 0.93f, 0.95f), keepModelColors = true },
        new Uniform { name = "Lacivert", shirt = new Color(0.78f, 0.86f, 0.96f), vest = new Color(0.08f, 0.12f, 0.28f), tie = new Color(0.62f, 0.08f, 0.1f) },
        new Uniform { name = "Bordo", shirt = new Color(0.94f, 0.94f, 0.95f), vest = new Color(0.36f, 0.05f, 0.09f), tie = new Color(0.78f, 0.62f, 0.22f) },
        new Uniform { name = "Zümrüt", shirt = new Color(0.95f, 0.93f, 0.86f), vest = new Color(0.04f, 0.3f, 0.2f), tie = new Color(0.08f, 0.08f, 0.09f) },
        new Uniform { name = "Gece mavisi", shirt = new Color(0.94f, 0.95f, 0.97f), vest = new Color(0.1f, 0.14f, 0.22f), tie = new Color(0.72f, 0.74f, 0.78f) },
        new Uniform { name = "Altın muavin", shirt = new Color(0.97f, 0.97f, 0.97f), vest = new Color(0.72f, 0.55f, 0.15f), tie = new Color(0.08f, 0.08f, 0.09f) },
    };

    public static Uniform Get(int index) => All[Mathf.Clamp(index, 0, All.Length - 1)];

    // Whether it's been earned on this machine, and how it's earned.
    public static bool Unlocked(int index, out string how)
    {
        switch (index)
        {
            case 1: how = "Seviye 3"; return CareerProgress.Level >= 3;
            case 2: how = "Seviye 5"; return CareerProgress.Level >= 5;
            case 3: how = "25 sefer"; return CareerProgress.TripsCompleted >= 25;
            case 4: how = "Bir hatta itibar 80"; return LineStanding.BestReputation >= 80f;
            case 5: how = "Bir hatta 5 yıldızlı sefer"; return LineStanding.AnyFiveStars;
            default: how = ""; return true;
        }
    }
}

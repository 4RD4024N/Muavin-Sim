using System.Collections.Generic;
using UnityEngine;

// Dresses the Human model (Assets/Models/people/Human.glb): which of its variant parts show
// (hair or headscarf, cap, glasses, mustache, jacket or skirt, the conductor's vest and tie) and
// the colors of its skin, hair and clothes. Everything follows from one seed, so every peer
// that gets the same seed (a replicated value - see Passenger, PlayerController) dresses the
// person the same way.
public class HumanAppearance : MonoBehaviour
{
    private static readonly string[] AllVariants =
    {
        "Hair_Short", "Hair_Long", "Hair_Bun", "Hair_Bald", "Headscarf", "Cap", "Glasses", "Mustache",
        "Outfit_Jacket", "Outfit_Skirt", "Outfit_MuavinVest", "Outfit_MuavinTie",
    };

    private static readonly Color[] SkinTones =
    {
        new Color(0.96f, 0.80f, 0.69f), new Color(0.89f, 0.72f, 0.58f), new Color(0.80f, 0.60f, 0.45f),
        new Color(0.66f, 0.48f, 0.35f), new Color(0.50f, 0.35f, 0.25f),
    };
    private static readonly Color[] HairColors =
    {
        new Color(0.08f, 0.06f, 0.05f), new Color(0.22f, 0.14f, 0.08f), new Color(0.40f, 0.26f, 0.14f),
        new Color(0.62f, 0.45f, 0.25f), new Color(0.70f, 0.70f, 0.70f),
    };
    private static readonly Color[] ClothColors =
    {
        new Color(0.85f, 0.85f, 0.82f), new Color(0.20f, 0.25f, 0.40f), new Color(0.55f, 0.15f, 0.15f),
        new Color(0.25f, 0.40f, 0.25f), new Color(0.75f, 0.62f, 0.35f), new Color(0.35f, 0.35f, 0.38f),
        new Color(0.60f, 0.45f, 0.60f), new Color(0.15f, 0.15f, 0.17f), new Color(0.35f, 0.55f, 0.75f),
    };
    private static readonly Color[] PantsColors =
    {
        new Color(0.15f, 0.17f, 0.25f), new Color(0.12f, 0.12f, 0.13f), new Color(0.35f, 0.30f, 0.25f),
        new Color(0.25f, 0.33f, 0.45f), new Color(0.45f, 0.42f, 0.38f),
    };

    // Even seeds dress a woman, odd ones a man - so the trip can pick a name to match.
    public static bool IsFeminine(int seed) => (seed & 1) == 0;

    public static int NewSeed(bool feminine) => (Random.Range(1, 1 << 29) << 1) | (feminine ? 0 : 1);

    private readonly Dictionary<string, GameObject> parts = new Dictionary<string, GameObject>();
    private Renderer[] renderers;
    private MaterialPropertyBlock block;

    private void Awake() => Cache();

    private void Cache()
    {
        if (renderers != null)
            return;
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (System.Array.IndexOf(AllVariants, t.name) >= 0)
                parts[t.name] = t.gameObject;
        }
        renderers = GetComponentsInChildren<Renderer>(true);
        block = new MaterialPropertyBlock();
    }

    // A passenger: styled at random from the seed. The conductor (muavin): the uniform - white
    // shirt, dark trousers, vest and tie - with only the face and hair varying.
    public void Apply(int seed, bool conductor)
    {
        Cache();
        var random = new System.Random(seed);
        foreach (GameObject part in parts.Values)
            part.SetActive(false);

        Color skin = SkinTones[random.Next(SkinTones.Length)];
        Color hair = HairColors[random.Next(HairColors.Length)];
        bool feminine = IsFeminine(seed);

        if (conductor)
        {
            Show(random.NextDouble() < 0.8 ? "Hair_Short" : "Hair_Bald");
            if (random.NextDouble() < 0.4)
                Show("Mustache");
            Show("Outfit_MuavinVest");
            Show("Outfit_MuavinTie");
            Paint(skin, hair, new Color(0.92f, 0.93f, 0.95f), new Color(0.12f, 0.13f, 0.18f), Color.black, Color.black);
            return;
        }

        if (feminine)
        {
            double style = random.NextDouble();
            Show(style < 0.35 ? "Headscarf" : style < 0.7 ? "Hair_Long" : "Hair_Bun");
            if (random.NextDouble() < 0.4)
                Show("Outfit_Skirt");
        }
        else
        {
            Show(random.NextDouble() < 0.75 ? "Hair_Short" : "Hair_Bald");
            if (random.NextDouble() < 0.45)
                Show("Mustache");
            if (random.NextDouble() < 0.2)
                Show("Cap");
        }
        if (random.NextDouble() < 0.25)
            Show("Glasses");
        if (random.NextDouble() < 0.4)
            Show("Outfit_Jacket");

        Color shirt = ClothColors[random.Next(ClothColors.Length)];
        Color pants = PantsColors[random.Next(PantsColors.Length)];
        Color jacket = ClothColors[random.Next(ClothColors.Length)];
        Color scarf = ClothColors[random.Next(ClothColors.Length)];
        Paint(skin, hair, shirt, pants, jacket, scarf);
    }

    private void Show(string part)
    {
        if (parts.TryGetValue(part, out GameObject obj))
            obj.SetActive(true);
    }

    // Per-renderer colors by material name, so the shared materials stay untouched.
    private void Paint(Color skin, Color hair, Color shirt, Color pants, Color jacket, Color scarf)
    {
        foreach (Renderer r in renderers)
        {
            Material[] materials = r.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null)
                    continue;
                string name = materials[i].name;
                Color? color = name switch
                {
                    "Human_Skin" => skin,
                    "Human_Hair" => hair,
                    "Human_Shirt" => shirt,
                    "Human_Pants" => pants,
                    "Human_Jacket" => jacket,
                    "Human_Scarf" => scarf,
                    _ => null,
                };
                if (color == null)
                    continue;
                r.GetPropertyBlock(block, i);
                block.SetColor("_BaseColor", color.Value);
                r.SetPropertyBlock(block, i);
            }
        }
    }
}

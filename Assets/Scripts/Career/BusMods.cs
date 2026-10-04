using UnityEngine;

// What's been done to each bus in the fleet (the garage's Modifiye page, ModMenu): engine
// tuning, suspension, rims, headlamps, the cabin's ambient light, window film, the horn - and
// accessories when their models are in (BusModParts). Each choice is bought once per bus and
// can be swapped back and forth for free after; saved with the career (SaveVault). The host's
// bus in service wears its set on every peer (BusLivery's network variable, BusModsVisual).
public static class BusMods
{
    public enum Category { Engine, Suspension, Rims, Headlights, Ambient, Tint, Horn, Visor, BullBar, RoofHorns, MudFlaps, Charm }

    public struct Option
    {
        public string name;
        public int price;
        public string effect; // what it does, one line
    }

    public struct CategoryInfo
    {
        public string name;
        public Option[] options; // [0] is how the bus comes
        public bool accessory;   // needs a model from BusModParts
    }

    public static readonly CategoryInfo[] Categories =
    {
        new CategoryInfo { name = "Motor yazılımı", options = new[]
        {
            new Option { name = "Fabrika", price = 0, effect = "Üreticinin ayarı." },
            new Option { name = "Stage 1", price = 18000, effect = "+%12 güç; biraz daha fazla yakar." },
            new Option { name = "Stage 2", price = 42000, effect = "+%25 güç; yokuşta fark eder, depo daha çabuk biter." },
        } },
        new CategoryInfo { name = "Süspansiyon", options = new[]
        {
            new Option { name = "Konfor", price = 0, effect = "Yumuşak, viraj alırken yatar." },
            new Option { name = "Sportif", price = 15000, effect = "Virajda dik durur; yolcular yolu biraz daha hisseder (-%8 konfor)." },
            new Option { name = "Havalı (körük)", price = 32000, effect = "Bulut gibi: +%15 konfor, virajda biraz daha dik." },
        } },
        new CategoryInfo { name = "Jant", options = new[]
        {
            new Option { name = "Standart", price = 0, effect = "Gri çelik." },
            new Option { name = "Krom", price = 9000, effect = "Ayna gibi parlar." },
            new Option { name = "Mat siyah", price = 7000, effect = "Sert bir duruş." },
            new Option { name = "Beyaz", price = 7000, effect = "Klasik otobüs jantı." },
            new Option { name = "Altın", price = 14000, effect = "Göz alır." },
        } },
        new CategoryInfo { name = "Farlar", options = new[]
        {
            new Option { name = "Halojen", price = 0, effect = "Sıcak sarımsı ışık." },
            new Option { name = "Xenon", price = 11000, effect = "Beyaz, %20 daha parlak." },
            new Option { name = "LED (buz mavisi)", price = 16000, effect = "Mavimsi beyaz, %35 daha parlak." },
        } },
        new CategoryInfo { name = "Tavan ambiyans LED'i", options = new[]
        {
            new Option { name = "Kapalı", price = 0, effect = "Düz tavan lambaları." },
            new Option { name = "Mavi", price = 4000, effect = "Gece kabinde mavi şerit ışık." },
            new Option { name = "Mor", price = 4000, effect = "Gece kabinde mor şerit ışık." },
            new Option { name = "Kırmızı", price = 4000, effect = "Gece kabinde kırmızı şerit ışık." },
            new Option { name = "Yeşil", price = 4000, effect = "Gece kabinde yeşil şerit ışık." },
            new Option { name = "Kehribar", price = 4000, effect = "Gece kabinde sıcak turuncu şerit ışık." },
        } },
        new CategoryInfo { name = "Cam filmi", options = new[]
        {
            new Option { name = "Yok", price = 0, effect = "Şeffaf camlar." },
            new Option { name = "Açık", price = 5000, effect = "Hafif füme." },
            new Option { name = "Koyu", price = 8000, effect = "Koyu füme yolcu camları." },
        } },
        new CategoryInfo { name = "Korna", options = new[]
        {
            new Option { name = "Standart", price = 0, effect = "İki tonlu klasik korna." },
            new Option { name = "Havalı korna", price = 6000, effect = "Kalın, üç tonlu tır kornası." },
            new Option { name = "Melodili", price = 9000, effect = "Basılı tutunca melodi çalar." },
        } },
        new CategoryInfo { name = "Güneşlik (siperlik)", accessory = true, options = new[]
        {
            new Option { name = "Yok", price = 0, effect = "" },
            new Option { name = "Takılı", price = 12000, effect = "Ön camın üstünde boydan boya siperlik." },
        } },
        new CategoryInfo { name = "Ön koruma demiri", accessory = true, options = new[]
        {
            new Option { name = "Yok", price = 0, effect = "" },
            new Option { name = "Krom", price = 14000, effect = "Ön tamponun önünde krom koruma." },
        } },
        new CategoryInfo { name = "Tavan kornaları", accessory = true, options = new[]
        {
            new Option { name = "Yok", price = 0, effect = "" },
            new Option { name = "Çift trompet", price = 8000, effect = "Tavanda krom trompet kornalar (havalı korna ile çalar)." },
        } },
        new CategoryInfo { name = "Çamurluk lastikleri", accessory = true, options = new[]
        {
            new Option { name = "Yok", price = 0, effect = "" },
            new Option { name = "Logolu", price = 3000, effect = "Arka tekerlek arkalarında, şirket adıyla." },
        } },
        new CategoryInfo { name = "Kabin süsü", accessory = true, options = new[]
        {
            new Option { name = "Yok", price = 0, effect = "" },
            new Option { name = "Nazar boncuğu", price = 500, effect = "Ön camda sallanan nazarlık." },
            new Option { name = "Tespih", price = 700, effect = "Dikiz aynasında sallanan tespih." },
        } },
    };

    public static int CategoryCount => Categories.Length;

    // --- A bus's set: one choice per category, packed 4 bits each (into the network variable) ---

    public struct Set
    {
        public ulong packed;

        public int this[Category category]
        {
            get => (int)((packed >> ((int)category * 4)) & 0xF);
            set
            {
                int shift = (int)category * 4;
                packed = (packed & ~(0xFUL << shift)) | ((ulong)(value & 0xF) << shift);
            }
        }

        public float PowerFactor => this[Category.Engine] switch { 1 => 1.12f, 2 => 1.25f, _ => 1f };
        public float FuelFactor => this[Category.Engine] switch { 1 => 1.04f, 2 => 1.1f, _ => 1f };
        public float ComfortFactor => this[Category.Suspension] switch { 1 => 0.92f, 2 => 1.15f, _ => 1f };
        public float RollStiffness => this[Category.Suspension] switch { 1 => 1.9f, 2 => 1.3f, _ => 1f };
        public float HeadlightBoost => this[Category.Headlights] switch { 1 => 1.2f, 2 => 1.35f, _ => 1f };

        public Color HeadlightColor => this[Category.Headlights] switch
        {
            1 => new Color(0.95f, 0.97f, 1f),
            2 => new Color(0.82f, 0.9f, 1f),
            _ => new Color(1f, 0.9f, 0.74f),
        };

        public Color? AmbientColor => this[Category.Ambient] switch
        {
            1 => new Color(0.15f, 0.35f, 1f),
            2 => new Color(0.6f, 0.15f, 1f),
            3 => new Color(1f, 0.1f, 0.08f),
            4 => new Color(0.1f, 1f, 0.3f),
            5 => new Color(1f, 0.45f, 0.08f),
            _ => (Color?)null,
        };

        public Color? RimColor => this[Category.Rims] switch
        {
            1 => new Color(0.95f, 0.95f, 0.97f),
            2 => new Color(0.05f, 0.05f, 0.055f),
            3 => new Color(0.92f, 0.92f, 0.9f),
            4 => new Color(0.85f, 0.65f, 0.2f),
            _ => (Color?)null,
        };

        public float RimMetal => this[Category.Rims] switch { 1 => 1f, 4 => 1f, 2 => 0.4f, _ => 0.6f };
        public float RimSmooth => this[Category.Rims] switch { 1 => 0.95f, 4 => 0.85f, 2 => 0.25f, _ => 0.6f };
        public float WindowTint => this[Category.Tint] switch { 1 => 0.6f, 2 => 0.3f, _ => 1f };
    }

    // --- Saved per bus ---

    private static string InstalledKey(string busId) => $"Mods.{busId}";
    private static string OwnedKey(string busId) => $"Mods.{busId}.Owned";

    public static Set For(int busIndex) => For(BusCatalog.Get(busIndex).id);

    public static Set For(string busId)
    {
        string text = PlayerPrefs.GetString(InstalledKey(busId), "0");
        return new Set { packed = ulong.TryParse(text, out ulong value) ? value : 0UL };
    }

    // Every option bought for this bus: one bit per category and option (16 per category).
    private static ulong OwnedBits(string busId, int half) =>
        ulong.TryParse(PlayerPrefs.GetString(OwnedKey(busId) + half, "0"), out ulong value) ? value : 0UL;

    public static bool Owns(string busId, Category category, int option)
    {
        if (option == 0)
            return true;
        int bit = (int)category * 16 + option;
        return (OwnedBits(busId, bit / 64) & (1UL << (bit % 64))) != 0;
    }

    private static void MarkOwned(string busId, Category category, int option)
    {
        int bit = (int)category * 16 + option;
        int half = bit / 64;
        ulong bits = OwnedBits(busId, half) | (1UL << (bit % 64));
        PlayerPrefs.SetString(OwnedKey(busId) + half, bits.ToString());
    }

    public static event System.Action Changed;

    // Fit 'option' of 'category' to the bus: buying it first if it's new to this bus. False when
    // there isn't the money (why says so).
    public static bool Install(int busIndex, Category category, int option, out string why)
    {
        why = null;
        string busId = BusCatalog.Get(busIndex).id;
        CategoryInfo info = Categories[(int)category];
        option = Mathf.Clamp(option, 0, info.options.Length - 1);
        if (!Owns(busId, category, option))
        {
            int price = info.options[option].price;
            if (CareerProgress.Money < price)
            {
                why = $"Kasada {price - CareerProgress.Money:N0} TL eksik.";
                return false;
            }
            CareerProgress.Spend(price);
            MarkOwned(busId, category, option);
        }
        Set set = For(busId);
        set[category] = option;
        PlayerPrefs.SetString(InstalledKey(busId), set.packed.ToString());
        SaveVault.Commit();
        Changed?.Invoke();
        return true;
    }
}

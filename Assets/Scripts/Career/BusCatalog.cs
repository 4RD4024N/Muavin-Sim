using UnityEngine;

// Every bus the career can own, from the worn-out midibus it starts with to the flagship. Each
// step up changes the game, not just the numbers: more power and speed, more seats and luggage
// room, a calmer ride (passengers' patience lasts longer, and on the best ones their mood even
// rises on the way), fewer breakdowns, a bigger and thriftier tank, dearer tickets and bigger
// tips - and its own engine, exhaust and horn. The stats are what the game runs on (Vehicle,
// TripManager, BusFuel, BusEngine, Passenger, BaggageCompartment, VehicleEngineAudio,
// BusSignals); the model is the bus's own (Assets/Models/busses/<model>.glb - derived from
// Bus_Big by muavin-sim-assets/busses/derive/derive_bus.py, so the same part names, markers
// and quality).
// Order matters: index = the id saved in the career and synced to every peer.
public static class BusCatalog
{
    // How the bus sounds (VehicleEngineAudio, BusSignals), against Bus_Big's V8 at 1.
    [System.Serializable]
    public struct Voice
    {
        public float pitch;      // a smaller, faster-revving engine sounds higher
        public float clatter;    // diesel knock - old engines rattle
        public float growl;      // low burble - big engines rumble
        public float exhaust;    // exhaust boom
        public float turbo;      // turbo whistle
        public float loudness;   // overall
        public float brightness; // the engine's high cut: tinny above 1, muffled below
        public float horn;       // horn pitch
    }

    [System.Serializable]
    public struct Spec
    {
        public string id;          // saved in the career
        public string name;
        public string blurb;
        public string perk;        // what's special about it, one line
        public string model;       // Assets/Models/busses/<model>.glb
        public int seats;          // passenger seats (the model's)
        public float horsepower;
        public float topKmh;
        public float tankLiters;   // the battery in kWh on an electric one
        public float fuelUse;      // consumption, 1 = Bus_Big's (an electric one's: 1 = the standard battery bus's)
        public bool electric;      // battery-electric: charged at a stop's charger, not the diesel pump (BusFuel)
        public float comfort;      // 1 = Bus_Big's: harsh rides, waits and thirst wear patience down this many times slower
        public float moodPerMinute; // satisfaction gained every minute of a calm ride
        public float reliability;  // 1 = Bus_Big's: faults come this many times less often
        public float fareFactor;   // ticket price on top of the line's fare
        public float tipFactor;    // tips (happy passengers, drinks)
        public int bays;           // luggage bays (the model's)
        public int price;          // TL
        public int unlockLevel;
        public Color paint;        // its paint while it borrows another bus's body
        public Voice voice;

        // Pull relative to Bus_Big's drivetrain (tuned for 430 hp).
        public float PowerFactor => horsepower / 430f;
        public string EnergyUnit => electric ? "kWh" : "L";
        // Rough, for the dealer: km on a full tank or battery at a steady 90, and TL per 100 km.
        public float RangeKm => tankLiters / ((electric ? ElectricPer100 : DieselPer100) * Mathf.Max(0.1f, fuelUse)) * 100f;
        public float CostPer100 => (electric ? ElectricPer100 * ChargePrice : DieselPer100 * DieselPrice) * Mathf.Max(0.1f, fuelUse);
    }

    // What BusFuel comes to at a steady 90 with fuelUse 1, and the pump/charger prices (BusFuel).
    public const float DieselPer100 = 28f;
    public const float ElectricPer100 = 116f;
    public const float DieselPrice = 12f;
    public const float ChargePrice = 1.5f;

    public static readonly Spec[] All =
    {
        new Spec { id = "midi_old", name = "Emektar Midibüs", model = "Bus_MidiOld",
            blurb = "Yıllarını yollarda geçirmiş, 10 metrelik, hantal bir midibüs. Her kasiste bir yeri tıkırdar.",
            perk = "Ucuz ama çok yakar, sık bozulur; yolcular çabuk sıkılır.",
            seats = 19, horsepower = 165f, topKmh = 85f, tankLiters = 140f, fuelUse = 1.35f, comfort = 0.6f, moodPerMinute = 0f,
            reliability = 0.35f, fareFactor = 1f, tipFactor = 0.6f, bays = 2, price = 0, unlockLevel = 1,
            paint = new Color(0.78f, 0.74f, 0.62f),
            voice = new Voice { pitch = 1.25f, clatter = 2.3f, growl = 0.45f, exhaust = 0.75f, turbo = 0.25f, loudness = 1.1f, brightness = 1.35f, horn = 1.35f } },
        new Spec { id = "midi", name = "Midibüs", model = "Bus_Midi",
            blurb = "10 metre, temiz bir midibüs. Kısa hatlar için ekonomik ve güvenilir.",
            perk = "Az yakar, kısa hatlarda kârlı.",
            seats = 22, horsepower = 230f, topKmh = 95f, tankLiters = 200f, fuelUse = 0.9f, comfort = 0.75f, moodPerMinute = 0f,
            reliability = 0.8f, fareFactor = 1f, tipFactor = 0.8f, bays = 2, price = 15000, unlockLevel = 2,
            paint = new Color(0.85f, 0.85f, 0.88f),
            voice = new Voice { pitch = 1.15f, clatter = 1.3f, growl = 0.6f, exhaust = 0.8f, turbo = 0.55f, loudness = 0.9f, brightness = 1.15f, horn = 1.2f } },
        new Spec { id = "coach_old", name = "Klasik Şehirlerarası", model = "Bus_CoachOld",
            blurb = "90'ların efsane 12 metresi. Geniş ama eski; motoru yorgun.",
            perk = "Bol koltuk ve bagaj, ama gürültülü ve arızalı.",
            seats = 25, horsepower = 290f, topKmh = 98f, tankLiters = 280f, fuelUse = 1.25f, comfort = 0.8f, moodPerMinute = 0f,
            reliability = 0.5f, fareFactor = 1f, tipFactor = 0.9f, bays = 3, price = 40000, unlockLevel = 4,
            paint = new Color(0.6f, 0.12f, 0.1f),
            voice = new Voice { pitch = 0.95f, clatter = 1.8f, growl = 1.25f, exhaust = 1.35f, turbo = 0.35f, loudness = 1.2f, brightness = 1.05f, horn = 1f } },
        new Spec { id = "coach", name = "Şehirlerarası", model = "Bus_Coach",
            blurb = "Bugünün standart 12 metre otobüsü. Dengeli, güçlü, rahat.",
            perk = "Her işi görür: dengeli, güvenilir, yolcu biraz keyiflenir.",
            seats = 28, horsepower = 360f, topKmh = 105f, tankLiters = 350f, fuelUse = 1f, comfort = 1f, moodPerMinute = 0.5f,
            reliability = 1f, fareFactor = 1f, tipFactor = 1f, bays = 3, price = 80000, unlockLevel = 6,
            paint = new Color(0.15f, 0.3f, 0.6f),
            voice = new Voice { pitch = 1f, clatter = 1f, growl = 1f, exhaust = 1f, turbo = 0.8f, loudness = 1f, brightness = 1f, horn = 1f } },
        new Spec { id = "lux3", name = "Lüks 3 Dingil", model = "Bus_Big",
            blurb = "13 metre, arka ek dingilli, 2+1 lüks koltuklu otobüs. Uzun yolun konforlu yüzü.",
            perk = "Lüks bilet: yolcular %15 fazla öder, yolculukta keyfi artar.",
            seats = 32, horsepower = 430f, topKmh = 110f, tankLiters = 420f, fuelUse = 0.95f, comfort = 1.3f, moodPerMinute = 1.5f,
            reliability = 1.4f, fareFactor = 1.15f, tipFactor = 1.3f, bays = 3, price = 140000, unlockLevel = 8,
            paint = new Color(0.55f, 0.56f, 0.6f),
            voice = new Voice { pitch = 0.95f, clatter = 0.75f, growl = 1.1f, exhaust = 1f, turbo = 0.7f, loudness = 0.9f, brightness = 0.92f, horn = 0.92f } },
        new Spec { id = "superlux", name = "Süper Lüks", model = "Bus_SuperLux",
            blurb = "15 metre, koltuk ekranlı, geniş dizli yeni nesil. Yolcunun gözdesi.",
            perk = "Koltuk ekranları: sabır neredeyse bitmez, bilet %35, bahşiş %80 fazla.",
            seats = 35, horsepower = 520f, topKmh = 118f, tankLiters = 520f, fuelUse = 0.8f, comfort = 1.7f, moodPerMinute = 3f,
            reliability = 2f, fareFactor = 1.35f, tipFactor = 1.8f, bays = 4, price = 260000, unlockLevel = 11,
            paint = new Color(0.08f, 0.08f, 0.1f),
            voice = new Voice { pitch = 0.9f, clatter = 0.45f, growl = 1.15f, exhaust = 0.85f, turbo = 0.6f, loudness = 0.75f, brightness = 0.82f, horn = 0.85f } },
        new Spec { id = "flagship", name = "Amiral Gemisi", model = "Bus_Flagship",
            blurb = "16,6 metre, üç dingil, filonun en büyüğü ve en güçlüsü. Kırıkkale hattının kralı.",
            perk = "Filonun kralı: 640 hp, neredeyse hiç bozulmaz, bilet %60, bahşiş 2,5 kat.",
            seats = 41, horsepower = 640f, topKmh = 125f, tankLiters = 650f, fuelUse = 0.7f, comfort = 2.2f, moodPerMinute = 5f,
            reliability = 3f, fareFactor = 1.6f, tipFactor = 2.5f, bays = 5, price = 450000, unlockLevel = 14,
            paint = new Color(0.95f, 0.95f, 0.97f),
            voice = new Voice { pitch = 0.8f, clatter = 0.35f, growl = 1.6f, exhaust = 1.3f, turbo = 0.75f, loudness = 1f, brightness = 0.78f, horn = 0.72f } },
        // Battery-electric: half the running cost of diesel, but ~270 km on a charge and a slow
        // charger (BusFuel) - top up while boarding, and on the long lines at the rest stop.
        new Spec { id = "electric", name = "Elektrikli Şehirlerarası", model = "Bus_Electric",
            blurb = "12,9 metre, tamamen elektrikli, sessiz bir otobüs. Egzoz yok, titreşim yok; frende enerjisini geri kazanır.",
            perk = "Şarj yakıtın yarı fiyatına; ama ~270 km menzil ve şarj uzun sürer.",
            seats = 28, horsepower = 400f, topKmh = 100f, tankLiters = 320f, fuelUse = 1f, electric = true, comfort = 1.2f, moodPerMinute = 1f,
            reliability = 1.6f, fareFactor = 1.05f, tipFactor = 1.1f, bays = 3, price = 110000, unlockLevel = 7,
            paint = new Color(0.92f, 0.95f, 0.93f),
            // An electric motor: no knock, rumble or exhaust boom - a faint, high whine.
            voice = new Voice { pitch = 1.7f, clatter = 0f, growl = 0.05f, exhaust = 0f, turbo = 0.9f, loudness = 0.3f, brightness = 1.4f, horn = 1.05f } },
        // The 80s classic: ribbed sides, a ladder on the back, a wooden dash. Cheap and tired, but
        // passengers love the nostalgia - their mood rises a little, and they tip.
        new Spec { id = "retro80", name = "Retro 80'ler", model = "Bus_Retro80",
            blurb = "80'lerin efsane şehirlerarası otobüsü: nervürlü yanlar, arka merdiven, ahşap gösterge paneli.",
            perk = "Nostalji: yolcu keyiflenir ve bahşişi bol; ama eski motor çok yakar, sık bozulur.",
            seats = 28, horsepower = 270f, topKmh = 95f, tankLiters = 300f, fuelUse = 1.3f, comfort = 0.85f, moodPerMinute = 0.8f,
            reliability = 0.45f, fareFactor = 1f, tipFactor = 1.25f, bays = 3, price = 32000, unlockLevel = 3,
            paint = new Color(0.85f, 0.82f, 0.74f),
            voice = new Voice { pitch = 0.92f, clatter = 2.1f, growl = 1.35f, exhaust = 1.45f, turbo = 0.2f, loudness = 1.25f, brightness = 1.1f, horn = 1.1f } },
    };

    // The dealer's list, cheapest first (All's order is the saved id, so new buses go at its end).
    public static int[] DisplayOrder
    {
        get
        {
            int[] order = new int[All.Length];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;
            System.Array.Sort(order, (a, b) => All[a].price != All[b].price ? All[a].price.CompareTo(All[b].price) : a.CompareTo(b));
            return order;
        }
    }

    public static Spec Get(int index) => All[Mathf.Clamp(index, 0, All.Length - 1)];

    public static int IndexOf(string id)
    {
        for (int i = 0; i < All.Length; i++)
        {
            if (All[i].id == id)
                return i;
        }
        return -1;
    }
}

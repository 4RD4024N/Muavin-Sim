using UnityEngine;

// Every bus the career can own, from the worn-out midibus it starts with to the flagship -
// each a step up in power, top speed, seats, comfort, reliability, tank and luggage room
// (and price, and the level it's sold from). The stats are what the game runs on (Vehicle,
// TripManager, BusFuel, BusEngine, Passenger, BaggageCompartment); the model is the bus's own
// (Assets/Models/busses/<model>.glb - derived from Bus_Big by muavin-sim-assets/busses/derive/derive_bus.py,
// so the same part names, markers and quality) - until one
// is made, a bus drives on the Bus_Big body in its own paint.
// Order matters: index = the id saved in the career and synced to every peer.
public static class BusCatalog
{
    [System.Serializable]
    public struct Spec
    {
        public string id;          // saved in the career
        public string name;
        public string blurb;
        public string model;       // Assets/Models/busses/<model>.glb; Bus_Big stands in until it exists
        public int seats;          // passenger seats (capped by the body's)
        public float horsepower;
        public float topKmh;
        public float tankLiters;
        public float comfort;      // 1 = Bus_Big's; harsh rides and waits upset passengers less above it
        public float reliability;  // 1 = Bus_Big's; faults come this many times less often
        public int bays;           // luggage bays usable (Bus_Big has 3 a side)
        public int price;          // TL
        public int unlockLevel;
        public Color paint;        // its paint while it borrows the Bus_Big body

        // Pull relative to Bus_Big (its drivetrain is tuned for 430 hp).
        public float PowerFactor => horsepower / 430f;
    }

    public static readonly Spec[] All =
    {
        new Spec { id = "midi_old", name = "Emektar Midibüs", model = "Bus_MidiOld",
            blurb = "Yıllarını yollarda geçirmiş, 10 metrelik, hantal bir midibüs. Her kasiste bir yeri tıkırdar.",
            seats = 19, horsepower = 165f, topKmh = 88f, tankLiters = 150f, comfort = 0.7f, reliability = 0.4f, bays = 2,
            price = 0, unlockLevel = 1, paint = new Color(0.78f, 0.74f, 0.62f) },
        new Spec { id = "midi", name = "Midibüs", model = "Bus_Midi",
            blurb = "10 metre, temiz bir midibüs. Kısa hatlar için ekonomik ve güvenilir.",
            seats = 22, horsepower = 240f, topKmh = 98f, tankLiters = 200f, comfort = 0.8f, reliability = 0.65f, bays = 2,
            price = 15000, unlockLevel = 2, paint = new Color(0.85f, 0.85f, 0.88f) },
        new Spec { id = "coach_old", name = "Klasik Şehirlerarası", model = "Bus_CoachOld",
            blurb = "90'ların efsane 12 metresi. Geniş ama eski; motoru yorgun.",
            seats = 25, horsepower = 300f, topKmh = 100f, tankLiters = 300f, comfort = 0.85f, reliability = 0.6f, bays = 3,
            price = 40000, unlockLevel = 4, paint = new Color(0.6f, 0.12f, 0.1f) },
        new Spec { id = "coach", name = "Şehirlerarası", model = "Bus_Coach",
            blurb = "Bugünün standart 12 metre otobüsü. Dengeli, güçlü, rahat.",
            seats = 28, horsepower = 370f, topKmh = 105f, tankLiters = 350f, comfort = 0.95f, reliability = 0.85f, bays = 3,
            price = 80000, unlockLevel = 6, paint = new Color(0.15f, 0.3f, 0.6f) },
        new Spec { id = "lux3", name = "Lüks 3 Dingil", model = "Bus_Big",
            blurb = "13 metre, arka ek dingilli, 2+1 lüks koltuklu otobüs. Uzun yolun konforlu yüzü.",
            seats = 32, horsepower = 430f, topKmh = 112f, tankLiters = 400f, comfort = 1.1f, reliability = 1f, bays = 3,
            price = 140000, unlockLevel = 8, paint = new Color(0.55f, 0.56f, 0.6f) },
        new Spec { id = "superlux", name = "Süper Lüks", model = "Bus_SuperLux",
            blurb = "15 metre, koltuk ekranlı, geniş dizli yeni nesil. Yolcunun gözdesi.",
            seats = 35, horsepower = 480f, topKmh = 115f, tankLiters = 450f, comfort = 1.2f, reliability = 1.3f, bays = 4,
            price = 220000, unlockLevel = 10, paint = new Color(0.08f, 0.08f, 0.1f) },
        new Spec { id = "flagship", name = "Amiral Gemisi", model = "Bus_Flagship",
            blurb = "16,6 metre, üç dingil, filonun en büyüğü ve en güçlüsü. Kırıkkale hattının kralı.",
            seats = 41, horsepower = 540f, topKmh = 118f, tankLiters = 500f, comfort = 1.3f, reliability = 1.5f, bays = 5,
            price = 340000, unlockLevel = 12, paint = new Color(0.95f, 0.95f, 0.97f) },
    };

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

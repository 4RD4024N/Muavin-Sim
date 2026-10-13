using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// The company beyond the bus you're on (saved with the career, SaveVault):
//
// Wear - every bus's condition (1 new, 0 worn out) and kilometres. It wears with the road, a
// rugged bus slower (BusCatalog.reliability), and a worn one breaks down more often
// (BusEngine), rides harder (Passenger) and sells for less (Fleet). Serviced at the garage
// (CompanyMenu) for a share of its price.
//
// Lines - the other buses in the fleet can be put on an open line with a hired crew of their own
// (a rookie, an experienced or a master pair - dearer, but they check every ticket, keep the bus
// and the line's opinion up). They run on their own while you play: a trip takes as long on the
// clock as it would driven (the line's length at a coach's average speed, plus the boarding), and
// each finished one brings in its fares (the line's demand at its reputation, LineStanding), less
// the crew's wages and the fuel, wears the bus and nudges the line's reputation by the crew's
// standard. Settled at the end of every trip you make (TripHud, on the host: it's the host's
// company), shown in the report and the company screen (CompanyMenu).
public static class Company
{
    private const string FleetKey = "Company.Fleet";
    private const string AssignKey = "Company.Assign";

    public enum Crew { None, Rookie, Veteran, Master }

    public struct CrewInfo
    {
        public string name;
        public int hireFee;      // once, hiring them
        public int baseWage;     // a trip
        public float wagePerKm;
        public float efficiency; // share of the fares they collect
        public float wear;       // how hard they are on the bus
        public float stars;      // what the passengers make of them (moves the line's reputation)
    }

    public static readonly CrewInfo[] Crews =
    {
        default,
        new CrewInfo { name = "Çaylak ekip", hireFee = 2000, baseWage = 400, wagePerKm = 6f, efficiency = 0.82f, wear = 1.25f, stars = 2.6f },
        new CrewInfo { name = "Tecrübeli ekip", hireFee = 6000, baseWage = 800, wagePerKm = 11f, efficiency = 0.92f, wear = 1f, stars = 3.5f },
        new CrewInfo { name = "Usta ekip", hireFee = 15000, baseWage = 1400, wagePerKm = 17f, efficiency = 0.98f, wear = 0.8f, stars = 4.3f },
    };

    public const float ServiceBelow = 0.15f;      // below this a bus doesn't go out until serviced
    private const float AverageKmh = 75f;         // a trip's pace on the clock, stops and all
    private const float BoardingMinutes = 8f;
    private const float MaxCatchUpHours = 2f;     // at most this much running settled at once (no idling for millions)

    public static event System.Action Changed;

    private struct BusState
    {
        public float condition;
        public float km;
    }

    private struct Assignment
    {
        public string line;
        public Crew crew;
        public float progress; // into the trip on the way now (0..1), not saved
    }

    private static Dictionary<string, BusState> buses;
    private static Dictionary<string, Assignment> assignments;
    private static float lastSettled;
    private static bool clockStarted;

    // --- Wear ---

    public static float Condition(string busId)
    {
        Load();
        return busId != null && buses.TryGetValue(busId, out BusState b) ? b.condition : 1f;
    }

    public static float Kilometres(string busId)
    {
        Load();
        return busId != null && buses.TryGetValue(busId, out BusState b) ? b.km : 0f;
    }

    // How far a bus goes from new to worn out: 3500 km for an average one.
    private static float LifetimeKm(BusCatalog.Spec spec) => 3500f * Mathf.Sqrt(Mathf.Max(0.1f, spec.reliability));

    public static void Wear(string busId, float km, float factor = 1f)
    {
        int index = BusCatalog.IndexOf(busId);
        if (index < 0 || km <= 0f)
            return;
        Load();
        BusState b = buses.TryGetValue(busId, out BusState existing) ? existing : new BusState { condition = 1f };
        b.condition = Mathf.Clamp01(b.condition - km / LifetimeKm(BusCatalog.Get(index)) * factor);
        b.km += km;
        buses[busId] = b;
        Save();
    }

    // A worn bus breaks down more (BusEngine): up to 3x when worn out.
    public static float FaultFactor(string busId)
    {
        float worn = 1f - Condition(busId);
        return Mathf.Lerp(1f, 3f, worn * worn);
    }

    // ... rides harder (Passenger's comfort): 80% of its comfort worn out.
    public static float ComfortFactor(string busId) => Mathf.Lerp(0.8f, 1f, Condition(busId));

    // ... and sells for less (Fleet.ResaleValue).
    public static float ResaleFactor(string busId) => Mathf.Lerp(0.55f, 1f, Condition(busId));

    public static string ConditionWord(float c) =>
        c >= 0.85f ? "Yeni gibi" : c >= 0.6f ? "İyi" : c >= 0.35f ? "Yıpranmış" : c >= ServiceBelow ? "Bakım şart" : "Yolda kalır";

    // A service: back to new, for 12% of its price at worst (the starting bus priced as 20 000).
    public static int ServiceCost(int index)
    {
        BusCatalog.Spec spec = BusCatalog.Get(index);
        float worn = 1f - Condition(spec.id);
        return worn < 0.01f ? 0 : Mathf.Max(100, Mathf.RoundToInt(worn * Mathf.Max(spec.price, 20000) * 0.12f / 10f) * 10);
    }

    public static bool Service(int index, out string why)
    {
        int cost = ServiceCost(index);
        why = cost <= 0 ? "Bu otobüs zaten bakımlı." : CareerProgress.Money < cost ? $"Kasada {cost - CareerProgress.Money} TL eksik." : null;
        if (why != null)
            return false;
        CareerProgress.Spend(cost);
        string id = BusCatalog.Get(index).id;
        Load();
        BusState b = buses.TryGetValue(id, out BusState existing) ? existing : new BusState();
        b.condition = 1f;
        buses[id] = b;
        Save();
        return true;
    }

    // --- Lines ---

    // How many buses can run lines of their own: one, and one more every two levels.
    public static int MaxAssigned => Mathf.Max(1, CareerProgress.Level / 2);

    public static int AssignedCount
    {
        get
        {
            Load();
            return assignments.Count;
        }
    }

    public static bool IsAssigned(string busId, out string line, out Crew crew)
    {
        Load();
        line = null;
        crew = Crew.None;
        if (busId == null || !assignments.TryGetValue(busId, out Assignment a))
            return false;
        line = a.line;
        crew = a.crew;
        return true;
    }

    public static float Progress(string busId)
    {
        Load();
        return busId != null && assignments.TryGetValue(busId, out Assignment a) ? a.progress : 0f;
    }

    public static bool CanAssign(int index, TripManager.Line line, Crew crew, out string why)
    {
        BusCatalog.Spec spec = BusCatalog.Get(index);
        bool already = IsAssigned(spec.id, out string current, out Crew currentCrew);
        int fee = already && currentCrew == crew ? 0 : Crews[(int)crew].hireFee;
        why = !Fleet.Owns(index) ? "Bu otobüs senin değil."
            : index == Fleet.Active ? "Seferdeki otobüsü sen kullanıyorsun - önce başka birini seferde kullan."
            : crew == Crew.None ? "Bir ekip seç."
            : !TripManager.LineUnlocked(line) ? $"{line.destination} hattı Seviye {line.unlockLevel}'de açılır."
            : !already && AssignedCount >= MaxAssigned ? $"Şu an en fazla {MaxAssigned} otobüs hatta çalışabilir (seviye atladıkça artar)."
            : CareerProgress.Money < fee ? $"Ekibi işe almak için kasada {fee - CareerProgress.Money} TL eksik."
            : null;
        return why == null;
    }

    // The bus onto 'line' with 'crew' (hired now, unless it's the same crew already on it).
    public static bool Assign(int index, TripManager.Line line, Crew crew, out string why)
    {
        if (!CanAssign(index, line, crew, out why))
            return false;
        string id = BusCatalog.Get(index).id;
        bool already = IsAssigned(id, out _, out Crew currentCrew);
        if (!already || currentCrew != crew)
            CareerProgress.Spend(Crews[(int)crew].hireFee);
        if (!already)
            Settle(); // what the others have run so far, before the clock starts for this one
        assignments[id] = new Assignment { line = line.destination, crew = crew, progress = already ? assignments[id].progress : 0f };
        Save();
        return true;
    }

    public static void Unassign(string busId)
    {
        Load();
        if (busId != null && assignments.Remove(busId))
            Save();
    }

    // One trip's money for a bus on a line, as expected (no luck either way).
    public struct TripMoney
    {
        public int riders, fares, wages, fuel;
        public int Net => fares - wages - fuel;
    }

    public static TripMoney Expected(BusCatalog.Spec spec, TripManager.Line line, Crew crew)
    {
        float demand = (line.demandBase + line.demandPerLevel * (CareerProgress.Level - 1)) * LineStanding.DemandFactor(line.destination);
        return Money(spec, line, crew, Mathf.Min(spec.seats, Mathf.RoundToInt(demand)));
    }

    private static TripMoney Money(BusCatalog.Spec spec, TripManager.Line line, Crew crew, int riders)
    {
        CrewInfo info = Crews[(int)crew];
        float km = line.length / 1000f;
        float fare = line.fare * spec.fareFactor * LineStanding.FareFactor(line.destination);
        return new TripMoney
        {
            riders = riders,
            fares = Mathf.RoundToInt(riders * fare * info.efficiency / 10f) * 10,
            wages = Mathf.RoundToInt(info.baseWage + info.wagePerKm * km),
            fuel = Mathf.RoundToInt(spec.CostPer100 * km / 100f),
        };
    }

    // How long one trip on a line takes on the clock (seconds).
    public static float TripSeconds(TripManager.Line line) => (line.length / 1000f / AverageKmh * 60f + BoardingMinutes) * 60f;

    // --- Settling up ---

    public struct LineRun
    {
        public string bus, line, note;
        public int trips, net;
    }

    public struct Round
    {
        public List<LineRun> runs;
        public int total;
    }

    // Everything the buses on lines have finished since the last time: paid in, worn, the lines'
    // reputation nudged. On the host only (TripHud, the company screen).
    public static Round Settle()
    {
        Load();
        var round = new Round { runs = new List<LineRun>() };
        float now = Time.realtimeSinceStartup;
        float elapsed = clockStarted ? Mathf.Clamp(now - lastSettled, 0f, MaxCatchUpHours * 3600f) : 0f;
        clockStarted = true;
        lastSettled = now;
        TripManager trip = TripManager.Instance;
        if (trip == null || assignments.Count == 0 || elapsed <= 0f)
            return round;

        var ids = new List<string>(assignments.Keys);
        foreach (string id in ids)
        {
            Assignment a = assignments[id];
            int index = BusCatalog.IndexOf(id);
            int lineIndex = LineIndex(trip, a.line);
            if (index < 0 || !Fleet.Owns(index) || lineIndex < 0)
            {
                assignments.Remove(id); // sold, or a line that's gone
                continue;
            }
            BusCatalog.Spec spec = BusCatalog.Get(index);
            TripManager.Line line = trip.Lines[lineIndex];
            var run = new LineRun { bus = spec.name, line = line.destination };
            if (index == Fleet.Active)
            {
                run.note = "seferde (sen kullanıyorsun)";
                round.runs.Add(run);
                continue;
            }
            if (Condition(id) < ServiceBelow)
            {
                run.note = "bakım gerekli, garajda bekliyor";
                round.runs.Add(run);
                continue;
            }

            a.progress += elapsed / TripSeconds(line);
            CrewInfo crew = Crews[(int)a.crew];
            while (a.progress >= 1f && Condition(id) >= ServiceBelow)
            {
                a.progress -= 1f;
                run.trips++;
                float demand = (line.demandBase + line.demandPerLevel * (CareerProgress.Level - 1)) * LineStanding.DemandFactor(line.destination);
                int riders = Mathf.Min(spec.seats, Mathf.Max(1, Mathf.RoundToInt(demand * Random.Range(0.8f, 1.1f))));
                TripMoney money = Money(spec, line, a.crew, riders);
                int net = money.Net;
                // A worn bus breaks down on the way more often: half the trip's fares lost and a repair.
                float worn = 1f - Condition(id);
                float breakdown = (0.03f + 0.4f * worn * worn) / Mathf.Sqrt(Mathf.Max(0.1f, spec.reliability));
                if (Random.value < breakdown)
                {
                    net -= money.fares / 2 + 600;
                    run.note = "yolda arıza yaptı";
                }
                run.net += net;
                Wear(id, line.length / 1000f, crew.wear);
                LineStanding.Nudge(line.destination, (crew.stars - 3f) * 1f);
            }
            if (Condition(id) < ServiceBelow && run.note == null)
                run.note = "yıprandı, bakım gerekli";
            assignments[id] = a;
            if (run.trips > 0 || run.note != null)
                round.runs.Add(run);
            round.total += run.net;
        }
        if (round.total != 0)
            CareerProgress.Spend(-round.total);
        Save();
        return round;
    }

    private static int LineIndex(TripManager trip, string destination)
    {
        for (int i = 0; i < trip.Lines.Length; i++)
        {
            if (trip.Lines[i].destination == destination)
                return i;
        }
        return -1;
    }

    // --- Saving ---

    public static void Reset()
    {
        buses = new Dictionary<string, BusState>();
        assignments = new Dictionary<string, Assignment>();
        PlayerPrefs.DeleteKey(FleetKey);
        PlayerPrefs.DeleteKey(AssignKey);
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // Sold: its record and its line go with it.
    public static void Forget(string busId)
    {
        Load();
        bool changed = buses.Remove(busId);
        changed |= assignments.Remove(busId);
        if (changed)
            Save();
    }

    private static void Load()
    {
        if (buses != null)
            return;
        buses = new Dictionary<string, BusState>();
        assignments = new Dictionary<string, Assignment>();
        foreach (string record in PlayerPrefs.GetString(FleetKey, "").Split(';'))
        {
            string[] f = record.Split('|');
            if (f.Length >= 3 && f[0].Length > 0)
                buses[f[0]] = new BusState { condition = Mathf.Clamp01(Parse(f[1], 1f)), km = Parse(f[2], 0f) };
        }
        foreach (string record in PlayerPrefs.GetString(AssignKey, "").Split(';'))
        {
            string[] f = record.Split('|');
            if (f.Length >= 3 && f[0].Length > 0 && int.TryParse(f[2], out int crew) && crew > 0 && crew < Crews.Length)
                assignments[f[0]] = new Assignment { line = f[1], crew = (Crew)crew };
        }
        lastSettled = Time.realtimeSinceStartup;
        clockStarted = true;
    }

    private static void Save()
    {
        var fleet = new List<string>();
        foreach (KeyValuePair<string, BusState> pair in buses)
            fleet.Add(string.Join("|", pair.Key, pair.Value.condition.ToString("0.###", CultureInfo.InvariantCulture), pair.Value.km.ToString("0.#", CultureInfo.InvariantCulture)));
        var lines = new List<string>();
        foreach (KeyValuePair<string, Assignment> pair in assignments)
            lines.Add(string.Join("|", pair.Key, pair.Value.line, ((int)pair.Value.crew).ToString(CultureInfo.InvariantCulture)));
        PlayerPrefs.SetString(FleetKey, string.Join(";", fleet));
        PlayerPrefs.SetString(AssignKey, string.Join(";", lines));
        SaveVault.Commit();
        Changed?.Invoke();
    }

    private static float Parse(string s, float fallback) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
}

using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// How each line thinks of this company, saved with the career (SaveVault, one key): its
// reputation (0-100, a new line starts at 50), the best trip on it (stars, then takings) and how
// many trips it's had. Every trip's stars (TripRating) move the reputation - five stars +8, three
// nothing, one -8 - and the reputation moves the line: more people want to travel with a
// well-liked company and pay a little more (the host's standing sets a shared game's demand and
// fares, TripManager), fewer with a poorly-liked one.
public static class LineStanding
{
    private const string Key = "Lines.Standing";
    public const float StartReputation = 50f;

    public struct Entry
    {
        public float reputation;
        public float bestStars;
        public int bestTotal;
        public int trips;
    }

    public static event System.Action Changed;

    private static Dictionary<string, Entry> entries;

    public static Entry Get(string line)
    {
        Load();
        return entries.TryGetValue(line ?? "", out Entry e) ? e : new Entry { reputation = StartReputation };
    }

    // More riders the better the line likes the company: 70% at the bottom, 130% at the top.
    public static float DemandFactor(string line) => Mathf.Lerp(0.7f, 1.3f, Get(line).reputation / 100f);

    // And a fare a little higher or lower: 90% to 115%.
    public static float FareFactor(string line) => Mathf.Lerp(0.9f, 1.15f, Get(line).reputation / 100f);

    // The best any line thinks of the company, and whether any trip has made five stars (Uniforms).
    public static float BestReputation
    {
        get
        {
            Load();
            float best = 0f;
            foreach (Entry e in entries.Values)
                best = Mathf.Max(best, e.reputation);
            return best;
        }
    }

    public static bool AnyFiveStars
    {
        get
        {
            Load();
            foreach (Entry e in entries.Values)
            {
                if (e.bestStars >= 5f)
                    return true;
            }
            return false;
        }
    }

    public static string ReputationWord(float reputation) =>
        reputation >= 85f ? "Efsane" : reputation >= 70f ? "Çok sevilen" : reputation >= 55f ? "İyi bilinen"
        : reputation >= 40f ? "Sıradan" : reputation >= 25f ? "Şikâyetli" : "Kara listede";

    // A finished trip on 'line': the reputation moved by its stars, the record kept.
    public static void RecordTrip(string line, float stars, int total, out float reputationChange, out bool starRecord, out bool moneyRecord)
    {
        Load();
        Entry e = Get(line);
        bool first = e.trips == 0;
        float before = e.reputation;
        e.reputation = Mathf.Clamp(e.reputation + (stars - 3f) * 4f, 0f, 100f);
        reputationChange = e.reputation - before;
        starRecord = !first && stars > e.bestStars + 0.01f;
        moneyRecord = !first && total > e.bestTotal;
        if (first || stars > e.bestStars)
            e.bestStars = stars;
        if (first || total > e.bestTotal)
            e.bestTotal = total;
        e.trips++;
        entries[line] = e;
        Save();
    }

    // A little up or down without a trip of your own (the company's crews on the line, Company).
    public static void Nudge(string line, float delta)
    {
        if (string.IsNullOrEmpty(line) || Mathf.Abs(delta) < 0.001f)
            return;
        Entry e = Get(line);
        e.reputation = Mathf.Clamp(e.reputation + delta, 0f, 100f);
        entries[line] = e;
        Save();
    }

    public static void Reset()
    {
        entries = new Dictionary<string, Entry>();
        PlayerPrefs.DeleteKey(Key);
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // Forgets what was read (a save restored, a career reset elsewhere).
    public static void Reload() => entries = null;

    private static void Load()
    {
        if (entries != null)
            return;
        entries = new Dictionary<string, Entry>();
        foreach (string record in PlayerPrefs.GetString(Key, "").Split(';'))
        {
            string[] f = record.Split('|');
            if (f.Length < 5 || f[0].Length == 0)
                continue;
            entries[f[0]] = new Entry
            {
                reputation = Parse(f[1], StartReputation),
                bestStars = Parse(f[2], 0f),
                bestTotal = (int)Parse(f[3], 0f),
                trips = (int)Parse(f[4], 0f),
            };
        }
    }

    private static void Save()
    {
        var parts = new List<string>();
        foreach (KeyValuePair<string, Entry> pair in entries)
        {
            Entry e = pair.Value;
            parts.Add(string.Join("|", pair.Key, e.reputation.ToString("0.#", CultureInfo.InvariantCulture),
                e.bestStars.ToString("0.#", CultureInfo.InvariantCulture), e.bestTotal.ToString(CultureInfo.InvariantCulture),
                e.trips.ToString(CultureInfo.InvariantCulture)));
        }
        PlayerPrefs.SetString(Key, string.Join(";", parts));
        SaveVault.Commit();
        Changed?.Invoke();
    }

    private static float Parse(string s, float fallback) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
}

using System.Collections.Generic;
using UnityEngine;

// The conductor's career across trips, saved on this machine (PlayerPrefs): money, experience
// and the level it gives, and trips completed. Every finished trip's report is added on every
// peer - the crew shares the takings. Each level past the first earns one skill point, spent
// in the skill tree (SkillTreeMenu, T).
public static class CareerProgress
{
    private const string MoneyKey = "Career.Money";
    private const string XpKey = "Career.Xp";
    private const string TripsKey = "Career.Trips";

    public static event System.Action Changed;

    public static int Money => PlayerPrefs.GetInt(MoneyKey, 0);
    public static int Xp => PlayerPrefs.GetInt(XpKey, 0);
    public static int TripsCompleted => PlayerPrefs.GetInt(TripsKey, 0);
    public static int Level => LevelForXp(Xp);
    public static int EarnedSkillPoints => Level - 1;

    // Total xp needed to reach a level: 400 for level 2, 1200 for 3, 2400 for 4, ...
    public static int XpForLevel(int level) => 200 * level * (level - 1);

    public static int LevelForXp(int xp)
    {
        int level = 1;
        while (xp >= XpForLevel(level + 1))
            level++;
        return level;
    }

    // What a finished trip is worth: a base for completing it plus a share of what it made.
    public static int XpForTrip(int tripTotal) => 150 + Mathf.Max(0, tripTotal) / 5;

    public const int StartingMoney = 5000;

    // Money out of the till (a bus bought; negative: money in, a bus sold).
    public static void Spend(int amount)
    {
        PlayerPrefs.SetInt(MoneyKey, Money - amount);
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // A new career: level 1, no skills, the starting cash and the old midibus.
    public static void NewCareer()
    {
        DevReset();
        PlayerPrefs.SetInt(MoneyKey, StartingMoney);
        Fleet.Reset();
        FirstTripGuide.Reset();
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // Dev tools (P): money added (or taken), a level up or down, or a fresh career.
    public static void DevAddMoney(int amount)
    {
        PlayerPrefs.SetInt(MoneyKey, Money + amount);
        SaveVault.Commit();
        Changed?.Invoke();
    }

    public static void DevChangeLevel(int levels)
    {
        int target = Mathf.Max(1, Level + levels);
        // Going down takes back the points: unlocked skills are refunded to spend again
        // (the tree would show negative points otherwise).
        if (target < Level)
            Skills.Save(new string[0]);
        PlayerPrefs.SetInt(XpKey, XpForLevel(target));
        SaveVault.Commit();
        Changed?.Invoke();
    }

    public static void DevReset()
    {
        PlayerPrefs.DeleteKey(MoneyKey);
        PlayerPrefs.DeleteKey(XpKey);
        PlayerPrefs.DeleteKey(TripsKey);
        Skills.Save(new string[0]); // a fresh career has no skills
        LineStanding.Reset();
        Company.Reset();
        PlayerProfile.Uniform = 0;
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // Adds a finished trip; returns how many levels it gained.
    public static int AddTrip(TripReport report)
    {
        int before = Level;
        PlayerPrefs.SetInt(MoneyKey, Money + report.total);
        PlayerPrefs.SetInt(XpKey, Xp + report.xp);
        PlayerPrefs.SetInt(TripsKey, TripsCompleted + 1);
        SaveVault.Commit();
        Changed?.Invoke();
        return Level - before;
    }
}

// Unlocked skills (SkillTreeMenu saves them) and what they do. Rules the server runs
// (passengers, fares, fines, the timetable) use the host's skills; the local player's own
// movement and spilling use their own.
public static class Skills
{
    public const string UnlockedPrefKey = "Skills.Unlocked";

    // Service
    public const string PatientPassengers = "srv_patient";            // requests wait 40% longer
    public const string SteadyTray = "srv_tray";                      // drinks spill 40% less
    public const string WarmWelcome = "srv_smile";                    // tips doubled
    // Baggage
    public const string QuickFeet = "bag_feet";                       // walk and run 15% faster
    public const string TidyHold = "bag_tidy";                        // waiting for bags annoys passengers 70% less
    public const string BaggageMaster = "bag_master";                 // +25 TL for every bag handled
    // Road
    public const string SmoothRide = "road_smooth";                   // rough driving upsets passengers 40% less
    public const string KnowsTheTimetable = "road_timetable";         // +60 s on the arrival time
    public const string FamiliarFace = "road_familiar";               // radar fines halved

    private static HashSet<string> unlocked;

    public static bool Has(string id)
    {
        if (unlocked == null)
            Reload();
        return unlocked.Contains(id);
    }

    public static IReadOnlyCollection<string> Unlocked
    {
        get
        {
            if (unlocked == null)
                Reload();
            return unlocked;
        }
    }

    public static void Save(IEnumerable<string> ids)
    {
        unlocked = new HashSet<string>(ids);
        PlayerPrefs.SetString(UnlockedPrefKey, string.Join(",", unlocked));
        SaveVault.Commit();
    }

    public static void Reload()
    {
        unlocked = new HashSet<string>();
        foreach (string id in PlayerPrefs.GetString(UnlockedPrefKey, string.Empty).Split(','))
        {
            if (!string.IsNullOrEmpty(id))
                unlocked.Add(id);
        }
    }
}

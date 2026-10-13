using System.Collections.Generic;
using UnityEngine;

// How the trip went, as the passengers would rate it: four marks out of 100 and the stars they
// make, worked out by the host from the report (TripManager.SendReport) so every peer shows the
// same, and a few of the passengers' own words (Reviews) - picked from the report with a seed of
// the trip, so they're the same on every peer too without being sent.
//   Dakiklik  - leaving and arriving on time, every stop made, nobody left behind;
//   Konfor    - the passengers' average satisfaction (the ride, the bus, the waiting, the service);
//   Hizmet    - tickets checked, bags handed back, troubles dealt with;
//   Kurallar  - no speeding tickets, no running from the police, the tachograph kept, signalling.
// Stars: 1 + 4 x the weighted marks (punctuality and comfort count most), to the half star.
public static class TripRating
{
    public static readonly string[] CategoryNames = { "Dakiklik", "Konfor", "Hizmet", "Kurallar" };
    private static readonly float[] Weights = { 0.3f, 0.3f, 0.25f, 0.15f };

    public static void Rate(ref TripReport r)
    {
        r.punctuality = Clamp100(100f - 6f * r.lateMinutes - 5f * r.lateArrivalMinutes - 20f * r.missedStops - 12f * r.leftBehind);
        r.comfort = Clamp100(r.averageSatisfaction);
        float tickets = Share(r.checkedTickets, r.uncheckedTickets);
        float bags = Share(r.bagsDelivered, r.undeliveredBags);
        float troubles = Share(r.troublesHandled, r.troublesIgnored);
        r.service = Clamp100(100f * (0.4f * tickets + 0.35f * bags + 0.25f * troubles));
        r.rules = Clamp100(100f - 15f * r.speedingTickets - 25f * r.policeEvasions - 15f * r.tachoViolations - 4f * r.unsignalled);
        float weighted = Weights[0] * r.punctuality + Weights[1] * r.comfort + Weights[2] * r.service + Weights[3] * r.rules;
        r.stars = Mathf.Clamp(Mathf.Round((1f + 4f * weighted / 100f) * 2f) / 2f, 1f, 5f);
    }

    public static int Mark(TripReport r, int category) => category switch
    {
        0 => r.punctuality,
        1 => r.comfort,
        2 => r.service,
        _ => r.rules,
    };

    public static string Verdict(float stars) =>
        stars >= 5f ? "Kusursuz sefer!" : stars >= 4.5f ? "Harika sefer" : stars >= 4f ? "Çok iyi sefer"
        : stars >= 3f ? "İdare eder" : stars >= 2f ? "Yolcular memnun değil" : "Felaket sefer";

    private static float Share(int good, int bad) => good + bad > 0 ? (float)good / (good + bad) : 1f;
    private static int Clamp100(float v) => Mathf.RoundToInt(Mathf.Clamp(v, 0f, 100f));

    // --- The passengers' words ---

    public struct Review
    {
        public string name;
        public int stars;
        public string text;
    }

    private static readonly string[] FirstNames =
    {
        "Ayşe", "Fatma", "Emine", "Zeynep", "Elif", "Hatice", "Merve", "Selin", "Gül", "Nermin", "Sevim", "Derya",
        "Mehmet", "Mustafa", "Ahmet", "Ali", "Hüseyin", "Hasan", "İbrahim", "Murat", "Emre", "Burak", "Kemal", "Osman",
    };
    private const string Initials = "ABÇDEGHIKLMNOÖPRSŞTUÜVYZ";

    // Something to say about each mark, good and bad, and about what happened on the way.
    private static readonly string[][] Good =
    {
        new[] { "Dakikası dakikasına kalktık, dakikasına vardık. Bravo.", "Saat gibi işleyen bir firma, toplantıma yetiştim.", "Hiç oyalanmadan, tam vaktinde. Böyle devam." },
        new[] { "Yolculuk çok rahattı, uyuyakalmışım.", "Koltuklar rahat, yol yumuşak, insan bir daha biner.", "Annem bile şikâyet etmedi, o derece rahat." },
        new[] { "Muavin bey çok ilgiliydi, çay da tavşan kanı.", "Bagajım elime tertemiz geldi, teşekkürler.", "Hasta olan yolcuya hemen yardım ettiler, çok insani." },
        new[] { "Şoför çok dikkatli sürdü, içim rahattı.", "Kurallara uyan, sinyal veren, hız yapmayan bir otobüs. Nadir!", "Güvenli sürüş için teşekkürler." },
    };
    private static readonly string[][] Bad =
    {
        new[] { "Yarım saat geç kaldık, aktarmayı kaçırdım.", "Bu ne gecikme! Bir daha bu firmayla gitmem.", "Saat dediğiniz şey sizde süs mü?" },
        new[] { "Koltuk sert, yol sarsıntılı, belim tutuldu.", "Frenler o kadar sert ki çayım üstüme döküldü.", "Yolculuk eziyet gibiydi." },
        new[] { "Muavini bir kere bile görmedim.", "Bagajım hâlâ bölmede, kimse vermedi!", "Yanımdaki yolcu fenalaştı, kimse ilgilenmedi." },
        new[] { "Şoför uçtu resmen, korkudan dua ettim.", "Polis çevirdi, ceza yedik, utandım.", "Sinyal vermeden sağa sola daldık, tehlikeliydi." },
    };
    private static readonly string[] LeftBehind = { "Molada beni unuttular, arkadan taksiyle geldim!", "Mola yerinde otobüs kalkmış, ben kaldım. Rezalet." };
    private static readonly string[] Neutral = { "Fena değildi, idare eder.", "Normal bir yolculuktu.", "Ne iyi ne kötü, beklediğim gibi." };

    public static List<Review> Reviews(TripReport r, int count = 3)
    {
        var random = new System.Random(r.tripNumber * 7919 + r.lineIndex * 104729 + r.total);
        var marks = new[] { r.punctuality, r.comfort, r.service, r.rules };
        int worst = 0, best = 0;
        for (int i = 1; i < marks.Length; i++)
        {
            if (marks[i] < marks[worst])
                worst = i;
            if (marks[i] > marks[best])
                best = i;
        }

        var reviews = new List<Review>();
        int starsBase = Mathf.RoundToInt(r.stars);
        // The worst thing that happened gets said first - it's what people write about.
        if (r.leftBehind > 0)
            reviews.Add(Make(random, 1, Pick(random, LeftBehind)));
        if (marks[worst] < 60)
            reviews.Add(Make(random, Mathf.Clamp(starsBase - 1 - (marks[worst] < 30 ? 1 : 0), 1, 3), Pick(random, Bad[worst])));
        if (marks[best] >= 80)
            reviews.Add(Make(random, Mathf.Clamp(starsBase + 1, 4, 5), Pick(random, Good[best])));
        // The rest: whatever this trip was like overall.
        int guard = 0;
        while (reviews.Count < count && guard++ < 10)
        {
            int c = random.Next(marks.Length);
            bool good = marks[c] >= 75, bad = marks[c] < 50;
            string text = good ? Pick(random, Good[c]) : bad ? Pick(random, Bad[c]) : Pick(random, Neutral);
            // Their stars as their words: praise 4-5, a complaint 1-2, the rest 3.
            int stars = good ? Mathf.Clamp(starsBase + random.Next(0, 2), 4, 5) : bad ? Mathf.Clamp(starsBase - 2 + random.Next(0, 2), 1, 2) : 3;
            bool repeat = false;
            foreach (Review existing in reviews)
                repeat |= existing.text == text;
            if (!repeat)
                reviews.Add(Make(random, stars, text));
        }
        if (reviews.Count > count)
            reviews.RemoveRange(count, reviews.Count - count);
        return reviews;
    }

    private static Review Make(System.Random random, int stars, string text) => new Review
    {
        name = $"{FirstNames[random.Next(FirstNames.Length)]} {Initials[random.Next(Initials.Length)]}.",
        stars = stars,
        text = text,
    };

    private static string Pick(System.Random random, string[] options) => options[random.Next(options.Length)];
}

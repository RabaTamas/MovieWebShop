using System.Text;
using MovieShop.ChatService.Models;

namespace MovieShop.ChatService.Services;

/// <summary>
/// Katalógusbeli filmcím felismerése egy szövegben (kérdésben vagy korábbi üzenetben).
///
/// Előbb pontos (kis- és nagybetűtől független) egyezést keres; több találatnál a
/// leghosszabb cím nyer, hogy egy rövid cím ne „nyelje el" a hosszabbat. Ha nincs pontos
/// egyezés, elgépelést is tűr: a szöveg minden, a címmel azonos szószámú szakaszát
/// összeveti a címmel, és legfeljebb egy-két karakternyi eltérést enged (betűcsere,
/// kimaradt, fölösleges vagy felcserélt betű) — így a „Project Hali Mary" is a
/// „Project Hail Mary"-t jelenti. Rövid címeknél nincs tűrés, mert ott egyetlen
/// eltérés is másik szót jelenthet.
/// </summary>
public static class MovieTitleMatcher
{
    public static CatalogMovie? FindIn(string text, IReadOnlyCollection<CatalogMovie> catalog)
    {
        if (string.IsNullOrWhiteSpace(text) || catalog.Count == 0)
            return null;

        var normalizedText = Normalize(text);

        var exact = catalog
            .Where(m => !string.IsNullOrWhiteSpace(m.Title))
            .Where(m => ContainsPhrase(normalizedText, Normalize(m.Title)))
            .OrderByDescending(m => m.Title.Length)
            .FirstOrDefault();
        if (exact != null)
            return exact;

        var words = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        CatalogMovie? best = null;
        var bestDistance = int.MaxValue;

        foreach (var movie in catalog)
        {
            var title = Normalize(movie.Title);
            var allowed = AllowedDistance(title);
            if (allowed == 0)
                continue;

            var titleWordCount = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            for (var start = 0; start + titleWordCount <= words.Length; start++)
            {
                var window = string.Join(' ', words, start, titleWordCount);
                var distance = Distance(window, title);
                if (distance <= allowed && distance < bestDistance)
                {
                    best = movie;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    /// <summary>
    /// A szövegben megnevezett összes katalógusbeli film, előfordulási sorrendben, legfeljebb
    /// <paramref name="max"/> darab — a „Does Project Hail Mary have reviews? Does The Matrix?"
    /// kérdés mindkét filmre vonatkozik. Pontos egyezéseket keres; egy cím, amely egy másik
    /// találat címének része (a „Matrix" a „The Matrix Reloaded"-ben), nem számít külön
    /// találatnak. Ha nincs pontos egyezés, az elgépelést tűrő <see cref="FindIn"/> egyetlen
    /// találatát adja vissza.
    /// </summary>
    public static List<CatalogMovie> FindAllIn(string text, IReadOnlyCollection<CatalogMovie> catalog, int max = 3)
    {
        if (string.IsNullOrWhiteSpace(text) || catalog.Count == 0)
            return [];

        var normalizedText = $" {Normalize(text)} ";

        var exact = catalog
            .Where(m => !string.IsNullOrWhiteSpace(m.Title))
            .Select(m => (Movie: m, Title: Normalize(m.Title)))
            .Where(x => x.Title.Length > 0 && normalizedText.Contains($" {x.Title} ", StringComparison.Ordinal))
            .ToList();

        var found = exact
            .Where(x => !exact.Any(o => o.Title.Length > x.Title.Length && $" {o.Title} ".Contains($" {x.Title} ", StringComparison.Ordinal)))
            .OrderBy(x => normalizedText.IndexOf($" {x.Title} ", StringComparison.Ordinal))
            .Select(x => x.Movie)
            .Take(max)
            .ToList();

        if (found.Count > 0)
            return found;

        var fuzzy = FindIn(text, catalog);
        return fuzzy == null ? [] : [fuzzy];
    }

    /// <summary>Hány karakternyi eltérés megengedett a cím hossza alapján.</summary>
    private static int AllowedDistance(string normalizedTitle) => normalizedTitle.Length switch
    {
        >= 12 => 2,
        >= 6 => 1,
        _ => 0
    };

    /// <summary>A kifejezés önálló szavakként szerepel-e a szövegben (a „notebook" nem találat a „notebooks"-ban).</summary>
    private static bool ContainsPhrase(string normalizedText, string normalizedPhrase)
        => normalizedPhrase.Length > 0
           && $" {normalizedText} ".Contains($" {normalizedPhrase} ", StringComparison.Ordinal);

    /// <summary>Kisbetűs, írásjelek nélküli, egyszeres szóközökkel elválasztott alak.</summary>
    private static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = true;
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastWasSpace = false;
            }
            else if (ch == '\'' || ch == '’')
            {
                // „Schindler's List" → „schindlers list": az aposztróf nem választ el szót
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Szerkesztési távolság, amelyben két szomszédos betű felcserélése is egy lépés
    /// (optimal string alignment) — a „hail" → „hali" így egyetlen elgépelés.
    /// </summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }

        return d[a.Length, b.Length];
    }
}

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The shared roster-name guard: pronouns, honorifics, and generics name no person, and a
/// role label is a weak canonical name. A variation equal to a blocked term, compared after
/// trim and case folding, never reaches the merge prompt, because a shared pronoun would
/// otherwise merge every speaker who uses it. Court and rank titles stop token linking too:
/// "Majesty" or "Princess" shared by two entries says they hold the same rank, not that they
/// are the same person.
/// </summary>
internal static class NameBlocklist
{
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        "i", "me", "my", "mine", "myself",
        "you", "your", "yours", "yourself",
        "he", "him", "his", "himself",
        "she", "her", "hers", "herself",
        "we", "us", "our", "ours", "ourselves",
        "they", "them", "their", "theirs", "themselves",
        "it", "its", "itself", "one",
        "someone", "somebody", "somebody's", "anyone", "anybody",
        "everyone", "everybody", "no one", "nobody", "none",
        "stranger", "figure", "voice", "person", "people",
        "man", "men", "woman", "women", "boy", "boys", "girl", "girls",
        "child", "children", "kid", "kids", "guy", "fellows", "fellow",
        "friend", "friends", "enemy",
        "master", "mistress", "slave", "servant", "merchant",
        "soldier", "warrior", "guard", "guards", "captain", "elder",
        "majordomo", "gefreiter", "consort", "specialist", "engineer",
        "ensign", "chief", "councilor", "governess", "acolyte",
        "cleric", "monk", "margrave", "monitor", "commander",
        "uncle", "aunt", "father", "mother", "brother", "sister",
        "son", "daughter", "husband", "wife", "cousin", "nephew", "niece",
        "sir", "madam", "madame", "lord", "lady", "mr", "mrs", "ms", "miss", "dr", "doctor",
        "narrator", "protagonist", "system",
    };

    private static readonly HashSet<string> TitleStops = new(StringComparer.OrdinalIgnoreCase)
    {
        "majesty", "highness", "princess", "prince", "king", "queen", "emperor", "empress",
        "duke", "duchess", "baron", "baroness", "count", "countess", "marquess", "lord",
        "lady", "sergeant", "corporal", "brigadier", "general", "admiral", "doctor",
        "senior", "junior",
    };

    private static readonly HashSet<string> RoleLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "protagonist", "narrator", "system", "guard", "captain", "soldier", "warrior",
        "mage", "wizard", "elder", "master", "slave", "servant", "merchant",
        "stranger", "voice", "figure", "man", "woman", "boy", "girl", "friend", "enemy",
    };

    public static bool IsBlocked(string variation) => Blocked.Contains(variation.Trim());

    public static bool IsRoleLabel(string canonicalName) => RoleLabels.Contains(canonicalName.Trim());

    public static bool IsTitleStop(string token) => TitleStops.Contains(token.Trim());

    public static IReadOnlyList<string> Strip(IReadOnlyList<string> variations)
    {
        int firstBlocked = -1;
        for (int index = 0; index < variations.Count; index++)
        {
            if (IsBlocked(variations[index]))
            {
                firstBlocked = index;
                break;
            }
        }

        if (firstBlocked < 0)
        {
            return variations;
        }

        var kept = new List<string>(variations.Count - 1);
        for (int index = 0; index < variations.Count; index++)
        {
            if (!IsBlocked(variations[index]))
            {
                kept.Add(variations[index]);
            }
        }

        return kept;
    }
}

#nullable enable

using System.Collections.ObjectModel;

namespace S7CommPlus;

/// <summary>A text list in one language.</summary>
/// <param name="Number">The number alarm texts use as <c>%t#&lt;number&gt;K</c>.</param>
/// <param name="Language">The language, as a Windows LCID; 0 for texts of no language.</param>
/// <param name="Texts">The text of each value.</param>
public sealed record TextList(int Number, int Language, IReadOnlyDictionary<int, string> Texts);

/// <summary>
/// The text lists of a PLC, which alarm texts use; <see cref="S7CommPlusClient.GetTextListsAsync"/> reads them.
/// </summary>
/// <param name="Languages">The project languages, as Windows LCIDs.</param>
/// <param name="Lists">The text lists, each in one language.</param>
/// <param name="Names">
/// The numbers of the lists with a known name. The PLC names only its system diagnostics lists; <see cref="WithName"/>
/// adds your own, to have <c>%t#&lt;name&gt;</c> filled in.
/// </param>
public sealed record TextLists(IReadOnlyList<int> Languages, IReadOnlyList<TextList> Lists, IReadOnlyDictionary<string, int> Names) {
    /// <summary>
    /// The numbers TIA Portal gives the text lists of ProDiag supervisions.
    /// Source: dotnetprojects/S7CommPlusDriver, S7CommPlusTextLists.cs.
    /// </summary>
    internal static readonly ReadOnlyDictionary<string, int> PRODIAG_NAMES = new(new Dictionary<string, int> {
        ["SYSTEM_Global_ProDiag_SupervisionCategories"] = 0x8200,
        ["SYSTEM_Global_ProDiag_SupervisionSubCategories1"] = 0x8201,
        ["SYSTEM_Global_ProDiag_SupervisionSubCategories2"] = 0x8202,
        ["SYSTEM_Global_ProDiag_SupervisionTypes"] = 0x8203,
    });

    /// <summary>These lists with a name for the list with a number.</summary>
    public TextLists WithName(string name, int number) {
        return this with { Names = new Dictionary<string, int>(Names) {[name] = number} };
    }

    /// <summary>
    /// The text of a value in the list with a number, or null. A text missing in the language is looked up in the list of
    /// no language.
    /// </summary>
    public string? Find(int number, int value, int language) => Find((long) number, value, language);

    /// <summary>The text of a value in the list with a name, or null.</summary>
    public string? Find(string name, int value, int language) => Find(name, (long) value, language);

    internal string? Find(long number, long value, long language) {
        if (value is < 0 or > 0xffff) {
            return null;
        }
        return Text(language) ?? Text(0);

        string? Text(long wanted) => Lists.FirstOrDefault(list => list.Number == number && list.Language == wanted)?.Texts
                .GetValueOrDefault((int) value);
    }

    internal string? Find(string name, long value, long language) {
        return Names.TryGetValue(name, out int number) ? Find((long) number, value, language) : null;
    }
}

#nullable enable

namespace S7CommPlus;

// The texts, alarm classes and folders of the PLC program.
public sealed partial class S7CommPlusClient {
    private static bool IsServiceResult(S7CommPlusReturnValueException e, int result) {
        ReturnValue value = ReturnValue.Of((long) e.ReturnValue);
        return value.Source == ReturnValue.SOURCE_OMS && value.Code == result;
    }

    private async Task<List<Explored>> ExploreObjectsAsync(long rid, List<long> attributes, CancellationToken cancellationToken) {
        Connection session = Session();
        byte[] reply = await session.SendRequestAsync(Protocol.Function.EXPLORE, Requests.ExplorePayload(rid, attributes), 5, cancellationToken)
                .ConfigureAwait(false);
        Replies.CheckReturnValue(reply, J.Format("EXPLORE of 0x%08X", rid));
        return Explored.Parse(reply, session.UsesIntegrityId);
    }

    /// <summary>As <see cref="ExploreObjectsAsync"/>, or null when the object is optional and the PLC has none.</summary>
    private async Task<List<Explored>?> ExploreIfFoundAsync(long rid, List<long> attributes, bool optional,
            CancellationToken cancellationToken) {
        try {
            return await ExploreObjectsAsync(rid, attributes, cancellationToken).ConfigureAwait(false);
        } catch (S7CommPlusReturnValueException e) when (optional && IsServiceResult(e, ReturnValue.SERVICE_OBJECT_NOT_FOUND)) {
            return null;
        }
    }

    /// <summary>The project languages, as Windows LCIDs such as 1033 for <c>en-US</c>.</summary>
    public Task<IReadOnlyList<int>> GetLanguagesAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync<IReadOnlyList<int>>(async token => await LanguagesCoreAsync(token).ConfigureAwait(false), cancellationToken);
    }

    private async Task<List<int>> LanguagesCoreAsync(CancellationToken cancellationToken) {
        return TextLibrary.Languages(await ExploreObjectsAsync(TextLibrary.TEXT_CONTAINER_RID, [TextLibrary.LANGUAGES], cancellationToken)
                .ConfigureAwait(false));
    }

    /// <summary>
    /// The text lists of the program and of the system diagnostics, in some languages and those of no language. Alarm texts
    /// use them; see <see cref="GetAlarmsAsync(IReadOnlyCollection{int}?, TextLists?, CancellationToken)"/>.
    /// </summary>
    /// <param name="languages">The languages, as Windows LCIDs; null for every project language.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<TextLists> GetTextListsAsync(IReadOnlyCollection<int>? languages = null, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => {
            List<int> wanted = languages?.ToList() ?? await LanguagesCoreAsync(token).ConfigureAwait(false);
            List<TextList> lists = new();
            foreach (int language in wanted.Prepend(0).Distinct()) {
                if (await ExploreIfFoundAsync(TextLibrary.TEXT_LISTS_BASE + language, [], languages == null || language == 0, token)
                        .ConfigureAwait(false) is {} found) {
                    lists.AddRange(TextLibrary.TextLists(found, language));
                }
            }
            Dictionary<string, int> names = new(TextLists.PRODIAG_NAMES);
            if (await ExploreIfFoundAsync(TextLibrary.SYSTEM_DIAGNOSTICS_RID, [TextLibrary.TEXT_LIST_NAMES], true, token)
                    .ConfigureAwait(false) is {} diagnostics) {
                foreach ((string name, int number) in TextLibrary.TextListNames(diagnostics)) {
                    names[name] = number;
                }
            }
            return new TextLists(wanted, lists, names);
        }, cancellationToken);
    }

    /// <summary>
    /// The texts of every alarm the PLC can raise, whether it is active or not, one language after the other. Their tokens
    /// are not filled in.
    /// </summary>
    /// <param name="languages">The languages, as Windows LCIDs; null for every project language.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyList<ConfiguredAlarm>> GetAlarmTextsAsync(IReadOnlyCollection<int>? languages = null,
            CancellationToken cancellationToken = default) {
        return RetryingAsync<IReadOnlyList<ConfiguredAlarm>>(async token => {
            List<ConfiguredAlarm> output = new();
            foreach (int language in languages ?? await LanguagesCoreAsync(token).ConfigureAwait(false)) {
                if (await ExploreIfFoundAsync(TextLibrary.ALARM_TEXTS_BASE + language, [], languages == null, token)
                        .ConfigureAwait(false) is {} found) {
                    output.AddRange(TextLibrary.AlarmTexts(found, language));
                }
            }
            return output;
        }, cancellationToken);
    }

    /// <summary>The alarm classes of the project: the two that every project has and those the blocks of the PLC use.</summary>
    public Task<IReadOnlyList<AlarmClass>> GetAlarmClassesAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync<IReadOnlyList<AlarmClass>>(async token => TextLibrary.AlarmClasses(await ExploreObjectsAsync(
                Protocol.Ids.NATIVE_THE_PLC_PROGRAM_RID, [TextLibrary.BLOCK_ALARM_DESCRIPTION], token).ConfigureAwait(false))
                .Select(raw => raw.ToAlarmClass()).ToList(), cancellationToken);
    }

    /// <summary>
    /// The blocks, data types and tag tables of the program with the folders they are in in TIA Portal. Experimental.
    /// </summary>
    public Task<ProgramStructure> GetProgramStructureAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => ProgramStructure.Parse(await ExploreObjectsAsync(ProgramStructure.ES_INFO_RID,
                [ProgramStructure.CONSTANTS_GLOBAL_SYMBOLICS], token).ConfigureAwait(false)), cancellationToken);
    }
}

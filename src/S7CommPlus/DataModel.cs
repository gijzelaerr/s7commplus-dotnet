#nullable enable

using System.Buffers.Binary;

namespace S7CommPlus;

/// <summary>A range of bytes in a data block.</summary>
/// <param name="Db">The number of the data block.</param>
/// <param name="Start">The offset of the first byte.</param>
/// <param name="Length">How many bytes.</param>
public sealed record DbRange(int Db, int Start, int Length);

/// <summary>Bytes to write to a data block.</summary>
/// <param name="Db">The number of the data block.</param>
/// <param name="Start">The offset of the first byte.</param>
/// <param name="Data">The bytes.</param>
public sealed record DbWrite(int Db, int Start, byte[] Data);

/// <summary>A memory area of the PLC outside the data blocks.</summary>
public enum PlcArea {
    /// <summary>The inputs (I).</summary>
    Inputs = 80,

    /// <summary>The outputs (Q).</summary>
    Outputs = 81,

    /// <summary>The markers (M).</summary>
    Markers = 82,

    /// <summary>The S7 counters (C).</summary>
    Counters = 83,

    /// <summary>The S7 timers (T).</summary>
    Timers = 84,
}

/// <summary>A variable to read by its address rather than its name.</summary>
/// <param name="AccessArea">The access area; see <see cref="Tag.AccessArea"/>.</param>
/// <param name="Lids">The path of LIDs; see <see cref="Tag.Lids"/>.</param>
/// <param name="SymbolCrc">The symbol checksum the PLC must have; 0 for no check.</param>
public sealed record SymbolicItem(uint AccessArea, IReadOnlyList<uint> Lids, uint SymbolCrc = 0);

/// <summary>A variable to write by its address rather than its name.</summary>
/// <param name="AccessArea">The access area; see <see cref="Tag.AccessArea"/>.</param>
/// <param name="Lids">The path of LIDs; see <see cref="Tag.Lids"/>.</param>
/// <param name="Data">The value's big-endian bytes.</param>
/// <param name="DataType">The type to send the value as.</param>
/// <param name="IsArray">Whether to send it as an array of that type.</param>
/// <param name="SymbolCrc">The symbol checksum the PLC must have; 0 for no check.</param>
public sealed record SymbolicWrite(uint AccessArea, IReadOnlyList<uint> Lids, byte[] Data, WireDataType DataType,
        bool IsArray = false, uint SymbolCrc = 0);

/// <summary>The type of a value in a <see cref="SymbolicWrite"/>.</summary>
public enum WireDataType {
#pragma warning disable CS1591 // the names say it
    Bool = 0x01,
    USInt = 0x02,
    UInt = 0x03,
    UDInt = 0x04,
    ULInt = 0x05,
    SInt = 0x06,
    Int = 0x07,
    DInt = 0x08,
    LInt = 0x09,
    Byte = 0x0a,
    Word = 0x0b,
    DWord = 0x0c,
    LWord = 0x0d,
    Real = 0x0e,
    LReal = 0x0f,
    Timestamp = 0x10,
    TimeSpan = 0x11,
    Rid = 0x12,
    Aid = 0x13,
    Blob = 0x14,
    WString = 0x15,
    S7String = 0x19,
#pragma warning restore CS1591
}

/// <summary>What a password must still unlock on the PLC.</summary>
public enum ProtectionLevel {
    /// <summary>No protection.</summary>
    None = 0,

    /// <summary>Full access.</summary>
    FullAccess = 1,

    /// <summary>Reading only.</summary>
    ReadAccess = 2,

    /// <summary>What an HMI needs only.</summary>
    HmiAccess = 3,

    /// <summary>No access.</summary>
    NoAccess = 4,
}

/// <summary>The versions of OMS, the PLC's object system, that a session negotiated.</summary>
/// <param name="System">That of the firmware: 64 to 448 for V1 to V7.</param>
/// <param name="Project">That of the loaded project: 0 when none is loaded, null when the PLC did not say.</param>
public sealed record OmsVersion(long System, long? Project);

/// <summary>An object of the PLC program, such as a block.</summary>
/// <param name="RelationId">The object's id.</param>
/// <param name="ClassId">The id of its class.</param>
/// <param name="Name">Its name.</param>
/// <param name="Number">The number of a block; null for another object.</param>
/// <param name="IsDataBlock">Whether it is a data block, that of a technology object included.</param>
public sealed record ProgramObject(uint RelationId, uint ClassId, string Name, int? Number, bool IsDataBlock) {
    /// <summary>The kind of block; null for another object.</summary>
    public BlockType? BlockType { get; init; }

    /// <summary>Whether it is a block of a safety program.</summary>
    public bool IsFailsafe { get; init; }
}

/// <summary>A kind of block.</summary>
public enum BlockType {
    /// <summary>A data block (DB).</summary>
    DataBlock,

    /// <summary>A function block (FB).</summary>
    FunctionBlock,

    /// <summary>A function (FC).</summary>
    Function,

    /// <summary>An organization block (OB).</summary>
    OrganizationBlock,

    /// <summary>A system function block (SFB).</summary>
    SystemFunctionBlock,

    /// <summary>A system function (SFC).</summary>
    SystemFunction,
}

/// <summary>The properties TIA Portal shows for a block. One is null when the PLC did not send it.</summary>
public sealed record BlockProperties {
    /// <summary>The name.</summary>
    public required string? Name { get; init; }

    /// <summary>The number.</summary>
    public int? Number { get; init; }

    /// <summary>The kind of block.</summary>
    public BlockType? BlockType { get; init; }

    /// <summary>The programming language, such as <c>SCL</c>.</summary>
    public string? Language { get; init; }

    /// <summary>The size in load memory, in bytes.</summary>
    public long? LoadMemory { get; init; }

    /// <summary>The size in work memory, in bytes.</summary>
    public long? WorkMemory { get; init; }

    /// <summary>When the block last changed.</summary>
    public DateTimeOffset? BlockModified { get; init; }

    /// <summary>When its interface last changed.</summary>
    public DateTimeOffset? InterfaceModified { get; init; }

    /// <summary>When its data last changed.</summary>
    public DateTimeOffset? DataModified { get; init; }

    /// <summary>When it was last loaded.</summary>
    public DateTimeOffset? LastLoaded { get; init; }

    /// <summary>The title, by language tag such as <c>en-US</c>.</summary>
    public required IReadOnlyDictionary<string, string> Title { get; init; }

    /// <summary>The comment, by language tag.</summary>
    public required IReadOnlyDictionary<string, string> Comment { get; init; }

    /// <summary>The author of the header.</summary>
    public string? Author { get; init; }

    /// <summary>The family of the header.</summary>
    public string? Family { get; init; }

    /// <summary>The user-defined id of the header.</summary>
    public string? UserDefinedId { get; init; }

    /// <summary>The version of the header.</summary>
    public string? Version { get; init; }

    /// <summary>The kind of a data block, such as <c>global</c>, <c>instance</c>, <c>udt</c> or <c>technology_object</c>.</summary>
    public string? DbKind { get; init; }

    /// <summary>The name of the FB or UDT a data block is declared with.</summary>
    public string? DbTypeName { get; init; }

    /// <summary>The number of the FB a data block is an instance of.</summary>
    public int? DbTypeNumber { get; init; }

    /// <summary>Whether it is a block of a safety program.</summary>
    public bool IsFailsafe { get; init; }
}

/// <summary>Whether the CPU runs its program.</summary>
public enum CpuState {
    /// <summary>The CPU reports another state, or none the client knows.</summary>
    Unknown,

    /// <summary>RUN.</summary>
    Run,

    /// <summary>STOP.</summary>
    Stop,
}

/// <summary>What the CPU reports about itself. A property is null when the PLC refused to tell or left the record empty.</summary>
/// <param name="OrderNumber">The order number, such as <c>6ES7 512-1SK01-0AB0</c>.</param>
/// <param name="SerialNumber">The serial number.</param>
/// <param name="HardwareRevision">The hardware revision.</param>
/// <param name="Firmware">The firmware version, such as <c>V2.9.4</c>.</param>
/// <param name="PlantDesignation">The plant designation typed in TIA Portal.</param>
/// <param name="Location">The location typed in TIA Portal.</param>
/// <param name="InstallationDate">The installation date typed in TIA Portal.</param>
/// <param name="AdditionalInformation">The additional information typed in TIA Portal.</param>
/// <param name="ModuleName">The name of the module.</param>
public sealed record CpuIdentification(string? OrderNumber, string? SerialNumber, int? HardwareRevision, string? Firmware,
        string? PlantDesignation, string? Location, string? InstallationDate, string? AdditionalInformation, string? ModuleName);

/// <summary>What <see cref="S7CommPlusClient.SubscribeAsync(IReadOnlyList{SubscriptionItem}, SubscriptionOptions?, CancellationToken)"/> asks the PLC to watch.</summary>
/// <param name="AccessArea">The access area; see <see cref="Tag.AccessArea"/>.</param>
/// <param name="Lids">The path of LIDs; see <see cref="Tag.Lids"/>.</param>
public sealed record SubscriptionItem(uint AccessArea, IReadOnlyList<uint> Lids) {
    /// <summary>
    /// The key of the value in <see cref="SubscriptionNotification.Values"/>; 0 gives the item its position in the list,
    /// from 1.
    /// </summary>
    public uint ReferenceId { get; init; }

    /// <summary>The attribute of the area to watch; null for the values of the data block or area.</summary>
    public uint? AccessSubArea { get; init; }

    /// <summary>The symbol checksum the PLC must have; 0 for no check.</summary>
    public uint SymbolCrc { get; init; }

    /// <summary>An item that watches a tag.</summary>
    public static SubscriptionItem FromTag(Tag tag) => new(tag.AccessArea, tag.Lids);

    /// <summary>An item from a <see cref="Tag.AccessSequence"/>, such as <c>8A0E0007.A.2</c>.</summary>
    public static SubscriptionItem FromAccessSequence(string accessSequence) {
        uint[] address = Tag.ParseAccessSequence(accessSequence);
        return new SubscriptionItem(address[0], address[1..]);
    }
}

/// <summary>How the PLC sends the notifications of a subscription, and how many the client keeps.</summary>
public sealed record SubscriptionOptions {
    /// <summary>The time between two notifications (100 ms).</summary>
    public TimeSpan CycleTime { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How many notifications the PLC may send before the client allows more (10); -1 is no limit.</summary>
    public int CreditLimit { get; init; } = 10;

    /// <summary>How many more the client allows each time (5).</summary>
    public int CreditStep { get; init; } = 5;

    /// <summary>How many unread notifications the client keeps (100); a new one then drops the oldest.</summary>
    public int QueueSize { get; init; } = 100;
}

/// <summary>What changed in the variables of a subscription.</summary>
/// <param name="SubscriptionId">The subscription.</param>
/// <param name="SequenceNumber">The PLC's count of the notifications of the subscription.</param>
/// <param name="Values">The new values as raw big-endian bytes, by <see cref="SubscriptionItem.ReferenceId"/>.</param>
/// <param name="Errors">The status of the items the PLC could not read, by reference id.</param>
public sealed record SubscriptionNotification(uint SubscriptionId, uint SequenceNumber, IReadOnlyDictionary<uint, byte[]> Values,
        IReadOnlyDictionary<uint, int> Errors);

/// <summary>What the client counted for a subscription.</summary>
/// <param name="SubscriptionId">The subscription.</param>
/// <param name="Queued">How many notifications wait to be read.</param>
/// <param name="Dropped">How many it dropped: the queue was full, or they came from before the subscription.</param>
/// <param name="Missed">How many never came, from the gaps in the sequence numbers.</param>
public sealed record SubscriptionDiagnostics(uint SubscriptionId, int Queued, long Dropped, long Missed);

/// <summary>A subscription that ended with its session; <see cref="S7CommPlusClient.ResubscribeAsync"/> makes it again.</summary>
/// <param name="SubscriptionId">The id it had.</param>
/// <param name="Items">What it watched.</param>
/// <param name="Options">Its options.</param>
public sealed record LostSubscription(uint SubscriptionId, IReadOnlyList<SubscriptionItem> Items, SubscriptionOptions Options);

/// <summary>What <see cref="S7CommPlusClient.ResubscribeAsync"/> did.</summary>
/// <param name="Restored">The new id of each subscription it made again, by the old one.</param>
/// <param name="Failed">Why it could not make the others, by their old id. They stay lost, for another try.</param>
public sealed record ResubscribeResult(IReadOnlyDictionary<uint, uint> Restored, IReadOnlyDictionary<uint, S7CommPlusException> Failed);

/// <summary>What <see cref="S7CommPlusClient.SubscribeAlarmsAsync"/> asks the PLC for.</summary>
/// <remarks>An S7-1200 refuses a choice of languages or domains, so both must be null there.</remarks>
public sealed record AlarmSubscriptionOptions {
    /// <summary>The languages of the texts, as Windows LCIDs such as 1033 for <c>en-US</c>; null for all.</summary>
    public IReadOnlyCollection<int>? Languages { get; init; }

    /// <summary>The alarm domains; null for all.</summary>
    public IReadOnlyCollection<int>? Domains { get; init; }

    /// <summary>How many notifications the PLC may send (10); -1 is no limit.</summary>
    public int CreditLimit { get; init; } = 10;
}

/// <summary>Whether an alarm came or went.</summary>
public enum AlarmState {
    /// <summary>The PLC did not say.</summary>
    Unknown,

    /// <summary>The alarm came.</summary>
    Coming,

    /// <summary>The alarm went.</summary>
    Going,
}

/// <summary>The texts of an alarm in one language, with its associated values filled in.</summary>
/// <param name="Text">The alarm text.</param>
/// <param name="InfoText">The info text.</param>
/// <param name="AdditionalTexts">The nine additional texts; empty where there is none.</param>
public sealed record AlarmTexts(string Text, string InfoText, IReadOnlyList<string> AdditionalTexts);

/// <summary>An alarm of the PLC.</summary>
public sealed record Alarm {
    /// <summary>The id of the alarm on the CPU.</summary>
    public required ulong CpuAlarmId { get; init; }

    /// <summary>The name of the alarm object.</summary>
    public string? Name { get; init; }

    /// <summary>Whether it came or went.</summary>
    public required AlarmState State { get; init; }

    /// <summary>When it came or went, by the PLC clock.</summary>
    public DateTimeOffset? Timestamp { get; init; }

    /// <summary>When it was acknowledged, by the PLC clock.</summary>
    public DateTimeOffset? Acknowledged { get; init; }

    /// <summary>The number of its domain.</summary>
    public long Domain { get; init; }

    /// <summary>The number of its message type.</summary>
    public long MessageType { get; init; }

    /// <summary>The PLC's count of alarm changes.</summary>
    public long SequenceCounter { get; init; }

    /// <summary>The PLC's bit field of all states of the alarm, not decoded.</summary>
    public long AllStatesInfo { get; init; }

    /// <summary>The HMI information as the PLC sent it; <see cref="Display"/> has it decoded.</summary>
    public required byte[] HmiInfo { get; init; }

    /// <summary><see cref="HmiInfo"/> decoded; null when it is cut short or has an unknown layout.</summary>
    public AlarmDisplay? Display => AlarmDisplay.Decode(HmiInfo);

    /// <summary>The raw associated values.</summary>
    public required IReadOnlyList<byte[]> AssociatedValues { get; init; }

    /// <summary>The texts by language, a Windows LCID such as 1033 for <c>en-US</c>.</summary>
    public required IReadOnlyDictionary<int, AlarmTexts> Texts { get; init; }
}

/// <summary>
/// What an alarm tells a display. The properties after the priority are null when the PLC sends an older layout without
/// them.
/// </summary>
/// <param name="SyntaxId">The layout: 256 up to the priority, 258 and more with every property.</param>
/// <param name="Version">The version of the layout.</param>
/// <param name="ClientAlarmId">The number TIA Portal gives the alarm.</param>
/// <param name="Priority">The priority.</param>
/// <param name="AlarmClass">The id of its <see cref="S7CommPlus.AlarmClass"/>, such as 34 for "No Acknowledgement".</param>
/// <param name="Producer">The kind of producer, such as 5 for a motion control alarm.</param>
/// <param name="GroupId">The acknowledgement group.</param>
/// <param name="Flags">Flags of unknown meaning.</param>
public sealed record AlarmDisplay(int SyntaxId, int Version, uint ClientAlarmId, int Priority, int? AlarmClass, int? Producer,
        int? GroupId, int? Flags) {
    internal static AlarmDisplay? Decode(byte[] data) {
        if (data.Length < 9) {
            return null;
        }
        int syntaxId = BinaryPrimitives.ReadUInt16BigEndian(data);
        bool all = syntaxId >= 258;
        if (syntaxId < 256 || all && data.Length < 17) {
            return null;
        }
        return new AlarmDisplay(syntaxId, BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)),
                BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)), data[8],
                all ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(12)) : null, all ? data[14] : null, all ? data[15] : null,
                all ? data[16] : null);
    }
}

/// <summary>An alarm the PLC can raise, with its texts in one language. Their tokens are not filled in.</summary>
/// <param name="CpuAlarmId">As <see cref="Alarm.CpuAlarmId"/>.</param>
/// <param name="Language">The language of the texts, as a Windows LCID.</param>
/// <param name="Texts">The texts.</param>
public sealed record ConfiguredAlarm(ulong CpuAlarmId, int Language, AlarmTexts Texts);

/// <summary>An alarm class of the TIA Portal project.</summary>
/// <param name="Id">The id alarms use for it; see <see cref="AlarmDisplay.AlarmClass"/>.</param>
/// <param name="Name">Its name.</param>
/// <param name="Priority">Its priority; null when the PLC does not say.</param>
/// <param name="Acknowledge">Whether its alarms must be acknowledged; null when the PLC does not say.</param>
/// <param name="DisplayNames">Its display name by language, a Windows LCID.</param>
/// <param name="ShortNames">Its short name by language.</param>
public sealed record AlarmClass(long Id, string Name, long? Priority, bool? Acknowledge, IReadOnlyDictionary<int, string> DisplayNames,
        IReadOnlyDictionary<int, string> ShortNames);

/// <summary>Alarms that came or went.</summary>
/// <param name="SubscriptionId">The alarm subscription.</param>
/// <param name="SequenceNumber">The PLC's count of the notifications of the subscription.</param>
/// <param name="Alarms">The alarms.</param>
public sealed record AlarmNotification(uint SubscriptionId, uint SequenceNumber, IReadOnlyList<Alarm> Alarms);

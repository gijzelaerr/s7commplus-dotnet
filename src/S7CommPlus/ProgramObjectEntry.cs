namespace S7CommPlus;

/// <summary>
/// An object of the PLC program: its RelationId, class, name, the block number it sent (null
/// for objects that are not blocks), and the language, know-how protection and unlinked flag
/// when the reply carries them, and the flags of its class (<c>GetProgramObjectsAsync</c> asks only for the name and number).
/// </summary>
internal sealed record ProgramObjectEntry(long Rid, long ClassId, string Name, long? BlockNumber, long? LanguageCode, bool KnowhowProtected, bool Unlinked, long ClassFlags = 0) {
    /// <summary>An object without language, protection or unlinked flag.</summary>
    public ProgramObjectEntry(long Rid, long ClassId, string Name, long? BlockNumber)
        : this(Rid, ClassId, Name, BlockNumber, null, false, false) {
    }

    /// <summary>DB, FB, FC, OB, SFB or SFC, or null for an object that is no block.</summary>
    public string BlockType => BlockPropertiesReply.BlockTypeOf(ClassId, Rid);

    /// <summary>Whether it is a block of a safety program.</summary>
    public bool IsFailsafe => (ClassFlags & BlockPropertiesReply.FAILSAFE_CLASS_FLAG) != 0;

    /// <summary>The block language name, or null when the reply did not carry it.</summary>
    public string Language { get {
        return LanguageCode == null ? null : BlockPropertiesReply.LanguageName(LanguageCode.Value);
    } }

    /// <summary>
    /// A data block: class <c>Protocol.Ids.DB_CLASS_RID</c>, or <c>Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID</c> for a
    /// technology object's DB, and a RelationId in the DB area.
    /// </summary>
    public bool IsDatablock() {
        return (ClassId == Protocol.Ids.DB_CLASS_RID || ClassId == Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID)
            && (Rid >>> 16) == 0x8a0e;
    }

    /// <summary>The block number, or for a data block without one the low 16 bits of its RelationId.</summary>
    public long? Number { get {
        if (BlockNumber != null) {
            return BlockNumber;
        }
        return IsDatablock() ? Rid & 0xffff : null;
    } }
}

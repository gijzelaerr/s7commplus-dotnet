using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>Request payload builders, byte for byte as s7commplus builds them.</summary>
internal static class Requests {

    /// <summary>
    /// The ObjectQualifier: ParentRID RID(0), CompositionAID AID(0) and KeyQualifier UDINT. A V1
    /// session sends the key qualifier as a fixed UInt32; V2 and later as a VLQ and a zero byte
    /// (s7commplus <c>codec.encode_object_qualifier</c>).
    /// </summary>
    public static byte[] ObjectQualifier(long keyQualifier, int protocolVersion) {
        ByteWriter output = new ByteWriter().U32(Protocol.Ids.OBJECT_QUALIFIER)
                .VlqU32(Protocol.Ids.PARENT_RID).U8(0).U8(DataType.RID).U32(0)
                .VlqU32(Protocol.Ids.COMPOSITION_AID).U8(0).U8(DataType.AID).VlqU32(0)
                .VlqU32(Protocol.Ids.KEY_QUALIFIER).U8(0).U8(DataType.UDINT);
        if (protocolVersion == Protocol.V1) {
            output.U32(keyQualifier);
        } else {
            output.VlqU32(keyQualifier).U8(0);
        }
        return output.ToByteArray();
    }

    /// <summary>An ItemAddress and its field count (s7commplus <c>codec.encode_item_address</c>).</summary>
    public sealed record Address(byte[] Bytes, int FieldCount) {}

    public static Address ItemAddress(long accessArea, long accessSubArea, List<long> lids, long symbolCrc) {
        ByteWriter output = new ByteWriter().VlqU32(symbolCrc).VlqU32(accessArea).VlqU32(lids.Size() + 1L)
                .VlqU32(accessSubArea);
        foreach (long lid in lids) {
            output.VlqU32(lid);
        }
        return new Address(output.ToByteArray(), 4 + lids.Size());
    }

    /// <summary>The access area of a data block; a number outside 1 to 65535 raises <c>ArgumentException</c>.</summary>
    public static long DbArea(int dbNumber) {
        if (dbNumber < 1 || dbNumber > 0xffff) {
            throw new ArgumentException("data block numbers run from 1 to 65535, not " + dbNumber);
        }
        return Protocol.Ids.DB_ACCESS_AREA_BASE + dbNumber;
    }

    /// <summary>The classic-blob address of a byte range of a DB or a controller area.</summary>
    public static Address RangeAddress(long area, long subArea, long start, long size) {
        return ItemAddress(area, subArea, J.ListOf(Protocol.Ids.LID_OMS_STB_CLASSIC_BLOB, start, size), 0);
    }

    /// <summary>A GetMultiVariables payload for the given addresses.</summary>
    public static byte[] ReadPayload(List<Address> addresses, int qualifierVersion) {
        int fields = 0;
        foreach (Address address in addresses) {
            fields += address.FieldCount;
        }
        ByteWriter output = new ByteWriter().U32(0).VlqU32(addresses.Size()).VlqU32(fields);
        foreach (Address address in addresses) {
            output.Bytes(address.Bytes);
        }
        return output.Bytes(ObjectQualifier(0, qualifierVersion)).U32(0).ToByteArray();
    }

    /// <summary>A SetMultiVariables payload writing an encoded PValue to each address.</summary>
    public static byte[] WritePayload(List<Address> addresses, List<byte[]> values, int qualifierVersion) {
        int fields = 0;
        foreach (Address address in addresses) {
            fields += address.FieldCount;
        }
        ByteWriter output = new ByteWriter().U32(0).VlqU32(addresses.Size()).VlqU32(fields);
        foreach (Address address in addresses) {
            output.Bytes(address.Bytes);
        }
        for (int i = 0; i < values.Size(); i++) {
            output.VlqU32(i + 1L).Bytes(values.Get(i));
        }
        return output.U8(0).Bytes(ObjectQualifier(0, qualifierVersion)).U32(0).ToByteArray();
    }

    /// <summary>A BLOB PValue with root id 0, as raw byte-offset writes send any data.</summary>
    public static byte[] BlobValue(byte[] data) {
        return new ByteWriter().U8(0).U8(DataType.BLOB).VlqU32(0).VlqU32(data.Length).Bytes(data).ToByteArray();
    }

    /// <summary>
    /// The address of a symbolic (LID) item: a data block's value or, below the data block area
    /// (<c>0x8A0E0000</c>), a controller area's.
    /// </summary>
    public static Address SymbolicAddress(long accessArea, List<long> lids, long symbolCrc) {
        long subArea = accessArea >= Protocol.Ids.DB_ACCESS_AREA_BASE ? Protocol.Ids.DB_VALUE_ACTUAL
                : Protocol.Ids.CONTROLLER_AREA_VALUE_ACTUAL;
        return ItemAddress(accessArea, subArea, lids, symbolCrc);
    }

    private static int FixedSize(int datatype) {
        switch (datatype) {
            case DataType.BOOL: case DataType.USINT: case DataType.BYTE: case DataType.SINT:
                return 1;
            case DataType.UINT: case DataType.WORD: case DataType.INT:
                return 2;
            case DataType.UDINT: case DataType.DWORD: case DataType.DINT: case DataType.REAL: case DataType.RID:
            case DataType.AID:
                return 4;
            case DataType.ULINT: case DataType.LWORD: case DataType.LINT: case DataType.LREAL: case DataType.TIMESTAMP:
            case DataType.TIMESPAN:
                return 8;
            default:
                return -1;
        }
    }

    private static long BigEndian(byte[] data) {
        long value = 0;
        foreach (byte b in data) {
            value = value << 8 | b;
        }
        return value;
    }

    /// <summary>
    /// Already-serialized big-endian value bytes as a scalar PValue of <c>datatype</c>
    /// (s7commplus <c>codec.encode_pvalue_typed</c>).
    /// </summary>
    public static byte[] TypedValue(int datatype, byte[] data) {
        int size = FixedSize(datatype);
        if (size >= 0 && data.Length != size) {
            throw new ArgumentException("datatype " + datatype + " requires " + size + " encoded bytes, got " + data.Length);
        }
        if (datatype == DataType.NULL && data.Length != 0) {
            throw new ArgumentException("NULL requires an empty value");
        }
        ByteWriter output = new ByteWriter().U8(0).U8(datatype);
        if (datatype == DataType.BLOB) {
            output.VlqU32(0).VlqU32(data.Length);
        } else if (datatype == DataType.WSTRING || datatype == DataType.S7STRING) {
            output.VlqU32(data.Length);
        }
        switch (datatype) {
            case DataType.UDINT: case DataType.AID:
                output.VlqU32(BigEndian(data));
                break;
            case DataType.ULINT:
                output.VlqU64(BigEndian(data));
                break;
            case DataType.DINT:
                output.VlqI32((int) BigEndian(data));
                break;
            case DataType.LINT: case DataType.TIMESPAN:
                output.VlqI64(BigEndian(data));
                break;
            default:
                output.Bytes(data);
                break;
        }
        return output.ToByteArray();
    }

    /// <summary>Raw big-endian elements as an array PValue of fixed-size <c>element</c>.</summary>
    public static byte[] ArrayValue(int element, byte[] data) {
        int size = DataType.ArrayElementSize(element);
        if (size == 0) {
            throw new ArgumentException("arrays of datatype " + element + " are not supported for writing");
        }
        if (data.Length % size != 0) {
            throw new ArgumentException("array data must be a multiple of " + size + " bytes, got " + data.Length);
        }
        return new ByteWriter().U8(0x10).U8(element).VlqU32(data.Length / size).Bytes(data).ToByteArray();
    }

    /// <summary>An EXPLORE of an object's children with the given attributes (all when empty).</summary>
    public static byte[] ExplorePayload(long exploreId, List<long> attributes) {
        ByteWriter output = new ByteWriter().U32(exploreId).VlqU32(0).Bytes(1, 1, 0, 0).VlqU32(attributes.Size());
        foreach (long attribute in attributes) {
            output.VlqU32(attribute);
        }
        return output.U32(0).U8(0).ToByteArray();
    }

    /// <summary>GetVarSubstreamed of one address of an object (s7commplus <c>_build_get_var_substreamed_payload</c>).</summary>
    public static byte[] GetVarSubstreamedPayload(long objectId, long address) {
        return GetVarSubstreamedPayload(objectId, [address]);
    }

    private static ByteWriter SubstreamedAddress(long objectId, List<long> address) {
        ByteWriter output = new ByteWriter().U32(objectId).Bytes(0x20, DataType.UDINT).VlqU32(address.Count);
        foreach (long id in address) {
            output.VlqU32(id);
        }
        return output.Bytes(ObjectQualifier(0, Protocol.V2)).U16(1);
    }

    /// <summary>
    /// GetVarSubstreamed of an address that goes on below the variable, as TIA Portal reads the values of a data block.
    /// </summary>
    public static byte[] GetVarSubstreamedPayload(long objectId, List<long> address) {
        return SubstreamedAddress(objectId, address).U32(0).ToByteArray();
    }

    /// <summary>SetVarSubstreamed of an encoded value to such an address (s7commplus <c>_build_set_var_substreamed_payload</c>).</summary>
    public static byte[] SetVarSubstreamedPayload(long objectId, List<long> address, byte[] value) {
        return SubstreamedAddress(objectId, address).Bytes(value).U32(0).ToByteArray();
    }

    /// <summary>SetVariable of an encoded value to an address of an object (s7commplus <c>_build_set_variable_payload</c>).</summary>
    public static byte[] SetVariablePayload(long objectId, long address, byte[] value) {
        return new ByteWriter().U32(objectId).VlqU32(1).VlqU32(address).Bytes(value)
                .Bytes(ObjectQualifier(0, Protocol.V2)).U8(0).U32(0).ToByteArray();
    }

    private static byte[] WstringAttribute(long id, string text) {
        byte[] data = text.JGetBytes(Encoding.UTF8);
        return new ByteWriter().U8(Protocol.Element.ATTRIBUTE).VlqU32(id).U8(0).U8(DataType.WSTRING).VlqU32(data.Length)
                .Bytes(data).ToByteArray();
    }

    /// <summary>The CreateObject payload of the NullServerSession (s7commplus <c>_encode_create_object</c>); no role is sent when it is null.</summary>
    public static byte[] CreateObjectPayload(uint? role = null) {
        string client = "s7commplus";
        byte[] roleAttribute = role is not uint value ? []
                : new ByteWriter().U8(Protocol.Element.ATTRIBUTE).VlqU32(299).U8(0).U8(DataType.UDINT).VlqU32(value).ToByteArray();
        return new ByteWriter().U32(Protocol.Ids.OBJECT_SERVER_SESSION_CONTAINER).U8(0).U8(DataType.UDINT).VlqU32(0).U32(0)
                .U8(Protocol.Element.START_OF_OBJECT).U32(Protocol.Ids.GET_NEW_RID_ON_SERVER)
                .VlqU32(Protocol.Ids.CLASS_SERVER_SESSION).VlqU32(0).VlqU32(0)
                .Bytes(WstringAttribute(233, client))
                .Bytes(WstringAttribute(289, "1:::6.0::" + client))
                .Bytes(WstringAttribute(296, client))
                .Bytes(WstringAttribute(297, ""))
                .Bytes(WstringAttribute(298, client))
                .Bytes(roleAttribute)
                .U8(Protocol.Element.ATTRIBUTE).VlqU32(Protocol.Ids.SERVER_SESSION_CLIENT_RID).U8(0).U8(DataType.RID)
                .U32(0x80c3c901L)
                .Bytes(WstringAttribute(301, ""))
                .U8(Protocol.Element.START_OF_OBJECT).U32(Protocol.Ids.GET_NEW_RID_ON_SERVER)
                .VlqU32(Protocol.Ids.CLASS_SUBSCRIPTIONS).VlqU32(0).VlqU32(0)
                .Bytes(WstringAttribute(233, "SubscriptionContainer"))
                .U8(Protocol.Element.TERMINATING_OBJECT)
                .U8(Protocol.Element.TERMINATING_OBJECT)
                .U32(0).ToByteArray();
    }

    /// <summary>
    /// Empties element 319 (the device's PAOM string) of a ServerSessionVersion, which real PLCs
    /// refuse to get back (s7commplus <c>_strip_paom_string_in_session_version</c>).
    /// </summary>
    public static byte[] StripPaomString(byte[] version) {
        for (int i = 0; i + 4 <= version.Length; i++) {
            if ((version[i] & 0xff) == 0x82 && (version[i + 1] & 0xff) == 0x3f && version[i + 2] == 0
                    && (version[i + 3] & 0xff) == 0x15) {
                int after = i + 4;
                try {
                    Vlq.Decoded length = Vlq.DecodeUInt32(version, after);
                    long end = after + length.Consumed + length.Value;
                    if (end > version.Length) {
                        return version;
                    }
                    return ByteWriter.Concat(J.CopyOf(version, after), new byte[] {0},
                            J.CopyOfRange(version, (int) end, version.Length));
                } catch (DecodeException) {
                    return version;
                }
            }
        }
        return version;
    }

    /// <summary>
    /// The SessionSetup payload: SetMultiVariables on the session object writing the
    /// ServerSessionVersion back to attribute 306 and, for a V1 SessionKey, the SecurityKey to
    /// attribute 1830 (s7commplus <c>_build_session_setup_frame</c>).
    /// </summary>
    public static byte[] SessionSetupPayload(long sessionId, byte[] serverSessionVersion, int protocolVersion,
            byte[]? securityKey) {
        ByteWriter output = new ByteWriter().U32(sessionId);
        if (securityKey != null) {
            output.VlqU32(2).VlqU32(2).VlqU32(Protocol.Ids.SESSION_SETUP_LEGITIMATION)
                    .VlqU32(Protocol.Ids.SERVER_SESSION_VERSION).VlqU32(1).Bytes(securityKey).VlqU32(2);
        } else {
            output.VlqU32(1).VlqU32(1).VlqU32(Protocol.Ids.SERVER_SESSION_VERSION).VlqU32(1);
        }
        return output.Bytes(StripPaomString(serverSessionVersion)).U8(0).Bytes(ObjectQualifier(0, protocolVersion)).U32(0)
                .ToByteArray();
    }

    /// <summary>
    /// The SecurityKey struct (1800) of the SessionSetup: the public and session key ids and flags,
    /// and the encrypted blob (s7commplus <c>_encode_security_key_struct</c>).
    /// </summary>
    public static byte[] SecurityKeyStruct(byte[] publicKeyId, int publicKeyFlags, byte[] sessionKeyId, int symmetricKeyFlags,
            byte[] blob) {
        return new ByteWriter().U8(0).U8(DataType.STRUCT).U32(Protocol.Ids.STRUCT_SECURITY_KEY)
                .VlqU32(1801).U8(0).U8(DataType.UDINT).VlqU32(0)
                .VlqU32(1802).U8(0).U8(DataType.USINT).U8(0)
                .VlqU32(1803).Bytes(KeyDescriptor(publicKeyId, publicKeyFlags))
                .VlqU32(1804).Bytes(KeyDescriptor(sessionKeyId, symmetricKeyFlags | 0x10000))
                .VlqU32(1805).U8(0).U8(DataType.BLOB).U8(0).VlqU32(blob.Length).Bytes(blob)
                .U8(0).ToByteArray();
    }

    private static byte[] KeyDescriptor(byte[] keyId, long flags) {
        long id = 0;
        for (int i = 7; i >= 0; i--) {
            id = (id << 8) | keyId[i];
        }
        return new ByteWriter().U8(0).U8(DataType.STRUCT).U32(Protocol.Ids.SECURITY_KEY_ID)
                .VlqU32(1826).U8(0).U8(DataType.ULINT).VlqU64(id)
                .VlqU32(1827).U8(0).U8(DataType.UDINT).VlqU32(flags)
                .VlqU32(1828).U8(0).U8(DataType.UDINT).VlqU32(0)
                .U8(0).ToByteArray();
    }

    /// <summary>
    /// The SetVariable that activates a SessionKey session: address 323 = USINT 5, with the
    /// request's sequence number as key qualifier (s7commplus <c>_build_session_activate_payload</c>).
    /// </summary>
    public static byte[] SessionActivatePayload(long sessionId, int sequence) {
        return new ByteWriter().U32(sessionId).VlqU32(1).VlqU32(323).U8(0).U8(DataType.USINT).VlqU32(5)
                .Bytes(ObjectQualifier(sequence, Protocol.V1)).Bytes(new byte[3]).ToByteArray();
    }

    /// <summary>
    /// The GetVarSubstreamed that reads the V1 legitimation challenge (address 303): an S7-1200
    /// layout with the sequence number as key qualifier, else the general one
    /// (s7commplus <c>_build_v1_get_var_substreamed_payload</c>).
    /// </summary>
    public static byte[] V1GetVarSubstreamedPayload(bool s71200, long sessionId, long address, int sequence) {
        if (s71200) {
            return new ByteWriter().U32(sessionId).U8(0x20).U8(DataType.UDINT).VlqU32(1).VlqU32(address)
                    .Bytes(ObjectQualifier(sequence, Protocol.V1)).VlqU32(1).Bytes(new byte[3]).ToByteArray();
        }
        return GetVarSubstreamedPayload(sessionId, address);
    }

    /// <summary>The SetVarSubstreamed that writes the V1 legitimation blob to address 1846 (s7commplus <c>_build_v1_legitimation_payload</c>).</summary>
    public static byte[] V1LegitimationPayload(long sessionId, byte[] blob) {
        return new ByteWriter().U32(sessionId).U8(0x20).U8(4).U8(1).VlqU32(Protocol.Ids.LEGITIMATE)
                .Bytes(ObjectQualifier(1, Protocol.V1)).U8(0).U8(DataType.BLOB).U8(0).VlqU32(blob.Length).Bytes(blob)
                .U32(0).ToByteArray();
    }

    /// <summary>An element of a struct value: its key, its datatype and where its value starts and ends.</summary>
    private readonly record struct StructElement(long Key, int Datatype, int ValueStart, int End);

    /// <summary>
    /// The elements of a struct value, up to the terminator, an element whose length cannot be told,
    /// or damage (s7commplus <c>iter_struct_elements</c>).
    /// </summary>
    private static List<StructElement> StructElements(byte[] structValue) {
        List<StructElement> elements = new List<StructElement>();
        if (structValue.Length < 2 || structValue[1] != DataType.STRUCT) {
            return elements;
        }
        int offset = 6;
        try {
            while (offset < structValue.Length) {
                Vlq.Decoded key = Vlq.DecodeUInt32(structValue, offset);
                offset += key.Consumed;
                if (key.Value == 0 || offset + 2 > structValue.Length || (structValue[offset] & 0x10) != 0) {
                    break;
                }
                int datatype = structValue[offset + 1];
                int valueStart = offset + 2;
                Vlq.Decoded value = Vlq.DecodeUInt32(structValue, valueStart);
                long end = valueStart + value.Consumed;
                if (datatype == DataType.WSTRING || datatype == DataType.BLOB || datatype == DataType.S7STRING) {
                    end += value.Value;
                    if (end > structValue.Length) {
                        break;
                    }
                } else if (datatype != DataType.UDINT) {
                    break;
                }
                offset = (int) end;
                elements.Add(new StructElement(key.Value, datatype, valueStart, offset));
            }
        } catch (DecodeException) {
            // keep what decoded
        }
        return elements;
    }

    /// <summary>
    /// PLCSIM accepts the post-SessionKey legitimation only with a real PLC's values in elements
    /// 315..318 of the echoed ServerSessionVersion (s7commplus <c>_patch_plcsim_server_session_version</c>).
    /// </summary>
    public static byte[] PatchPlcsimSessionVersion(byte[] structValue) {
        ByteWriter output = new ByteWriter();
        int cursor = 0;
        foreach (StructElement element in StructElements(structValue)) {
            byte[] replacement;
            if (element.Key == 315 || element.Key == 316) {
                replacement = new byte[] {(byte) 0x84, 0x00};
            } else if (element.Key == 317 || element.Key == 318) {
                replacement = new byte[] {(byte) 0x84, (byte) 0x81, (byte) 0x82, 0x40};
            } else {
                continue;
            }
            output.Bytes(J.CopyOfRange(structValue, cursor, element.ValueStart)).Bytes(replacement);
            cursor = element.End;
        }
        return output.Bytes(J.CopyOfRange(structValue, cursor, structValue.Length)).ToByteArray();
    }

    /// <summary>The SystemOMS an older engineering tool echoes (s7commplus <c>LEGACY_SYSTEM_OMS</c>).</summary>
    private const int LegacySystemOms = 704;

    /// <summary>
    /// The ServerSessionVersion a V1 SessionKey session with a password echoes: a SystemOMS (element
    /// 315) above 704 lowered to it, every other byte kept (s7commplus
    /// <c>_downgrade_system_oms_in_session_version</c>). A CPU 1214C on FW V4.7 reports 897 and refuses the
    /// password of a session that echoes it (gijzelaerr/s7commplus-python#353, seen on that CPU only).
    /// </summary>
    public static byte[] LegacySystemOmsEcho(byte[] structValue) {
        foreach (StructElement element in StructElements(structValue)) {
            if (element.Key != 315) {
                continue;
            }
            if (element.Datatype != DataType.UDINT
                    || Vlq.DecodeUInt32(structValue, element.ValueStart).Value <= LegacySystemOms) {
                return structValue;
            }
            return new ByteWriter().Bytes(J.CopyOfRange(structValue, 0, element.ValueStart)).VlqU32(LegacySystemOms)
                    .Bytes(J.CopyOfRange(structValue, element.End, structValue.Length)).ToByteArray();
        }
        return structValue;
    }
}

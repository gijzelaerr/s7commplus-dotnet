using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// A CreateObject reply payload (after the 10-byte response header): the return value, the object
/// ids (the first is the session, the second its subscription container) and the session
/// attributes scanned from the object tree, as s7commplus <c>parse_create_object_attributes</c>
/// finds them:
///
///
///   306 ServerSessionVersion: the raw typed value, echoed back in the session setup;
///   233: a <c>FF:HHHHHHHHHHHHHHHH</c> public-key fingerprint (V1 SessionKey PLCs);
///   303: a 20-byte session challenge as a USINT array (V1 SessionKey PLCs);
///   299 and 305: the ServerSession role and roles.
/// </summary>
internal sealed record CreateObjectReply(long ReturnValue, List<long> ObjectIds, byte[] ServerSessionVersion, string PublicKeyFingerprint, byte[] SessionChallenge, long? ServerSessionRole, long? ServerSessionRoles) {

    public static CreateObjectReply Decode(byte[] payload) {
        ByteReader input = new ByteReader(payload);
        long ReturnValue = input.VlqU64();
        int count = input.AtEnd() ? 0 : input.U8();
        List<long> ids = new();
        for (int i = 0; i < count; i++) {
            ids.Add(input.VlqU32());
        }
        byte[] version = null;
        string fingerprint = null;
        byte[] challenge = null;
        long? role = null;
        long? roles = null;
        int offset = input.Offset;
        while (offset < payload.Length) {
            int tag = payload[offset] & 0xff;
            if (tag == Protocol.Element.ATTRIBUTE) {
                offset++;
                if (offset >= payload.Length) {
                    break;
                }
                Vlq.Decoded id = Vlq.DecodeUInt32(payload, offset);
                offset += id.Consumed;
                if (offset + 2 > payload.Length) {
                    break;
                }
                int flags = payload[offset] & 0xff;
                int datatype = payload[offset + 1] & 0xff;
                if (id.Value == Protocol.Ids.SERVER_SESSION_VERSION) {
                    int end = SkipTypedValue(payload, offset + 2, datatype, flags);
                    version = J.CopyOfRange(payload, offset, Math.Min(end, payload.Length));
                    offset = end;
                } else if (id.Value == Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME && datatype == DataType.WSTRING) {
                    offset += 2;
                    Vlq.Decoded length = Vlq.DecodeUInt32(payload, offset);
                    offset += length.Consumed;
                    int end = (int) Math.Min(payload.Length, offset + length.Value);
                    string text = Legitimation.StrictUtf8(J.CopyOfRange(payload, offset, end));
                    offset = end;
                    if (text != null && text.CodePoints().Length == 19 && text[2] == ':') {
                        fingerprint = text;
                    }
                } else if (id.Value == 303 && challenge == null) {
                    offset += 2;
                    if ((flags & 0x10) != 0 && datatype == DataType.USINT) {
                        Vlq.Decoded length = Vlq.DecodeUInt32(payload, offset);
                        offset += length.Consumed;
                        int end = (int) Math.Min(payload.Length, offset + length.Value);
                        challenge = J.CopyOfRange(payload, offset, end);
                        offset = end;
                    } else {
                        offset = SkipTypedValue(payload, offset, datatype, flags);
                    }
                } else if ((id.Value == 299 || id.Value == 305) && datatype == DataType.UDINT && (flags & 0x10) == 0) {
                    offset += 2;
                    Vlq.Decoded value;
                    try {
                        value = Vlq.DecodeUInt32(payload, offset);
                    } catch (DecodeException) {
                        break;
                    }
                    offset += value.Consumed;
                    if (id.Value == 299) {
                        role = value.Value;
                    } else {
                        roles = value.Value;
                    }
                } else {
                    offset = SkipTypedValue(payload, offset + 2, datatype, flags);
                }
            } else if (tag == Protocol.Element.START_OF_OBJECT) {
                offset++;
                if (offset + 4 > payload.Length) {
                    break;
                }
                offset += 4;
                for (int i = 0; i < 3; i++) {
                    offset += Vlq.DecodeUInt32(payload, offset).Consumed;
                }
            } else {
                offset++;
            }
        }
        return new CreateObjectReply(ReturnValue, ids, version, fingerprint, challenge, role, roles);
    }

    private static bool PackedStruct(long id) {
        return (id > 0x90000000L && id < 0x9fffffffL) || (id > 0x02000000L && id < 0x02ffffffL);
    }

    private static int VlqElementSkip(byte[] data, int offset, int datatype) {
        switch (datatype) {
            case DataType.ULINT:
                return Vlq.DecodeUInt64(data, offset).Consumed;
            case DataType.LINT: case DataType.TIMESPAN:
                return Vlq.DecodeInt64(data, offset).Consumed;
            case DataType.DINT:
                return Vlq.DecodeInt32(data, offset).Consumed;
            default:
                return Vlq.DecodeUInt32(data, offset).Consumed;
        }
    }

    private static int ArraySize(int datatype) {
        switch (datatype) {
            case DataType.BOOL: case DataType.USINT: case DataType.BYTE: case DataType.SINT:
                return 1;
            case DataType.UINT: case DataType.WORD: case DataType.INT:
                return 2;
            case DataType.REAL: case DataType.DWORD: case DataType.RID:
                return 4;
            case DataType.LREAL: case DataType.TIMESTAMP: case DataType.LWORD:
                return 8;
            default:
                return 0;
        }
    }

    private static int SkipBlob(byte[] data, int offset) {
        ByteReader input = new ByteReader(data, offset, data.Length);
        PValue.DecodeBlobBody(input);
        return input.Offset;
    }

    /// <summary>Best-effort skip of a typed value (s7commplus <c>codec.skip_typed_value</c>); returns the new offset.</summary>
    internal static int SkipTypedValue(byte[] data, int offset, int datatype, int flags) {
        int kind = flags & 0x70;
        if (kind == 0x40) {
            if (datatype != DataType.BLOB && datatype != DataType.WSTRING) {
                return offset;
            }
            ByteReader input = new ByteReader(data, offset, data.Length);
            while (true) {
                if (input.VlqU32() == 0) {
                    return input.Offset;
                }
                PValue.DecodeBody(datatype, input);
            }
        }
        if (kind == 0x10 || kind == 0x20) {
            if (offset >= data.Length) {
                return offset;
            }
            Vlq.Decoded count = Vlq.DecodeUInt32(data, offset);
            offset += count.Consumed;
            if (datatype == DataType.BLOB) {
                for (long i = 0; i < count.Value; i++) {
                    offset = SkipBlob(data, offset);
                }
                return offset;
            }
            int size = ArraySize(datatype);
            if (size > 0) {
                return (int) Math.Min(int.MaxValue, offset + count.Value * size);
            }
            for (long i = 0; i < count.Value && offset < data.Length; i++) {
                offset += VlqElementSkip(data, offset, datatype);
            }
            return offset;
        }
        if (kind != 0) {
            return offset;
        }
        switch (datatype) {
            case DataType.NULL:
                return offset;
            case DataType.BOOL: case DataType.USINT: case DataType.BYTE: case DataType.SINT:
                return offset + 1;
            case DataType.UINT: case DataType.WORD: case DataType.INT:
                return offset + 2;
            case DataType.UDINT: case DataType.AID:
                return offset + Vlq.DecodeUInt32(data, offset).Consumed;
            case DataType.DINT:
                return offset + Vlq.DecodeInt32(data, offset).Consumed;
            case DataType.ULINT: case DataType.LINT: case DataType.TIMESPAN:
                return offset + Vlq.DecodeUInt64(data, offset).Consumed;
            case DataType.DWORD: case DataType.REAL: case DataType.RID:
                return offset + 4;
            case DataType.LWORD: case DataType.LREAL: case DataType.TIMESTAMP:
                return offset + 8;
            case DataType.BLOB:
                return SkipBlob(data, offset);
            case DataType.WSTRING: case DataType.S7STRING: {
                Vlq.Decoded length = Vlq.DecodeUInt32(data, offset);
                return (int) Math.Min(int.MaxValue, offset + length.Consumed + length.Value);
            }
            case DataType.STRUCT: {
                if (offset + 4 > data.Length) {
                    return data.Length;
                }
                long id = ((data[offset] & 0xffL) << 24) | ((data[offset + 1] & 0xffL) << 16) | ((data[offset + 2] & 0xffL) << 8)
                        | (data[offset + 3] & 0xffL);
                offset += 4;
                if (PackedStruct(id)) {
                    offset += 8;
                    Vlq.Decoded transport = Vlq.DecodeUInt32(data, offset);
                    offset += transport.Consumed;
                    Vlq.Decoded count = Vlq.DecodeUInt32(data, offset);
                    offset += count.Consumed;
                    if ((transport.Value & 0x400) != 0) {
                        count = Vlq.DecodeUInt32(data, offset);
                        offset += count.Consumed;
                    }
                    return (int) Math.Min(int.MaxValue, offset + count.Value);
                }
                while (offset < data.Length) {
                    if (data[offset] == 0) {
                        offset++;
                        break;
                    }
                    offset += Vlq.DecodeUInt32(data, offset).Consumed;
                    if (offset + 2 > data.Length) {
                        break;
                    }
                    int subFlags = data[offset] & 0xff;
                    int subType = data[offset + 1] & 0xff;
                    offset = SkipTypedValue(data, offset + 2, subType, subFlags);
                }
                return offset;
            }
            default:
                return offset;
        }
    }
}

using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>Reply payload parsers, following s7commplus <c>client.py</c>.</summary>
internal static class Replies {
    private static readonly Logger LOG = Logger.GetLogger(typeof(Replies));
    /// <summary>An S7-1200 wraps a single BOOL or USINT in <c>[value 00 | 00 04 00 00 00 00]</c>.</summary>
    private static readonly byte[] SCALAR_SUFFIX = {0x00, 0x04, 0x00, 0x00, 0x00, 0x00};

    /// <summary>Block.KnowhowProtected.</summary>
    internal const long BLOCK_KNOWHOW_PROTECTED = 0x9dc;
    /// <summary>Block.Unlinked.</summary>
    internal const long BLOCK_UNLINKED = 0x9df;


    /// <summary>Raises when a payload's leading return value is not 0.</summary>
    public static int CheckReturnValue(byte[] reply, string operation) {
        Vlq.Decoded value;
        try {
            value = Vlq.DecodeUInt64(reply, 0);
        } catch (DecodeException e) {
            throw new S7CommPlusException(operation + ": truncated ReturnValue", e);
        }
        if (value.Value != 0) {
            ReturnValue decoded = ReturnValue.Of(value.Value);
            string message = operation + " failed: PLC returned " + decoded;
            if (decoded.Failed && decoded.Source == 0 && decoded.Code == ReturnValue.SERVICE_ACCESS_DENIED) {
                message += ". The session's access level does not allow it; log in with a password that grants this access";
            }
            throw new S7CommPlusReturnValueException(message, (ulong) value.Value);
        }
        return value.Consumed;
    }

    /// <summary>
    /// The values of a GetMultiVariables reply for <c>count</c> items, null for an item the PLC
    /// could not read (s7commplus <c>_db_read_values</c> and <c>_parse_read_response</c>). An item
    /// answered both with an empty value and an error counts as an error; an answer that does not
    /// account for every item exactly once raises.
    /// </summary>
    public static List<byte[]> ReadValues(byte[] reply, int count) {
        if (reply.Length == SCALAR_SUFFIX.Length + 2 && reply[1] == 0
                && J.ArrayEquals(J.CopyOfRange(reply, 2, reply.Length), SCALAR_SUFFIX) && count == 1) {
            List<byte[]> single = new();
            single.Add(new byte[] {reply[0]});
            return single;
        }
        try {
            Vlq.Decoded returnValue = Vlq.DecodeUInt64(reply, 0);
            List<byte[]> results;
            if (returnValue.Value == 0) {
                results = ReadItems(reply, returnValue.Consumed, count);
            } else {
                try {
                    results = ReadItems(reply, returnValue.Consumed, count);
                } catch (Exception e) when (e is DecodeException || e is S7CommPlusException) {
                    results = new();
                }
                if (!results.Contains(null)) {
                    LOG.Severe(J.Format("Read: PLC returned error 0x%X", returnValue.Value));
                    results = new();
                    for (int i = 0; i < count; i++) {
                        results.Add(null);
                    }
                    return results;
                }
            }
            if (results.Size() != count) {
                throw new S7CommPlusException("Multi-read failed: PLC returned " + results.Size() + " of " + count + " items");
            }
            return results;
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed read response: " + e.Message, e);
        }
    }

    private static List<byte[]> ReadItems(byte[] reply, int offset, int count) {
        Dictionary<long, byte[]> values = new();
        while (offset < reply.Length) {
            Vlq.Decoded item = Vlq.DecodeUInt32(reply, offset);
            offset += item.Consumed;
            if (item.Value == 0) {
                break;
            }
            RawValues.Decoded value = RawValues.Decode(reply, offset);
            offset += value.Consumed;
            if (item.Value > count || values.ContainsKey(item.Value)) {
                throw new S7CommPlusException("Multi-read failed: unexpected or duplicate item " + item.Value);
            }
            values.Put(item.Value, value.Bytes);
        }
        Dictionary<long, long> errors = new();
        while (offset < reply.Length) {
            Vlq.Decoded item = Vlq.DecodeUInt32(reply, offset);
            offset += item.Consumed;
            if (item.Value == 0) {
                break;
            }
            Vlq.Decoded error = Vlq.DecodeUInt64(reply, offset);
            offset += error.Consumed;
            byte[] value = values.Get(item.Value);
            bool duplicate = errors.ContainsKey(item.Value) || (value != null && value.Length > 0);
            if (item.Value > count || duplicate) {
                throw new S7CommPlusException("Multi-read failed: unexpected or duplicate item " + item.Value);
            }
            errors.Put(item.Value, error.Value);
        }
        HashSet<long> answered = new(values.Keys);
        answered.AddAll(errors.KeySet());
        if (answered.Size() != count) {
            throw new S7CommPlusException("Multi-read failed: PLC answered " + answered.Size() + " of " + count + " items");
        }
        List<byte[]> results = new();
        for (long i = 1; i <= count; i++) {
            results.Add(errors.ContainsKey(i) ? null : values.Get(i));
        }
        return results;
    }

    /// <summary>
    /// The per-item errors of a SetMultiVariables reply, numbered from 1, or null when the PLC
    /// refused the request as a whole (s7commplus <c>_write_errors_or_refusal</c>).
    /// </summary>
    public static Dictionary<long, long> WriteErrors(byte[] reply, int count) {
        try {
            Vlq.Decoded returnValue = Vlq.DecodeUInt64(reply, 0);
            if (returnValue.Value == 0) {
                return WriteErrorList(reply, returnValue.Consumed, count);
            }
            ReturnValue decoded = ReturnValue.Of(returnValue.Value);
            if (decoded.Source != 0 || decoded.Code != ReturnValue.SERVICE_EXECUTED_WITH_PARTIAL_ERROR) {
                return null;
            }
            Dictionary<long, long> errors;
            try {
                errors = WriteErrorList(reply, returnValue.Consumed, count);
            } catch (DecodeException) {
                return null;
            }
            return errors.IsEmpty() ? null : errors;
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed write response: " + e.Message, e);
        }
    }

    private static Dictionary<long, long> WriteErrorList(byte[] reply, int offset, int count) {
        Dictionary<long, long> errors = new();
        while (offset < reply.Length) {
            Vlq.Decoded item = Vlq.DecodeUInt32(reply, offset);
            offset += item.Consumed;
            if (item.Value == 0) {
                break;
            }
            Vlq.Decoded error = Vlq.DecodeUInt64(reply, offset);
            offset += error.Consumed;
            if (item.Value > count || errors.ContainsKey(item.Value)) {
                throw new S7CommPlusException("Multi-write failed: unexpected or duplicate item " + item.Value);
            }
            errors.Put(item.Value, error.Value);
        }
        return errors;
    }

    /// <summary>Raises unless the PLC wrote every item.</summary>
    public static void CheckWrite(byte[] reply, int count) {
        Dictionary<long, long> errors = WriteErrors(reply, count);
        if (errors == null) {
            long value = 0;
            try {
                value = Vlq.DecodeUInt64(reply, 0).Value;
            } catch (DecodeException) {
                // reported below
            }
            throw new S7CommPlusReturnValueException("Write failed with return value " + ReturnValue.Of(value), (ulong) value);
        }
        if (errors.Count != 0) {
            StringBuilder text = new StringBuilder("Write failed:");
            foreach (KeyValuePair<long, long> entry in errors.EntrySet()) {
                text.Append(J.Format(" item %d: error 0x%X;", entry.GetKey(), entry.GetValue()));
            }
            throw new S7CommPlusException(text.ToString());
        }
    }

    /// <summary>
    /// An object name such as a block name (s7commplus <c>decode_object_name</c>, issue #325):
    /// UTF-16BE when it holds a zero byte, else UTF-8, or Latin-1 when it is not valid UTF-8; trailing
    /// NULs removed.
    /// </summary>
    internal static string BlockName(byte[] value) {
        bool wide = false;
        foreach (byte b in value) {
            if (b == 0) {
                wide = true;
                break;
            }
        }
        string name;
        if (wide) {
            name = J.NewString(value, Encoding.BigEndianUnicode);
        } else {
            name = Legitimation.StrictUtf8(value);
            if (name == null) {
                name = J.NewString(value, Encoding.Latin1);
            }
        }
        int end = name.Length;
        while (end > 0 && name[end - 1] == 0) {
            end--;
        }
        return name.JSubstring(0, end);
    }

    /// <summary>
    /// The objects of an EXPLORE reply's object tree, each listed when it closes (s7commplus
    /// <c>_parse_program_objects</c>). The walk stops at the first value it cannot decode.
    /// </summary>
    public static List<ProgramObjectEntry> ProgramObjects(byte[] reply) {
        List<ProgramObjectEntry> objects = new();
        LinkedList<object[]> stack = new();
        try {
            int offset = reply.Length > 0 ? Vlq.DecodeUInt64(reply, 0).Consumed : 0;
            while (offset < reply.Length) {
                int tag = reply[offset] & 0xff;
                if (tag == Protocol.Element.START_OF_OBJECT) {
                    offset++;
                    if (offset + 4 > reply.Length) {
                        break;
                    }
                    long rid = ((reply[offset] & 0xffL) << 24) | ((reply[offset + 1] & 0xffL) << 16)
                            | ((reply[offset + 2] & 0xffL) << 8) | (reply[offset + 3] & 0xffL);
                    offset += 4;
                    Vlq.Decoded classId = Vlq.DecodeUInt32(reply, offset);
                    offset += classId.Consumed;
                    Vlq.Decoded classFlags = Vlq.DecodeUInt32(reply, offset);
                    offset += classFlags.Consumed;
                    offset += Vlq.DecodeUInt32(reply, offset).Consumed;
                    stack.Push(new object[] {rid, classId.Value, "", null, null, false, false, classFlags.Value});
                } else if (tag == Protocol.Element.TERMINATING_OBJECT) {
                    offset++;
                    if (stack.Count != 0) {
                        object[] o = stack.Pop();
                        objects.Add(new ProgramObjectEntry((long) o[0], (long) o[1], (string) o[2], (long?) o[3], (long?) o[4],
                                (bool) o[5], (bool) o[6], (long) o[7]));
                    }
                } else if (tag == Protocol.Element.ATTRIBUTE) {
                    offset++;
                    Vlq.Decoded id = Vlq.DecodeUInt32(reply, offset);
                    offset += id.Consumed;
                    int start = offset;
                    RawValues.Decoded value;
                    try {
                        value = RawValues.Decode(reply, offset);
                    } catch (DecodeException) {
                        LOG.Warning("EXPLORE reply has an undecodable value of attribute " + id.Value + " at offset "
                                + start + "; object list is partial");
                        break;
                    }
                    int flags = reply[start] & 0xff;
                    int datatype = reply[start + 1] & 0xff;
                    offset = start + value.Consumed;
                    if (stack.IsEmpty()) {
                        continue;
                    }
                    byte[] bytes = value.Bytes;
                    bool scalar = (flags & 0x10) == 0;
                    if (id.Value == Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME) {
                        stack.Peek()[2] = BlockName(bytes);
                    } else if (id.Value == BlockPropertiesReply.BLOCK_BLOCK_LANGUAGE) {
                        // a fixed-width USINT or UINT by firmware, never a VLQ
                        if (scalar && datatype == DataType.USINT && bytes.Length >= 1) {
                            stack.Peek()[4] = (long) (bytes[0] & 0xff);
                        } else if (scalar && (datatype == DataType.UINT || datatype == DataType.WORD) && bytes.Length >= 2) {
                            stack.Peek()[4] = (long) ((bytes[0] & 0xff) << 8 | (bytes[1] & 0xff));
                        }
                    } else if (id.Value == BLOCK_KNOWHOW_PROTECTED) {
                        // A WORD, 0 when not protected (lab, 2026-12-17); any other form counts as protected.
                        bool integer = datatype == DataType.USINT || datatype == DataType.UINT || datatype == DataType.UDINT
                                || datatype == DataType.BYTE || datatype == DataType.WORD || datatype == DataType.DWORD;
                        bool any = false;
                        foreach (byte b in bytes) {
                            any |= b != 0;
                        }
                        stack.Peek()[5] = scalar && integer ? any : true;
                    } else if (id.Value == BLOCK_UNLINKED) {
                        if (bytes.Length > 0) {
                            stack.Peek()[6] = bytes[0] != 0;
                        }
                    } else if (id.Value == Protocol.Ids.BLOCK_BLOCK_NUMBER && value.Bytes.Length > 0
                            && (flags & 0x10) == 0 && (datatype == DataType.UINT || datatype == DataType.UDINT)) {
                        long number = 0;
                        foreach (byte b in value.Bytes) {
                            number = (number << 8) | b;
                        }
                        stack.Peek()[3] = number;
                    }
                } else {
                    offset++;
                }
            }
        } catch (DecodeException) {
            LOG.Warning("EXPLORE reply is truncated; object list is partial");
        }
        if (stack.Count != 0) {
            LOG.Warning("EXPLORE reply ends inside " + stack.Size() + " open object(s)");
        }
        return objects;
    }
}

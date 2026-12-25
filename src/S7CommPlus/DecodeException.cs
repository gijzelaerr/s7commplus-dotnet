namespace S7CommPlus;

/// <summary>Why a decoder refused its input.</summary>
internal enum DecodeError
{
    /// <summary>The input ends inside the value.</summary>
    Truncated,
    /// <summary>The value has more groups than its type allows.</summary>
    TooLong,
    /// <summary>The value does not fit its type.</summary>
    Range,
    /// <summary>A field holds a value the decoder does not accept.</summary>
    Invalid,
    /// <summary>The PLC answered with a failing return value.</summary>
    RemoteFailure,
}

/// <summary>A decoder refused its input.</summary>
internal sealed class DecodeException : Exception
{
    /// <summary>A refusal whose message is the reason's name.</summary>
    public DecodeException(DecodeError reason) : base(Name(reason)) => Reason = reason;

    /// <summary>A refusal with a message.</summary>
    public DecodeException(DecodeError reason, string message) : base(message) => Reason = reason;

    /// <summary>Why the input was refused.</summary>
    public DecodeError Reason { get; }

    /// <summary>An <see cref="DecodeError.Invalid"/> field.</summary>
    public static DecodeException Invalid(string message) => new(DecodeError.Invalid, message);

    /// <summary>The reason's lower-case name, as the Lean oracle spells it.</summary>
    public static string Name(DecodeError reason) => reason switch
    {
        DecodeError.Truncated => "truncated",
        DecodeError.TooLong => "too_long",
        DecodeError.Range => "range",
        DecodeError.Invalid => "invalid",
        _ => "remote_failure",
    };
}

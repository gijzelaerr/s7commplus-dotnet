#nullable enable

using System.Globalization;

namespace S7CommPlus;

/// <summary>
/// A failure of the S7CommPlus connection, the protocol or the PLC. The derived classes say which; a bad argument
/// raises <see cref="ArgumentException"/>, and a canceled call <see cref="OperationCanceledException"/>.
/// </summary>
public class S7CommPlusException : Exception {
    /// <summary>A failure with a message.</summary>
    public S7CommPlusException(string message) : base(message) {
    }

    /// <summary>A failure with a message and its cause.</summary>
    public S7CommPlusException(string message, Exception? innerException) : base(message, innerException) {
    }
}

/// <summary>The PLC answered a request as a whole with a failing return value.</summary>
public class S7CommPlusReturnValueException : S7CommPlusException {
    /// <summary>A refusal with this return value.</summary>
    public S7CommPlusReturnValueException(string message, ulong returnValue) : base(message) {
        ReturnValue = returnValue;
    }

    /// <summary>The 64-bit return value.</summary>
    public ulong ReturnValue { get; }
}

/// <summary>
/// The connection to the PLC was lost: closed by the peer, reset, or found closed. With
/// <see cref="S7CommPlusClientOptions.AutoReconnect"/> on, a read runs once more on a new session instead.
/// </summary>
public class S7CommPlusConnectionLostException : S7CommPlusException {
    /// <summary>A lost connection.</summary>
    public S7CommPlusConnectionLostException(string message) : base(message) {
    }

    /// <summary>A lost connection and its cause.</summary>
    public S7CommPlusConnectionLostException(string message, Exception? innerException) : base(message, innerException) {
    }
}

/// <summary>One item of a write that the PLC refused.</summary>
/// <param name="Index">The item's 0-based position in the whole batch.</param>
/// <param name="Name">The tag's name, for a write by name.</param>
/// <param name="ReturnValue">The PLC's 64-bit return value for the item.</param>
public sealed record S7CommPlusItemError(int Index, string? Name, ulong ReturnValue);

/// <summary>
/// The PLC refused one or more items of a write. It has written the other items: every item was sent before this
/// was raised.
/// </summary>
public class S7CommPlusWriteException : S7CommPlusException {
    /// <summary>A write of <paramref name="total"/> items of which these were refused.</summary>
    public S7CommPlusWriteException(IReadOnlyList<S7CommPlusItemError> errors, int total) : base(Describe(errors, total)) {
        Errors = errors;
    }

    /// <summary>The refused items, by position.</summary>
    public IReadOnlyList<S7CommPlusItemError> Errors { get; }

    private static string Describe(IReadOnlyList<S7CommPlusItemError> errors, int total) {
        IEnumerable<string> items = errors.Take(5).Select(error => string.Create(CultureInfo.InvariantCulture,
                $"{error.Name ?? "item " + error.Index}: 0x{error.ReturnValue:X}"));
        return string.Create(CultureInfo.InvariantCulture,
                $"The PLC refused {errors.Count} of {total} items: {string.Join(", ", items)}{(errors.Count > 5 ? ", ..." : "")}");
    }
}

/// <summary>
/// A write split over several requests that a failure interrupted after its first request. Positions are 0-based
/// across the whole batch: the <see cref="Answered"/> items before the request in flight were answered (refusals in
/// <see cref="Errors"/>), the <see cref="InFlight"/> items of that request may or may not have been written, and the
/// rest were never sent. <see cref="Exception.InnerException"/> is the failure, also when the call was canceled.
/// </summary>
public class S7CommPlusWriteInterruptedException : S7CommPlusException {
    /// <summary>A write interrupted by <paramref name="innerException"/>.</summary>
    public S7CommPlusWriteInterruptedException(IReadOnlyList<S7CommPlusItemError> errors, int answered, int inFlight, int total,
            Exception innerException) : base(Describe(answered, inFlight, total) + " (" + innerException.Message + ")", innerException) {
        Errors = errors;
        Answered = answered;
        InFlight = inFlight;
        Total = total;
    }

    /// <summary>The items the PLC refused before the interruption.</summary>
    public IReadOnlyList<S7CommPlusItemError> Errors { get; }

    /// <summary>How many items, from the first, the PLC answered.</summary>
    public int Answered { get; }

    /// <summary>How many items after those may or may not have been written.</summary>
    public int InFlight { get; }

    /// <summary>How many items the write had.</summary>
    public int Total { get; }

    private static string Describe(int answered, int inFlight, int total) {
        string text = string.Create(CultureInfo.InvariantCulture, $"Write interrupted after {answered} of {total} items were "
                + $"answered: items {answered}-{answered + inFlight - 1} may or may not have been written");
        if (answered + inFlight < total) {
            text += string.Create(CultureInfo.InvariantCulture, $" and items {answered + inFlight}-{total - 1} were not sent");
        }
        return text;
    }
}

/// <summary>
/// <see cref="S7CommPlusClient.SubscribeManyAsync"/> failed after it created some subscriptions, which stay active.
/// <see cref="Exception.InnerException"/> is the failure.
/// </summary>
public class S7CommPlusSubscriptionsInterruptedException : S7CommPlusException {
    /// <summary>A failure after <paramref name="created"/> of <paramref name="total"/> subscriptions.</summary>
    public S7CommPlusSubscriptionsInterruptedException(IReadOnlyList<uint> created, int total, Exception innerException)
            : base(string.Create(CultureInfo.InvariantCulture,
                    $"Created {created.Count} of {total} subscriptions, then: {innerException.Message}"), innerException) {
        Created = created;
    }

    /// <summary>The ids of the subscriptions created before the failure, in item order.</summary>
    public IReadOnlyList<uint> Created { get; }
}

/// <summary>The PLC program has no tag, struct or array of this name.</summary>
public class S7CommPlusUnknownTagException : S7CommPlusException {
    /// <summary>An unknown name.</summary>
    public S7CommPlusUnknownTagException(string tagName) : base("Unknown tag: " + tagName) {
        TagName = tagName;
    }

    /// <summary>The unknown name.</summary>
    public string TagName { get; }
}

/// <summary>
/// Something did not arrive in time. A connect, or a request whose reply did not come, closes the session; a wait for
/// a notification leaves it open.
/// </summary>
public class S7CommPlusTimeoutException : S7CommPlusException {
    /// <summary>A timeout.</summary>
    public S7CommPlusTimeoutException(string message) : base(message) {
    }
}

/// <summary>The PLC refused the password or user name.</summary>
public class S7CommPlusAuthenticationException : S7CommPlusException {
    /// <summary>A refused login.</summary>
    public S7CommPlusAuthenticationException(string message) : base(message) {
    }
}

/// <summary>A frame failed its integrity check, which closes the session.</summary>
public class S7CommPlusIntegrityException : S7CommPlusException {
    /// <summary>A failed integrity check.</summary>
    public S7CommPlusIntegrityException(string message) : base(message) {
    }
}

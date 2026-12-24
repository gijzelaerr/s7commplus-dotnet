using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>A connection, protocol or PLC failure.</summary>
public class S7CommPlusException : IOException {

    public S7CommPlusException(string message) : base(message) {
    }

    public S7CommPlusException(string message, Exception cause) : base(message, cause) {
    }

    /// <summary>The PLC answered with a failing return value.</summary>
    public class ReturnValueException : S7CommPlusException {
        private readonly long returnValue;

        public ReturnValueException(string message, long returnValue) : base(message) {
            this.returnValue = returnValue;
        }

        /// <summary>The 64-bit return value.</summary>
        public long ReturnValue { get {
            return returnValue;
        } }
    }

    /// <summary>
    /// The connection to the PLC was lost (closed by the peer, reset, or found closed). A read on
    /// a client with auto-reconnect on is run once more on a fresh session.
    /// </summary>
    public class ConnectionLostException : S7CommPlusException {

        public ConnectionLostException(string message) : base(message) {
        }

        public ConnectionLostException(string message, Exception cause) : base(message, cause) {
        }
    }

    /// <summary>
    /// A multi-item write split over several requests that a failure interrupted after its first
    /// request. Positions are 0-based across the whole batch: the <c>.Answered()</c> items before
    /// the request in flight were answered (refusals in <c>.ItemErrors()</c>), the <c>.InFlight()</c>
    /// items of that request may or may not have been written, and the rest were never sent. The
    /// interrupting failure is the cause.
    /// </summary>
    public class WriteInterruptedException : S7CommPlusException {
        private readonly Dictionary<long, long> itemErrors;
        private readonly int answered;
        private readonly int inFlight;
        private readonly int total;

        public WriteInterruptedException(Dictionary<long, long> itemErrors, int answered, int inFlight, int total,
                Exception cause) : base(FormatMessage(answered, inFlight, total) + " (" + cause.Message + ")", cause) {
            this.itemErrors = J.MapCopyOf(itemErrors);
            this.answered = answered;
            this.inFlight = inFlight;
            this.total = total;
        }

        private static string FormatMessage(int answered, int inFlight, int total) {
            string text = J.Format("Write interrupted after %d of %d items were answered: items %d-%d may or may "
                    + "not have been written", answered, total, answered, answered + inFlight - 1);
            if (answered + inFlight < total) {
                text += J.Format(" and items %d-%d were not sent", answered + inFlight, total - 1);
            }
            return text;
        }

        /// <summary>The PLC error of each item refused before the interruption, by 0-based position.</summary>
        public Dictionary<long, long> ItemErrors() {
            return itemErrors;
        }

        public int Answered() {
            return answered;
        }

        public int InFlight() {
            return inFlight;
        }

        public int Total() {
            return total;
        }
    }

    /// <summary>
    /// <c>Client.CreateSubscriptions</c> failed after creating some subscriptions, which stay
    /// active (<c>.Created()</c>); the failure is the cause.
    /// </summary>
    public class SubscriptionsInterruptedException : S7CommPlusException {
        private readonly List<long> created;

        public SubscriptionsInterruptedException(List<long> created, int total, Exception cause) : base(J.Format("created %d of %d subscriptions, then: %s", created.Size(), total, cause.Message), cause) {
            this.created = J.ListCopyOf(created);
        }

        /// <summary>The ids of the subscriptions created before the failure, in item order.</summary>
        public List<long> Created() {
            return created;
        }
    }

    /// <summary>A tag name the browsed catalog does not have.</summary>
    public class UnknownTagException : S7CommPlusException {

        public UnknownTagException(string message) : base(message) {
        }
    }

    /// <summary>
    /// Something did not arrive in time. A connect, or a request whose reply did not come, closes the
    /// session; a wait for a notification leaves it open.
    /// </summary>
    public class TimeoutException : S7CommPlusException {

        public TimeoutException(string message) : base(message) {
        }
    }

    /// <summary>The PLC refused the password or user name.</summary>
    public class AuthenticationException : S7CommPlusException {

        public AuthenticationException(string message) : base(message) {
        }
    }

    /// <summary>A frame failed its integrity check; the session can no longer be trusted.</summary>
    public class IntegrityException : S7CommPlusException {

        public IntegrityException(string message) : base(message) {
        }
    }
}

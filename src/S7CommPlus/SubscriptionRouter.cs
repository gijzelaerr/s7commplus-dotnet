#nullable enable

using RawNotification = S7CommPlus.Subscriptions.Notification;

namespace S7CommPlus;

/// <summary>
/// Sorts the notifications that arrive into a bounded queue for each data subscription (s7commplus
/// <c>SubscriptionRegistry</c>) and block watch and one for the alarms, and remembers the data subscriptions of an ended session.
/// </summary>
/// <remarks>Safe for use by several threads. Ids are per session, and a PLC gives the id of a deleted object again.</remarks>
internal sealed class SubscriptionRouter {
    private const int MAX_UNCLAIMED_FRAMES = 100;
    private const int MAX_ALARM_FRAMES = 100;

    private static readonly Logger LOG = Logger.GetLogger(typeof(SubscriptionRouter));

    /// <summary>What it takes to make a data subscription again.</summary>
    internal sealed record Spec(long SubscriptionId, IReadOnlyList<SubscriptionItem> Items, SubscriptionOptions Options);

    /// <summary>The job and the subscription reference of a block watch, and its reports that wait to be read.</summary>
    internal sealed record BlockWatch(long Job, long Reference) {
        // The PLC sends one report for each credit, so the queue stays short.
        internal Queue<byte[]> Frames { get; } = new();
    }

    private sealed class State {
        internal required Spec Spec { get; init; }
        internal required int ChangeCounter { get; init; }
        internal Queue<RawNotification> Queue { get; } = new();
        internal long Dropped { get; set; }
        internal long Missed { get; set; }
        internal long? LastSequence { get; set; }
        internal int NextCreditLimit { get; set; }
    }

    private readonly object sync = new();
    private readonly AsyncSignal arrived = new();
    private readonly Dictionary<long, State> states = new();
    private readonly HashSet<long> alarmSubscriptions = new();
    private readonly HashSet<long> retired = new();
    private readonly Dictionary<long, BlockWatch> blockWatches = new();
    private readonly Queue<byte[]> alarmFrames = new();

    /// <summary>Frames of subscriptions whose CreateObject reply the client has not handled yet.</summary>
    private readonly List<(long Id, byte[] Frame)> unclaimed = new();

    /// <summary>The session the notifications belong to, or null.</summary>
    private object? session;

    // In the order they were lost. One waiting from an earlier session can have the id of a live one, so this is not
    // keyed by id.
    private readonly List<Spec> lost = new();

    /// <summary>Completes when the next notification is queued. Take it before a <c>Pop</c>.</summary>
    internal Task NextArrival => arrived.Next;

    /// <summary>Whether a data or alarm subscription, live or lost, or a block watch depends on the session.</summary>
    internal bool HasSubscriptions {
        get {
            lock (sync) {
                return states.Count + alarmSubscriptions.Count + blockWatches.Count + lost.Count > 0;
            }
        }
    }

    internal void BeginSession(object started) {
        lock (sync) {
            session = started;
        }
    }

    private void CheckSession(object of) {
        if (session != of) {
            throw new S7CommPlusConnectionLostException("The session ended while the PLC made the subscription");
        }
    }

    /// <summary>
    /// Adds a data subscription; returns the credit limit to send when notifications of it had come already, or null.
    /// </summary>
    internal int? Add(object of, Spec spec, int changeCounter) {
        int? credit = null;
        lock (sync) {
            CheckSession(of);
            long id = spec.SubscriptionId;
            retired.Remove(id);
            states[id] = new State {Spec = spec, ChangeCounter = changeCounter, NextCreditLimit = spec.Options.CreditLimit};
            foreach (byte[] frame in Claim(id)) {
                credit = Route(Subscriptions.Parse(frame)) ?? credit;
            }
        }
        arrived.Set();
        return credit;
    }

    internal void AddAlarms(object of, long id) {
        lock (sync) {
            CheckSession(of);
            retired.Remove(id);
            alarmSubscriptions.Add(id);
            Claim(id).ForEach(QueueAlarmFrame);
        }
        arrived.Set();
    }

    internal void AddBlockWatch(object of, long id, BlockWatch watch) {
        lock (sync) {
            CheckSession(of);
            retired.Remove(id);
            blockWatches[id] = watch;
            Claim(id).ForEach(watch.Frames.Enqueue);
        }
        arrived.Set();
    }

    internal BlockWatch FindBlockWatch(long id) {
        lock (sync) {
            return blockWatches.TryGetValue(id, out BlockWatch? watch) ? watch
                    : throw new ArgumentException(J.Format("Unknown block watch: 0x%x", id));
        }
    }

    /// <summary>The oldest unread report of a block watch; null when there is none.</summary>
    internal byte[]? PopBlockWatch(long id) {
        lock (sync) {
            return FindBlockWatch(id).Frames.TryDequeue(out byte[]? frame) ? frame : null;
        }
    }

    private List<byte[]> Claim(long id) {
        List<byte[]> frames = unclaimed.Where(entry => entry.Id == id).Select(entry => entry.Frame).ToList();
        unclaimed.RemoveAll(entry => entry.Id == id);
        return frames;
    }

    /// <summary>Raises unless the session has this data subscription.</summary>
    internal void Check(long id) {
        lock (sync) {
            Find(id);
        }
    }

    internal bool HasAlarms(long id) {
        lock (sync) {
            return alarmSubscriptions.Contains(id);
        }
    }

    /// <summary>Forgets a deleted subscription and drops its queued and late notifications.</summary>
    internal void Remove(long id) {
        lock (sync) {
            states.Remove(id);
            blockWatches.Remove(id);
            retired.Add(id);
            Claim(id);
            if (alarmSubscriptions.Remove(id)) {
                List<byte[]> kept = alarmFrames.Where(frame => Subscriptions.SubscriptionId(frame) != id).ToList();
                alarmFrames.Clear();
                kept.ForEach(alarmFrames.Enqueue);
            }
        }
        arrived.Set();
    }

    /// <summary>
    /// Forgets the subscriptions of an ended session, and remembers its data subscriptions as lost, after those of
    /// earlier sessions that are not made again yet.
    /// </summary>
    internal void EndSession() {
        lock (sync) {
            session = null;
            lost.AddRange(states.Values.Select(state => state.Spec));
            states.Clear();
            alarmSubscriptions.Clear();
            blockWatches.Clear();
            retired.Clear();
            alarmFrames.Clear();
            unclaimed.Clear();
        }
        arrived.Set();
    }

    /// <summary>The data subscriptions lost with earlier sessions.</summary>
    internal List<Spec> Lost() {
        lock (sync) {
            return lost.ToList();
        }
    }

    /// <summary>Forgets one of <see cref="Lost"/>: by identity, as two can be equal.</summary>
    internal void MarkRestored(Spec restored) {
        lock (sync) {
            lost.RemoveAll(spec => ReferenceEquals(spec, restored));
        }
    }

    internal void ForgetLost() {
        lock (sync) {
            lost.Clear();
        }
    }

    private State Find(long id) {
        return states.TryGetValue(id, out State? state) ? state
                : throw new ArgumentException(J.Format("Unknown subscription: 0x%x", id));
    }

    /// <summary>
    /// Queues a notification frame for its subscription. Returns the subscription and its new credit limit when the PLC
    /// must be told one.
    /// </summary>
    internal (long SubscriptionId, int CreditLimit)? Dispatch(object of, byte[] frame) {
        long id = Subscriptions.SubscriptionId(frame);
        int? credit = null;
        lock (sync) {
            if (session != of) {
                return null; // its ids mean nothing in the next session
            }
            if (states.ContainsKey(id)) {
                credit = Route(Subscriptions.Parse(frame));
            } else if (blockWatches.TryGetValue(id, out BlockWatch? watch)) {
                watch.Frames.Enqueue(frame);
            } else if (id == 0 || alarmSubscriptions.Contains(id)) {
                QueueAlarmFrame(frame); // one with id 0 names its alarm subscription in the alarm part
            } else if (!retired.Contains(id)) {
                if (unclaimed.Count >= MAX_UNCLAIMED_FRAMES) {
                    unclaimed.RemoveAt(0);
                }
                unclaimed.Add((id, frame));
            }
        }
        arrived.Set();
        return credit == null ? null : (id, credit.Value);
    }

    private void QueueAlarmFrame(byte[] frame) {
        if (alarmFrames.Count >= MAX_ALARM_FRAMES) {
            alarmFrames.Dequeue();
            LOG.Warning("Dropped the oldest unread alarm notification");
        }
        alarmFrames.Enqueue(frame);
    }

    /// <summary>Queues a data notification; returns the credit limit to send, or null for none.</summary>
    internal int? Route(RawNotification notification) {
        lock (sync) {
            State state = Find(notification.SubscriptionId);
            if (notification.ChangeCounter != state.ChangeCounter) {
                state.Dropped++; // of an earlier subscription with this id
                return null;
            }
            if (state.LastSequence is long last && notification.SequenceNumber > last + 1) {
                state.Missed += notification.SequenceNumber - last - 1;
            }
            state.LastSequence = notification.SequenceNumber;
            if (state.Queue.Count >= state.Spec.Options.QueueSize) {
                state.Queue.Dequeue();
                state.Dropped++;
            }
            state.Queue.Enqueue(notification);
            SubscriptionOptions options = state.Spec.Options;
            if (options.CreditLimit > 0 && options.CreditStep > 0 && notification.CreditTick >= state.NextCreditLimit - 1) {
                int next = (state.NextCreditLimit + options.CreditStep) % 255;
                state.NextCreditLimit = next == 0 ? options.CreditStep : next;
                return state.NextCreditLimit;
            }
            return null;
        }
    }

    /// <summary>The oldest queued notification of a subscription, or of any when null; null when there is none.</summary>
    internal RawNotification? Pop(long? id) {
        lock (sync) {
            Queue<RawNotification>? queue = id == null ? states.Values.Select(state => state.Queue).FirstOrDefault(q => q.Count > 0)
                    : Find(id.Value).Queue;
            return queue != null && queue.TryDequeue(out RawNotification? notification) ? notification : null;
        }
    }

    internal byte[]? PopAlarms() {
        lock (sync) {
            return alarmFrames.TryDequeue(out byte[]? frame) ? frame : null;
        }
    }

    internal SubscriptionDiagnostics Diagnostics(long id) {
        lock (sync) {
            State state = Find(id);
            return new SubscriptionDiagnostics((uint) id, state.Queue.Count, state.Dropped, state.Missed);
        }
    }
}

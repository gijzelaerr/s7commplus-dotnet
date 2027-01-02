#nullable enable

using System.Runtime.CompilerServices;

namespace S7CommPlus;

// Data and alarm subscriptions.
public sealed partial class S7CommPlusClient {
    private readonly object subscriptionIds = new();
    private int nextChangeCounter = 1;
    private uint nextSubscriptionRelationId = 0x7fffc001;

    /// <summary>
    /// Subscribes to variables: the PLC sends their values at once, and then each change, at most once per cycle. Read the
    /// notifications with <see cref="ReadNotificationsAsync"/> or
    /// <see cref="ReceiveNotificationAsync(uint?, TimeSpan, CancellationToken)"/>. Experimental.
    /// </summary>
    /// <returns>The id of the subscription.</returns>
    /// <exception cref="ArgumentException">
    /// The items do not fit one request of <see cref="S7CommPlusClientOptions.MaxRequestBytes"/>, which holds about 40; use
    /// <see cref="SubscribeManyAsync"/>.
    /// </exception>
    public Task<uint> SubscribeAsync(IReadOnlyList<SubscriptionItem> items, SubscriptionOptions? options = null,
            CancellationToken cancellationToken = default) {
        return CheckedAsync(token => SubscribeCoreAsync(items, options ?? new SubscriptionOptions(), token), cancellationToken);
    }

    /// <summary>Subscribes to tags by name; the first has reference id 1 in the notifications, the next 2, and so on.</summary>
    /// <returns>The id of the subscription.</returns>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    public Task<uint> SubscribeAsync(IReadOnlyList<string> tagNames, SubscriptionOptions? options = null,
            CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            List<Tag> tags = (await ResolveAsync(known => FindAll(known, tagNames), token).ConfigureAwait(false)).Found;
            return await SubscribeCoreAsync(tags.Select(SubscriptionItem.FromTag).ToList(), options ?? new SubscriptionOptions(), token)
                    .ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>
    /// Subscribes to any number of variables, with as many subscriptions as they need. An item without a reference id gets
    /// its position in the whole list, from 1.
    /// </summary>
    /// <returns>The ids of the subscriptions, in the order of the items.</returns>
    /// <exception cref="S7CommPlusSubscriptionsInterruptedException">One failed after others were made.</exception>
    public Task<IReadOnlyList<uint>> SubscribeManyAsync(IReadOnlyList<SubscriptionItem> items, SubscriptionOptions? options = null,
            CancellationToken cancellationToken = default) {
        return CheckedAsync<IReadOnlyList<uint>>(async token => {
            SubscriptionOptions wanted = options ?? new SubscriptionOptions();
            Connection session = SubscribingSession();
            List<RequestPlanner.Chunk<SubscriptionItem>> groups = SubscriptionGroups(items, session.SubscriptionContainerId, wanted,
                    this.options.MaxRequestBytes, session.RequestFrameOverhead);
            List<uint> created = new();
            foreach (RequestPlanner.Chunk<SubscriptionItem> group in groups) {
                try {
                    created.Add(await SubscribeCoreAsync(group.Items, wanted, token).ConfigureAwait(false));
                } catch (Exception e) when (created.Count != 0) {
                    throw new S7CommPlusSubscriptionsInterruptedException(created, groups.Count, e);
                }
            }
            return created;
        }, cancellationToken);
    }

    /// <summary>The groups <see cref="SubscribeManyAsync"/> subscribes, in the order of the items.</summary>
    internal static List<RequestPlanner.Chunk<SubscriptionItem>> SubscriptionGroups(IReadOnlyList<SubscriptionItem> items, long containerId,
            SubscriptionOptions options, int maxRequestBytes, int overhead) {
        if (items.Count == 0) {
            throw new ArgumentException("A subscription needs at least one item");
        }
        List<SubscriptionItem> numbered = items.Select((item, i) => item.ReferenceId != 0 ? item
                : item with { ReferenceId = (uint) i + 1 }).ToList();
        if (numbered.GroupBy(item => item.ReferenceId).FirstOrDefault(same => same.Count() > 1) is {} repeated) {
            throw new ArgumentException(Invariant($"Two items have reference id {repeated.Key}"));
        }
        // The change counter and relation id used here take at least as many bytes as the ones sent.
        return RequestPlanner.Plan(numbered, 0, maxRequestBytes, overhead,
                group => SubscriptionRequest(containerId, group, options, 1, 0x7fffc001).Payload);
    }

    private static Subscriptions.Request SubscriptionRequest(long containerId, IReadOnlyList<SubscriptionItem> items,
            SubscriptionOptions options, int changeCounter, uint relationId) {
        return Subscriptions.BuildRequest(containerId, items, (long) options.CycleTime.TotalMilliseconds, options.CreditLimit,
                changeCounter, relationId);
    }

    private Connection SubscribingSession() {
        Connection session = Session();
        return session.SubscriptionContainerId != 0 ? session
                : throw new S7CommPlusException("The PLC gave the session no place for subscriptions");
    }

    private async Task<uint> SubscribeCoreAsync(IReadOnlyList<SubscriptionItem> items, SubscriptionOptions options,
            CancellationToken cancellationToken) {
        if (options.CycleTime < TimeSpan.FromMilliseconds(1)) {
            throw new ArgumentException("The cycle time must be at least 1 ms");
        }
        if (options.CreditStep is < 0 or > 255) {
            throw new ArgumentException("The credit step must be 0 to 255");
        }
        if (options.QueueSize < 1) {
            throw new ArgumentException("The queue size must be at least 1");
        }
        Connection session = SubscribingSession();
        int changeCounter;
        uint relationId;
        lock (subscriptionIds) {
            changeCounter = nextChangeCounter;
            nextChangeCounter = nextChangeCounter % 0xff + 1;
            relationId = nextSubscriptionRelationId++;
        }
        Subscriptions.Request request = SubscriptionRequest(session.SubscriptionContainerId, items, options, changeCounter, relationId);
        int frame = request.Payload.Length + session.RequestFrameOverhead;
        int most = this.options.MaxRequestBytes;
        if (most > 0 && frame > most) {
            // The PLC would close the connection.
            throw new ArgumentException(Invariant($"The subscription takes a request of {frame} bytes, over MaxRequestBytes ({most}); ")
                    + "SubscribeManyAsync spreads the items over several subscriptions");
        }
        long id = await CreateSubscriptionAsync(session, request.Payload, request.IntegrityTail, cancellationToken).ConfigureAwait(false);
        await SendCreditAsync(session, id, router.Add(session, new SubscriptionRouter.Spec(id, items.ToList(), options), changeCounter))
                .ConfigureAwait(false);
        return (uint) id;
    }

    private static async Task<long> CreateSubscriptionAsync(Connection session, byte[] payload, int integrityTail,
            CancellationToken cancellationToken) {
        byte[] reply = await session.SendRequestAsync(Protocol.Function.CREATE_OBJECT, payload, integrityTail, cancellationToken)
                .ConfigureAwait(false);
        Subscriptions.Created created = Subscriptions.ParseCreated(reply);
        if (created.ReturnValue != 0) {
            throw new S7CommPlusReturnValueException(J.Format("The PLC refused the subscription: return value 0x%X", created.ReturnValue),
                    (ulong) created.ReturnValue);
        }
        return created.ObjectIds.Count != 0 ? created.ObjectIds[0]
                : throw new S7CommPlusException("The PLC gave the subscription no id");
    }

    private static Task SendCreditAsync(Connection session, long id, int? limit) {
        // Not canceled with the wait that sends it: the subscription would stop.
        return limit == null ? Task.CompletedTask : session.SendSubscriptionCreditAsync(id, limit.Value, CancellationToken.None);
    }

    /// <summary>Ends a data subscription; its unread notifications are dropped.</summary>
    /// <exception cref="ArgumentException">The session has no such subscription.</exception>
    public Task UnsubscribeAsync(uint subscriptionId, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            Connection session = Session();
            router.Check(subscriptionId);
            await DeleteSubscriptionAsync(session, subscriptionId, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    private async Task DeleteSubscriptionAsync(Connection session, uint id, CancellationToken cancellationToken) {
        await session.SendRequestAsync(Protocol.Function.DELETE_OBJECT, Subscriptions.DeleteRequest(id, session.QualifierVersion), 4,
                cancellationToken).ConfigureAwait(false);
        router.Remove(id);
    }

    /// <summary>What the client counted for a data subscription: a rising count of dropped notifications means it reads too slowly.</summary>
    /// <exception cref="ArgumentException">The session has no such subscription.</exception>
    public SubscriptionDiagnostics GetSubscriptionDiagnostics(uint subscriptionId) => router.Diagnostics(subscriptionId);

    // --- Notifications -------------------------------------------------------------------------

    /// <summary>
    /// The next notification of a data subscription, or of any when <paramref name="subscriptionId"/> is null; the oldest
    /// unread one first. Canceling the wait, or letting it time out, leaves the session open.
    /// </summary>
    /// <param name="subscriptionId">The subscription; null for any.</param>
    /// <param name="timeout">
    /// How long to wait; <see cref="TimeSpan.Zero"/> only returns one that has come already, and
    /// <see cref="Timeout.InfiniteTimeSpan"/> waits without a limit.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentException">The session has no such subscription.</exception>
    /// <exception cref="S7CommPlusTimeoutException">None came in time.</exception>
    /// <exception cref="S7CommPlusConnectionLostException">The session ended.</exception>
    public Task<SubscriptionNotification> ReceiveNotificationAsync(uint? subscriptionId, TimeSpan timeout,
            CancellationToken cancellationToken = default) {
        return ReceiveAsync(() => router.Pop(subscriptionId) is {} raw ? ToNotification(raw) : null, timeout, cancellationToken);
    }

    /// <summary>
    /// The notifications of a data subscription, or of all when <paramref name="subscriptionId"/> is null, as they come. The
    /// stream ends with an exception, when the session ends or the token is canceled.
    /// </summary>
    public async IAsyncEnumerable<SubscriptionNotification> ReadNotificationsAsync(uint? subscriptionId = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default) {
        while (true) {
            yield return await ReceiveNotificationAsync(subscriptionId, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }
    }

    private static SubscriptionNotification ToNotification(Subscriptions.Notification raw) {
        return new SubscriptionNotification((uint) raw.SubscriptionId, (uint) raw.SequenceNumber,
                raw.Values.ToDictionary(entry => (uint) entry.Key, entry => entry.Value),
                raw.Errors.ToDictionary(entry => (uint) entry.Key, entry => entry.Value));
    }

    /// <summary>
    /// Waits until <paramref name="pop"/> gives a notification. Whichever task waits reads what arrives for every
    /// subscription.
    /// </summary>
    private Task<T> ReceiveAsync<T>(Func<T?> pop, TimeSpan timeout, CancellationToken cancellationToken) where T : class {
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan) {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "The timeout is negative");
        }
        return CheckedAsync(async token => {
            using CancellationTokenSource until = new();
            if (timeout == TimeSpan.Zero) {
                until.Cancel();
            } else {
                until.CancelAfter(timeout);
            }
            CheckOpened();
            Connection session = connection ?? throw new S7CommPlusConnectionLostException("Connection lost");
            while (true) {
                token.ThrowIfCancellationRequested();
                Task arrival = router.NextArrival;
                if (connection != session) {
                    throw new S7CommPlusConnectionLostException("The session of the subscription ended");
                }
                if (pop() is T notification) {
                    return notification;
                }
                byte[]? frame = await session.ReceiveNotificationAsync(arrival, until.Token, token).ConfigureAwait(false);
                if (frame != null) {
                    if (router.Dispatch(session, frame) is var (id, limit)) {
                        await SendCreditAsync(session, id, limit).ConfigureAwait(false);
                    }
                } else if (until.IsCancellationRequested && !arrival.IsCompleted) {
                    throw new S7CommPlusTimeoutException(Invariant($"No notification within {timeout.TotalSeconds:0.###} s"));
                }
            }
        }, cancellationToken);
    }

    // --- After a reconnect ---------------------------------------------------------------------

    /// <summary>The data subscriptions that ended with earlier sessions.</summary>
    public IReadOnlyList<LostSubscription> LostSubscriptions =>
            router.Lost().Select(spec => new LostSubscription((uint) spec.SubscriptionId, spec.Items, spec.Options)).ToList();

    /// <summary>
    /// Makes the <see cref="LostSubscriptions"/> again on the current session, with new ids. One the PLC refuses is
    /// reported in the result and stays lost.
    /// </summary>
    public async Task<ResubscribeResult> ResubscribeAsync(CancellationToken cancellationToken = default) {
        Session();
        Dictionary<uint, uint> restored = new();
        Dictionary<uint, S7CommPlusException> failed = new();
        foreach (SubscriptionRouter.Spec spec in router.Lost()) {
            uint old = (uint) spec.SubscriptionId;
            try {
                restored[old] = await CheckedAsync(token => SubscribeCoreAsync(spec.Items, spec.Options, token), cancellationToken)
                        .ConfigureAwait(false);
                router.MarkRestored(spec);
            } catch (S7CommPlusException e) {
                LOG.Warning(J.Format("Could not restore subscription 0x%x: %s", spec.SubscriptionId, e.Message));
                failed[old] = e;
            }
        }
        return new ResubscribeResult(restored, failed);
    }

    /// <summary>Forgets the <see cref="LostSubscriptions"/>.</summary>
    public void ForgetLostSubscriptions() => router.ForgetLost();

    // --- Alarms --------------------------------------------------------------------------------

    /// <summary>
    /// Subscribes to the alarms of the PLC. Read them with <see cref="ReadAlarmNotificationsAsync(CancellationToken)"/> or
    /// <see cref="ReceiveAlarmNotificationAsync(TimeSpan, CancellationToken)"/>. After a reconnect it must be made again.
    /// </summary>
    /// <returns>The id of the subscription.</returns>
    public Task<uint> SubscribeAlarmsAsync(AlarmSubscriptionOptions? options = null, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            AlarmSubscriptionOptions wanted = options ?? new AlarmSubscriptionOptions();
            Connection session = SubscribingSession();
            bool s71200Key = session.SessionKeyActive && session.SessionKeyFamily == V1SessionKey.KeyFamily.S7_1200;
            string? device = session.ServerSessionVersion is byte[] version ? Legitimation.SessionVersionString(version) : null;
            byte[] payload = Alarms.SubscriptionRequest(session.SubscriptionContainerId, wanted.Languages?.Select(lcid => (long) lcid),
                    wanted.Domains, wanted.CreditLimit, Alarms.TextsAndDomainFilter(s71200Key, device));
            long id = await CreateSubscriptionAsync(session, payload, payload.Length - 11, token).ConfigureAwait(false);
            router.AddAlarms(session, id);
            return (uint) id;
        }, cancellationToken);
    }

    /// <summary>Ends an alarm subscription; its unread notifications are dropped.</summary>
    /// <exception cref="ArgumentException">The session has no such alarm subscription.</exception>
    public Task UnsubscribeAlarmsAsync(uint subscriptionId, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            Connection session = Session();
            if (!router.HasAlarms(subscriptionId)) {
                throw new ArgumentException(J.Format("Unknown alarm subscription: 0x%x", (long) subscriptionId));
            }
            await DeleteSubscriptionAsync(session, subscriptionId, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// The next notification of the alarm subscriptions; see
    /// <see cref="ReceiveNotificationAsync(uint?, TimeSpan, CancellationToken)"/>.
    /// </summary>
    /// <exception cref="S7CommPlusTimeoutException">None came in time.</exception>
    /// <exception cref="S7CommPlusConnectionLostException">The session ended.</exception>
    public Task<AlarmNotification> ReceiveAlarmNotificationAsync(TimeSpan timeout, CancellationToken cancellationToken = default) {
        return ReceiveAlarmNotificationAsync(timeout, null, cancellationToken);
    }

    /// <summary>
    /// The next notification of the alarm subscriptions, with the texts of text lists filled in; see
    /// <see cref="GetAlarmsAsync(IReadOnlyCollection{int}?, TextLists?, CancellationToken)"/>.
    /// </summary>
    /// <exception cref="S7CommPlusTimeoutException">None came in time.</exception>
    /// <exception cref="S7CommPlusConnectionLostException">The session ended.</exception>
    public Task<AlarmNotification> ReceiveAlarmNotificationAsync(TimeSpan timeout, TextLists? textLists,
            CancellationToken cancellationToken = default) {
        return ReceiveAsync(() => {
            if (router.PopAlarms() is not byte[] frame) {
                return null;
            }
            Alarms.Notification raw = Alarms.ParseNotification(frame, null, textLists);
            return new AlarmNotification((uint) raw.SubscriptionId, (uint) raw.SequenceNumber, raw.Alarms.Select(ToAlarm).ToList());
        }, timeout, cancellationToken);
    }

    /// <summary>The notifications of the alarm subscriptions as they come; see <see cref="ReadNotificationsAsync"/>.</summary>
    public IAsyncEnumerable<AlarmNotification> ReadAlarmNotificationsAsync(CancellationToken cancellationToken = default) {
        return ReadAlarmNotificationsAsync(null, cancellationToken);
    }

    /// <summary>The notifications of the alarm subscriptions as they come, with the texts of text lists filled in.</summary>
    public async IAsyncEnumerable<AlarmNotification> ReadAlarmNotificationsAsync(TextLists? textLists,
            [EnumeratorCancellation] CancellationToken cancellationToken = default) {
        while (true) {
            yield return await ReceiveAlarmNotificationAsync(Timeout.InfiniteTimeSpan, textLists, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The alarms that are active now; this needs no subscription.</summary>
    /// <param name="languages">The languages of the texts, as Windows LCIDs; null for all.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyList<Alarm>> GetAlarmsAsync(IReadOnlyCollection<int>? languages = null, CancellationToken cancellationToken = default) {
        return GetAlarmsAsync(languages, null, cancellationToken);
    }

    /// <summary>
    /// The alarms that are active now, with the texts of text lists filled in. Without the lists such a token stays in the
    /// text. An alarm whose texts hold for every language has them in each language of the lists.
    /// </summary>
    /// <param name="languages">The languages of the texts, as Windows LCIDs; null for all.</param>
    /// <param name="textLists">What <see cref="GetTextListsAsync"/> returned.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyList<Alarm>> GetAlarmsAsync(IReadOnlyCollection<int>? languages, TextLists? textLists,
            CancellationToken cancellationToken = default) {
        return RetryingAsync<IReadOnlyList<Alarm>>(async token => {
            byte[] reply = await Session().SendRequestAsync(Protocol.Function.EXPLORE, Alarms.ExploreRequest(), 5, token)
                    .ConfigureAwait(false);
            return Alarms.ParseExplore(reply, languages?.Select(lcid => (long) lcid), textLists).Select(ToAlarm).ToList();
        }, cancellationToken);
    }

    private static Alarm ToAlarm(Alarms.Alarm raw) {
        return new Alarm {
            CpuAlarmId = (ulong) raw.CpuAlarmId,
            Name = raw.Name,
            State = raw.State switch {
                "coming" => AlarmState.Coming,
                "going" => AlarmState.Going,
                _ => AlarmState.Unknown,
            },
            Timestamp = FromUnixNanoseconds(raw.Timestamp),
            Acknowledged = FromUnixNanoseconds(raw.AcknowledgeTimestamp),
            Domain = raw.Domain,
            MessageType = raw.MessageType,
            SequenceCounter = raw.SequenceCounter,
            AllStatesInfo = raw.AllStatesInfo,
            HmiInfo = raw.HmiInfo ?? [],
            AssociatedValues = raw.AssociatedValues,
            Texts = raw.Texts.ToDictionary(entry => (int) entry.Key,
                    entry => new AlarmTexts(entry.Value.Text, entry.Value.InfoText, entry.Value.AdditionalTexts)),
        };
    }
}

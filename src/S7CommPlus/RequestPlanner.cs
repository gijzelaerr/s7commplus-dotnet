using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>Splits a batch over requests that fit the item and byte limits (s7commplus <c>_request_chunks</c>).</summary>
static class RequestPlanner {

    /// <summary>One request: its items and payload.</summary>
    internal sealed record Chunk<T>(List<T> Items, byte[] Payload, int Start) {}

    /// <summary>
    /// Splits <c>items</c>, in order, into requests of at most <c>maxItems</c> items (<c>&lt;= 0</c>:
    /// no cap) whose frame, the payload plus <c>overhead</c>, stays within <c>maxRequestBytes</c>
    /// (<c>&lt;= 0</c>: no limit). Every payload is built before the caller sends the first, so an
    /// item too large for a request on its own fails before anything reaches the PLC.
    /// </summary>
    internal static List<Chunk<T>> Plan<T>(List<T> items, int maxItems, int maxRequestBytes, int overhead,
            Func<List<T>, byte[]> build) {
        List<Chunk<T>> requests = new();
        if (items.IsEmpty()) {
            return requests;
        }
        int cap = maxItems > 0 ? maxItems : items.Size();
        if (maxRequestBytes <= 0) {
            for (int i = 0; i < items.Size(); i += cap) {
                List<T> chunk = J.ListCopyOf(items.SubList(i, Math.Min(items.Size(), i + cap)));
                requests.Add(new Chunk<T>(chunk, build(chunk), i));
            }
            return requests;
        }
        int budget = maxRequestBytes - overhead;
        int[] single = new int[items.Size()];
        for (int i = 0; i < items.Size(); i++) {
            single[i] = build(J.ListOf(items.Get(i))).Length;
        }
        // a payload is a fixed part plus one encoding per item, so two one-item payloads count the
        // fixed part twice; the estimate leaves out a growing VLQ count, which the check below trims
        int isFixed = items.Size() > 1 ? single[0] + single[1] - build(J.ListOf(items.Get(0), items.Get(1))).Length : 0;
        int start = 0;
        while (start < items.Size()) {
            int end = start + 1;
            int estimate = single[start];
            while (end < items.Size() && end - start < cap && estimate + single[end] - isFixed <= budget) {
                estimate += single[end] - isFixed;
                end++;
            }
            List<T> chunk = new(items.SubList(start, end));
            byte[] payload = build(chunk);
            while (payload.Length > budget && chunk.Size() > 1) {
                chunk.RemoveAt(chunk.Count - 1);
                payload = build(chunk);
            }
            if (payload.Length > budget) {
                throw new ArgumentException(J.Format("item %d alone needs a %d-byte request, over "
                        + "maxRequestBytes=%d; split the value or raise maxRequestBytes", start + 1, payload.Length + overhead,
                        maxRequestBytes));
            }
            requests.Add(new Chunk<T>(J.ListCopyOf(chunk), payload, start));
            start += chunk.Size();
        }
        return requests;
    }
}

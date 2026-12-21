using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace McpIt;

/// <summary>
/// Per-session visible tool sets for <see cref="ToolSearchMode.Dynamic"/> (#29): the hidden
/// catalog tools that <c>search_tools</c> returned to a session, most recently found first,
/// bounded by <see cref="McpToolSearchOptions.MaxDiscoveredTools"/>.
/// </summary>
/// <remarks>
/// One instance per <see cref="McpToolSearchExtensions.WithToolSearch"/> registration (not a
/// static), keyed by the MCP session id. Only live sessions are tracked: an entry is created by
/// <see cref="Begin"/> when the SDK starts the session's run loop and removed by <see cref="End"/>
/// when it ends (<see cref="McpToolSearchExtensions.WithToolSearch"/> wraps
/// <c>HttpServerTransportOptions.RunSessionHandler</c> for that). Searches and <c>tools/list</c>
/// never create entries for a session id, so a request that outlives its session, or carries an
/// id that never went through the wrapper, cannot grow the table.
/// <para>
/// Transports without a session id (stdio) have no run-loop hook. They are one session per
/// process, so the single key <c>""</c> is registered on first use: at most one such entry exists
/// and it lives as long as the process, like the session.
/// </para>
/// <para>
/// At most <see cref="MaxTrackedSessions"/> sessions are tracked at once. When the table is full a
/// new session gets no dynamic state (its <c>tools/list</c> stays the search-only list); live
/// sessions are never evicted to make room.
/// </para>
/// </remarks>
internal sealed class McpToolSearchSessions
{
    /// <summary>Default cap on tracked sessions (the SDK's default <c>MaxIdleSessionCount</c>).</summary>
    internal const int MaxTrackedSessions = 10_000;

    private readonly ConcurrentDictionary<string, DiscoveredTools> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _discoverable;
    private readonly int _max;
    private readonly int _maxSessions;
    private int _count;

    /// <param name="discoverable">The catalog tools hidden from <c>tools/list</c>: the only names
    /// a search can add to a session's list.</param>
    /// <param name="maxPerSession">Bound on each session's set.</param>
    /// <param name="maxSessions">Bound on the number of tracked sessions.</param>
    internal McpToolSearchSessions(HashSet<string> discoverable, int maxPerSession, int maxSessions = MaxTrackedSessions)
    {
        _discoverable = discoverable;
        _max = maxPerSession;
        _maxSessions = maxSessions;
    }

    /// <summary>Number of tracked (live) sessions.</summary>
    internal int Count => Volatile.Read(ref _count);

    private static string Key(string? sessionId) => sessionId ?? string.Empty;

    /// <summary>
    /// Starts tracking a live session. False when the id is already tracked or the table is
    /// full; the caller then must not call <see cref="End"/> for it.
    /// </summary>
    internal bool Begin(string? sessionId)
    {
        if (Interlocked.Increment(ref _count) > _maxSessions)
        {
            Interlocked.Decrement(ref _count);
            return false;
        }

        if (_sessions.TryAdd(Key(sessionId), new DiscoveredTools(_max)))
            return true;

        Interlocked.Decrement(ref _count);
        return false;
    }

    /// <summary>Stops tracking a session; called when its run loop ends.</summary>
    internal void End(string? sessionId)
    {
        if (_sessions.TryRemove(Key(sessionId), out _))
            Interlocked.Decrement(ref _count);
    }

    // The live session's set, or null. Only the id-less key "" (stdio) is registered on demand.
    private DiscoveredTools? Live(string? sessionId)
    {
        if (_sessions.TryGetValue(Key(sessionId), out var set))
            return set;
        if (sessionId is null && Begin(null))
            return _sessions.TryGetValue(string.Empty, out set) ? set : null;
        return null;
    }

    /// <summary>
    /// Adds the found tools (best match first) to the session's set. Names that are not hidden
    /// catalog tools, or not accepted by <paramref name="isRegistered"/>, are ignored.
    /// </summary>
    /// <returns>True when the session's visible set changed (a tool was added or evicted), so the
    /// client should be told with <c>notifications/tools/list_changed</c>. Always false for a
    /// session that is not tracked (ended, never started through the wrapper, or over the cap).</returns>
    internal bool Discover(string? sessionId, IReadOnlyList<string> found, Func<string, bool> isRegistered)
    {
        var set = Live(sessionId);
        if (set is null)
            return false;

        var eligible = new List<string>(Math.Min(found.Count, _max));
        // Least important first, so the best match ends up most recently found and is the last
        // to be evicted when a search returns more tools than the bound.
        for (var i = found.Count - 1; i >= 0; i--)
        {
            var name = found[i];
            if (!_discoverable.Contains(name) || !isRegistered(name))
                continue;
            eligible.Add(name);
        }
        return set.Apply(eligible);
    }

    /// <summary>The session's discovered tools, or null when the session is not tracked.</summary>
    internal IReadOnlySet<string>? Snapshot(string? sessionId) =>
        _sessions.TryGetValue(Key(sessionId), out var set) ? set.Snapshot() : null;

    // Bounded least-recently-found set. Small (default 20), so a lock is fine.
    private sealed class DiscoveredTools(int max)
    {
        private readonly LinkedList<string> _order = new();
        private readonly Dictionary<string, LinkedListNode<string>> _nodes = new(StringComparer.Ordinal);

        // Publish one complete search to readers. Ignore transient evictions when an
        // oversized search ends with the same tools that were visible before it.
        internal bool Apply(List<string> names)
        {
            if (names.Count == 0)
                return false;

            lock (_order)
            {
                var before = new HashSet<string>(_order, StringComparer.Ordinal);
                foreach (var name in names)
                {
                    if (_nodes.TryGetValue(name, out var node))
                    {
                        _order.Remove(node);
                        _order.AddFirst(node);
                        continue;
                    }

                    _nodes[name] = _order.AddFirst(name);
                    if (_order.Count > max)
                    {
                        var last = _order.Last!;
                        _order.RemoveLast();
                        _nodes.Remove(last.Value);
                    }
                }
                return !before.SetEquals(_nodes.Keys);
            }
        }

        internal IReadOnlySet<string> Snapshot()
        {
            lock (_order)
                return new HashSet<string>(_order, StringComparer.Ordinal);
        }
    }
}

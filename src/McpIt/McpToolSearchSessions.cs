using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace McpIt;

/// <summary>
/// Per-session visible tool sets for <see cref="ToolSearchMode.Dynamic"/> (#29): the hidden
/// catalog tools that <c>search_tools</c> returned to a session, most recently found first,
/// bounded by <see cref="McpToolSearchOptions.MaxDiscoveredTools"/>.
/// </summary>
/// <remarks>
/// One instance per <see cref="McpToolSearchExtensions.WithToolSearch"/> registration (not a
/// static), keyed by the MCP session id. A session's entry is created by its first search and
/// removed when the SDK's session run loop ends (see
/// <see cref="McpToolSearchExtensions.WithToolSearch"/>, which wraps
/// <c>HttpServerTransportOptions.RunSessionHandler</c>). Transports without a session id (stdio)
/// have one session per process and use the key <c>""</c>.
/// </remarks>
internal sealed class McpToolSearchSessions
{
    private readonly ConcurrentDictionary<string, DiscoveredTools> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _discoverable;
    private readonly int _max;

    /// <param name="discoverable">The catalog tools hidden from <c>tools/list</c>: the only names
    /// a search can add to a session's list.</param>
    /// <param name="maxPerSession">Bound on each session's set.</param>
    internal McpToolSearchSessions(HashSet<string> discoverable, int maxPerSession)
    {
        _discoverable = discoverable;
        _max = maxPerSession;
    }

    /// <summary>Number of sessions with discovered tools.</summary>
    internal int Count => _sessions.Count;

    private static string Key(string? sessionId) => sessionId ?? string.Empty;

    /// <summary>
    /// Adds the found tools (best match first) to the session's set. Names that are not hidden
    /// catalog tools, or not accepted by <paramref name="isRegistered"/>, are ignored.
    /// </summary>
    /// <returns>True when the session's visible set changed (a tool was added or evicted), so the
    /// client should be told with <c>notifications/tools/list_changed</c>.</returns>
    internal bool Discover(string? sessionId, IReadOnlyList<string> found, Func<string, bool> isRegistered)
    {
        DiscoveredTools? set = null;
        var changed = false;
        // Least important first, so the best match ends up most recently found and is the last
        // to be evicted when a search returns more tools than the bound.
        for (var i = found.Count - 1; i >= 0; i--)
        {
            var name = found[i];
            if (!_discoverable.Contains(name) || !isRegistered(name))
                continue;
            set ??= _sessions.GetOrAdd(Key(sessionId), static (_, max) => new DiscoveredTools(max), _max);
            changed |= set.Touch(name);
        }
        return changed;
    }

    /// <summary>The session's discovered tools, or null when it has none.</summary>
    internal IReadOnlySet<string>? Snapshot(string? sessionId) =>
        _sessions.TryGetValue(Key(sessionId), out var set) ? set.Snapshot() : null;

    /// <summary>Forgets the session's set; called when the session ends.</summary>
    internal void Remove(string? sessionId) => _sessions.TryRemove(Key(sessionId), out _);

    // Bounded least-recently-found set. Small (default 20), so a lock is fine.
    private sealed class DiscoveredTools(int max)
    {
        private readonly LinkedList<string> _order = new();
        private readonly Dictionary<string, LinkedListNode<string>> _nodes = new(StringComparer.Ordinal);

        // Marks the tool as most recently found. True when it was not in the set before.
        internal bool Touch(string name)
        {
            lock (_order)
            {
                if (_nodes.TryGetValue(name, out var node))
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    return false;
                }

                _nodes[name] = _order.AddFirst(name);
                if (_order.Count > max)
                {
                    var last = _order.Last!;
                    _order.RemoveLast();
                    _nodes.Remove(last.Value);
                }
                return true;
            }
        }

        internal IReadOnlySet<string> Snapshot()
        {
            lock (_order)
                return new HashSet<string>(_order, StringComparer.Ordinal);
        }
    }
}

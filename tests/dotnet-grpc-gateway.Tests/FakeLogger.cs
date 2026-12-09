#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// In-memory <see cref="ILogger{TCategoryName}"/> that records every entry, its structured
/// properties, and the scopes that were active when it was written.
/// </summary>
/// <typeparam name="T">The logger category type.</typeparam>
internal sealed class FakeLogger<T> : ILogger<T>
{
    private readonly List<object> _scopes = new();

    /// <summary>Gets every entry written through this logger, in order.</summary>
    public List<FakeLogEntry> Entries { get; } = new();

    /// <inheritdoc />
    public IDisposable BeginScope<TState>(TState state) where TState : notnull
    {
        _scopes.Add(state);
        return new ScopeHandle(this, state);
    }

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
            ? pairs.ToDictionary(p => p.Key, p => p.Value)
            : new Dictionary<string, object?>();

        Entries.Add(new FakeLogEntry(
            logLevel,
            eventId,
            formatter(state, exception),
            properties,
            exception,
            _scopes.ToList()));
    }

    private void RemoveScope(object state)
    {
        var index = _scopes.FindLastIndex(s => ReferenceEquals(s, state));
        if (index >= 0)
            _scopes.RemoveAt(index);
    }

    private sealed class ScopeHandle(FakeLogger<T> owner, object state) : IDisposable
    {
        public void Dispose() => owner.RemoveScope(state);
    }
}

/// <summary>
/// A single entry captured by <see cref="FakeLogger{T}"/>.
/// </summary>
/// <param name="Level">The severity the entry was logged at.</param>
/// <param name="EventId">The event id supplied with the entry.</param>
/// <param name="Message">The formatted message text.</param>
/// <param name="Properties">The structured template values, keyed by placeholder name.</param>
/// <param name="Exception">The exception attached to the entry, if any.</param>
/// <param name="Scopes">The scope state objects that were active when the entry was written.</param>
internal sealed record FakeLogEntry(
    LogLevel Level,
    EventId EventId,
    string Message,
    IReadOnlyDictionary<string, object?> Properties,
    Exception? Exception,
    IReadOnlyList<object> Scopes);

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using SmartX.Core.Contracts;

namespace SmartX.Api.Services;

// Operator sessions, held in memory, so a restart signs everyone out. Only the SHA-256 digest
// of each token is stored, never the token itself.
public sealed class SessionStore
{
    private const int TokenBytes = 32;

    private readonly ConcurrentDictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
    private readonly TimeSpan _idleTimeout;
    private readonly TimeProvider _time;

    public SessionStore(GatewayOptions options, TimeProvider time)
    {
        _idleTimeout = TimeSpan.FromMinutes(Math.Max(1, options.SessionIdleMinutes));
        _time = time;
    }

    public int Count => _sessions.Count;

    public string Issue(OperatorProfileDto operatorProfile)
    {
        DropExpired();

        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes));
        _sessions[Digest(token)] = new Entry(operatorProfile, _time.GetUtcNow().UtcTicks);

        return token;
    }

    public bool TryResolve(string token, out OperatorProfileDto operatorProfile)
    {
        operatorProfile = null!;

        if (string.IsNullOrEmpty(token) || !_sessions.TryGetValue(Digest(token), out Entry? entry))
        {
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();

        if (entry.HasExpiredBy(now, _idleTimeout))
        {
            _sessions.TryRemove(Digest(token), out _);
            return false;
        }

        entry.Touch(now);
        operatorProfile = entry.Operator;

        return true;
    }

    public void Revoke(string token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            _sessions.TryRemove(Digest(token), out _);
        }
    }

    private void DropExpired()
    {
        DateTimeOffset now = _time.GetUtcNow();

        foreach ((string key, Entry entry) in _sessions)
        {
            if (entry.HasExpiredBy(now, _idleTimeout))
            {
                _sessions.TryRemove(key, out _);
            }
        }
    }

    private static string Digest(string token) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed class Entry
    {
        private long _lastSeenTicks;

        public Entry(OperatorProfileDto operatorProfile, long lastSeenTicks)
        {
            Operator = operatorProfile;
            _lastSeenTicks = lastSeenTicks;
        }

        public OperatorProfileDto Operator { get; }

        public bool HasExpiredBy(DateTimeOffset now, TimeSpan idleTimeout) =>
            now.UtcTicks - Interlocked.Read(ref _lastSeenTicks) > idleTimeout.Ticks;

        // Requests for one session arrive together, over HTTP and over the hub.
        public void Touch(DateTimeOffset now) => Interlocked.Exchange(ref _lastSeenTicks, now.UtcTicks);
    }
}

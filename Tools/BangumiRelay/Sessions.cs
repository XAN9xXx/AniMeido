using System.Security.Cryptography;
using System.Text;

namespace AniMeido.BangumiRelay;

internal sealed class Sessions(Func<DateTimeOffset> clock)
{
    private readonly Dictionary<string, Row> _rows = [];
    private readonly Lock _gate = new();
    private sealed class Row(int port, string challenge, DateTimeOffset expiry)
    {
        internal readonly int Port = port;
        internal readonly string Challenge = challenge;
        internal DateTimeOffset Expiry = expiry;
        internal string? Ticket;
        internal string? Code;
    }

    private static string Key() => Base64(RandomNumberGenerator.GetBytes(32));
    private static string Base64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static bool Valid(string value) => value.Length == 43 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool Equal(string left, string right) => CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(left), Encoding.ASCII.GetBytes(right));

    internal string Begin(int port, string challenge)
    {
        if (port is < 1024 or > 65535 || !Valid(challenge)) throw new ArgumentException();
        lock (_gate)
        {
            var now = clock();
            foreach (var pair in _rows)
                if (pair.Value.Expiry <= now) _rows.Remove(pair.Key);
            if (_rows.Count >= 256) throw new SessionLimitException();
            var state = Key();
            _rows.Add(state, new Row(port, challenge, now.AddMinutes(5)));
            return state;
        }
    }

    private Row Lookup(string state)
    {
        if (!Valid(state) || !_rows.TryGetValue(state, out var row)) throw new ArgumentException();
        if (row.Expiry > clock()) return row;
        _rows.Remove(state);
        throw new ArgumentException();
    }

    internal string Callback(string state, string? code)
    {
        lock (_gate)
        {
            var row = Lookup(state);
            if (row.Ticket != null) throw new ArgumentException();
            var location = $"http://127.0.0.1:{row.Port}/bangumi?state={state}";
            if (code == null)
            {
                _rows.Remove(state);
                return location + "&error=denied";
            }
            row.Code = code;
            row.Ticket = Key();
            row.Expiry = clock().AddSeconds(55);
            return location + "&ticket=" + row.Ticket;
        }
    }

    internal string Take(string state, string ticket, string proof)
    {
        if (!Valid(ticket) || !Valid(proof)) throw new ArgumentException();
        var challenge = Base64(SHA256.HashData(Encoding.ASCII.GetBytes(proof)));
        lock (_gate)
        {
            var row = Lookup(state);
            if (row.Ticket == null || !Equal(row.Ticket,ticket) || !Equal(row.Challenge,challenge))
                throw new ArgumentException();
            _rows.Remove(state);
            return row.Code!;
        }
    }
}

internal sealed class SessionLimitException : Exception;

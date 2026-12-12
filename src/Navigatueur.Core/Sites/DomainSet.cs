using System.Text;

namespace Navigatueur.Core.Sites;

/// <summary>
/// A big, read-only list of domains (the ad and phishing lists hold half a
/// million between them) kept as sorted 64-bit hashes: 8 bytes per domain
/// instead of the hundred or so of a string in a HashSet, and nothing to
/// allocate when looking one up. Two different domains sharing a hash is
/// possible in theory, about one chance in 10¹³ for a given site.
/// </summary>
public sealed class DomainSet
{
    private readonly ulong[] _hashes;

    private DomainSet(ulong[] hashes) => _hashes = hashes;

    public static DomainSet Empty { get; } = new(Array.Empty<ulong>());

    public int Count => _hashes.Length;

    public static DomainSet From(IEnumerable<string> domains) =>
        FromHashes(domains.Where(d => d.Length > 0).Select(d => Hash(d)).ToArray());

    /// <summary>One domain per line, blank lines and "#" comments aside — straight from the file's bytes, without a string per line.</summary>
    public static DomainSet Parse(ReadOnlySpan<byte> text)
    {
        if (text.StartsWith(Encoding.UTF8.Preamble))
        {
            text = text[Encoding.UTF8.Preamble.Length..];
        }

        var hashes = new List<ulong>(text.Length / 24);
        while (!text.IsEmpty)
        {
            var end = text.IndexOf((byte)'\n');
            var line = (end < 0 ? text : text[..end]).Trim(" \t\r"u8);
            text = end < 0 ? default : text[(end + 1)..];
            if (!line.IsEmpty && line[0] != (byte)'#')
            {
                hashes.Add(Hash(line));
            }
        }

        return FromHashes(hashes.ToArray());
    }

    /// <summary>True when <paramref name="host"/>, or a domain it's under, is in the list: "ads.example.com" is covered by "example.com".</summary>
    public bool Covers(ReadOnlySpan<char> host)
    {
        while (!host.IsEmpty)
        {
            if (Array.BinarySearch(_hashes, Hash(host)) >= 0)
            {
                return true;
            }

            var dot = host.IndexOf('.');
            host = dot < 0 ? default : host[(dot + 1)..];
        }

        return false;
    }

    private static DomainSet FromHashes(ulong[] hashes)
    {
        Array.Sort(hashes);
        var count = 0;
        foreach (var hash in hashes)
        {
            if (count == 0 || hashes[count - 1] != hash)
            {
                hashes[count++] = hash;
            }
        }

        return new DomainSet(count == hashes.Length ? hashes : hashes[..count]);
    }

    // FNV-1a over the lower-cased characters, then MurmurHash3's finalizer to spread it over all 64 bits.
    // Domains are ASCII (international ones come as "xn--…"), so bytes and characters give the same hash.
    private const ulong Seed = 14695981039346656037;

    private static ulong Hash(ReadOnlySpan<char> domain)
    {
        var hash = Seed;
        foreach (var c in domain)
        {
            hash = Add(hash, c);
        }

        return Spread(hash);
    }

    private static ulong Hash(ReadOnlySpan<byte> domain)
    {
        var hash = Seed;
        foreach (var b in domain)
        {
            hash = Add(hash, b);
        }

        return Spread(hash);
    }

    private static ulong Add(ulong hash, uint c) => (hash ^ (c is >= 'A' and <= 'Z' ? c | 0x20 : c)) * 1099511628211;

    private static ulong Spread(ulong hash)
    {
        hash ^= hash >> 33;
        hash *= 0xff51afd7ed558ccd;
        hash ^= hash >> 33;
        hash *= 0xc4ceb9fe1a85ec53;
        return hash ^ (hash >> 33);
    }
}

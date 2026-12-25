namespace Jarvis.Service;

/// <summary>
/// Reads bzip2. .NET has no reader for it, and the tar that comes with Windows 10 can't be counted on to have one either.
/// Every block carries a checksum, and a block that doesn't match is an error, never output.
/// </summary>
public sealed class Bunzip(Stream from) : Stream
{
    const int Group = 50, Longest = 20; const long BlockStart = 0x314159265359, End = 0x177245385090;
    static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(i => { var c = (uint)i << 24; for (int k = 0; k < 8; k++) c = (c & 0x80000000) != 0 ? c << 1 ^ 0x04C11DB7 : c << 1; return c; })];

    // ---- bits, highest first

    readonly byte[] _in = new byte[1 << 16]; int _at, _have, _bits, _beyond; ulong _hold;
    int Next()
    {
        if (_at == _have) { _have = from.Read(_in); _at = 0; if (_have == 0) return -1; }
        return _in[_at++];
    }
    /// <summary>Looks ahead. Past the end it sees zeros; using those up is the error, not seeing them.</summary>
    uint Peek(int n)
    {
        while (_bits < n) { var b = Next(); if (b < 0) { b = 0; _beyond += 8; } _hold = _hold << 8 | (uint)b; _bits += 8; }
        return (uint)(_hold >> _bits - n & (1UL << n) - 1);
    }
    void Skip(int n) { _bits -= n; if (_bits < _beyond) throw new InvalidDataException("The bzip2 file ends early."); }
    uint Bits(int n) { var v = Peek(n); Skip(n); return v; }

    // ---- one block

    uint[] _block = []; int _size, _left, _run, _same, _last; uint _pos, _crc, _want, _all; byte _byte; bool _open, _started, _done;

    bool Begin()
    {
        if (!_open)
        {
            if (Bits(24) != 0x425A68) throw new InvalidDataException("This isn't a bzip2 file."); var level = (int)Bits(8) - '0'; if (level is < 1 or > 9) throw new InvalidDataException("This isn't a bzip2 file.");
            _size = level * 100_000; if (_block.Length < _size) _block = new uint[_size]; _all = 0; _open = true;
        }
        var mark = (long)Bits(24) << 24 | Bits(24); var sum = Bits(16) << 16 | Bits(16);
        if (mark == End)
        {
            if (sum != _all) throw new InvalidDataException("The bzip2 file is damaged."); _open = false; Skip(_bits % 8);
            if (_bits - _beyond == 0) { var b = Next(); if (b < 0) return false; _hold = (uint)b; _bits = 8; _beyond = 0; } return Begin(); // several files may follow one another
        }
        if (mark != BlockStart) throw new InvalidDataException("The bzip2 file is damaged."); _want = sum; Load(); return true;
    }

    void Load()
    {
        if (Bits(1) != 0) throw new InvalidDataException("This old kind of bzip2 file isn't supported."); var origin = Bits(24);
        Span<byte> used = stackalloc byte[256]; int kinds = 0; var map = Bits(16);
        for (int i = 0; i < 16; i++) if ((map >> 15 - i & 1) != 0) { var row = Bits(16); for (int j = 0; j < 16; j++) if ((row >> 15 - j & 1) != 0) used[kinds++] = (byte)(i * 16 + j); }
        int groups = (int)Bits(3), n = (int)Bits(15); if (kinds == 0 || groups is < 2 or > 6 || n == 0) throw new InvalidDataException("The bzip2 file is damaged.");
        var pick = new byte[n]; Span<byte> order = [0, 1, 2, 3, 4, 5];
        for (int i = 0; i < n; i++) { int j = 0; while (Bits(1) != 0) if (++j >= groups) throw new InvalidDataException("The bzip2 file is damaged."); var v = order[j]; order[..j].CopyTo(order[1..]); order[0] = pick[i] = v; }

        int symbols = kinds + 2; var limit = new uint[groups, Longest + 2]; var first = new int[groups, Longest + 2]; var perm = new ushort[groups, symbols]; Span<int> length = stackalloc int[258];
        for (int g = 0; g < groups; g++)
        {
            var l = (int)Bits(5); for (int s = 0; s < symbols; s++) { while (true) { if (l is < 1 or > Longest) throw new InvalidDataException("The bzip2 file is damaged."); if (Bits(1) == 0) break; l += Bits(1) == 0 ? 1 : -1; } length[s] = l; }
            // Codes of one length are consecutive numbers, so each length needs only where it ends and where its symbols start.
            uint code = 0; int k = 0; for (int len = 1; len <= Longest; len++) { first[g, len] = k - (int)code; for (int s = 0; s < symbols; s++) if (length[s] == len) { perm[g, k++] = (ushort)s; code++; } limit[g, len] = code << Longest - len; code <<= 1; }
        }

        Span<int> count = stackalloc int[257]; count.Clear(); int total = 0, group = 0, left = 0, set = 0, run = 0, step = 1; var stop = symbols - 1;
        while (true)
        {
            if (left == 0) { if (group == n) throw new InvalidDataException("The bzip2 file is damaged."); set = pick[group++]; left = Group; } left--;
            var ahead = Peek(Longest); int len = 1; while (len <= Longest && ahead >= limit[set, len]) len++; if (len > Longest) throw new InvalidDataException("The bzip2 file is damaged."); Skip(len); var at = (int)(ahead >> Longest - len) + first[set, len]; int symbol = perm[set, at];
            if (symbol <= 1) { if (step > _size) throw new InvalidDataException("The bzip2 file is damaged."); run += step << symbol; step <<= 1; continue; }
            if (run > 0) { if (run > _size - total) throw new InvalidDataException("The bzip2 file is damaged."); var b = used[0]; count[b + 1] += run; _block.AsSpan(total, run).Fill(b); total += run; run = 0; step = 1; }
            if (symbol == stop) break; if (total == _size) throw new InvalidDataException("The bzip2 file is damaged.");
            var pos = symbol - 1; var hit = used[pos]; used[..pos].CopyTo(used[1..]); used[0] = hit; count[hit + 1]++; _block[total++] = hit;
        }
        if (origin >= total) throw new InvalidDataException("The bzip2 file is damaged.");
        for (int i = 1; i <= 256; i++) count[i] += count[i - 1];
        for (int i = 0; i < total; i++) { var b = (byte)_block[i]; _block[count[b]++] |= (uint)i << 8; }
        _pos = _block[origin] >> 8; _left = total; _crc = uint.MaxValue; _run = _same = 0; _last = -1;
    }

    public override int Read(Span<byte> to)
    {
        int n = 0;
        while (n < to.Length && !_done)
        {
            if (_run > 0) { _run--; Put(to, ref n, _byte); continue; }
            if (_left == 0)
            {
                if (_started) Check(); if (!Begin()) { _done = true; break; } _started = true; continue;
            }
            var e = _block[_pos]; _pos = e >> 8; _left--; var b = (byte)e;
            // Four equal bytes are followed by how many more there are.
            if (_same == 4) { _run = b; _same = 0; _last = -1; continue; }
            if (b == _last) _same++; else { _last = b; _same = 1; } _byte = b; Put(to, ref n, b);
        }
        return n;
    }
    void Check() { if (~_crc != _want) throw new InvalidDataException("The bzip2 file is damaged."); _all = (_all << 1 | _all >> 31) ^ _want; _started = false; }
    void Put(Span<byte> to, ref int n, byte b) { to[n++] = b; _crc = _crc << 8 ^ Table[_crc >> 24 ^ b]; }

    public override int Read(byte[] b, int at, int n) => Read(b.AsSpan(at, n));
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { } public override long Seek(long o, SeekOrigin f) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int at, int n) => throw new NotSupportedException();
    protected override void Dispose(bool all) { if (all) from.Dispose(); base.Dispose(all); }
}

using System.Numerics;

namespace AioLite;

// encodeur jpeg maison, pour sortir des images comme celles de l'app d'origine (electron -> libjpeg)
// 4:2:0, tables de quantif standard x qualite, huffman optimise, dct entiere "islow" de libjpeg
// entree: yuv 4:2:0 full range (y puis u puis v)
public sealed class Jpeg
{
    static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];
    static readonly byte[] StdLuma =
    [
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    ];
    static readonly byte[] StdChroma =
    [
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    ];

    readonly int _w, _h, _mcuX, _mcuY;
    readonly short[] _coef;              // coefs quantifies en zigzag, 6 blocs par mcu (4 y, u, v)
    readonly int[] _qLuma = new int[64], _qChroma = new int[64];
    readonly int[] _blk = new int[64];
    // tables huffman: 0 = dc y, 1 = ac y, 2 = dc uv, 3 = ac uv
    readonly int[][] _freq = [new int[257], new int[257], new int[257], new int[257]];
    readonly byte[][] _bits = [new byte[17], new byte[17], new byte[17], new byte[17]];
    readonly byte[][] _vals = [new byte[256], new byte[256], new byte[256], new byte[256]];
    readonly int[] _nVals = new int[4];
    readonly uint[][] _code = [new uint[256], new uint[256], new uint[256], new uint[256]];
    readonly byte[][] _size = [new byte[256], new byte[256], new byte[256], new byte[256]];
    byte[] _out;
    int _n;
    ulong _acc;
    int _accBits;

    public Jpeg(int w, int h)
    {
        _w = w; _h = h;
        _mcuX = (w + 15) / 16; _mcuY = (h + 15) / 16;
        _coef = new short[_mcuX * _mcuY * 6 * 64];
        _out = new byte[512 * 1024];
    }

    // valable jusqu'au prochain Encode
    public ReadOnlyMemory<byte> Data => _out.AsMemory(0, _n);

    // renvoie la taille du jpeg
    public int Encode(byte[] yuv, int quality)
    {
        MakeQuant(StdLuma, _qLuma, quality);
        MakeQuant(StdChroma, _qChroma, quality);
        Transform(yuv);

        foreach (var f in _freq) Array.Clear(f);
        Scan(count: true);
        for (int i = 0; i < 4; i++) BuildTable(i);

        _n = 0; _acc = 0; _accBits = 0;
        Header();
        Scan(count: false);
        if (_accBits > 0) { int pad = 8 - _accBits; Put((1u << pad) - 1, pad); } // on finit l'octet avec des 1
        Byte(0xFF); Byte(0xD9);
        return _n;
    }

    static void MakeQuant(byte[] std, int[] q, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        int scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        for (int i = 0; i < 64; i++) q[i] = Math.Clamp((std[i] * scale + 50) / 100, 1, 255);
    }

    void Transform(byte[] yuv)
    {
        int cw = (_w + 1) / 2, ch = (_h + 1) / 2;
        int uOff = _w * _h, vOff = uOff + cw * ch;
        int p = 0;
        for (int my = 0; my < _mcuY; my++)
        for (int mx = 0; mx < _mcuX; mx++)
        {
            for (int b = 0; b < 4; b++, p += 64)
                Block(yuv, 0, _w, _h, mx * 16 + (b & 1) * 8, my * 16 + (b >> 1) * 8, _qLuma, p);
            Block(yuv, uOff, cw, ch, mx * 8, my * 8, _qChroma, p); p += 64;
            Block(yuv, vOff, cw, ch, mx * 8, my * 8, _qChroma, p); p += 64;
        }
    }

    void Block(byte[] src, int off, int w, int h, int x0, int y0, int[] q, int p)
    {
        var d = _blk;
        for (int y = 0; y < 8; y++)
        {
            int row = off + Math.Min(y0 + y, h - 1) * w;
            for (int x = 0; x < 8; x++) d[y * 8 + x] = src[row + Math.Min(x0 + x, w - 1)] - 128; // on repete le bord
        }
        Dct(d);
        for (int i = 0; i < 64; i++)
        {
            int z = ZigZag[i], v = d[z], div = q[z] * 8; // la dct sort des valeurs x8
            _coef[p + i] = (short)(v < 0 ? -((-v + (div >> 1)) / div) : (v + (div >> 1)) / div);
        }
    }

    // dct entiere de libjpeg (jfdctint.c), lignes puis colonnes
    static void Dct(int[] d)
    {
        for (int i = 0; i < 64; i += 8) Pass(d, i, 1, true);
        for (int i = 0; i < 8; i++) Pass(d, i, 8, false);
    }

    static void Pass(int[] d, int o, int s, bool rows)
    {
        int t0 = d[o] + d[o + 7 * s], t7 = d[o] - d[o + 7 * s];
        int t1 = d[o + s] + d[o + 6 * s], t6 = d[o + s] - d[o + 6 * s];
        int t2 = d[o + 2 * s] + d[o + 5 * s], t5 = d[o + 2 * s] - d[o + 5 * s];
        int t3 = d[o + 3 * s] + d[o + 4 * s], t4 = d[o + 3 * s] - d[o + 4 * s];

        int t10 = t0 + t3, t13 = t0 - t3, t11 = t1 + t2, t12 = t1 - t2;
        int sh = rows ? 11 : 15, r = 1 << (sh - 1);
        if (rows) { d[o] = (t10 + t11) << 2; d[o + 4 * s] = (t10 - t11) << 2; }
        else { d[o] = (t10 + t11 + 2) >> 2; d[o + 4 * s] = (t10 - t11 + 2) >> 2; }
        int z1 = (t12 + t13) * 4433;
        d[o + 2 * s] = (z1 + t13 * 6270 + r) >> sh;
        d[o + 6 * s] = (z1 - t12 * 15137 + r) >> sh;

        z1 = t4 + t7;
        int z2 = t5 + t6, z3 = t4 + t6, z4 = t5 + t7, z5 = (z3 + z4) * 9633;
        t4 *= 2446; t5 *= 16819; t6 *= 25172; t7 *= 12299;
        z1 *= -7373; z2 *= -20995; z3 = z3 * -16069 + z5; z4 = z4 * -3196 + z5;
        d[o + 7 * s] = (t4 + z1 + z3 + r) >> sh;
        d[o + 5 * s] = (t5 + z2 + z4 + r) >> sh;
        d[o + 3 * s] = (t6 + z2 + z3 + r) >> sh;
        d[o + s] = (t7 + z1 + z4 + r) >> sh;
    }

    // 2 passages: un pour compter les symboles (tables optimales), un pour ecrire
    void Scan(bool count)
    {
        int dcY = 0, dcU = 0, dcV = 0;
        for (int p = 0; p < _coef.Length; p += 6 * 64)
        {
            for (int b = 0; b < 4; b++) One(p + b * 64, 0, ref dcY, count);
            One(p + 4 * 64, 2, ref dcU, count);
            One(p + 5 * 64, 2, ref dcV, count);
        }
    }

    void One(int p, int t, ref int lastDc, bool count)
    {
        int dc = _coef[p], diff = dc - lastDc;
        lastDc = dc;
        Symbol(t, 0, diff, count);
        int run = 0;
        for (int k = 1; k < 64; k++)
        {
            int v = _coef[p + k];
            if (v == 0) { run++; continue; }
            while (run > 15) { Only(t + 1, 0xF0, count); run -= 16; }
            Symbol(t + 1, run << 4, v, count);
            run = 0;
        }
        if (run > 0) Only(t + 1, 0, count);
    }

    void Only(int t, int sym, bool count)
    {
        if (count) _freq[t][sym]++;
        else Put(_code[t][sym], _size[t][sym]);
    }

    void Symbol(int t, int hi, int v, bool count)
    {
        int nb = 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(v));
        Only(t, hi | nb, count);
        if (!count && nb > 0) Put((uint)(v < 0 ? v - 1 : v) & ((1u << nb) - 1), nb);
    }

    // table huffman optimale (meme algo que jpeg_gen_optimal_table de libjpeg)
    void BuildTable(int t)
    {
        var freq = _freq[t];
        freq[256] = 1; // reserve le code tout a 1
        var codeSize = new int[257];
        var others = new int[257];
        Array.Fill(others, -1);
        while (true)
        {
            int c1 = -1, c2 = -1, v = int.MaxValue;
            for (int i = 0; i <= 256; i++) if (freq[i] != 0 && freq[i] <= v) { v = freq[i]; c1 = i; }
            v = int.MaxValue;
            for (int i = 0; i <= 256; i++) if (freq[i] != 0 && freq[i] <= v && i != c1) { v = freq[i]; c2 = i; }
            if (c2 < 0) break;
            freq[c1] += freq[c2]; freq[c2] = 0;
            codeSize[c1]++;
            while (others[c1] >= 0) { c1 = others[c1]; codeSize[c1]++; }
            others[c1] = c2;
            codeSize[c2]++;
            while (others[c2] >= 0) { c2 = others[c2]; codeSize[c2]++; }
        }
        // 16 bits max en jpeg
        var bits = new int[258];
        for (int i = 0; i <= 256; i++) if (codeSize[i] > 0) bits[codeSize[i]]++;
        for (int i = bits.Length - 1; i > 16; i--)
            while (bits[i] > 0)
            {
                int j = i - 2;
                while (bits[j] == 0) j--;
                bits[i] -= 2; bits[i - 1]++; bits[j + 1] += 2; bits[j]--;
            }
        int last = 16;
        while (bits[last] == 0) last--;
        bits[last]--; // on enleve le code reserve

        for (int i = 1; i <= 16; i++) _bits[t][i] = (byte)bits[i];
        int n = 0;
        for (int i = 1; i < 258; i++)
            for (int j = 0; j < 256; j++)
                if (codeSize[j] == i) _vals[t][n++] = (byte)j;
        _nVals[t] = n;

        uint code = 0;
        int k = 0;
        for (int l = 1; l <= 16; l++, code <<= 1)
            for (int i = 0; i < bits[l]; i++, k++) { _code[t][_vals[t][k]] = code++; _size[t][_vals[t][k]] = (byte)l; }
    }

    void Header()
    {
        Bytes([0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        for (int i = 0; i < 2; i++)
        {
            Bytes([0xFF, 0xDB, 0, 67, (byte)i]);
            var q = i == 0 ? _qLuma : _qChroma;
            for (int k = 0; k < 64; k++) Byte((byte)q[ZigZag[k]]);
        }
        Bytes([0xFF, 0xC0, 0, 17, 8, (byte)(_h >> 8), (byte)_h, (byte)(_w >> 8), (byte)_w, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1]);
        for (int t = 0; t < 4; t++)
        {
            int len = 19 + _nVals[t];
            Bytes([0xFF, 0xC4, (byte)(len >> 8), (byte)len, (byte)((t & 1) << 4 | t >> 1)]);
            Bytes(_bits[t].AsSpan(1, 16));
            Bytes(_vals[t].AsSpan(0, _nVals[t]));
        }
        Bytes([0xFF, 0xDA, 0, 12, 3, 1, 0, 2, 0x11, 3, 0x11, 0, 63, 0]);
    }

    void Put(uint code, int size)
    {
        _acc = _acc << size | code;
        _accBits += size;
        while (_accBits >= 8)
        {
            byte b = (byte)(_acc >> (_accBits - 8));
            Byte(b);
            if (b == 0xFF) Byte(0);
            _accBits -= 8;
        }
    }

    void Byte(byte b)
    {
        if (_n == _out.Length) Array.Resize(ref _out, _out.Length * 2);
        _out[_n++] = b;
    }

    void Bytes(ReadOnlySpan<byte> s) { foreach (var b in s) Byte(b); }
}

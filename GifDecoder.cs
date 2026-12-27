using System;
using System.Collections.Generic;

namespace VideoMonitor
{
    /// <summary>
    /// GIF（動くGIFを含む）を読み込んで、各コマの画像（Unity向けに下から上の行順）と表示時間にする。
    /// Unity は GIF を読めないので、自前で LZW を解く。メインスレッド以外で呼んでよい（Unity の API を使わない）。
    /// </summary>
    internal sealed class GifImage
    {
        public int Width, Height;
        public readonly List<byte[]> Frames = new List<byte[]>();   // RGBA32、下の行から
        public readonly List<float> Delays = new List<float>();     // 秒

        /// <summary>読み込み。maxBytes を超えるコマは捨てる（メモリを使いすぎないように）</summary>
        public static GifImage Decode(byte[] data, long maxBytes = 256L * 1024 * 1024, int maxFrameCount = int.MaxValue)
        {
            var r = new Reader(data);
            string sig = r.Ascii(6);
            if (sig != "GIF87a" && sig != "GIF89a") throw new Exception("not a GIF");
            var g = new GifImage { Width = r.U16(), Height = r.U16() };
            if (g.Width <= 0 || g.Height <= 0 || g.Width > 8192 || g.Height > 8192) throw new Exception("bad GIF size");
            int packed = r.U8();
            int bgIndex = r.U8();
            r.U8(); // aspect
            byte[] globalCT = null;
            if ((packed & 0x80) != 0) globalCT = r.Bytes(3 * (1 << ((packed & 7) + 1)));

            int w = g.Width, h = g.Height;
            var canvas = new byte[w * h * 4];   // 上の行から（GIF と同じ）
            byte[] saved = null;
            long frameBytes = (long)w * h * 4;
            long maxFrames = Math.Min(maxFrameCount, Math.Max(1, maxBytes / frameBytes));

            int delayCs = 0, disposal = 0, transIndex = -1;
            while (r.Pos < data.Length)
            {
                int b = r.U8();
                if (b == 0x3B) break;           // 終わり
                if (b == 0x21)                  // 拡張
                {
                    int label = r.U8();
                    if (label == 0xF9)
                    {
                        int size = r.U8();
                        int p = r.U8();
                        delayCs = r.U16();
                        int ti = r.U8();
                        r.Skip(size - 4);
                        r.U8(); // ブロック終わり
                        disposal = (p >> 2) & 7;
                        transIndex = (p & 1) != 0 ? ti : -1;
                    }
                    else r.SkipSubBlocks();
                    continue;
                }
                if (b != 0x2C) break;           // 想定外のデータ：ここまでで終わり

                int fx = r.U16(), fy = r.U16(), fw = r.U16(), fh = r.U16();
                int ip = r.U8();
                byte[] ct = globalCT;
                if ((ip & 0x80) != 0) ct = r.Bytes(3 * (1 << ((ip & 7) + 1)));
                bool interlace = (ip & 0x40) != 0;
                int minCode = r.U8();
                byte[] lzw = r.SubBlocks();
                byte[] idx = Lzw(lzw, minCode, fw * fh);

                if (disposal == 3) saved = (byte[])canvas.Clone();

                if (ct != null)
                {
                    int ctLen = ct.Length / 3;
                    for (int row = 0; row < fh; row++)
                    {
                        int srcRow = interlace ? InterlacedRow(row, fh) : row;
                        int y = fy + srcRow;
                        if (y < 0 || y >= h) continue;
                        for (int col = 0; col < fw; col++)
                        {
                            int x = fx + col;
                            if (x < 0 || x >= w) continue;
                            int k = row * fw + col;
                            if (k >= idx.Length) break;
                            int ci = idx[k];
                            if (ci == transIndex || ci >= ctLen) continue;
                            int o = (y * w + x) * 4;
                            canvas[o] = ct[ci * 3];
                            canvas[o + 1] = ct[ci * 3 + 1];
                            canvas[o + 2] = ct[ci * 3 + 2];
                            canvas[o + 3] = 255;
                        }
                    }
                }

                // Unity 用に上下を入れ替えて保存
                var outFrame = new byte[canvas.Length];
                int stride = w * 4;
                for (int y = 0; y < h; y++)
                    Buffer.BlockCopy(canvas, y * stride, outFrame, (h - 1 - y) * stride, stride);
                g.Frames.Add(outFrame);
                // 0 や極端に短い表示時間は、ブラウザと同じく 0.1 秒にする
                g.Delays.Add(delayCs <= 1 ? 0.1f : delayCs / 100f);
                if (g.Frames.Count >= maxFrames) break;

                // 次のコマの前の後始末
                if (disposal == 2)
                {
                    for (int row = 0; row < fh; row++)
                    {
                        int y = fy + row;
                        if (y < 0 || y >= h) continue;
                        for (int col = 0; col < fw; col++)
                        {
                            int x = fx + col;
                            if (x < 0 || x >= w) continue;
                            int o = (y * w + x) * 4;
                            canvas[o] = canvas[o + 1] = canvas[o + 2] = canvas[o + 3] = 0;
                        }
                    }
                }
                else if (disposal == 3 && saved != null) canvas = saved;
                delayCs = 0; disposal = 0; transIndex = -1;
            }
            if (g.Frames.Count == 0) throw new Exception("GIF has no frames");
            return g;
        }

        private static int InterlacedRow(int row, int h)
        {
            // 交互配置：8行おき(0) → 8行おき(4) → 4行おき(2) → 2行おき(1)
            int n1 = (h + 7) / 8, n2 = (h + 3) / 8, n3 = (h + 1) / 4;
            if (row < n1) return row * 8;
            row -= n1;
            if (row < n2) return row * 8 + 4;
            row -= n2;
            if (row < n3) return row * 4 + 2;
            row -= n3;
            return row * 2 + 1;
        }

        private static byte[] Lzw(byte[] data, int minCode, int pixelCount)
        {
            var output = new byte[pixelCount];
            int outPos = 0;
            int clear = 1 << minCode, end = clear + 1;
            int codeSize = minCode + 1, next = end + 1;
            var prefix = new int[4096];
            var suffix = new byte[4096];
            var length = new int[4096];
            for (int i = 0; i < clear; i++) { prefix[i] = -1; suffix[i] = (byte)i; length[i] = 1; }
            var stack = new byte[4097];
            int prev = -1;
            int bytePos = 0, bitBuf = 0, bitCnt = 0;

            while (outPos < pixelCount)
            {
                while (bitCnt < codeSize && bytePos < data.Length) { bitBuf |= data[bytePos++] << bitCnt; bitCnt += 8; }
                if (bitCnt < codeSize) break;
                int code = bitBuf & ((1 << codeSize) - 1);
                bitBuf >>= codeSize;
                bitCnt -= codeSize;

                if (code == clear) { codeSize = minCode + 1; next = end + 1; prev = -1; continue; }
                if (code == end) break;

                int cur;
                if (prev == -1)
                {
                    if (code >= clear) break;
                    output[outPos++] = suffix[code];
                    prev = code;
                    continue;
                }
                if (code < next) cur = code;
                else if (code == next) cur = prev;   // KwKwK
                else break;                          // 壊れたデータ

                // cur の文字列を取り出す
                int sp = 0, c = cur;
                while (c >= 0 && sp < stack.Length) { stack[sp++] = suffix[c]; c = c < clear ? -1 : prefix[c]; }
                byte f = stack[sp - 1];
                for (int i = sp - 1; i >= 0 && outPos < pixelCount; i--) output[outPos++] = stack[i];
                if (code == next && outPos < pixelCount) output[outPos++] = f;

                if (next < 4096)
                {
                    prefix[next] = prev;
                    suffix[next] = f;
                    length[next] = length[prev] + 1;
                    next++;
                    if (next == (1 << codeSize) && codeSize < 12) codeSize++;
                }
                prev = code;
            }
            return output;
        }

        private sealed class Reader
        {
            private readonly byte[] d;
            public int Pos;
            public Reader(byte[] data) { d = data; }
            public int U8() => Pos < d.Length ? d[Pos++] : 0x3B;
            public int U16() { int a = U8(); int b = U8(); return a | (b << 8); }
            public string Ascii(int n) { var s = new char[n]; for (int i = 0; i < n; i++) s[i] = (char)U8(); return new string(s); }
            public byte[] Bytes(int n)
            {
                var b = new byte[n];
                int k = Math.Min(n, d.Length - Pos);
                if (k > 0) Buffer.BlockCopy(d, Pos, b, 0, k);
                Pos += n;
                return b;
            }
            public void Skip(int n) { if (n > 0) Pos += n; }
            public void SkipSubBlocks() { int n; while ((n = U8()) > 0 && Pos < d.Length) Pos += n; }
            public byte[] SubBlocks()
            {
                var list = new List<byte>();
                int n;
                while ((n = U8()) > 0 && Pos < d.Length)
                {
                    int k = Math.Min(n, d.Length - Pos);
                    for (int i = 0; i < k; i++) list.Add(d[Pos + i]);
                    Pos += n;
                }
                return list.ToArray();
            }
        }
    }
}

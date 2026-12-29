// MPEG-TS cozumleyici: bit hizi, sureklilik hatasi, bos paket orani, servis adi, kodekler.
using System;
using System.Collections.Generic;
using System.Text;

namespace Qo100
{
    class TsAnalyzer
    {
        readonly object sync = new object();
        readonly int[] cc = new int[8192];
        readonly HashSet<int> pmtPids = new HashSet<int>();
        readonly Dictionary<int, byte[]> sections = new Dictionary<int, byte[]>();
        readonly Dictionary<int, int> fill = new Dictionary<int, int>();
        long bytes, packets, nulls, errors, winBytes, winPackets, winNulls, winErrors;
        DateTime winStart = DateTime.UtcNow, last = DateTime.MinValue;

        public string Service = "", Provider = "", VideoCodec = "", AudioCodec = "";
        public double Kbps, NullPct, ErrorsPerSec;
        public long TotalErrors { get { return errors; } }
        public long TotalPackets { get { return packets; } }
        public bool Active { get { return (DateTime.UtcNow - last).TotalSeconds < 1.5; } }
        public double IdleSeconds { get { return (DateTime.UtcNow - last).TotalSeconds; } }

        public TsAnalyzer() { Reset(); }

        public void Reset()
        {
            lock (sync)
            {
                for (int i = 0; i < cc.Length; i++) cc[i] = -1;
                pmtPids.Clear(); sections.Clear(); fill.Clear();
                bytes = packets = nulls = errors = winBytes = winPackets = winNulls = winErrors = 0;
                Service = Provider = VideoCodec = AudioCodec = ""; Kbps = NullPct = ErrorsPerSec = 0;
                winStart = DateTime.UtcNow; last = DateTime.MinValue;
            }
        }

        public void Feed(byte[] b, int off, int len)
        {
            lock (sync)
            {
                last = DateTime.UtcNow;
                for (int p = off; p + 188 <= off + len; p += 188)
                {
                    if (b[p] != 0x47) { errors++; continue; }
                    Packet(b, p);
                }
                bytes += len;
            }
        }

        // Saniyede bir kac kez cagrilir; pencere istatistiklerini gunceller
        public void Tick()
        {
            lock (sync)
            {
                double s = (DateTime.UtcNow - winStart).TotalSeconds; if (s < 0.9) return;
                Kbps = (bytes - winBytes) * 8 / s / 1000; long dp = packets - winPackets;
                NullPct = dp > 0 ? 100.0 * (nulls - winNulls) / dp : 0; ErrorsPerSec = (errors - winErrors) / s;
                winBytes = bytes; winPackets = packets; winNulls = nulls; winErrors = errors; winStart = DateTime.UtcNow;
            }
        }

        void Packet(byte[] b, int p)
        {
            packets++;
            int pid = ((b[p + 1] & 0x1F) << 8) | b[p + 2];
            if (pid == 0x1FFF) { nulls++; return; }
            if ((b[p + 1] & 0x80) != 0) { errors++; return; }
            int afc = (b[p + 3] >> 4) & 3, c = b[p + 3] & 15; bool pay = (afc & 1) != 0, disc = false; int q = p + 4;
            if ((afc & 2) != 0) { int al = b[q]; if (al > 0) disc = (b[q + 1] & 0x80) != 0; q += al + 1; }
            if (pay)
            {
                int prev = cc[pid];
                if (prev >= 0 && !disc && c != ((prev + 1) & 15) && c != prev) errors++;
                cc[pid] = c;
                if ((pid == 0 || pid == 0x11 || pmtPids.Contains(pid)) && q < p + 188) Psi(pid, b, q, p + 188 - q, (b[p + 1] & 0x40) != 0);
            }
        }

        void Psi(int pid, byte[] b, int q, int n, bool start)
        {
            if (start)
            {
                int ptr = b[q]; q += 1 + ptr; n -= 1 + ptr; if (n <= 0) return;
                sections[pid] = new byte[4100]; fill[pid] = 0;
            }
            byte[] s; if (!sections.TryGetValue(pid, out s)) return;
            int f = fill[pid], m = Math.Min(n, s.Length - f); Buffer.BlockCopy(b, q, s, f, m); f += m; fill[pid] = f;
            if (f < 3) return;
            int len = 3 + (((s[1] & 0x0F) << 8) | s[2]);
            if (f < len || len < 8) return;
            sections.Remove(pid); fill.Remove(pid);
            if (Crc(s, len) != 0) return;   // bozuk tablo servis adini kirletmesin
            try { Table(s, len); } catch (IndexOutOfRangeException) { }
        }

        static uint Crc(byte[] d, int n)
        {
            uint c = 0xFFFFFFFF;
            for (int i = 0; i < n; i++) { c ^= (uint)d[i] << 24; for (int k = 0; k < 8; k++) c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1; }
            return c;
        }

        void Table(byte[] s, int len)
        {
            if (s[0] == 0)            // PAT
                for (int i = 8; i + 4 <= len - 4; i += 4) { int prog = (s[i] << 8) | s[i + 1]; if (prog != 0) pmtPids.Add(((s[i + 2] & 0x1F) << 8) | s[i + 3]); }
            else if (s[0] == 2)       // PMT
            {
                int i = 12 + (((s[10] & 0x0F) << 8) | s[11]); string v = "", a = "";
                while (i + 5 <= len - 4)
                {
                    int st = s[i], dl = ((s[i + 3] & 0x0F) << 8) | s[i + 4];
                    switch (st)
                    {
                        case 0x01: case 0x02: v = "MPEG-2"; break;
                        case 0x10: v = "MPEG-4"; break;
                        case 0x1B: v = "H.264"; break;
                        case 0x24: v = "H.265"; break;
                        case 0x33: v = "H.266"; break;
                        case 0x03: case 0x04: a = "MP2"; break;
                        case 0x0F: case 0x11: a = "AAC"; break;
                        case 0x81: a = "AC-3"; break;
                        case 0x06: for (int k = i + 5; k + 1 < i + 5 + dl; k += 2 + s[k + 1]) if (s[k] == 0x05 && s[k + 1] >= 4) { string r = Encoding.ASCII.GetString(s, k + 2, 4); if (r == "Opus") a = "Opus"; else if (r == "AV01") v = "AV1"; } break;
                    }
                    i += 5 + dl;
                }
                VideoCodec = v; AudioCodec = a;
            }
            else if (s[0] == 0x42)    // SDT
            {
                int i = 11;
                while (i + 5 <= len - 4)
                {
                    int dl = ((s[i + 3] & 0x0F) << 8) | s[i + 4];
                    for (int k = i + 5; k + 1 < i + 5 + dl; k += 2 + s[k + 1])
                        if (s[k] == 0x48) { int pl = s[k + 3], nl = s[k + 4 + pl]; Provider = Text(s, k + 4, pl); Service = Text(s, k + 5 + pl, nl); }
                    i += 5 + dl;
                }
            }
        }

        // Havadan gelen metin: yalnizca yazdirilabilir karakterler
        static string Text(byte[] s, int o, int n)
        {
            if (n > 0 && s[o] < 0x20) { o++; n--; }
            var sb = new StringBuilder();
            foreach (char c in Encoding.GetEncoding("ISO-8859-9").GetString(s, o, Math.Max(0, n))) if (c >= ' ' && c < 0x7F || c >= 0xA0) sb.Append(c);
            return sb.Length > 40 ? sb.ToString(0, 40) : sb.ToString();
        }
    }
}

// Ayarlar ve gunluk.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Qo100
{
    static class Json
    {
        public static string Write(object o) { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(o); }
        public static Dictionary<string, object> Read(string s)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(s) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }
        public static object Get(object o, params object[] path)
        {
            foreach (var p in path)
            {
                var d = o as Dictionary<string, object>; var a = o as object[];
                if (d != null && p is string) { if (!d.TryGetValue((string)p, out o)) return null; }
                else if (a != null && p is int && (int)p < a.Length) o = a[(int)p];
                else return null;
            }
            return o;
        }
        public static double Num(object o, double def)
        {
            if (o == null) return def;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return def; }
        }
        // JSON'da NaN yoktur: gecersiz olcum null gider
        public static object R(double v, int digits) { if (double.IsNaN(v) || double.IsInfinity(v)) return null; return Math.Round(v, digits); }
    }

    static class Log
    {
        static readonly object sync = new object(); static string file;
        public static readonly List<object[]> Lines = new List<object[]>(); static int id;
        public static void Init(string dir)
        {
            file = Path.Combine(dir, "gunluk.txt");
            try { if (File.Exists(file) && new FileInfo(file).Length > 2000000) File.Delete(file); } catch { }
        }
        // level: 0 bilgi, 1 uyari, 2 hata. Arayuzde serit telgrafa basilir.
        public static void Say(int level, string msg)
        {
            lock (sync)
            {
                Lines.Add(new object[] { ++id, level, DateTime.Now.ToString("HH:mm:ss"), msg }); if (Lines.Count > 60) Lines.RemoveAt(0);
                try { if (file != null) File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + "BUH"[level] + " " + msg + Environment.NewLine, Encoding.UTF8); } catch { }
            }
        }
        public static object[] Tail(int n) { lock (sync) return Lines.GetRange(Math.Max(0, Lines.Count - n), Math.Min(n, Lines.Count)).ToArray(); }
    }

    class Config
    {
        readonly string path; readonly object sync = new object();
        readonly Dictionary<string, object> v;
        static readonly Dictionary<string, object> Def = new Dictionary<string, object> {
            {"demo", true}, {"call", ""}, {"rxFreq", 10491.5}, {"rxSr", 1500}, {"rxGain", 40}, {"rxAlpha", 0.2}, {"afc", true},
            {"link", true}, {"txFreq", 10497.75}, {"txSr", 333}, {"txMod", "QPSK"}, {"txFec", "3/4"}, {"txAlpha", 0.2}, {"txAtt", 30.0}, {"txLimit", true}, {"txMax", 10},
            {"txSrc", "test"}, {"cam", ""}, {"mic", ""}, {"camSize", "auto"}, {"micGain", 0.0}, {"file", ""}, {"codec", "h265"}, {"hw", true}, {"audioK", 32},
            {"lnbLo", 9750.0}, {"lnbCorr", 0.0}, {"txCorr", 0.0}, {"rate", 2.5}, {"rxDev", ""}, {"txDev", ""}, {"iqFile", ""}, {"txW", 0.0},
            {"pluto", "192.168.2.1"}, {"ffmpeg", ""}, {"vol", 60}, {"recDir", ""} };

        public Config(string file)
        {
            path = file; v = new Dictionary<string, object>(Def);
            try
            {
                if (File.Exists(path)) foreach (var kv in Json.Read(File.ReadAllText(path, Encoding.UTF8))) { string e; Set(kv.Key, kv.Value, out e); }
            }
            catch (Exception ex) { Log.Say(1, "Ayar dosyası okunamadı, varsayılanlar kullanılıyor: " + ex.Message); }
        }

        public string S(string k) { lock (sync) return Convert.ToString(v[k], CultureInfo.InvariantCulture); }
        public double D(string k) { lock (sync) return Convert.ToDouble(v[k], CultureInfo.InvariantCulture); }
        public bool B(string k) { lock (sync) return (bool)v[k]; }
        public Dictionary<string, object> All() { lock (sync) return new Dictionary<string, object>(v); }

        static readonly Dictionary<string, double[]> Range = new Dictionary<string, double[]> {
            {"rxFreq", new[]{10489.4,10499.6}}, {"txFreq", new[]{10490.5,10499.5}}, {"rxSr", new[]{25.0,2000}}, {"txSr", new[]{33.0,1500}}, {"rxGain", new[]{0.0,73}},
            {"rxAlpha", new[]{0.05,0.35}}, {"txAlpha", new[]{0.05,0.35}}, {"txAtt", new[]{0.0,80}}, {"txMax", new[]{1.0,60}}, {"micGain", new[]{-30.0,30}}, {"audioK", new[]{16.0,192}},
            {"lnbLo", new[]{0.0,10490}}, {"lnbCorr", new[]{-500.0,500}}, {"txCorr", new[]{-500.0,500}}, {"rate", new[]{2.1,10}}, {"txW", new[]{0.0,200}}, {"vol", new[]{0.0,100}} };
        static readonly Dictionary<string, string[]> Allowed = new Dictionary<string, string[]> {
            {"txMod", new[]{"QPSK","8PSK","16APSK","32APSK"}},
            {"txSrc", new[]{"test","cam","screen","file","obs"}}, {"codec", new[]{"h264","h265"}}, {"camSize", new[]{"auto","640x480","1280x720","1920x1080"}} };

        public bool Set(string k, object val, out string err)
        {
            err = null; object d; if (!Def.TryGetValue(k, out d)) { err = "Bilinmeyen ayar: " + k; return false; }
            object nv;
            if (d is bool) nv = val is bool ? val : (object)(Convert.ToString(val).ToLowerInvariant() == "true");
            else if (d is string)
            {
                string s = (Convert.ToString(val, CultureInfo.InvariantCulture) ?? "").Trim(); string[] al;
                if (s.IndexOf('"') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0) { err = "Geçersiz karakter"; return false; }
                if (k == "call") s = s.ToUpperInvariant(); if (k == "pluto") { if (s == "") s = "192.168.2.1"; if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9.\-]{1,60}(:\d{2,5})?$")) { err = "Pluto adresi geçersiz: " + s; return false; } }
                if (Allowed.TryGetValue(k, out al) && Array.IndexOf(al, s) < 0) { err = "Geçersiz değer: " + s; return false; }
                nv = s;
            }
            else
            {
                double x = Json.Num(val, double.NaN); if (double.IsNaN(x) || double.IsInfinity(x)) { err = "Sayı bekleniyor: " + k; return false; }
                double[] r; if (Range.TryGetValue(k, out r)) x = Math.Max(r[0], Math.Min(r[1], x)); nv = x;
            }
            lock (sync) v[k] = nv; return true;
        }

        public void Save()
        {
            // Virus tarayicisi dosyayi kisa sure tutabilir: birkac kez denenir, olmazsa uzerine yazilir
            lock (sync)
            {
                string t = path + ".yeni", j = Json.Write(v); var enc = new UTF8Encoding(false);
                for (int i = 0; ; i++)
                    try { if (i < 5) { File.WriteAllText(t, j, enc); if (File.Exists(path)) File.Replace(t, path, null); else File.Move(t, path); } else { File.WriteAllText(path, j, enc); File.Delete(t); } return; }
                    catch (Exception ex) { if (i >= 6) { Log.Say(1, "Ayarlar kaydedilemedi: " + ex.Message.Trim()); return; } System.Threading.Thread.Sleep(20); }
            }
        }
    }

    class AppException : Exception { public AppException(string m) : base(m) { } }
}

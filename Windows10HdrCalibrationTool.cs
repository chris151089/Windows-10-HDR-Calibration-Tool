// Windows 10 HDR Calibration Tool (ab Windows 10 Version 2004).
// Kompilierbar mit dem C#-5-Compiler aus dem .NET Framework 4 (siehe build.cmd).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Windows 10 HDR Calibration Tool")]
[assembly: System.Reflection.AssemblyProduct("Windows 10 HDR Calibration Tool")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2027 chris151089, MIT License")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

[StructLayout(LayoutKind.Sequential)]
struct Luid { public uint Low; public int High; }

// Oberflaechensprache: wie Windows, per Knopf umschaltbar.
static class Lang
{
    public const string Key = "Software\\Windows10HdrCalibrationTool";
    public static bool German = true;
    public static CultureInfo Culture { get { return CultureInfo.GetCultureInfo(German ? "de-DE" : "en-US"); } }
    public static string T(string german, string english) { return German ? german : english; }

    public static void Load()
    {
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key))
        {
            string v = k == null ? null : k.GetValue("Sprache") as string;
            German = (v ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) == "de";
        }
    }
    public static void Toggle()
    {
        German = !German;
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Sprache", German ? "de" : "en");
    }
}

static class Com
{
    public static T Fn<T>(IntPtr obj, int slot)
    {
        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size), typeof(T));
    }
    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new Exception(what + Lang.T(" ist fehlgeschlagen (0x", " failed (0x") + hr.ToString("X8") + ").");
    }
    public static void Release(ref IntPtr p)
    {
        if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; }
    }
}

// ---------------------------------------------------------------- Bildschirme

class DisplayInfo
{
    public string Device, Name;
    public Rectangle Bounds;
    public bool Hdr;
    public float[] Prim;              // rx ry gx gy bx by wx wy
    public float Min, Max, FullFrame; // nits
    public Luid Adapter;
    public uint SourceId, TargetId;
    public Luid TargetAdapter;
    public bool HasPath;

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(uint flags, ref uint paths, IntPtr pathArr, ref uint modes, IntPtr modeArr, IntPtr topology);
    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(IntPtr packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    static extern int GetDeviceInfo([In, Out] int[] packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")]
    static extern int SetDeviceInfo(int[] packet);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumFn(IntPtr self, uint i, out IntPtr obj);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int DescFn(IntPtr self, IntPtr desc);

    public static List<DisplayInfo> List()
    {
        var result = new List<DisplayInfo>();
        Guid idFactory = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Guid idOutput6 = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
        IntPtr factory;
        Com.Check(CreateDXGIFactory1(ref idFactory, out factory), "CreateDXGIFactory1");
        IntPtr desc = Marshal.AllocHGlobal(256);
        for (uint a = 0; ; a++)
        {
            IntPtr adapter;
            if (Com.Fn<EnumFn>(factory, 7)(factory, a, out adapter) < 0) break;
            for (uint o = 0; ; o++)
            {
                IntPtr output, out6;
                if (Com.Fn<EnumFn>(adapter, 7)(adapter, o, out output) < 0) break;
                if (Marshal.QueryInterface(output, ref idOutput6, out out6) >= 0)
                {
                    if (Com.Fn<DescFn>(out6, 27)(out6, desc) >= 0)
                    {
                        var d = new DisplayInfo();
                        d.Device = d.Name = Marshal.PtrToStringUni(desc);
                        d.Bounds = Rectangle.FromLTRB(Marshal.ReadInt32(desc, 64), Marshal.ReadInt32(desc, 68),
                                                      Marshal.ReadInt32(desc, 72), Marshal.ReadInt32(desc, 76));
                        d.Hdr = Marshal.ReadInt32(desc, 100) == 12; // RGB_FULL_G2084_NONE_P2020
                        var f = new float[11];
                        Marshal.Copy(new IntPtr(desc.ToInt64() + 104), f, 0, 11);
                        d.Prim = new float[8];
                        Array.Copy(f, d.Prim, 8);
                        d.Min = f[8]; d.Max = f[9]; d.FullFrame = f[10];
                        result.Add(d);
                    }
                    Com.Release(ref out6);
                }
                Com.Release(ref output);
            }
            Com.Release(ref adapter);
        }
        Marshal.FreeHGlobal(desc);
        Com.Release(ref factory);
        FillPaths(result);
        return result;
    }

    // Helligkeit von SDR-Weiss (Desktop) in nits; 0, wenn unbekannt.
    public double GetSdrWhite()
    {
        int[] q = { 11, 24, (int)TargetAdapter.Low, TargetAdapter.High, (int)TargetId, 0 };
        return GetDeviceInfo(q) == 0 ? q[5] * 0.08 : 0;
    }
    // Entspricht dem Windows-Regler "Helligkeitsbalance fuer SDR-Inhalte".
    // Windows 10 hat dafuer keine dokumentierte Funktion; Paket 0xFFFFFFEE nutzt auch die Einstellungen-App.
    public void SetSdrWhite(double nits)
    {
        int[] q = { unchecked((int)0xFFFFFFEE), 28, (int)TargetAdapter.Low, TargetAdapter.High, (int)TargetId,
                    (int)Math.Round(nits * 12.5), 1 };
        int err = SetDeviceInfo(q);
        if (err != 0) throw new Exception(Lang.T("Die Desktop-Helligkeit konnte nicht gesetzt werden (Fehler ", "Could not set the desktop brightness (error ") + err + ").");
    }

    // Gemeldete Werte: 8 Farbkoordinaten, Min, Max, Vollbild.
    public float[] Values()
    {
        var v = new float[11];
        Array.Copy(Prim, v, 8);
        v[8] = Min; v[9] = Max; v[10] = FullFrame;
        return v;
    }

    public static DisplayInfo Find(string device)
    {
        return List().Find(delegate(DisplayInfo d) { return d.Device == device; });
    }

    static void FillPaths(List<DisplayInfo> list)
    {
        const uint activeOnly = 2;
        uint np, nm;
        if (GetDisplayConfigBufferSizes(activeOnly, out np, out nm) != 0) return;
        IntPtr paths = Marshal.AllocHGlobal((int)np * 72), modes = Marshal.AllocHGlobal((int)nm * 64);
        IntPtr packet = Marshal.AllocHGlobal(420);
        if (QueryDisplayConfig(activeOnly, ref np, paths, ref nm, modes, IntPtr.Zero) == 0)
        {
            for (int i = 0; i < np; i++)
            {
                IntPtr p = new IntPtr(paths.ToInt64() + i * 72);
                string dev = Query(packet, 1, 84, 20, p, 0, 8);
                string name = Query(packet, 2, 420, 36, p, 20, 28);
                foreach (var d in list)
                {
                    if (d.Device != dev || d.HasPath) continue;
                    d.HasPath = true;
                    d.Adapter.Low = (uint)Marshal.ReadInt32(p, 0);
                    d.Adapter.High = Marshal.ReadInt32(p, 4);
                    d.SourceId = (uint)Marshal.ReadInt32(p, 8);
                    d.TargetAdapter.Low = (uint)Marshal.ReadInt32(p, 20);
                    d.TargetAdapter.High = Marshal.ReadInt32(p, 24);
                    d.TargetId = (uint)Marshal.ReadInt32(p, 28);
                    if (!string.IsNullOrEmpty(name)) d.Name = name.Trim();
                }
            }
        }
        Marshal.FreeHGlobal(packet); Marshal.FreeHGlobal(paths); Marshal.FreeHGlobal(modes);
    }

    static string Query(IntPtr packet, int type, int size, int textOffset, IntPtr path, int luidOffset, int idOffset)
    {
        for (int i = 0; i < size; i += 4) Marshal.WriteInt32(packet, i, 0);
        Marshal.WriteInt32(packet, 0, type);
        Marshal.WriteInt32(packet, 4, size);
        Marshal.WriteInt64(packet, 8, Marshal.ReadInt64(path, luidOffset));
        Marshal.WriteInt32(packet, 16, Marshal.ReadInt32(path, idOffset));
        if (DisplayConfigGetDeviceInfo(packet) != 0) return null;
        return Marshal.PtrToStringUni(new IntPtr(packet.ToInt64() + textOffset));
    }
}

// ---------------------------------------------------------------- ICC-Profil

static class IccProfile
{
    static void U32(List<byte> b, uint v) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }
    static void U16(List<byte> b, int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }
    static void Sig(List<byte> b, string s) { foreach (char c in s) b.Add((byte)c); }
    static void Fix(List<byte> b, double v) { U32(b, (uint)(int)Math.Round(v * 65536.0)); }

    static byte[] Text(string s)
    {
        var b = new List<byte>();
        Sig(b, "mluc"); U32(b, 0); U32(b, 1); U32(b, 12);
        Sig(b, "enUS"); U32(b, (uint)s.Length * 2); U32(b, 28);
        b.AddRange(Encoding.BigEndianUnicode.GetBytes(s));
        return b.ToArray();
    }
    static byte[] Xyz(double x, double y, double z)
    {
        var b = new List<byte>();
        Sig(b, "XYZ "); U32(b, 0); Fix(b, x); Fix(b, y); Fix(b, z);
        return b.ToArray();
    }
    static byte[] Gamma22()
    {
        var b = new List<byte>();
        Sig(b, "curv"); U32(b, 0); U32(b, 1); U16(b, 0x0233);
        return b.ToArray();
    }

    // Saettigung als XYZ->XYZ-Matrix: s*I + (1-s)*(Weiss * Luminanzzeile).
    public static double[] SaturationMatrix(double s)
    {
        double k = 1 - s;
        return new double[] {
            s, k * 0.95046, 0, 0,
            0, s + k,       0, 0,
            0, k * 1.08906, s, 0 };
    }

    // Gamma-Korrektur auf dem PQ-Signal: bis SDR-Weiss wird die sRGB-Kurve durch das gewaehlte Gamma ersetzt.
    public static double GammaCurve(double e, double white, double gamma)
    {
        double n = Pq.ToNits(e);
        if (e <= 0 || n >= white) return e;
        double v = n / white;
        double signal = v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
        return Pq.FromNits(white * Math.Pow(signal, gamma));
    }

    // gammaWhite: SDR-Weiss in nits oder 0 ohne Gamma-Korrektur.
    static byte[] Mhc2(double min, double max, double sat, double gammaWhite, double gamma)
    {
        var b = new List<byte>();
        uint n = gammaWhite > 0 ? 4096u : 2u;
        Sig(b, "MHC2"); U32(b, 0); U32(b, n);
        Fix(b, min + 0.00005); Fix(b, max); // Windows schneidet Min auf 0,0001 ab
        const uint matrix = 36, lut = 36 + 48;
        uint lutSize = 8 + 4 * n;
        U32(b, matrix); U32(b, lut); U32(b, lut + lutSize); U32(b, lut + 2 * lutSize);
        foreach (double v in SaturationMatrix(sat)) Fix(b, v);
        for (int c = 0; c < 3; c++)
        {
            Sig(b, "sf32"); U32(b, 0);
            for (int i = 0; i < n; i++)
            {
                double e = i / (double)(n - 1);
                Fix(b, gammaWhite > 0 ? GammaCurve(e, gammaWhite, gamma) : e);
            }
        }
        return b.ToArray();
    }

    static double[] Solve3(double[,] m, double[] r)
    {
        double d = Det(m);
        var x = new double[3];
        for (int c = 0; c < 3; c++)
        {
            var t = (double[,])m.Clone();
            for (int i = 0; i < 3; i++) t[i, c] = r[i];
            x[c] = Det(t) / d;
        }
        return x;
    }
    static double Det(double[,] m)
    {
        return m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
             - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
             + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
    }

    public static byte[] Build(string title, float[] prim, double min, double max, double fullFrame, double sat, double gammaWhite, double gamma, float[] original)
    {
        // Auf die Genauigkeit des Profils runden, damit Zuruecklesen und Neuschreiben dasselbe ergibt.
        sat = Math.Round(sat * 65536) / 65536;
        gamma = Math.Round(gamma * 65536) / 65536;
        // Windows schneidet die Koordinaten auf 1/1024 ab; etwas aufrunden, damit sie gleich bleiben.
        prim = Array.ConvertAll(prim, delegate(float v) { return v + 0.0004f; });
        // Primaerfarben so skalieren, dass ihre Summe den Weisspunkt (Y=1) ergibt.
        var m = new double[3, 3];
        for (int c = 0; c < 3; c++)
        {
            double x = prim[c * 2], y = prim[c * 2 + 1];
            m[0, c] = x / y; m[1, c] = 1; m[2, c] = (1 - x - y) / y;
        }
        double wx = prim[6], wy = prim[7];
        var w = new double[] { wx / wy, 1, (1 - wx - wy) / wy };
        var k = Solve3(m, w);

        var tags = new List<KeyValuePair<string, byte[]>>();
        Action<string, byte[]> add = delegate(string n, byte[] d) { tags.Add(new KeyValuePair<string, byte[]>(n, d)); };
        add("desc", Text(title));
        add("cprt", Text("Public Domain"));
        add("wtpt", Xyz(w[0], w[1], w[2]));
        string[] names = { "rXYZ", "gXYZ", "bXYZ" };
        for (int c = 0; c < 3; c++) add(names[c], Xyz(m[0, c] * k[c], m[1, c] * k[c], m[2, c] * k[c]));
        add("rTRC", Gamma22()); add("gTRC", Gamma22()); add("bTRC", Gamma22());
        add("lumi", Xyz(0, fullFrame, 0));
        add("MHC2", Mhc2(min, max, sat, gammaWhite, gamma));
        if (original != null)
        {
            var o = new List<byte>();
            Sig(o, OriginalTag); U32(o, 0);
            foreach (float v in original) Fix(o, v);
            add(OriginalTag, o.ToArray());
        }

        var table = new List<byte>();
        var data = new List<byte>();
        uint start = (uint)(128 + 4 + tags.Count * 12);
        U32(table, (uint)tags.Count);
        foreach (var t in tags)
        {
            Sig(table, t.Key); U32(table, start + (uint)data.Count); U32(table, (uint)t.Value.Length);
            data.AddRange(t.Value);
            while (data.Count % 4 != 0) data.Add(0);
        }

        var h = new List<byte>();
        U32(h, start + (uint)data.Count);
        U32(h, 0); U32(h, 0x04300000);
        Sig(h, "mntrRGB XYZ ");
        DateTime now = DateTime.UtcNow;
        foreach (int v in new int[] { now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second }) U16(h, v);
        Sig(h, "acspMSFT");
        U32(h, 0); U32(h, 0); U32(h, 0); U32(h, 0); U32(h, 0); // Flags, Hersteller, Modell, Attribute
        U32(h, 0);                                             // Rendering Intent
        U32(h, 0xF6D6); U32(h, 0x10000); U32(h, 0xD32D);       // PCS D50
        while (h.Count < 128) h.Add(0);
        h.AddRange(table); h.AddRange(data);
        return h.ToArray();
    }

    const string OriginalTag = "HKal"; // privates Tag: Werte vor der Kalibrierung

    static int I32(byte[] f, int o) { return (f[o] << 24) | (f[o + 1] << 16) | (f[o + 2] << 8) | f[o + 3]; }
    static int FindTag(byte[] f, string name)
    {
        int n = I32(f, 128);
        for (int i = 0; i < n; i++)
            if (Encoding.ASCII.GetString(f, 132 + i * 12, 4) == name) return I32(f, 132 + i * 12 + 4);
        return -1;
    }

    // Liest die Saettigung aus einem von uns erzeugten Profil zurueck (Spur = 2s + 1).
    public static double ReadSaturation(byte[] f)
    {
        int tag = FindTag(f, "MHC2");
        if (tag < 0 || I32(f, tag + 20) == 0) return 1;
        int q = tag + I32(f, tag + 20);
        double trace = (I32(f, q) + (double)I32(f, q + 20) + I32(f, q + 40)) / 65536.0;
        return (trace - 1) / 2;
    }

    // 0-10: gemeldete Werte vor der Kalibrierung, 11: SDR-Weiss davor, 12: gesetztes SDR-Weiss,
    // 13: SDR-Weiss der Gamma-Korrektur (0 = aus), 14: Gammawert,
    // 15: 1 = Gamma von der Automatik pausiert. Aeltere Profile enthalten nur 0-10 oder 0-13 (Gamma 2,2).
    public const int OriginalCount = 16;
    public static int LutSize(byte[] f) { return I32(f, FindTag(f, "MHC2") + 8); }

    // Gleiches Profil mit pausierter oder wieder aktiver Gamma-Korrektur.
    public static byte[] WithPause(byte[] f, string title, bool paused)
    {
        float[] o = ReadOriginal(f);
        o[15] = paused ? 1 : 0;
        int m = FindTag(f, "MHC2");
        return Build(title, o, I32(f, m + 12) / 65536.0 - 0.00005, I32(f, m + 16) / 65536.0, I32(f, FindTag(f, "lumi") + 12) / 65536.0,
                     ReadSaturation(f), paused ? 0 : o[13], o[14], o);
    }

    public static float[] ReadOriginal(byte[] f)
    {
        int n = I32(f, 128);
        for (int i = 0; i < n; i++)
        {
            int e = 132 + i * 12;
            if (Encoding.ASCII.GetString(f, e, 4) != OriginalTag) continue;
            int tag = I32(f, e + 4), count = Math.Min(OriginalCount, (I32(f, e + 8) - 8) / 4);
            var v = new float[OriginalCount];
            for (int k = 0; k < count; k++) v[k] = I32(f, tag + 8 + k * 4) / 65536f;
            if (v[13] > 0 && v[14] <= 0) v[14] = 2.2f;
            return v;
        }
        return null;
    }
}
static class ProfileStore
{
    public const string Prefix = "Windows 10 HDR Calibration ";
    const int SystemWide = 0, CurrentUser = 1, Icc = 0, ExtendedMode = 8; // CPST_EXTENDED_DISPLAY_COLOR_MODE
    const uint ClassMonitor = 0x6D6E7472; // 'mntr'

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool InstallColorProfileW(string machine, string file);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UninstallColorProfileW(string machine, string file, bool delete);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetColorDirectoryW(string machine, StringBuilder buf, ref uint size);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WcsSetUsePerUserProfiles(string device, uint cls, bool perUser);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    static extern int ColorProfileAddDisplayAssociation(int scope, string name, Luid adapter, uint source, bool setDefault, bool advanced);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    static extern int ColorProfileRemoveDisplayAssociation(int scope, string name, Luid adapter, uint source, bool advanced);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    static extern int ColorProfileSetDisplayDefaultAssociation(int scope, string name, int type, int subType, Luid adapter, uint source);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    static extern int ColorProfileGetDisplayDefault(int scope, Luid adapter, uint source, int type, int subType, out IntPtr name);
    [DllImport("mscms.dll")]
    static extern int ColorProfileGetDisplayUserScope(Luid adapter, uint source, out int scope);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr p);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevicesW(string device, uint i, ref DisplayDevice dd, uint flags);

    public static bool Supported()
    {
        try { Marshal.Prelink(typeof(ProfileStore).GetMethod("ColorProfileAddDisplayAssociation",
                  System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)); return true; }
        catch (EntryPointNotFoundException) { return false; }
    }

    static string ColorDir()
    {
        uint size = 1040;
        var sb = new StringBuilder(520);
        if (!GetColorDirectoryW(null, sb, ref size)) throw new System.ComponentModel.Win32Exception();
        return sb.ToString();
    }

    // Name des aktiven HDR-Profils des Benutzers oder null.
    public static string Active(DisplayInfo d)
    {
        IntPtr p;
        if (!d.HasPath || ColorProfileGetDisplayDefault(CurrentUser, d.Adapter, d.SourceId, Icc, ExtendedMode, out p) < 0 || p == IntPtr.Zero)
            return null;
        string s = Marshal.PtrToStringUni(p);
        LocalFree(p);
        return string.IsNullOrEmpty(s) ? null : Path.GetFileName(s);
    }
    public static bool IsOurs(string name) { return name != null && name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase); }

    // Inhalt des aktiven eigenen Profils oder null.
    public static byte[] ActiveBytes(DisplayInfo d)
    {
        string n = Active(d);
        try { return IsOurs(n) ? File.ReadAllBytes(Path.Combine(ColorDir(), n)) : null; }
        catch (IOException) { return null; }
    }

    static string MonitorKey(DisplayInfo d)
    {
        for (uint i = 0; ; i++)
        {
            var dd = new DisplayDevice();
            dd.Size = Marshal.SizeOf(typeof(DisplayDevice));
            if (!EnumDisplayDevicesW(d.Device, i, ref dd, 0)) return null;
            if ((dd.Flags & 1) != 0) return dd.Key;
        }
    }

    public static bool UsesUserScope(DisplayInfo d)
    {
        int scope;
        return ColorProfileGetDisplayUserScope(d.Adapter, d.SourceId, out scope) >= 0 && scope == CurrentUser;
    }
    public static void SetUserScope(DisplayInfo d, bool on)
    {
        string key = MonitorKey(d);
        if (key == null || !WcsSetUsePerUserProfiles(key, ClassMonitor, on))
            throw new Exception(Lang.T("Benutzerdefinierte Farbprofile konnten für diesen Bildschirm nicht umgeschaltet werden.", "Could not switch per-user color profiles for this display."));
    }

    // Werte ohne Kalibrierung: aus dem aktiven eigenen Profil, sonst die aktuellen.
    public static float[] Original(DisplayInfo d)
    {
        byte[] f = ActiveBytes(d);
        float[] v = f == null ? null : IccProfile.ReadOriginal(f);
        if (v == null)
        {
            v = new float[IccProfile.OriginalCount];
            d.Values().CopyTo(v, 0);
        }
        if (v[11] <= 0) v[11] = (float)d.GetSdrWhite();
        return v;
    }

    // desktop: SDR-Weiss in nits (0 = nicht aendern); gamma: Zielwert der Korrektur (0 = aus).
    public static string Apply(DisplayInfo d, double min, double max, double fullFrame, double sat, double desktop, double gamma)
    {
        float[] o = Original(d);
        double before = d.GetSdrWhite();
        bool change = desktop > 0 && Math.Abs(desktop - before) > 0.5;
        if (change) d.SetSdrWhite(desktop);
        o[12] = (float)(desktop > 0 ? desktop : before);
        o[13] = gamma > 0 ? o[12] : 0;
        o[14] = (float)gamma;
        o[15] = 0;
        try { return Install(d, o, min, max, fullFrame, sat); }
        catch
        {
            if (change) d.SetSdrWhite(before);
            throw;
        }
    }

    // Windows behaelt die zuletzt geladenen Werte auch ohne Profil bei. Deshalb zuerst ein
    // neutrales Profil mit den Originalwerten laden und erst dieses entfernen.
    public static DisplayInfo Reset(DisplayInfo d)
    {
        float[] o = Original(d);
        // Desktop-Helligkeit nur zuruecksetzen, wenn sie seitdem nicht von Hand geaendert wurde.
        if (o[11] > 0 && o[12] > 0 && Math.Abs(d.GetSdrWhite() - o[12]) < 0.5) d.SetSdrWhite(o[11]);
        o[13] = o[14] = o[15] = 0;
        string neutral = Install(d, o, o[8], o[9], o[10], 1);
        DisplayInfo now = WaitFor(d.Device, o[9], o[10]);
        Remove(d, neutral);
        if (!Matches(now, o[9], o[10]))
            throw new Exception(Lang.T("Das Profil ist entfernt, aber Windows meldet noch die alten Werte. Bitte den PC neu starten.", "The profile has been removed, but Windows still reports the old values. Please restart the PC."));
        return now;
    }

    static string Install(DisplayInfo d, float[] original, double min, double max, double fullFrame, double sat)
    {
        string name = NewName();
        return InstallFile(d, name, IccProfile.Build(Path.GetFileNameWithoutExtension(name), original, min, max, fullFrame, sat, original[13], original[14], original));
    }

    static string NewName() { return Prefix + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff") + ".icm"; }

    public static void SetPaused(DisplayInfo d, byte[] profile, bool paused)
    {
        string name = NewName();
        InstallFile(d, name, IccProfile.WithPause(profile, Path.GetFileNameWithoutExtension(name), paused));
    }

    public static string InstallFile(DisplayInfo d, string name, byte[] content)
    {
        if (!d.HasPath) throw new Exception(Lang.T("Der Bildschirm wurde in der Windows-Anzeigekonfiguration nicht gefunden.", "The display was not found in the Windows display configuration."));
        string old = Active(d);
        string dir = Path.Combine(Path.GetTempPath(), "hdrkal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        try
        {
            File.WriteAllBytes(file, content);
            if (!InstallColorProfileW(null, file))
                throw new Exception(Lang.T("Das Farbprofil konnte nicht installiert werden: ", "Could not install the color profile: ") + new System.ComponentModel.Win32Exception().Message);
        }
        finally { Directory.Delete(dir, true); }
        try
        {
            if (!UsesUserScope(d)) SetUserScope(d, true);
            Com.Check(ColorProfileAddDisplayAssociation(CurrentUser, name, d.Adapter, d.SourceId, true, true), Lang.T("Zuordnen des Profils", "Assigning the profile"));
            Com.Check(ColorProfileSetDisplayDefaultAssociation(CurrentUser, name, Icc, ExtendedMode, d.Adapter, d.SourceId), Lang.T("Aktivieren des Profils", "Activating the profile"));
        }
        catch
        {
            ColorProfileRemoveDisplayAssociation(CurrentUser, name, d.Adapter, d.SourceId, true);
            UninstallColorProfileW(null, name, true);
            throw;
        }
        if (IsOurs(old) && old != name) Remove(d, old);
        return name;
    }

    static void Remove(DisplayInfo d, string name)
    {
        Com.Check(ColorProfileRemoveDisplayAssociation(CurrentUser, name, d.Adapter, d.SourceId, true), Lang.T("Entfernen des Profils", "Removing the profile"));
        UninstallColorProfileW(null, name, true);
    }

    // Wartet, bis Windows die neuen Werte meldet; liefert den letzten Stand.
    public static DisplayInfo WaitFor(string device, double max, double fullFrame)
    {
        DisplayInfo d = null;
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(200);
            d = DisplayInfo.Find(device);
            if (Matches(d, max, fullFrame)) break;
        }
        return d;
    }
    public static bool Matches(DisplayInfo d, double max, double fullFrame)
    {
        return d != null && Math.Abs(d.Max - max) < 2 && Math.Abs(d.FullFrame - fullFrame) < 2;
    }
}

// ---------------------------------------------------------------- Direct3D 11

class Renderer : IDisposable
{
    const string Hlsl = @"
cbuffer C : register(b0) { float mode, level, sat, uiNits; float2 size; float oldSat, white, gamma, oldWhite; float inset, oldGamma; };
Texture2D<float4> ui : register(t0);
float4 vs(uint id : SV_VertexID) : SV_Position {
    return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
}
float3 lin(float3 c) { return c <= 0.04045 ? c / 12.92 : pow(abs((c + 0.055) / 1.055), 2.4); }
float3 hue(float h) { return saturate(abs(frac(h + float3(0, 2.0/3, 1.0/3)) * 6 - 3) - 1); }
float3 satur(float3 c, float s) { float l = dot(c, float3(0.2126, 0.7152, 0.0722)); return l + (c - l) * s; }
static const float3x3 to2020 = { .627404,.329283,.043313, .069097,.919540,.011362, .016391,.088013,.895595 };
static const float3x3 to709 = { 1.660491,-.587641,-.072850, -.124550,1.132900,-.008349, -.018151,-.100579,1.118730 };
float3 enc(float3 v) { return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(abs(v), 1 / 2.4) - 0.055; }
// Gamma-Korrektur des Profils und ihre Umkehrung, je Kanal in BT.2020 bis SDR-Weiss w
float3 curve(float3 c, float w, float g, bool inverse) {
    c = mul(to2020, c);
    float3 v = abs(c) / w;
    float3 r = inverse ? lin(pow(v, 1 / g)) : pow(enc(v), g);
    return mul(to709, v >= 1 ? c : sign(c) * w * r);
}
bool checker(float2 p, float t) { float2 q = floor(p / t); return frac((q.x + q.y) * 0.5) > 0.25; }
float4 ps(float4 pos : SV_Position) : SV_Target {
    float2 p = pos.xy, c = p - size * 0.5;
    float3 nits = 0;
    if (mode == 1) {                          // Schwarz
        c.y += size.y * 0.12;
        float r = size.y * 0.24;
        if (all(abs(c) < r) && checker(c + r, r / 3)) nits = level;
    } else if (mode == 2) {                   // Spitze: 10 % der Flaeche
        c.y += size.y * 0.12;
        float2 r = size.y * float2(0.28, 0.16); // 7 x 4 Felder
        if (all(abs(c) < r)) nits = checker(c + r, r.y / 2) ? level : 10000;
    } else if (mode == 3) {                   // ganze Flaeche
        nits = checker(p, size.y / 8) ? level : 10000;
    } else if (mode == 6) {                   // Gamma: oben Windows-Standard, unten Einstellung
        float2 a = float2(size.x * 0.1, size.y * 0.08), b = float2(size.x * 0.9, size.y * 0.68);
        if (all(p > a) && all(p < b)) {
            float2 t = (p - a) / (b - a);
            float row = floor(t.y * 3), y = frac(t.y * 3);
            float3 col;
            if (row == 0) col = t.x * 0.6;
            else if (row == 1) col = floor(t.x * 12) * 0.02;
            else {
                float3 s[6] = { float3(.20,.12,.09), float3(.10,.14,.24), float3(.10,.18,.10),
                                float3(.24,.09,.10), float3(.35,.27,.20), float3(.17,.17,.18) };
                col = s[min(5, (int)(t.x * 6))];
            }
            nits = y < 0.9 ? white * lin(col) : 0;
            if (y >= 0.45 && y < 0.9 && gamma > 0) nits = curve(nits, white, gamma, false);
        }
    }
    float4 u = ui.Load(int3(p, 0));
    float2 cell = (p / size - float2(0.1, 0.08)) / float2(0.8, 0.6) * float2(6, 4);
    if (mode == 4 && all(cell > 0) && all(cell < float2(6, 4))) {
        // Referenztafel in Desktop-Helligkeit; auf Wunsch zeigt ein Punkt je Feld die 100-%-Farbe.
        float2 f = (frac(cell) - 0.5) * float2(size.x * 0.8 / 6, size.y * 0.6 / 4);
        bool original = inset > 0 && length(f) < size.y * 0.03;
        nits = satur(white * lin(u.rgb), original ? 1 : sat);
    }
    else if (u.a > 0) nits = lin(u.rgb / u.a) * uiNits * u.a + nits * (1 - u.a);
    // Das aktive Profil wirkt auch auf dieses Bild: Gamma und Saettigung vorab herausrechnen.
    if (oldWhite > 0) nits = curve(nits, oldWhite, oldGamma, true);
    if (oldSat != 1) nits = satur(nits, 1 / oldSat);
    return float4(nits / 80, 1);              // scRGB: 1.0 = 80 nits
}";

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr sw, uint flags, IntPtr levels, uint n, uint sdk,
        out IntPtr device, IntPtr level, out IntPtr context);
    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] src, IntPtr len, string name, IntPtr defs, IntPtr inc, string entry, string target,
        uint f1, uint f2, out IntPtr code, out IntPtr errors);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr PtrFn(IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateRes(IntPtr s, int[] desc, IntPtr init, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateView(IntPtr s, IntPtr res, IntPtr desc, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateShader(IntPtr s, IntPtr code, IntPtr len, IntPtr link, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetShader(IntPtr s, IntPtr sh, IntPtr inst, uint n);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetArr(IntPtr s, uint slot, uint n, ref IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetTargets(IntPtr s, uint n, ref IntPtr o, IntPtr depth);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetUint(IntPtr s, uint v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetViewports(IntPtr s, uint n, float[] v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DrawFn(IntPtr s, uint n, uint start);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateRes(IntPtr s, IntPtr res, uint sub, IntPtr box, IntPtr data, uint pitch, uint depth);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyRes(IntPtr s, IntPtr dst, IntPtr src);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapFn(IntPtr s, IntPtr res, uint sub, int type, uint flags, [Out] long[] mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SwapFn(IntPtr s, IntPtr dev, IntPtr hwnd, int[] desc, IntPtr fs, IntPtr output, out IntPtr sc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PresentFn(IntPtr s, uint sync, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetBuf(IntPtr s, uint i, ref Guid iid, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int IntFn(IntPtr s, int v);

    IntPtr dev, ctx, swap, target, rtv, cb, uiTex, uiSrv, vs, ps;
    readonly int w, h;
    const int Fp16 = 10, Bgra8 = 87;

    // hwnd == 0: in eine Textur rendern (fuer Tests).
    public Renderer(IntPtr hwnd, int width, int height)
    {
        w = width; h = height;
        Com.Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out dev, IntPtr.Zero, out ctx), "Direct3D 11");
        Guid idTex = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        if (hwnd != IntPtr.Zero)
        {
            Guid idFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
            IntPtr factory;
            Com.Check(CreateDXGIFactory1(ref idFactory2, out factory), "DXGI");
            // Breite, Hoehe, Format, Stereo, Samples, Qualitaet, Usage, Puffer, Scaling, FLIP_DISCARD, Alpha, Flags
            int[] sd = { w, h, Fp16, 0, 1, 0, 0x20, 2, 0, 4, 0, 0 };
            int hr = Com.Fn<SwapFn>(factory, 15)(factory, dev, hwnd, sd, IntPtr.Zero, IntPtr.Zero, out swap);
            Com.Release(ref factory);
            Com.Check(hr, Lang.T("Erstellen der HDR-Ausgabe", "Creating the HDR output"));
            Guid idSwap3 = new Guid("94d99bdb-f1f8-4ab0-b236-7da0170edab1");
            IntPtr s3;
            Com.Check(Marshal.QueryInterface(swap, ref idSwap3, out s3), "IDXGISwapChain3");
            hr = Com.Fn<IntFn>(s3, 38)(s3, 1); // RGB_FULL_G10_NONE_P709 (scRGB)
            Com.Release(ref s3);
            Com.Check(hr, Lang.T("Setzen des scRGB-Farbraums", "Setting the scRGB color space"));
            Com.Check(Com.Fn<GetBuf>(swap, 9)(swap, 0, ref idTex, out target), "GetBuffer");
        }
        else target = Texture(Fp16, 0x20, 0, 0);
        Com.Check(Com.Fn<CreateView>(dev, 9)(dev, target, IntPtr.Zero, out rtv), Lang.T("Renderziel", "Render target"));
        uiTex = Texture(Bgra8, 8, 0, 0);
        Com.Check(Com.Fn<CreateView>(dev, 7)(dev, uiTex, IntPtr.Zero, out uiSrv), Lang.T("Textur", "Texture"));
        Com.Check(Com.Fn<CreateRes>(dev, 3)(dev, new int[] { 48, 0, 4, 0, 0, 0 }, IntPtr.Zero, out cb), Lang.T("Konstantenpuffer", "Constant buffer"));
        vs = Shader("vs", "vs_5_0", 12);
        ps = Shader("ps", "ps_5_0", 15);
    }

    IntPtr Texture(int format, int bind, int usage, int cpu)
    {
        IntPtr t;
        Com.Check(Com.Fn<CreateRes>(dev, 5)(dev, new int[] { w, h, 1, 1, format, 1, 0, usage, bind, cpu, 0 }, IntPtr.Zero, out t), Lang.T("Textur", "Texture"));
        return t;
    }

    IntPtr Shader(string entry, string profile, int slot)
    {
        byte[] src = Encoding.ASCII.GetBytes(Hlsl);
        IntPtr code, err, sh;
        int hr = D3DCompile(src, new IntPtr(src.Length), null, IntPtr.Zero, IntPtr.Zero, entry, profile, 0, 0, out code, out err);
        if (hr < 0)
            throw new Exception("Shader: " + (err == IntPtr.Zero ? hr.ToString("X8") : Marshal.PtrToStringAnsi(Com.Fn<PtrFn>(err, 3)(err))));
        Com.Release(ref err);
        hr = Com.Fn<CreateShader>(dev, slot)(dev, Com.Fn<PtrFn>(code, 3)(code), Com.Fn<PtrFn>(code, 4)(code), IntPtr.Zero, out sh);
        Com.Release(ref code);
        Com.Check(hr, "Shader");
        return sh;
    }

    public void UploadUi(Bitmap bmp)
    {
        BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        Com.Fn<UpdateRes>(ctx, 48)(ctx, uiTex, 0, IntPtr.Zero, d.Scan0, (uint)d.Stride, 0);
        bmp.UnlockBits(d);
    }

    public void Render(Wizard z)
    {
        float[] c = { z.Mode, (float)z.Level, (float)z.Sat, (float)z.UiNits, w, h, (float)z.OldSat, (float)z.DesktopNits,
                      (float)z.GammaTarget, (float)z.OldGammaWhite, z.ShowOriginal ? 1 : 0, (float)z.OldGamma };
        GCHandle pin = GCHandle.Alloc(c, GCHandleType.Pinned);
        Com.Fn<UpdateRes>(ctx, 48)(ctx, cb, 0, IntPtr.Zero, pin.AddrOfPinnedObject(), 0, 0);
        pin.Free();
        Com.Fn<SetTargets>(ctx, 33)(ctx, 1, ref rtv, IntPtr.Zero);
        Com.Fn<SetViewports>(ctx, 44)(ctx, 1, new float[] { 0, 0, w, h, 0, 1 });
        Com.Fn<SetUint>(ctx, 24)(ctx, 4);
        Com.Fn<SetShader>(ctx, 11)(ctx, vs, IntPtr.Zero, 0);
        Com.Fn<SetShader>(ctx, 9)(ctx, ps, IntPtr.Zero, 0);
        Com.Fn<SetArr>(ctx, 16)(ctx, 0, 1, ref cb);
        Com.Fn<SetArr>(ctx, 8)(ctx, 0, 1, ref uiSrv);
        Com.Fn<DrawFn>(ctx, 13)(ctx, 3, 0);
        if (swap != IntPtr.Zero) Com.Check(Com.Fn<PresentFn>(swap, 8)(swap, 1, 0), Lang.T("Anzeigen des Bildes", "Presenting the picture"));
    }

    // Liest das gerenderte Bild in nits zurueck (RGB je Pixel).
    public float[] ReadNits()
    {
        IntPtr st = Texture(Fp16, 0, 3, 0x20000);
        Com.Fn<CopyRes>(ctx, 47)(ctx, st, target);
        var m = new long[2];
        Com.Check(Com.Fn<MapFn>(ctx, 14)(ctx, st, 0, 1, 0, m), "Map");
        int pitch = (int)(m[1] & 0xffffffff);
        var res = new float[w * h * 3];
        var row = new short[w * 4];
        for (int y = 0; y < h; y++)
        {
            Marshal.Copy(new IntPtr(m[0] + (long)y * pitch), row, 0, row.Length);
            for (int x = 0; x < w; x++)
                for (int k = 0; k < 3; k++) res[(y * w + x) * 3 + k] = Half(row[x * 4 + k]) * 80;
        }
        Com.Release(ref st);
        return res;
    }
    static float Half(short s)
    {
        int e = (s >> 10) & 31, f = s & 1023;
        double v = e == 0 ? f * Math.Pow(2, -24) : (1 + f / 1024.0) * Math.Pow(2, e - 15);
        return (float)(s < 0 ? -v : v);
    }

    public void Dispose()
    {
        Com.Release(ref rtv); Com.Release(ref target); Com.Release(ref uiSrv); Com.Release(ref uiTex);
        Com.Release(ref cb); Com.Release(ref vs); Com.Release(ref ps);
        Com.Release(ref swap); Com.Release(ref ctx); Com.Release(ref dev);
    }
}

// ---------------------------------------------------------------- Oberflaeche

static class Pq
{
    public static double ToNits(double e)
    {
        double p = Math.Pow(e, 1 / 78.84375);
        return 10000 * Math.Pow(Math.Max(p - 0.8359375, 0) / (18.8515625 - 18.6875 * p), 1 / 0.1593017578125);
    }
    public static double FromNits(double n)
    {
        double y = Math.Pow(n / 10000, 0.1593017578125);
        return Math.Pow((0.8359375 + 18.8515625 * y) / (1 + 18.6875 * y), 78.84375);
    }
}

// Seiten und Bedienung, unabhaengig vom Fenster (damit testbar).
class Wizard
{
    public enum Page { Intro, Black, Peak, Full, Color, Desktop, Gamma, Summary, Done }
    class Button { public Rectangle R; public string Text; public Action Run; public bool Primary; }

    public Page Current = Page.Intro;
    public DisplayInfo Display;
    public readonly int W, H;
    public int BlackCode = 0, PeakCode, FullCode, SatPercent = 100; // Codes: 10-Bit-PQ
    public double OldSat = 1, OldGammaWhite, OldGamma = 2.2;
    public int GammaCode = 220;                // Hundertstel
    public double GammaTarget { get { return Gamma ? GammaCode / 100.0 : 0; } }
    public int DesktopPercent;                 // wie der Regler in den Windows-Einstellungen
    public bool Gamma, ShowOriginal;
    string notice;
    public readonly double StartNits;
    readonly int startPercent;
    public string Result = "";
    public bool ResultOk;
    public Action Close, SwitchDisplay, Save, RemoveProfile, StartAuto;
    public bool HasOwnProfile, MoreDisplays;
    public bool Dirty = true;

    readonly List<Button> buttons = new List<Button>();
    Rectangle track;
    bool dragging;
    Point mouse;

    public Wizard(DisplayInfo d, int w, int h)
    {
        Display = d; W = w; H = h;
        PeakCode = FullCode = CodeMin(Page.Peak);
        StartNits = d.GetSdrWhite();
        DesktopPercent = startPercent = Math.Max(0, Math.Min(100, (int)Math.Round(((StartNits > 0 ? StartNits : 200) - 80) / 4)));
    }

    // Uebernimmt die Werte der vorhandenen Kalibrierung als Ausgangspunkt.
    public void LoadProfile(byte[] profile)
    {
        HasOwnProfile = true;
        BlackCode = Clamp(Page.Black, Pq.FromNits(Display.Min + 0.00005) * 1023);
        PeakCode = Clamp(Page.Peak, Pq.FromNits(Display.Max) * 1023);
        FullCode = Clamp(Page.Full, Pq.FromNits(Display.FullFrame) * 1023);
        OldSat = IccProfile.ReadSaturation(profile);
        SatPercent = Clamp(Page.Color, OldSat * 100);
        float[] o = IccProfile.ReadOriginal(profile);
        Gamma = o != null && o[13] > 0;
        OldGammaWhite = Gamma && o[15] <= 0 ? o[13] : 0;
        if (Gamma)
        {
            OldGamma = o[14];
            GammaCode = Clamp(Page.Gamma, OldGamma * 100);
        }
    }
    static int Clamp(Page p, double v) { return Math.Max(CodeMin(p), Math.Min(CodeMax(p), (int)Math.Round(v))); }

    static int CodeMin(Page p) { return p == Page.Black || p == Page.Desktop ? 0 : p == Page.Gamma ? 180 : p == Page.Color ? 80 : (int)Math.Round(Pq.FromNits(100) * 1023); }
    static int CodeMax(Page p) { return p == Page.Black ? (int)Math.Round(Pq.FromNits(1) * 1023) : p == Page.Color ? 150 : p == Page.Desktop ? 100 : p == Page.Gamma ? 260 : 1023; }
    public bool IsStep { get { return Current >= Page.Black && Current <= Page.Gamma; } }

    int Value
    {
        get { return Current == Page.Black ? BlackCode : Current == Page.Peak ? PeakCode : Current == Page.Full ? FullCode : Current == Page.Desktop ? DesktopPercent : Current == Page.Gamma ? GammaCode : SatPercent; }
        set
        {
            int v = Math.Max(CodeMin(Current), Math.Min(CodeMax(Current), value));
            if (v == Value) return;
            if (Current == Page.Black) BlackCode = v;
            else if (Current == Page.Peak) PeakCode = v;
            else if (Current == Page.Full) FullCode = v;
            else if (Current == Page.Desktop) DesktopPercent = v;
            else if (Current == Page.Gamma) { GammaCode = v; Gamma = true; } // Ziehen schaltet ein
            else SatPercent = v;
            Dirty = true;
        }
    }

    public double Black { get { return Pq.ToNits(BlackCode / 1023.0); } }
    public double Peak { get { return Math.Round(Pq.ToNits(PeakCode / 1023.0)); } }
    public double Full { get { return Math.Min(Peak, Math.Round(Pq.ToNits(FullCode / 1023.0))); } }
    public double Sat { get { return SatPercent / 100.0; } }

    public double DesktopNits { get { return DesktopPercent == startPercent && StartNits > 0 ? StartNits : 80 + 4 * DesktopPercent; } }

    public int Mode { get { return IsStep ? (int)Current : 0; } }
    public double Level { get { return Current >= Page.Black && Current <= Page.Full ? Pq.ToNits(Value / 1023.0) : 0; } }
    public double UiNits { get { return Current == Page.Black ? 30 : Current == Page.Desktop ? DesktopNits : 160; } }

    public void Go(Page p) { Current = p; notice = null; dragging = false; Dirty = true; }
    void ToggleGamma() { Gamma = !Gamma; Dirty = true; }
    void Next() { if (Current < Page.Summary) Go(Current + 1); }
    void Back() { if (Current > Page.Intro && Current <= Page.Summary) Go(Current - 1); }

    public void Key(Keys k, bool shift)
    {
        int step = shift ? 10 : 1;
        if (k == Keys.Escape) Close();
        else if (IsStep && k == Keys.Left) Value -= step;
        else if (IsStep && k == Keys.Right) Value += step;
        else if (Current == Page.Gamma && k == Keys.Space) ToggleGamma();
        else if (k == Keys.Back) Back();
        else if (k == Keys.Enter)
        {
            Button b = buttons.Find(delegate(Button x) { return x.Primary; });
            if (b != null) b.Run();
        }
    }
    public void Wheel(int delta) { if (IsStep) Value += Math.Sign(delta) * 2; }
    public void Down(Point p)
    {
        foreach (Button b in buttons) if (b.R.Contains(p)) { b.Run(); return; }
        Rectangle hit = track; hit.Inflate(H / 50, H / 40);
        if (IsStep && hit.Contains(p)) { dragging = true; Move(p); }
    }
    public void Up() { dragging = false; }
    public void Move(Point p)
    {
        foreach (Button b in buttons) if (b.R.Contains(p) != b.R.Contains(mouse)) Dirty = true;
        mouse = p;
        if (dragging)
            Value = CodeMin(Current) + (int)Math.Round((p.X - track.X) / (double)track.Width * (CodeMax(Current) - CodeMin(Current)));
    }

    static string Nits(double v) { return v.ToString(v < 10 ? "0.####" : "0", Lang.Culture) + " nits"; }

    public void Draw(Graphics g)
    {
        buttons.Clear();
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float u = H / 1080f;
        using (Font big = new Font("Segoe UI Light", 40 * u, GraphicsUnit.Pixel))
        using (Font mid = new Font("Segoe UI Semibold", 25 * u, GraphicsUnit.Pixel))
        using (Font txt = new Font("Segoe UI", 20 * u, GraphicsUnit.Pixel))
        {
            if (Current == Page.Desktop) DrawDesktop(g, u);
            if (Current == Page.Color) DrawChart(g, new RectangleF(W * 0.1f, H * 0.08f, W * 0.8f, H * 0.6f));
            if (IsStep) DrawCalibration(g, u, mid, txt);
            else DrawText(g, u, big, mid, txt);
        }
    }

    // Referenzfarben (sRGB): Hauttoene, bekannte Dinge, Grundfarben, Graustufen.
    public static readonly int[] Chart = {
        0xF1D3C0, 0xDDAE90, 0xC2906F, 0x9C6B4C, 0x704832, 0x472D22,
        0x7FA8D6, 0x5B7A3A, 0xE58A2B, 0xF0D03C, 0xB8322A, 0x6B3F7A,
        0xE02020, 0x20B040, 0x2848D0, 0x20B8C8, 0xC830A0, 0xE8D820,
        0xFFFFFF, 0xC8C8C8, 0x969696, 0x646464, 0x373737, 0x000000 };

    public static void DrawChart(Graphics g, RectangleF r)
    {
        SmoothingMode old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using (var b = new SolidBrush(Color.FromArgb(80, 80, 80))) g.FillRectangle(b, r);
        float cw = r.Width / 6, ch = r.Height / 4, gap = r.Height * 0.012f;
        for (int i = 0; i < Chart.Length; i++)
            using (var b = new SolidBrush(Color.FromArgb(255, Color.FromArgb(Chart[i]))))
                g.FillRectangle(b, r.X + i % 6 * cw + gap, r.Y + i / 6 * ch + gap, cw - 2 * gap, ch - 2 * gap);
        g.SmoothingMode = old;
    }

    public static void SaveChart(string file)
    {
        using (var bmp = new Bitmap(1920, 810, PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(bmp)) DrawChart(g, new RectangleF(0, 0, bmp.Width, bmp.Height));
            bmp.Save(file, ImageFormat.Png);
        }
    }

    void SaveReference()
    {
        string name = Lang.T("HDR-Referenzfarben.png", "HDR-Reference-Colors.png");
        try
        {
            SaveChart(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), name));
            notice = Lang.T("Gespeichert im Ordner „Bilder“ als ", "Saved to your Pictures folder as ") + name + Lang.T(". Aufs Handy schicken, im Vollbild öffnen und neben den Bildschirm halten.", ". Send it to your phone, open it full screen and hold it next to the display.");
        }
        catch (Exception ex) { notice = Lang.T("Speichern fehlgeschlagen: ", "Saving failed: ") + ex.Message; }
        Dirty = true;
    }

    // Nachgebildeter Desktop; wird wie echte SDR-Inhalte mit der eingestellten Helligkeit angezeigt.
    void DrawDesktop(Graphics g, float u)
    {
        using (var b = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(18, 52, 92), Color.FromArgb(92, 140, 178), 35f))
            g.FillRectangle(b, 0, 0, W, H);
        float top = 90 * u, h = 640 * u, w = 700 * u, x = W / 2f - 740 * u;
        for (int i = 0; i < 2; i++, x += 780 * u)
        {
            bool dark = i == 1;
            using (var back = new SolidBrush(dark ? Color.FromArgb(32, 32, 32) : Color.White))
            using (var bar = new SolidBrush(dark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(230, 232, 235)))
            using (var ink = new SolidBrush(dark ? Color.FromArgb(220, 220, 220) : Color.FromArgb(30, 30, 30)))
            using (var head = new Font("Segoe UI Semibold", 26 * u, GraphicsUnit.Pixel))
            using (var text = new Font("Segoe UI", 18 * u, GraphicsUnit.Pixel))
            {
                g.FillRectangle(back, x, top, w, h);
                g.FillRectangle(bar, x, top, w, 44 * u);
                g.DrawString(dark ? Lang.T("Dunkles Fenster", "Dark window") : Lang.T("Helles Fenster", "Light window"), text, ink, x + 16 * u, top + 9 * u);
                g.DrawString(dark ? Lang.T("Texte sollen gut lesbar sein", "Text should be easy to read") : Lang.T("Weiß soll nicht blenden", "White should not glare"), head, ink, x + 28 * u, top + 66 * u);
                g.DrawString(Lang.T("So hell erscheinen normale Programme, Webseiten und Dokumente, während HDR eingeschaltet ist. ", "This is how bright normal apps, web pages and documents look while HDR is on. ") +
                    Lang.T("Vergleiche das Weiß mit einem Blatt Papier, das neben dem Bildschirm liegt: Beides sollte ähnlich hell wirken.", "Compare the white with a sheet of paper next to the display: both should look about equally bright."),
                    text, ink, new RectangleF(x + 28 * u, top + 112 * u, w - 56 * u, 110 * u));
            }
            // Kleine Landschaft als Bildbeispiel
            var pic = new RectangleF(x + 28 * u, top + 240 * u, w - 56 * u, 300 * u);
            using (var sky = new LinearGradientBrush(new RectangleF(pic.X, pic.Y - 1, pic.Width, pic.Height + 2),
                       Color.FromArgb(70, 130, 200), Color.FromArgb(250, 205, 150), 90f)) g.FillRectangle(sky, pic);
            using (var sun = new SolidBrush(Color.FromArgb(255, 244, 214))) g.FillEllipse(sun, pic.X + 450 * u, pic.Y + 90 * u, 70 * u, 70 * u);
            Color[] hills = { Color.FromArgb(112, 124, 140), Color.FromArgb(62, 92, 66), Color.FromArgb(30, 46, 32) };
            for (int k = 0; k < 3; k++)
            {
                var pts = new List<PointF> { new PointF(pic.Left, pic.Bottom) };
                for (int j = 0; j <= 40; j++)
                    pts.Add(new PointF(pic.Left + pic.Width * j / 40f, pic.Y + (165 + 45 * k + 28 * (float)Math.Sin(j * (0.16 + 0.05 * k) + k * 2.1)) * u));
                pts.Add(new PointF(pic.Right, pic.Bottom));
                using (var b = new SolidBrush(hills[k])) g.FillPolygon(b, pts.ToArray());
            }
            for (int k = 0; k < 11; k++)
                using (var b = new SolidBrush(Color.FromArgb(k * 255 / 10, k * 255 / 10, k * 255 / 10)))
                    g.FillRectangle(b, x + 28 * u + k * (w - 56 * u) / 11, top + 562 * u, (w - 56 * u) / 11 + 1, 50 * u);
        }
    }

    void DrawCalibration(Graphics g, float u, Font mid, Font txt)
    {
        int pw = (int)(1100 * u), ph = (int)(236 * u);
        var panel = new Rectangle((W - pw) / 2, H - ph - (int)(30 * u), pw, ph);
        using (var b = new SolidBrush(Color.FromArgb(28, 28, 30))) g.FillRectangle(b, panel);
        int pad = (int)(28 * u), x = panel.X + pad, iw = pw - 2 * pad;

        string title, hint, val = Nits(Level);
        if (Current == Page.Black)
        {
            title = Lang.T("1/6  Schwarzwert", "1/6  Black level");
            hint = Lang.T("Raum abdunkeln. Regler nach rechts ziehen, bis das Schachbrett gerade sichtbar wird, dann einen Schritt zurück.", "Darken the room. Move the slider right until the checkerboard just becomes visible, then go back one step.");
        }
        else if (Current == Page.Peak)
        {
            title = Lang.T("2/6  Spitzenhelligkeit (kleine Fläche)", "2/6  Peak brightness (small area)");
            hint = Lang.T("Regler nach rechts ziehen, bis das Schachbrett gerade im hellen Rechteck verschwindet.", "Move the slider right until the checkerboard just disappears into the bright rectangle.");
        }
        else if (Current == Page.Full)
        {
            title = Lang.T("3/6  Helligkeit im Vollbild", "3/6  Full-screen brightness");
            hint = Lang.T("Wieder nach rechts ziehen, bis das Muster gerade verschwindet. Das Bild ist sehr hell – nicht unnötig lange stehen lassen.", "Again, move right until the pattern just disappears. The picture is very bright, so don't leave it on longer than needed.");
        }
        else if (Current == Page.Desktop)
        {
            title = Lang.T("5/6  Desktop-Helligkeit", "5/6  Desktop brightness");
            hint = Lang.T("Ziehen, bis Weiß angenehm hell ist, ohne zu blenden. Gilt für normale Programme, nicht für HDR-Spiele.", "Adjust until white is comfortably bright without glare. Applies to normal apps, not to HDR games.");
            val = DesktopPercent + " %  (" + Nits(DesktopNits) + ")";
        }
        else if (Current == Page.Gamma)
        {
            title = Lang.T("6/6  Desktop-Gamma (optional)", "6/6  Desktop gamma (optional)");
            hint = Lang.T("Je Reihe: oben Windows-Standard, unten deine Einstellung. Standard 2,2, heller Raum 2,0, dunkler Raum 2,4. ", "In each row: Windows default on top, your setting below. Default 2.2, bright room 2.0, dark room 2.4. ") +
                   Lang.T("Wirkt auch in HDR-Spielen und HDR-Filmen.", "Also affects HDR games and HDR movies.");
            val = Gamma ? (GammaCode / 100.0).ToString("0.00", Lang.Culture) : Lang.T("Aus", "Off");
        }
        else
        {
            title = Lang.T("4/6  Farbsättigung (optional)", "4/6  Color saturation (optional)");
            hint = notice ?? Lang.T("Referenzbild auf dem Handy daneben halten (Farbmodus „Natürlich“, True Tone/Nachtmodus aus, Weiß gleich hell). ", "Hold the reference picture next to it on a phone (natural colors, True Tone/night mode off, equally bright white). ") +
                   Lang.T("Ziehen, bis Hauttöne und Farben gleich kräftig sind. Ohne Referenz: 100 %.", "Adjust until skin tones and colors look equally strong. Without a reference: 100 %.");
            val = SatPercent + " %";
        }
        using (var right = new StringFormat { Alignment = StringAlignment.Far })
        {
            g.DrawString(title, mid, Brushes.White, x, panel.Y + 16 * u);
            g.DrawString(val, mid, Brushes.White, new RectangleF(x, panel.Y + 16 * u, iw, 40 * u), right);
        }
        g.DrawString(hint, txt, Brushes.Silver, new RectangleF(x, panel.Y + 54 * u, iw, 58 * u));

        track = new Rectangle(x + (int)(8 * u), panel.Y + (int)(132 * u), iw - (int)(16 * u), (int)(6 * u));
        float t = (Value - CodeMin(Current)) / (float)(CodeMax(Current) - CodeMin(Current));
        using (var b = new SolidBrush(Color.FromArgb(90, 90, 95))) g.FillRectangle(b, track);
        using (var b = new SolidBrush(Current == Page.Gamma && !Gamma ? Color.FromArgb(130, 130, 135) : Color.FromArgb(76, 160, 255)))
        {
            g.FillRectangle(b, track.X, track.Y, track.Width * t, track.Height);
            float r = 13 * u;
            g.FillEllipse(b, track.X + track.Width * t - r, track.Y + track.Height / 2f - r, 2 * r, 2 * r);
        }
        int by = panel.Bottom - (int)(64 * u);
        AddButton(g, u, txt, Lang.T("Zurück", "Back"), x, by, 150, false, Back);
        AddButton(g, u, txt, Lang.T("Weiter", "Next"), x + iw - (int)(150 * u), by, 150, true, Next);
        if (Current == Page.Color)
        {
            AddButton(g, u, txt, Lang.T("Referenzbild speichern", "Save reference picture"), x + iw / 2 - (int)(290 * u), by, 280, false, SaveReference);
            AddButton(g, u, txt, ShowOriginal ? Lang.T("100 % ausblenden", "Hide 100 %") : Lang.T("100 % einblenden", "Show 100 %"), x + iw / 2 + (int)(10 * u), by, 280, false,
                      delegate { ShowOriginal = !ShowOriginal; Dirty = true; });
        }
        else if (Current == Page.Gamma)
            AddButton(g, u, txt, Gamma ? Lang.T("Gamma-Korrektur ausschalten", "Turn off gamma correction") : Lang.T("Gamma-Korrektur einschalten", "Turn on gamma correction"),
                      x + iw / 2 - (int)(170 * u), by, 340, false, ToggleGamma);
        else using (var c = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(Lang.T("← → fein   ·   Umschalt grob   ·   Esc beendet", "← → fine   ·   Shift coarse   ·   Esc quits"), txt, Brushes.Gray,
                new RectangleF(x, by, iw, 42 * u), c);
    }

    void DrawText(Graphics g, float u, Font big, Font mid, Font txt)
    {
        int x = (int)(W / 2 - 500 * u), y = (int)(190 * u), w = (int)(1000 * u);
        string title, body;
        string reported = Lang.T("Spitze ", "Peak ") + Nits(Display.Max) + Lang.T("   ·   Vollbild ", "   ·   Full screen ") + Nits(Display.FullFrame) + Lang.T("   ·   Schwarz ", "   ·   Black ") + Nits(Display.Min);
        if (Current == Page.Intro)
        {
            title = "Windows 10 HDR Calibration Tool";
            body = Lang.T("Bildschirm: ", "Display: ") + Display.Name + "\n" +
                   Lang.T("Windows meldet Spielen zurzeit:\n", "Windows currently reports to games:\n") + reported + "\n\n" +
                   (OldGammaWhite > 0 && Math.Abs(StartNits - OldGammaWhite) > 1
                       ? Lang.T("Die Desktop-Helligkeit wurde seit der Gamma-Korrektur geändert. Bitte „Nur Desktop“ wählen und neu speichern.\n\n", "The desktop brightness has changed since the gamma correction was saved. Please choose “Desktop only” and save again.\n\n") : "") +
                   Lang.T("Sechs kurze Schritte passen HDR-Spiele und Desktop an den Bildschirm an. Das Ergebnis wird als HDR-Farbprofil gespeichert.\n\n", "Six short steps adapt HDR games and the desktop to your display. The result is saved as an HDR color profile.\n\n") +
                   Lang.T("Vorher:\n", "Before you start:\n") +
                   Lang.T("•  Gleichen Bildmodus wie beim Spielen einstellen.\n", "•  Use the same picture mode as for gaming.\n") +
                   Lang.T("•  Dynamisches Tone-Mapping am TV/Monitor ausschalten; falls vorhanden, HGiG wählen.\n", "•  Turn off dynamic tone mapping on the TV/monitor; choose HGiG if available.\n") +
                   Lang.T("•  RTX HDR, Auto-HDR-Filter und Nachtmodus ausschalten.", "•  Turn off RTX HDR, auto HDR filters and night mode.");
        }
        else if (Current == Page.Summary)
        {
            title = Lang.T("Zusammenfassung", "Summary");
            body = Lang.T("Eingestellt:\n", "Your settings:\n") +
                   Lang.T("Spitze ", "Peak ") + Nits(Peak) + Lang.T("   ·   Vollbild ", "   ·   Full screen ") + Nits(Full) + Lang.T("   ·   Schwarz ", "   ·   Black ") + Nits(Black) + Lang.T("   ·   Sättigung ", "   ·   Saturation ") + SatPercent + " %\n" +
                   "Desktop " + DesktopPercent + " % (" + Nits(DesktopNits) + Lang.T(")   ·   Gamma-Korrektur ", ")   ·   Gamma correction ") + (Gamma ? (GammaCode / 100.0).ToString("0.00", Lang.Culture) : Lang.T("aus", "off")) + "\n\n" +
                   Lang.T("Bisher von Windows gemeldet:\n", "Reported by Windows so far:\n") + reported + "\n\n" +
                   Lang.T("„Speichern“ installiert ein Farbprofil und aktiviert es für diesen Bildschirm. ", "“Save” installs a color profile and activates it for this display. ") +
                   Lang.T("Über dieses Programm lässt es sich jederzeit wieder entfernen.", "You can remove it at any time with this program.");
        }
        else
        {
            title = ResultOk ? Lang.T("Fertig", "Done") : Lang.T("Hinweis", "Note");
            body = Result;
        }
        g.DrawString(title, big, Brushes.White, x, y);
        g.DrawString(body, txt, Brushes.Gainsboro, new RectangleF(x + 4 * u, y + 80 * u, w, 480 * u));
        int by = (int)(820 * u), step = (int)(16 * u);
        if (Current == Page.Intro)
        {
            // Zeigt die jeweils andere Sprache an.
            AddButton(g, u, txt, Lang.T("English", "Deutsch"), x + w - (int)(130 * u), y + (int)(8 * u), 130, false, delegate { Lang.Toggle(); Dirty = true; });
            int bx = x + AddButton(g, u, txt, Lang.T("Starten", "Start"), x, by, 170, true, Next) + step;
            if (HasOwnProfile) bx += AddButton(g, u, txt, Lang.T("Nur Desktop", "Desktop only"), bx, by, 170, false, delegate { Go(Page.Desktop); }) + step;
            if (HasOwnProfile) bx += AddButton(g, u, txt, Lang.T("Kalibrierung entfernen", "Remove calibration"), bx, by, 270, false, RemoveProfile) + step;
            if (HasOwnProfile && Gamma && !GammaWatcher.Running) bx += AddButton(g, u, txt, Lang.T("Gamma-Automatik", "Auto gamma"), bx, by, 220, false, StartAuto) + step;
            if (MoreDisplays) bx += AddButton(g, u, txt, Lang.T("Anderer Bildschirm", "Other display"), bx, by, 240, false, SwitchDisplay) + step;
            AddButton(g, u, txt, Lang.T("Beenden", "Quit"), bx, by, 150, false, Close);
        }
        else if (Current == Page.Summary)
        {
            int bx = x + AddButton(g, u, txt, Lang.T("Speichern", "Save"), x, by, 170, true, Save) + step;
            bx += AddButton(g, u, txt, Lang.T("Zurück", "Back"), bx, by, 150, false, Back) + step;
            AddButton(g, u, txt, Lang.T("Verwerfen", "Discard"), bx, by, 160, false, Close);
        }
        else
        {
            int bx = x + AddButton(g, u, txt, Lang.T("Schließen", "Close"), x, by, 170, true, Close) + step;
            if (OldGammaWhite > 0 && !GammaWatcher.Running) AddButton(g, u, txt, Lang.T("Gamma-Automatik starten", "Start auto gamma"), bx, by, 300, false, StartAuto);
        }
    }

    int AddButton(Graphics g, float u, Font f, string text, int x, int y, int w, bool primary, Action run)
    {
        var r = new Rectangle(x, y, (int)(w * u), (int)(42 * u));
        bool hot = r.Contains(mouse);
        Color c = primary ? (hot ? Color.FromArgb(40, 125, 225) : Color.FromArgb(20, 100, 200))
                          : (hot ? Color.FromArgb(85, 85, 90) : Color.FromArgb(60, 60, 64));
        using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(text, f, Brushes.White, r, sf);
        buttons.Add(new Button { R = r, Text = text, Run = run, Primary = primary });
        return r.Width;
    }
}

class MainForm : Form
{
    List<DisplayInfo> displays;
    int index;
    Renderer renderer;
    Wizard wiz;
    Bitmap bmp;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };

    public MainForm(List<DisplayInfo> hdr)
    {
        displays = hdr;
        Text = "Windows 10 HDR Calibration Tool";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        KeyPreview = true;
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        Bounds = hdr[0].Bounds;
        timer.Tick += delegate { if (wiz != null && wiz.Dirty) Redraw(); };
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Guard(delegate { Open(0); }); timer.Start(); Activate(); }

    void Open(int i)
    {
        index = i;
        DisplayInfo d = displays[i];
        if (renderer != null) renderer.Dispose();
        if (bmp != null) bmp.Dispose();
        Bounds = d.Bounds;
        int w = d.Bounds.Width, h = d.Bounds.Height;
        renderer = new Renderer(Handle, w, h);
        bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        wiz = new Wizard(d, w, h);
        wiz.MoreDisplays = displays.Count > 1;
        byte[] profile = ProfileStore.ActiveBytes(d);
        if (profile != null) wiz.LoadProfile(profile);
        wiz.Close = Close;
        wiz.SwitchDisplay = delegate { Guard(delegate { Open((index + 1) % displays.Count); }); };
        wiz.Save = delegate { Guard(Save); };
        wiz.StartAuto = delegate
        {
            Guard(delegate
            {
                Process.Start(Application.ExecutablePath, GammaWatcher.Argument);
                wiz.ResultOk = true;
                wiz.Result = Lang.T("Die Gamma-Automatik läuft jetzt als Symbol neben der Uhr, sobald dieses Fenster geschlossen ist.\n\n", "Auto gamma now runs as an icon next to the clock once you close this window.\n\n") +
                    Lang.T("Sie schaltet die Gamma-Korrektur ab, solange ein Spiel oder Film im Vollbild läuft. Ein Rechtsklick auf das Symbol zeigt ", "It turns the gamma correction off while a game or movie is running full screen. Right-click the icon for ") +
                    Lang.T("die Ausnahmen und den Start mit Windows.", "exceptions and the option to start with Windows.");
                GammaWatcher.Running = true;
                wiz.Go(Wizard.Page.Done);
            });
        };
        wiz.RemoveProfile = delegate { Guard(RemoveProfile); };
    }

    void Save()
    {
        DisplayInfo d = wiz.Display;
        double max = wiz.Peak, full = wiz.Full;
        ProfileStore.Apply(d, wiz.Black, max, full, wiz.Sat, wiz.DesktopNits, wiz.GammaTarget);
        // Ab jetzt wirkt das neue Profil auf dieses Fenster.
        wiz.OldSat = wiz.Sat;
        wiz.OldGammaWhite = wiz.Gamma ? wiz.DesktopNits : 0;
        wiz.OldGamma = wiz.GammaCode / 100.0;
        DisplayInfo now = ProfileStore.WaitFor(d.Device, max, full);
        wiz.ResultOk = ProfileStore.Matches(now, max, full);
        string seen = now == null ? Lang.T("nichts", "nothing") : now.Max.ToString("0") + Lang.T(" nits Spitze, ", " nits peak, ") + now.FullFrame.ToString("0") + Lang.T(" nits Vollbild", " nits full screen");
        wiz.Result = wiz.ResultOk
            ? Lang.T("Das Profil ist aktiv. Windows meldet jetzt ", "The profile is active. Windows now reports ") + seen + Lang.T(".\n\nLaufende Spiele neu starten, damit sie die Werte übernehmen. ", ".\n\nRestart any running games so that they pick up the values. ") +
              Lang.T("Spiele mit eigenen HDR-Reglern am besten auf dieselben Werte stellen.", "In games with their own HDR sliders, it is best to enter the same values.")
            : Lang.T("Das Profil wurde installiert, aber Windows meldet noch ", "The profile has been installed, but Windows still reports ") + seen + Lang.T(".\n\nHDR in den Anzeigeeinstellungen einmal aus- und ", ".\n\nTurn HDR off and on again in the display settings, ") +
              Lang.T("einschalten oder neu anmelden. Der Startbildschirm dieses Programms zeigt, was Windows meldet.", "or sign out and back in. The start page of this program shows what Windows reports.");
        wiz.Go(Wizard.Page.Done);
    }

    void RemoveProfile()
    {
        ProfileStore.Reset(wiz.Display);
        wiz.OldSat = 1;
        wiz.OldGammaWhite = 0;
        wiz.ResultOk = true;
        wiz.Result = Lang.T("Die Kalibrierung wurde entfernt. Es gelten wieder die Werte, die der Bildschirm selbst meldet.", "The calibration has been removed. The values reported by the display itself apply again.");
        wiz.Go(Wizard.Page.Done);
    }

    void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (wiz == null) Close();
        }
    }

    void Redraw()
    {
        wiz.Dirty = false;
        try
        {
            using (Graphics g = Graphics.FromImage(bmp)) wiz.Draw(g);
            renderer.UploadUi(bmp);
            renderer.Render(wiz);
        }
        catch (Exception ex)
        {
            timer.Stop();
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    protected override void OnPaint(PaintEventArgs e) { if (wiz != null) wiz.Dirty = true; }
    protected override bool IsInputKey(Keys k) { return true; }
    protected override void OnKeyDown(KeyEventArgs e) { if (wiz != null) wiz.Key(e.KeyCode, e.Shift); }
    protected override void OnMouseDown(MouseEventArgs e) { if (wiz != null && e.Button == MouseButtons.Left) wiz.Down(e.Location); }
    protected override void OnMouseUp(MouseEventArgs e) { if (wiz != null) wiz.Up(); }
    protected override void OnMouseMove(MouseEventArgs e) { if (wiz != null) wiz.Move(e.Location); }
    protected override void OnMouseWheel(MouseEventArgs e) { if (wiz != null) wiz.Wheel(e.Delta); }
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        if (renderer != null) renderer.Dispose();
        base.OnFormClosed(e);
    }
}

// ---------------------------------------------------------------- Gamma-Automatik

// Pausiert die Gamma-Korrektur, solange auf einem HDR-Bildschirm ein Vollbildprogramm laeuft.
// Der Zustand steht im Profil selbst, deshalb stimmt er auch nach einem Absturz oder neuer Kalibrierung.
class GammaWatcher
{
    public const string Argument = "--automatik", InstanceName = "HdrKalibrierung.Automatik", BusyName = "HdrKalibrierung.Fenster";
    public static bool Running;

    class State
    {
        public IntPtr Window;
        public string App;
        public bool Want;
        public DateTime Since, RetryAt;
    }

    public Func<IntPtr> Foreground = GetForegroundWindow;
    public readonly SortedSet<string> Exceptions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Recent = new List<string>();
    public bool Enabled = true, Refresh = true, IgnoreBusy;
    public string Status = "";
    public bool Paused;

    readonly Dictionary<string, State> states = new Dictionary<string, State>();
    List<DisplayInfo> displays = new List<DisplayInfo>();
    DateTime refreshed;
    IntPtr lastForeground;

    public static bool Exists(string mutex)
    {
        Mutex m;
        if (!Mutex.TryOpenExisting(mutex, out m)) return false;
        m.Dispose();
        return true;
    }

    public void Tick()
    {
        // Solange Kalibrierung oder Selbsttest offen sind, nichts umschalten.
        if (!IgnoreBusy && Exists(BusyName)) { Refresh = true; return; }
        DateTime now = DateTime.UtcNow;
        IntPtr fg = Foreground();
        if (Refresh || fg != lastForeground || (now - refreshed).TotalSeconds > 60)
        {
            displays = DisplayInfo.List().FindAll(delegate(DisplayInfo d) { return d.Hdr; });
            Refresh = false; refreshed = now; lastForeground = fg;
        }
        string status = displays.Count == 0 ? Lang.T("HDR ist ausgeschaltet", "HDR is turned off") : Lang.T("Keine Gamma-Korrektur gespeichert", "No gamma correction saved");
        bool anyPaused = false;
        foreach (DisplayInfo d in displays)
        {
            State st;
            if (!states.TryGetValue(d.Device, out st)) states[d.Device] = st = new State();
            bool want = Enabled && FindFullscreen(d, st, fg) && !Exceptions.Contains(st.App);
            if (want != st.Want) { st.Want = want; st.Since = now; }

            byte[] profile = ProfileStore.ActiveBytes(d);
            float[] o = profile == null ? null : IccProfile.ReadOriginal(profile);
            if (o == null || o[13] <= 0) continue;
            bool paused = o[15] > 0;
            // Kurz warten, damit Alt+Tab und Startfenster kein Flackern ausloesen.
            if (paused != want && (now - st.Since).TotalSeconds >= (want ? 1 : 1.5) && now >= st.RetryAt)
            {
                try { ProfileStore.SetPaused(d, profile, want); paused = want; }
                catch (Exception ex) { st.RetryAt = now.AddSeconds(30); Status = ex.Message; return; }
            }
            anyPaused |= paused;
            if (paused) status = Lang.T("Gamma pausiert", "Gamma paused") + (st.App == null ? "" : ": " + st.App);
            else if (!anyPaused) status = Lang.T("Gamma aktiv (", "Gamma active (") + o[14].ToString("0.00", Lang.Culture) + ")";
        }
        Paused = anyPaused;
        Status = status;
    }

    // Beim Beenden die Korrektur wieder einschalten.
    public void Resume()
    {
        foreach (DisplayInfo d in DisplayInfo.List())
        {
            byte[] f = d.Hdr ? ProfileStore.ActiveBytes(d) : null;
            float[] o = f == null ? null : IccProfile.ReadOriginal(f);
            if (o != null && o[13] > 0 && o[15] > 0) ProfileStore.SetPaused(d, f, false);
        }
    }

    bool FindFullscreen(DisplayInfo d, State st, IntPtr fg)
    {
        string device = MonitorOf(fg);
        // Liegt der Fokus auf einem anderen Bildschirm, zaehlt das zuletzt erkannte Vollbildfenster weiter.
        IntPtr window = device == d.Device ? fg : st.Window;
        if (!Covers(window, d))
        {
            if (device == d.Device || st.Window != IntPtr.Zero) st.Window = IntPtr.Zero;
            return false;
        }
        if (window != st.Window || st.App == null)
        {
            st.Window = window;
            st.App = AppName(window);
            Recent.RemoveAll(delegate(string a) { return string.Equals(a, st.App, StringComparison.OrdinalIgnoreCase); });
            Recent.Insert(0, st.App);
            if (Recent.Count > 8) Recent.RemoveAt(8);
        }
        return true;
    }

    public static bool Covers(IntPtr w, DisplayInfo d)
    {
        if (w == IntPtr.Zero || !IsWindowVisible(w) || IsIconic(w) || MonitorOf(w) != d.Device) return false;
        var name = new StringBuilder(128);
        GetClassNameW(w, name, 128);
        switch (name.ToString())
        {
            case "Progman": case "WorkerW": case "Shell_TrayWnd": case "MultitaskingViewFrame":
            case "ForegroundStaging": case "XamlExplorerHostIslandWindow": case "Windows.UI.Core.CoreWindow": return false;
        }
        // Maximierte normale Fenster sind bei ausgeblendeter Taskleiste auch bildschirmgross.
        const int caption = 0x00C00000;
        if ((GetWindowLongW(w, -16) & caption) == caption && IsZoomed(w)) return false;
        Rect r;
        return GetWindowRect(w, out r) && r.L <= d.Bounds.Left && r.T <= d.Bounds.Top && r.R >= d.Bounds.Right && r.B >= d.Bounds.Bottom;
    }

    static string MonitorOf(IntPtr w)
    {
        if (w == IntPtr.Zero) return null;
        var mi = new MonitorInfo();
        mi.Size = Marshal.SizeOf(typeof(MonitorInfo));
        return GetMonitorInfoW(MonitorFromWindow(w, 2), ref mi) ? mi.Device : null;
    }

    static string AppName(IntPtr w)
    {
        uint pid;
        GetWindowThreadProcessId(w, out pid);
        string app = ProcessName(pid);
        if (!string.Equals(app, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return app;
        // Store-Apps: das eigentliche Programm besitzt ein untergeordnetes Fenster.
        EnumChildWindows(w, delegate(IntPtr c, IntPtr x)
        {
            uint child;
            GetWindowThreadProcessId(c, out child);
            if (child == pid) return true;
            app = ProcessName(child);
            return false;
        }, IntPtr.Zero);
        return app;
    }
    static string ProcessName(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid); // nur PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return Lang.T("Unbekanntes Programm", "Unknown program");
        var sb = new StringBuilder(1024);
        uint n = 1024;
        bool ok = QueryFullProcessImageNameW(h, 0, sb, ref n);
        CloseHandle(h);
        return ok ? Path.GetFileName(sb.ToString()) : Lang.T("Unbekanntes Programm", "Unknown program");
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size; public Rect Monitor, Work; public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    delegate bool EnumProc(IntPtr w, IntPtr x);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr w);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr w, int i);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out Rect r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr w, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr m, ref MonitorInfo i);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w, EnumProc f, IntPtr x);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint f, StringBuilder s, ref uint n);
}

// Symbol neben der Uhr.
class TrayApp : ApplicationContext
{
    const string Key = Lang.Key, RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Windows10HdrCalibrationTool";
    readonly GammaWatcher watcher = new GammaWatcher();
    readonly NotifyIcon icon = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 500 };
    readonly Icon on = MakeIcon(Color.FromArgb(76, 160, 255)), off = MakeIcon(Color.FromArgb(130, 130, 135));

    public TrayApp()
    {
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key))
        {
            var list = k == null ? null : k.GetValue("Ausnahmen") as string[];
            if (list != null) watcher.Exceptions.UnionWith(list);
        }
        icon.Icon = on;
        icon.Text = Lang.T("HDR-Gamma-Automatik", "HDR auto gamma");
        icon.ContextMenuStrip = new ContextMenuStrip();
        icon.ContextMenuStrip.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e) { BuildMenu(); e.Cancel = false; };
        icon.Visible = true;
        icon.ShowBalloonTip(5000, Lang.T("Gamma-Automatik läuft", "Auto gamma is running"), Lang.T("Rechtsklick auf das Symbol zeigt Ausnahmen und Einstellungen.", "Right-click the icon for exceptions and settings."), ToolTipIcon.None);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate { watcher.Refresh = true; };
        Microsoft.Win32.SystemEvents.SessionEnding += delegate { Stop(); };
        timer.Tick += delegate { Tick(); };
        timer.Start();
    }

    void Tick()
    {
        try { watcher.Tick(); }
        catch (Exception ex) { watcher.Status = ex.Message; watcher.Refresh = true; }
        icon.Icon = watcher.Paused ? off : on;
        string t = "HDR: " + watcher.Status;
        icon.Text = t.Length > 63 ? t.Substring(0, 62) + "…" : t;
    }

    void BuildMenu()
    {
        ToolStripItemCollection m = icon.ContextMenuStrip.Items;
        m.Clear();
        Lang.Load();
        m.Add(new ToolStripMenuItem(watcher.Status) { Enabled = false });
        m.Add(new ToolStripSeparator());
        m.Add(new ToolStripMenuItem(Lang.T("Automatik aktiv", "Automatic switching on"), null, delegate { watcher.Enabled = !watcher.Enabled; }) { Checked = watcher.Enabled });

        var keep = new ToolStripMenuItem(Lang.T("Gamma behalten bei", "Keep gamma for"));
        var apps = new SortedSet<string>(watcher.Exceptions, StringComparer.OrdinalIgnoreCase);
        apps.UnionWith(watcher.Recent);
        foreach (string a in apps)
        {
            string app = a;
            keep.DropDownItems.Add(new ToolStripMenuItem(app.Replace("&", "&&"), null, delegate { Toggle(app); }) { Checked = watcher.Exceptions.Contains(app) });
        }
        if (apps.Count == 0) keep.DropDownItems.Add(new ToolStripMenuItem(Lang.T("Noch kein Vollbildprogramm erkannt", "No full-screen program detected yet")) { Enabled = false });
        keep.DropDownItems.Add(new ToolStripSeparator());
        keep.DropDownItems.Add(new ToolStripMenuItem(Lang.T("Programm auswählen…", "Choose a program…"), null, delegate { Browse(); }));
        m.Add(keep);

        m.Add(new ToolStripMenuItem(Lang.T("Mit Windows starten", "Start with Windows"), null, delegate { SetAutostart(!Autostart); }) { Checked = Autostart });
        m.Add(new ToolStripMenuItem(Lang.T("English", "Deutsch"), null, delegate { Lang.Toggle(); }));
        m.Add(new ToolStripMenuItem(Lang.T("Kalibrierung öffnen", "Open calibration"), null, delegate { Process.Start(Application.ExecutablePath); }));
        m.Add(new ToolStripSeparator());
        m.Add(new ToolStripMenuItem(Lang.T("Beenden", "Quit"), null, delegate { Stop(); ExitThread(); }));
    }

    void Toggle(string app)
    {
        if (!watcher.Exceptions.Remove(app)) watcher.Exceptions.Add(app);
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key))
        {
            var list = new string[watcher.Exceptions.Count];
            watcher.Exceptions.CopyTo(list);
            k.SetValue("Ausnahmen", list, Microsoft.Win32.RegistryValueKind.MultiString);
        }
    }

    void Browse()
    {
        using (var f = new OpenFileDialog { Filter = Lang.T("Programme (*.exe)|*.exe", "Programs (*.exe)|*.exe"), Title = Lang.T("Bei diesem Programm die Gamma-Korrektur behalten", "Keep the gamma correction for this program") })
            if (f.ShowDialog() == DialogResult.OK && !watcher.Exceptions.Contains(Path.GetFileName(f.FileName))) Toggle(Path.GetFileName(f.FileName));
    }

    static string RunCommand { get { return "\"" + Application.ExecutablePath + "\" " + GammaWatcher.Argument; } }
    static bool Autostart
    {
        get
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && string.Equals(k.GetValue(RunName) as string, RunCommand, StringComparison.OrdinalIgnoreCase);
        }
    }
    static void SetAutostart(bool enable)
    {
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            if (enable) k.SetValue(RunName, RunCommand); else k.DeleteValue(RunName, false);
    }

    void Stop()
    {
        timer.Stop();
        try { if (!GammaWatcher.Exists(GammaWatcher.BusyName)) watcher.Resume(); } catch (Exception) { } // naechster Start holt es nach
        icon.Visible = false;
    }

    static Icon MakeIcon(Color c)
    {
        using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            using (var b = new SolidBrush(c))
            using (var pen = new Pen(c, 3))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawEllipse(pen, 3, 3, 26, 26);
                g.FillPie(b, 3, 3, 26, 26, 90, 180);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
}

// ---------------------------------------------------------------- Start und Tests

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4)); // Per-Monitor V2
        Lang.Load();
        if (args.Length > 0) args[0] = args[0].Replace("--images", "--bilder").Replace("--selftest", "--selbsttest").Replace("--tray", GammaWatcher.Argument);
        if (args.Length >= 2 && args[0] == "--bilder")
        {
            if (args.Length > 2) Lang.German = args[2] == "de";
            Images(args[1]);
            return 0;
        }
        Application.EnableVisualStyles();
        if (args.Length == 2 && args[0] == "--selbsttest")
            using (new Mutex(false, GammaWatcher.BusyName)) return SelfTest(args[1]);
        if (args.Length == 1 && args[0] == GammaWatcher.Argument)
        {
            bool first;
            using (new Mutex(false, GammaWatcher.InstanceName, out first))
            {
                if (!first || !ProfileStore.Supported()) return 1;
                Application.Run(new TrayApp());
                return 0;
            }
        }
        GammaWatcher.Running = GammaWatcher.Exists(GammaWatcher.InstanceName);
        try
        {
            if (!ProfileStore.Supported())
                throw new Exception(Lang.T("Diese Windows-Version unterstützt keine HDR-Farbprofile. Nötig ist Windows 10 Version 2004 oder neuer.", "This version of Windows does not support HDR color profiles. Windows 10 version 2004 or later is required."));
            List<DisplayInfo> hdr = DisplayInfo.List().FindAll(delegate(DisplayInfo d) { return d.Hdr; });
            if (hdr.Count == 0)
            {
                if (MessageBox.Show(Lang.T("Auf keinem Bildschirm ist HDR eingeschaltet.\n\nAnzeigeeinstellungen öffnen?", "HDR is not turned on for any display.\n\nOpen the display settings?"), "Windows 10 HDR Calibration Tool",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start("ms-settings:display");
                return 1;
            }
            using (new Mutex(false, GammaWatcher.BusyName)) Application.Run(new MainForm(hdr));
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Windows 10 HDR Calibration Tool", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // Rendert alle Seiten unsichtbar und schreibt PNGs, Messwerte und ein Beispielprofil.
    static void Images(string dir)
    {
        Directory.CreateDirectory(dir);
        const int w = 1920, h = 1080;
        var d = DisplayInfo.List()[0];
        var log = new StringBuilder();
        log.AppendLine(d.Name + " HDR=" + d.Hdr + " " + d.Bounds + " Pfad=" + d.HasPath + " aktiv=" + ProfileStore.Active(d) + " userScope=" + ProfileStore.UsesUserScope(d));
        using (var r = new Renderer(IntPtr.Zero, w, h))
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
        {
            var wiz = new Wizard(d, w, h);
            wiz.HasOwnProfile = true; wiz.MoreDisplays = true;
            wiz.BlackCode = 60; wiz.PeakCode = 767; wiz.FullCode = 693; wiz.SatPercent = 130; wiz.DesktopPercent = 30; wiz.Gamma = true; wiz.ShowOriginal = true;
            wiz.Result = "Beispieltext"; wiz.ResultOk = true;
            foreach (Wizard.Page p in Enum.GetValues(typeof(Wizard.Page)))
            {
                wiz.Go(p);
                using (Graphics g = Graphics.FromImage(bmp)) wiz.Draw(g);
                r.UploadUi(bmp);
                r.Render(wiz);
                float[] n = r.ReadNits();
                float max = 0; var seen = new SortedDictionary<string, int>();
                for (int i = 0; i < n.Length; i += 3)
                {
                    max = Math.Max(max, n[i + 1]);
                    string key = n[i + 1].ToString("0.###", CultureInfo.InvariantCulture);
                    int c; seen.TryGetValue(key, out c); seen[key] = c + 1;
                }
                log.Append(p + ": Soll " + wiz.Level.ToString("0.###", CultureInfo.InvariantCulture) + ", Max " + max + ", häufig:");
                foreach (var kv in seen) if (kv.Value > w * h / 50) log.Append(" " + kv.Key + "=" + (100.0 * kv.Value / (w * h)).ToString("0.0") + "%");
                log.AppendLine();
                double refw = p == Wizard.Page.Peak || p == Wizard.Page.Full ? 10000 : p == Wizard.Page.Black ? 30 : p == Wizard.Page.Gamma ? 80 : 200;
                using (var o = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                {
                    var px = new int[w * h];
                    for (int i = 0; i < px.Length; i++)
                        px[i] = (Enc(n[i * 3] / refw) << 16) | (Enc(n[i * 3 + 1] / refw) << 8) | Enc(n[i * 3 + 2] / refw);
                    BitmapData bd = o.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    Marshal.Copy(px, 0, bd.Scan0, px.Length);
                    o.UnlockBits(bd);
                    o.Save(Path.Combine(dir, (int)p + "-" + p + ".png"), ImageFormat.Png);
                }
            }
            // Farbtafel: bei 100 % exakt die Referenzfarben, bei 130 % nur noch in den Punkten; Luminanz bleibt gleich.
            Wizard.SaveChart(Path.Combine(dir, "HDR-Reference-Colors.png"));
            wiz.Go(Wizard.Page.Color);
            using (Graphics g = Graphics.FromImage(bmp)) wiz.Draw(g);
            r.UploadUi(bmp);
            foreach (int percent in new int[] { 100, 130 })
            {
                wiz.SatPercent = percent; r.Render(wiz); float[] n = r.ReadNits();
                double field = 0, dot = 0, lum = 0;
                for (int c = 0; c < 24; c++)
                {
                    int cx = (int)(w * (0.1 + 0.8 * (c % 6 + 0.5) / 6)), cy = (int)(h * (0.08 + 0.6 * (c / 6 + 0.5) / 4));
                    int inner = (cy * w + cx) * 3, outer = (cy * w + cx - 70) * 3;
                    double l = 0, want = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        double v = ((Wizard.Chart[c] >> (16 - 8 * k)) & 255) / 255.0, weight = k == 0 ? 0.2126 : k == 1 ? 0.7152 : 0.0722;
                        v = wiz.DesktopNits * (v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));
                        dot = Math.Max(dot, Math.Abs(n[inner + k] - v)); field = Math.Max(field, Math.Abs(n[outer + k] - v));
                        l += weight * n[outer + k]; want += weight * v;
                    }
                    lum = Math.Max(lum, Math.Abs(l - want));
                }
                log.AppendLine(string.Format(CultureInfo.InvariantCulture, "Farbtafel {0} %: Abweichung Feld {1:0.###}, Punkt {2:0.###}, Luminanz {3:0.###} nits", percent, field, dot, lum));
            }
            // Gegenprobe: Herausrechnen des aktiven Profils muss die Gamma-Korrektur genau aufheben.
            wiz.Go(Wizard.Page.Gamma);
            using (Graphics g = Graphics.FromImage(bmp)) wiz.Draw(g);
            r.UploadUi(bmp);
            wiz.Gamma = false; r.Render(wiz); float[] plain = r.ReadNits();
            wiz.Gamma = true;
            foreach (int code in new int[] { 180, 220, 260 })
            {
                wiz.GammaCode = code; wiz.OldGamma = code / 100.0;
                wiz.OldGammaWhite = 0; r.Render(wiz); float[] on = r.ReadNits();
                wiz.OldGammaWhite = wiz.DesktopNits; r.Render(wiz); float[] undone = r.ReadNits();
                double worst = 0, diff = 0, effect = 0;
                for (int row = 0; row < 3; row++)
                    for (int x = w / 10 + 2; x < w * 9 / 10 - 2; x += 7)
                        for (int k = 0; k < 3; k++)
                        {
                            int i = ((int)(h * (0.08 + 0.2 * (row + 0.7))) * w + x) * 3 + k;
                            worst = Math.Max(worst, Math.Abs(undone[i] - plain[i]));
                            effect = Math.Max(effect, Math.Abs(on[i] - plain[i]));
                            // Shader und Profilkurve muessen bei Grau dasselbe ergeben.
                            if (row < 2) diff = Math.Max(diff, Math.Abs(on[i] - Pq.ToNits(IccProfile.GammaCurve(Pq.FromNits(plain[i]), wiz.DesktopNits, code / 100.0))));
                        }
                log.AppendLine(string.Format(CultureInfo.InvariantCulture, "Gamma {0}: Wirkung {1:0.##}, Umkehrung ±{2:0.####}, Shader gegen Profilkurve ±{3:0.####} nits", code / 100.0, effect, worst, diff));
            }
        }
        byte[] icc = IccProfile.Build("Test", d.Prim, 0.01, 1000, 600, 1.3, 200, 2.2, ProfileStore.Original(d));
        File.WriteAllBytes(Path.Combine(dir, "test.icm"), icc);
        log.AppendLine("Sättigung zurückgelesen: " + IccProfile.ReadSaturation(icc));
        File.WriteAllText(Path.Combine(dir, "werte.txt"), log.ToString(), Encoding.UTF8);
    }
    static int Enc(double v)
    {
        v = Math.Max(0, Math.Min(1, v));
        return (int)Math.Round(255 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
    }

    static string Show(DisplayInfo d)
    {
        return d == null ? "-" : string.Format(CultureInfo.InvariantCulture, "min {0} max {1} vollbild {2} prim {3}", d.Min, d.Max, d.FullFrame,
            string.Join(" ", Array.ConvertAll(d.Prim, delegate(float f) { return f.ToString("0.000", CultureInfo.InvariantCulture); })));
    }

    // Spielt Vollbild, Ausnahme und maximiertes Fenster mit einem eigenen schwarzen Fenster durch.
    static void TestWatcher(DisplayInfo d, byte[] before, Action<bool, string> check)
    {
        using (var form = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
                                     BackColor = Color.Black, Text = "Selbsttest", ShowInTaskbar = false })
        {
            form.Bounds = d.Bounds;
            form.Show();
            bool desktop = false;
            var w = new GammaWatcher { IgnoreBusy = true };
            w.Foreground = delegate { return desktop ? IntPtr.Zero : form.Handle; };
            Func<double, byte[]> run = delegate(double seconds)
            {
                DateTime end = DateTime.UtcNow.AddSeconds(seconds);
                while (DateTime.UtcNow < end) { Application.DoEvents(); w.Tick(); Thread.Sleep(100); }
                return ProfileStore.ActiveBytes(d);
            };
            byte[] f = run(0.5);
            check(IccProfile.LutSize(f) == 4096, "Automatik wartet kurz, bevor sie umschaltet.");
            f = run(1.2);
            check(IccProfile.LutSize(f) == 2 && IccProfile.ReadOriginal(f)[15] == 1 && w.Paused, "Vollbild pausiert das Gamma (" + w.Status + ").");
            check(ProfileStore.Matches(DisplayInfo.Find(d.Device), 1234, 567) && Math.Abs(IccProfile.ReadSaturation(f) - 1.1) < 0.001,
                  "Helligkeit und Sättigung bleiben beim Pausieren gleich.");
            w.Exceptions.Add(Path.GetFileName(Application.ExecutablePath));
            f = run(2);
            check(IccProfile.LutSize(f) == 4096, "Ausnahme behält das Gamma im Vollbild.");
            w.Exceptions.Clear();
            run(1.5);
            form.Hide();
            f = run(2);
            // Kopf (Datum) und Titel unterscheiden sich, die Korrekturdaten muessen gleich sein.
            int a = Find(before), b = Find(f);
            bool same = before.Length == f.Length && a == b;
            for (int i = a; same && i < f.Length; i++) same = before[i] == f[i];
            check(same && !w.Paused, "Nach dem Vollbild ist das Gamma unverändert zurück.");
            form.FormBorderStyle = FormBorderStyle.Sizable;
            form.WindowState = FormWindowState.Maximized;
            form.Show();
            check(!GammaWatcher.Covers(form.Handle, d), "Maximiertes Fenster gilt nicht als Vollbild.");
        }
    }
    static int Find(byte[] f)
    {
        for (int i = 132 + 12 * 16; i < f.Length - 4; i++)
            if (f[i] == 'M' && f[i + 1] == 'H' && f[i + 2] == 'C' && f[i + 3] == '2') return i;
        return -1;
    }

    // Installiert kurz ein Testprofil, prueft, ob Windows die Werte uebernimmt, und macht alles rueckgaengig.
    // Eine vorhandene eigene Kalibrierung wird danach unveraendert wieder installiert.
    static int SelfTest(string file)
    {
        var log = new StringBuilder();
        int failed = 0;
        Action<bool, string> check = delegate(bool ok, string what)
        {
            log.AppendLine((ok ? "OK:     " : "FEHLER: ") + what);
            if (!ok) failed++;
        };
        try
        {
            DisplayInfo d = DisplayInfo.List().Find(delegate(DisplayInfo x) { return x.Hdr; });
            if (d == null) throw new Exception("Kein HDR-Bildschirm aktiv.");
            string name = ProfileStore.Active(d);
            byte[] saved = ProfileStore.ActiveBytes(d);
            if (name != null && saved == null) throw new Exception("Ein fremdes HDR-Profil ist aktiv; Test abgebrochen, um es nicht zu verändern.");
            if (ProfileStore.Matches(d, 1234, 567)) throw new Exception("Windows meldet bereits die Testwerte; so ist kein Test möglich.");
            bool scope = ProfileStore.UsesUserScope(d);
            double white = d.GetSdrWhite();
            double testWhite = white > 400 ? white - 20 : white + 20; // Windows erlaubt 80 bis 480 nits
            float[] original = ProfileStore.Original(d);
            log.AppendLine("vorher:  " + Show(d) + " desktop " + white + " aktiv=" + name);
            try
            {
                ProfileStore.Apply(d, 0.05, 1234, 567, 1.1, testWhite, 2.4);
                DisplayInfo now = ProfileStore.WaitFor(d.Device, 1234, 567);
                log.AppendLine("Profil:  " + Show(now) + " desktop " + d.GetSdrWhite());
                check(ProfileStore.Matches(now, 1234, 567), "Windows übernimmt die Helligkeitswerte.");
                check(Math.Abs(d.GetSdrWhite() - testWhite) < 0.5, "Windows übernimmt die Desktop-Helligkeit.");
                byte[] back = ProfileStore.ActiveBytes(d);
                check(back != null && Math.Abs(IccProfile.ReadSaturation(back) - 1.1) < 0.001
                      && Math.Abs(IccProfile.ReadOriginal(back)[13] - testWhite) < 0.5
                      && Math.Abs(IccProfile.ReadOriginal(back)[14] - 2.4) < 0.001, "Sättigung und Gamma stehen im aktiven Profil.");
                TestWatcher(d, back, check);
            }
            finally
            {
                DisplayInfo reset = ProfileStore.Reset(d);
                float[] v = reset.Values();
                bool same = true;
                for (int i = 0; i < 11; i++) same &= Math.Abs(v[i] - original[i]) < 0.002;
                check(same, "Entfernen stellt die Originalwerte her.");
                check(Math.Abs(d.GetSdrWhite() - original[11]) < 0.5, "Entfernen stellt die Desktop-Helligkeit her.");
                d.SetSdrWhite(white);
                if (saved != null) ProfileStore.InstallFile(d, name, saved);
                else if (!scope) ProfileStore.SetUserScope(d, false);
            }
            DisplayInfo after = ProfileStore.WaitFor(d.Device, d.Max, d.FullFrame);
            log.AppendLine("nachher: " + Show(after) + " desktop " + d.GetSdrWhite() + " aktiv=" + ProfileStore.Active(d));
            check(ProfileStore.Matches(after, d.Max, d.FullFrame) && ProfileStore.Active(d) == name
                  && Math.Abs(d.GetSdrWhite() - white) < 0.5, "Ausgangszustand wiederhergestellt.");
        }
        catch (Exception ex) { check(false, ex.Message); }
        File.WriteAllText(file, log.ToString(), Encoding.UTF8);
        return failed;
    }
}

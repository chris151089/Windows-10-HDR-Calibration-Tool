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

[StructLayout(LayoutKind.Sequential)]
struct Luid { public uint Low; public int High; }

static class Com
{
    public static T Fn<T>(IntPtr obj, int slot)
    {
        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size), typeof(T));
    }
    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new Exception(what + " ist fehlgeschlagen (0x" + hr.ToString("X8") + ").");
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
    public uint SourceId;
    public bool HasPath;

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(uint flags, ref uint paths, IntPtr pathArr, ref uint modes, IntPtr modeArr, IntPtr topology);
    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(IntPtr packet);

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

    static byte[] Mhc2(double min, double max, double sat)
    {
        var b = new List<byte>();
        Sig(b, "MHC2"); U32(b, 0); U32(b, 2);
        Fix(b, min + 0.00005); Fix(b, max); // Windows schneidet Min auf 0,0001 ab
        const uint matrix = 36, lut = 36 + 48, lutSize = 16;
        U32(b, matrix); U32(b, lut); U32(b, lut + lutSize); U32(b, lut + 2 * lutSize);
        foreach (double v in SaturationMatrix(sat)) Fix(b, v);
        for (int i = 0; i < 3; i++) { Sig(b, "sf32"); U32(b, 0); Fix(b, 0); Fix(b, 1); }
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

    public static byte[] Build(string title, float[] prim, double min, double max, double fullFrame, double sat, float[] original)
    {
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
        add("MHC2", Mhc2(min, max, sat));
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

    public static float[] ReadOriginal(byte[] f)
    {
        int tag = FindTag(f, OriginalTag);
        if (tag < 0) return null;
        var v = new float[11];
        for (int i = 0; i < 11; i++) v[i] = I32(f, tag + 8 + i * 4) / 65536f;
        return v;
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

    public static double ActiveSaturation(DisplayInfo d)
    {
        try
        {
            string n = Active(d);
            return IsOurs(n) ? IccProfile.ReadSaturation(File.ReadAllBytes(Path.Combine(ColorDir(), n))) : 1;
        }
        catch (IOException) { return 1; }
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
            throw new Exception("Benutzerdefinierte Farbprofile konnten für diesen Bildschirm nicht umgeschaltet werden.");
    }

    // Werte ohne Kalibrierung: aus dem aktiven eigenen Profil, sonst die aktuell gemeldeten.
    static float[] Original(DisplayInfo d)
    {
        string n = Active(d);
        float[] v = null;
        if (IsOurs(n))
            try { v = IccProfile.ReadOriginal(File.ReadAllBytes(Path.Combine(ColorDir(), n))); } catch (IOException) { }
        return v ?? d.Values();
    }

    public static string Apply(DisplayInfo d, double min, double max, double fullFrame, double sat)
    {
        return Install(d, Original(d), min, max, fullFrame, sat);
    }

    // Windows behaelt die zuletzt geladenen Werte auch ohne Profil bei. Deshalb zuerst ein
    // neutrales Profil mit den Originalwerten laden und erst dieses entfernen.
    public static DisplayInfo Reset(DisplayInfo d)
    {
        float[] o = Original(d);
        string neutral = Install(d, o, o[8], o[9], o[10], 1);
        DisplayInfo now = WaitFor(d.Device, o[9], o[10]);
        Remove(d, neutral);
        if (!Matches(now, o[9], o[10]))
            throw new Exception("Das Profil ist entfernt, aber Windows meldet noch die alten Werte. Bitte den PC neu starten.");
        return now;
    }

    static string Install(DisplayInfo d, float[] original, double min, double max, double fullFrame, double sat)
    {
        if (!d.HasPath) throw new Exception("Der Bildschirm wurde in der Windows-Anzeigekonfiguration nicht gefunden.");
        string old = Active(d);
        string name = Prefix + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff") + ".icm";
        string dir = Path.Combine(Path.GetTempPath(), "hdrkal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        try
        {
            File.WriteAllBytes(file, IccProfile.Build(Path.GetFileNameWithoutExtension(name), original, min, max, fullFrame, sat, original));
            if (!InstallColorProfileW(null, file))
                throw new Exception("Das Farbprofil konnte nicht installiert werden: " + new System.ComponentModel.Win32Exception().Message);
        }
        finally { Directory.Delete(dir, true); }
        try
        {
            if (!UsesUserScope(d)) SetUserScope(d, true);
            Com.Check(ColorProfileAddDisplayAssociation(CurrentUser, name, d.Adapter, d.SourceId, true, true), "Zuordnen des Profils");
            Com.Check(ColorProfileSetDisplayDefaultAssociation(CurrentUser, name, Icc, ExtendedMode, d.Adapter, d.SourceId), "Aktivieren des Profils");
        }
        catch
        {
            ColorProfileRemoveDisplayAssociation(CurrentUser, name, d.Adapter, d.SourceId, true);
            UninstallColorProfileW(null, name, true);
            throw;
        }
        if (IsOurs(old)) Remove(d, old);
        return name;
    }

    static void Remove(DisplayInfo d, string name)
    {
        Com.Check(ColorProfileRemoveDisplayAssociation(CurrentUser, name, d.Adapter, d.SourceId, true), "Entfernen des Profils");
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
cbuffer C : register(b0) { float mode, level, sat, uiNits; float2 size; float oldSat, pad; };
Texture2D<float4> ui : register(t0);
float4 vs(uint id : SV_VertexID) : SV_Position {
    return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
}
float3 lin(float3 c) { return c <= 0.04045 ? c / 12.92 : pow(abs((c + 0.055) / 1.055), 2.4); }
float3 hue(float h) { return saturate(abs(frac(h + float3(0, 2.0/3, 1.0/3)) * 6 - 3) - 1); }
float3 satur(float3 c, float s) { float l = dot(c, float3(0.2126, 0.7152, 0.0722)); return l + (c - l) * s; }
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
    } else if (mode == 4) {                   // Farben: oben original, unten angepasst
        float2 a = float2(size.x * 0.1, size.y * 0.08), b = float2(size.x * 0.9, size.y * 0.68);
        if (all(p > a) && all(p < b)) {
            float2 t = (p - a) / (b - a);
            float row = floor(t.y * 3), y = frac(t.y * 3);
            float3 col;
            if (row == 0) col = lin(hue(t.x));
            else if (row == 1) col = lin(lerp(0.75, hue(t.x), 0.45));
            else {
                float3 s[6] = { float3(.94,.78,.68), float3(.76,.55,.43), float3(.42,.27,.20),
                                float3(.45,.65,.88), float3(.36,.52,.24), float3(.60,.60,.60) };
                col = lin(s[min(5, (int)(t.x * 6))]);
            }
            // oldSat herausrechnen: das aktive Profil wird von Windows zusaetzlich angewendet.
            nits = y < 0.9 ? 200 * satur(col, (y < 0.45 ? 1 : sat) / oldSat) : 0;
        }
    }
    float4 u = ui.Load(int3(p, 0));
    if (u.a > 0) nits = lin(u.rgb / u.a) * uiNits * u.a + nits * (1 - u.a);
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
            Com.Check(hr, "Erstellen der HDR-Ausgabe");
            Guid idSwap3 = new Guid("94d99bdb-f1f8-4ab0-b236-7da0170edab1");
            IntPtr s3;
            Com.Check(Marshal.QueryInterface(swap, ref idSwap3, out s3), "IDXGISwapChain3");
            hr = Com.Fn<IntFn>(s3, 38)(s3, 1); // RGB_FULL_G10_NONE_P709 (scRGB)
            Com.Release(ref s3);
            Com.Check(hr, "Setzen des scRGB-Farbraums");
            Com.Check(Com.Fn<GetBuf>(swap, 9)(swap, 0, ref idTex, out target), "GetBuffer");
        }
        else target = Texture(Fp16, 0x20, 0, 0);
        Com.Check(Com.Fn<CreateView>(dev, 9)(dev, target, IntPtr.Zero, out rtv), "Renderziel");
        uiTex = Texture(Bgra8, 8, 0, 0);
        Com.Check(Com.Fn<CreateView>(dev, 7)(dev, uiTex, IntPtr.Zero, out uiSrv), "Textur");
        Com.Check(Com.Fn<CreateRes>(dev, 3)(dev, new int[] { 32, 0, 4, 0, 0, 0 }, IntPtr.Zero, out cb), "Konstantenpuffer");
        vs = Shader("vs", "vs_5_0", 12);
        ps = Shader("ps", "ps_5_0", 15);
    }

    IntPtr Texture(int format, int bind, int usage, int cpu)
    {
        IntPtr t;
        Com.Check(Com.Fn<CreateRes>(dev, 5)(dev, new int[] { w, h, 1, 1, format, 1, 0, usage, bind, cpu, 0 }, IntPtr.Zero, out t), "Textur");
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

    public void Render(int mode, double level, double sat, double oldSat, double uiNits)
    {
        float[] c = { mode, (float)level, (float)sat, (float)uiNits, w, h, (float)oldSat, 0 };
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
        if (swap != IntPtr.Zero) Com.Check(Com.Fn<PresentFn>(swap, 8)(swap, 1, 0), "Anzeigen des Bildes");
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
    public enum Page { Intro, Black, Peak, Full, Color, Summary, Done }
    class Button { public Rectangle R; public string Text; public Action Run; public bool Primary; }

    public Page Current = Page.Intro;
    public DisplayInfo Display;
    public readonly int W, H;
    public int BlackCode = 0, PeakCode, FullCode, SatPercent = 100; // Codes: 10-Bit-PQ
    public double OldSat = 1;
    public string Result = "";
    public bool ResultOk;
    public Action Close, SwitchDisplay, Save, RemoveProfile;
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
    }

    static int CodeMin(Page p) { return p == Page.Black ? 0 : p == Page.Color ? 80 : (int)Math.Round(Pq.FromNits(100) * 1023); }
    static int CodeMax(Page p) { return p == Page.Black ? (int)Math.Round(Pq.FromNits(1) * 1023) : p == Page.Color ? 150 : 1023; }
    public bool HasSlider { get { return Current >= Page.Black && Current <= Page.Color; } }

    int Value
    {
        get { return Current == Page.Black ? BlackCode : Current == Page.Peak ? PeakCode : Current == Page.Full ? FullCode : SatPercent; }
        set
        {
            int v = Math.Max(CodeMin(Current), Math.Min(CodeMax(Current), value));
            if (v == Value) return;
            if (Current == Page.Black) BlackCode = v;
            else if (Current == Page.Peak) PeakCode = v;
            else if (Current == Page.Full) FullCode = v;
            else SatPercent = v;
            Dirty = true;
        }
    }

    public double Black { get { return Pq.ToNits(BlackCode / 1023.0); } }
    public double Peak { get { return Math.Round(Pq.ToNits(PeakCode / 1023.0)); } }
    public double Full { get { return Math.Min(Peak, Math.Round(Pq.ToNits(FullCode / 1023.0))); } }
    public double Sat { get { return SatPercent / 100.0; } }

    public int Mode { get { return HasSlider ? (int)Current : 0; } }
    public double Level { get { return HasSlider && Current != Page.Color ? Pq.ToNits(Value / 1023.0) : 0; } }
    public double UiNits { get { return Current == Page.Black ? 30 : 160; } }

    public void Go(Page p) { Current = p; dragging = false; Dirty = true; }
    void Next() { if (Current < Page.Summary) Go(Current + 1); }
    void Back() { if (Current > Page.Intro && Current <= Page.Summary) Go(Current - 1); }

    public void Key(Keys k, bool shift)
    {
        int step = shift ? 10 : 1;
        if (k == Keys.Escape) Close();
        else if (HasSlider && k == Keys.Left) Value -= step;
        else if (HasSlider && k == Keys.Right) Value += step;
        else if (k == Keys.Back) Back();
        else if (k == Keys.Enter)
        {
            Button b = buttons.Find(delegate(Button x) { return x.Primary; });
            if (b != null) b.Run();
        }
    }
    public void Wheel(int delta) { if (HasSlider) Value += Math.Sign(delta) * 2; }
    public void Down(Point p)
    {
        foreach (Button b in buttons) if (b.R.Contains(p)) { b.Run(); return; }
        Rectangle hit = track; hit.Inflate(H / 50, H / 40);
        if (HasSlider && hit.Contains(p)) { dragging = true; Move(p); }
    }
    public void Up() { dragging = false; }
    public void Move(Point p)
    {
        foreach (Button b in buttons) if (b.R.Contains(p) != b.R.Contains(mouse)) Dirty = true;
        mouse = p;
        if (dragging)
            Value = CodeMin(Current) + (int)Math.Round((p.X - track.X) / (double)track.Width * (CodeMax(Current) - CodeMin(Current)));
    }

    static string Nits(double v) { return v.ToString(v < 10 ? "0.####" : "0", CultureInfo.GetCultureInfo("de-DE")) + " nits"; }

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
            if (HasSlider) DrawCalibration(g, u, mid, txt);
            else DrawText(g, u, big, mid, txt);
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
            title = "1/4  Schwarzwert";
            hint = "Raum abdunkeln. Regler nach rechts ziehen, bis das Schachbrett gerade sichtbar wird, dann einen Schritt zurück.";
        }
        else if (Current == Page.Peak)
        {
            title = "2/4  Spitzenhelligkeit (kleine Fläche)";
            hint = "Regler nach rechts ziehen, bis das Schachbrett gerade im hellen Rechteck verschwindet.";
        }
        else if (Current == Page.Full)
        {
            title = "3/4  Helligkeit im Vollbild";
            hint = "Wieder nach rechts ziehen, bis das Muster gerade verschwindet. Das Bild ist sehr hell – nicht unnötig lange stehen lassen.";
        }
        else
        {
            title = "4/4  Farbsättigung (optional)";
            hint = "Je Reihe: oben das Original, unten deine Einstellung. Wirkt auf das ganze Bild in HDR. 100 % = unverändert.";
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
        using (var b = new SolidBrush(Color.FromArgb(76, 160, 255)))
        {
            g.FillRectangle(b, track.X, track.Y, track.Width * t, track.Height);
            float r = 13 * u;
            g.FillEllipse(b, track.X + track.Width * t - r, track.Y + track.Height / 2f - r, 2 * r, 2 * r);
        }
        int by = panel.Bottom - (int)(64 * u);
        AddButton(g, u, txt, "Zurück", x, by, 150, false, Back);
        AddButton(g, u, txt, "Weiter", x + iw - (int)(150 * u), by, 150, true, Next);
        using (var c = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString("← → fein   ·   Umschalt grob   ·   Esc beendet", txt, Brushes.Gray,
                new RectangleF(x, by, iw, 42 * u), c);
    }

    void DrawText(Graphics g, float u, Font big, Font mid, Font txt)
    {
        int x = (int)(W / 2 - 500 * u), y = (int)(190 * u), w = (int)(1000 * u);
        string title, body;
        string reported = "Spitze " + Nits(Display.Max) + "   ·   Vollbild " + Nits(Display.FullFrame) + "   ·   Schwarz " + Nits(Display.Min);
        if (Current == Page.Intro)
        {
            title = "Windows 10 HDR Calibration Tool";
            body = "Bildschirm: " + Display.Name + "\n" +
                   "Windows meldet Spielen zurzeit:\n" + reported + "\n\n" +
                   "Vier kurze Schritte ermitteln, was der Bildschirm wirklich darstellt. Das Ergebnis wird als HDR-Farbprofil gespeichert.\n\n" +
                   "Vorher:\n" +
                   "•  Gleichen Bildmodus wie beim Spielen einstellen.\n" +
                   "•  Dynamisches Tone-Mapping am TV/Monitor ausschalten; falls vorhanden, HGiG wählen.\n" +
                   "•  RTX HDR, Auto-HDR-Filter und Nachtmodus ausschalten.";
        }
        else if (Current == Page.Summary)
        {
            title = "Zusammenfassung";
            body = "Gemessen:\n" +
                   "Spitze " + Nits(Peak) + "   ·   Vollbild " + Nits(Full) + "   ·   Schwarz " + Nits(Black) + "   ·   Sättigung " + SatPercent + " %\n\n" +
                   "Bisher von Windows gemeldet:\n" + reported + "\n\n" +
                   "„Speichern“ installiert ein Farbprofil und aktiviert es für diesen Bildschirm. " +
                   "Über dieses Programm lässt es sich jederzeit wieder entfernen.";
        }
        else
        {
            title = ResultOk ? "Fertig" : "Hinweis";
            body = Result;
        }
        g.DrawString(title, big, Brushes.White, x, y);
        g.DrawString(body, txt, Brushes.Gainsboro, new RectangleF(x + 4 * u, y + 80 * u, w, 480 * u));
        int by = (int)(820 * u), step = (int)(16 * u);
        if (Current == Page.Intro)
        {
            int bx = x + AddButton(g, u, txt, "Starten", x, by, 170, true, Next) + step;
            if (HasOwnProfile) bx += AddButton(g, u, txt, "Kalibrierung entfernen", bx, by, 270, false, RemoveProfile) + step;
            if (MoreDisplays) bx += AddButton(g, u, txt, "Anderer Bildschirm", bx, by, 240, false, SwitchDisplay) + step;
            AddButton(g, u, txt, "Beenden", bx, by, 150, false, Close);
        }
        else if (Current == Page.Summary)
        {
            int bx = x + AddButton(g, u, txt, "Speichern", x, by, 170, true, Save) + step;
            bx += AddButton(g, u, txt, "Zurück", bx, by, 150, false, Back) + step;
            AddButton(g, u, txt, "Verwerfen", bx, by, 160, false, Close);
        }
        else AddButton(g, u, txt, "Schließen", x, by, 170, true, Close);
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
        wiz.HasOwnProfile = ProfileStore.IsOurs(ProfileStore.Active(d));
        wiz.OldSat = ProfileStore.ActiveSaturation(d);
        wiz.SatPercent = Math.Max(80, Math.Min(150, (int)Math.Round(wiz.OldSat * 100)));
        wiz.Close = Close;
        wiz.SwitchDisplay = delegate { Guard(delegate { Open((index + 1) % displays.Count); }); };
        wiz.Save = delegate { Guard(Save); };
        wiz.RemoveProfile = delegate { Guard(RemoveProfile); };
    }

    void Save()
    {
        DisplayInfo d = wiz.Display;
        double max = wiz.Peak, full = wiz.Full;
        ProfileStore.Apply(d, wiz.Black, max, full, wiz.Sat);
        DisplayInfo now = ProfileStore.WaitFor(d.Device, max, full);
        wiz.ResultOk = ProfileStore.Matches(now, max, full);
        string seen = now == null ? "nichts" : now.Max.ToString("0") + " nits Spitze, " + now.FullFrame.ToString("0") + " nits Vollbild";
        wiz.Result = wiz.ResultOk
            ? "Das Profil ist aktiv. Windows meldet jetzt " + seen + ".\n\nLaufende Spiele neu starten, damit sie die Werte übernehmen. " +
              "Spiele mit eigenen HDR-Reglern am besten auf dieselben Werte stellen."
            : "Das Profil wurde installiert, aber Windows meldet noch " + seen + ".\n\nHDR in den Anzeigeeinstellungen einmal aus- und " +
              "einschalten oder neu anmelden. Der Startbildschirm dieses Programms zeigt, was Windows meldet.";
        wiz.Go(Wizard.Page.Done);
    }

    void RemoveProfile()
    {
        ProfileStore.Reset(wiz.Display);
        wiz.ResultOk = true;
        wiz.Result = "Die Kalibrierung wurde entfernt. Es gelten wieder die Werte, die der Bildschirm selbst meldet.";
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
            renderer.Render(wiz.Mode, wiz.Level, wiz.Sat, wiz.OldSat, wiz.UiNits);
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

// ---------------------------------------------------------------- Start und Tests

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4)); // Per-Monitor V2
        if (args.Length == 2 && args[0] == "--bilder") { Images(args[1]); return 0; }
        if (args.Length == 2 && args[0] == "--selbsttest") return SelfTest(args[1]);
        Application.EnableVisualStyles();
        try
        {
            if (!ProfileStore.Supported())
                throw new Exception("Diese Windows-Version unterstützt keine HDR-Farbprofile. Nötig ist Windows 10 Version 2004 oder neuer.");
            List<DisplayInfo> hdr = DisplayInfo.List().FindAll(delegate(DisplayInfo d) { return d.Hdr; });
            if (hdr.Count == 0)
            {
                if (MessageBox.Show("Auf keinem Bildschirm ist HDR eingeschaltet.\n\nAnzeigeeinstellungen öffnen?", "Windows 10 HDR Calibration Tool",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start("ms-settings:display");
                return 1;
            }
            Application.Run(new MainForm(hdr));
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
            wiz.BlackCode = 60; wiz.PeakCode = 767; wiz.FullCode = 693; wiz.SatPercent = 130;
            wiz.Result = "Beispieltext"; wiz.ResultOk = true;
            foreach (Wizard.Page p in Enum.GetValues(typeof(Wizard.Page)))
            {
                wiz.Go(p);
                using (Graphics g = Graphics.FromImage(bmp)) wiz.Draw(g);
                r.UploadUi(bmp);
                r.Render(wiz.Mode, wiz.Level, wiz.Sat, 1, wiz.UiNits);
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
                double refw = p == Wizard.Page.Peak || p == Wizard.Page.Full ? 10000 : p == Wizard.Page.Black ? 30 : 200;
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
        }
        byte[] icc = IccProfile.Build("Test", d.Prim, 0.01, 1000, 600, 1.3, d.Values());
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

    // Installiert kurz ein Testprofil, prueft, ob Windows die Werte uebernimmt, und macht alles rueckgaengig.
    static int SelfTest(string file)
    {
        var log = new StringBuilder();
        int code = 1;
        try
        {
            DisplayInfo d = DisplayInfo.List().Find(delegate(DisplayInfo x) { return x.Hdr; });
            if (d == null) throw new Exception("Kein HDR-Bildschirm aktiv.");
            if (ProfileStore.Active(d) != null) throw new Exception("Es ist bereits ein HDR-Profil aktiv; Test abgebrochen, um es nicht zu verändern.");
            bool scope = ProfileStore.UsesUserScope(d);
            log.AppendLine("vorher:  " + Show(d) + " userScope=" + scope);
            string name = null;
            try
            {
                if (ProfileStore.Matches(d, 1234, 567)) throw new Exception("Windows meldet bereits die Testwerte; so ist kein Test möglich.");
                name = ProfileStore.Apply(d, 0.05, 1234, 567, 1);
                DisplayInfo now = ProfileStore.WaitFor(d.Device, 1234, 567);
                bool ok = ProfileStore.Matches(now, 1234, 567);
                log.AppendLine("Profil:  " + Show(now) + " aktiv=" + ProfileStore.Active(d));
                log.AppendLine(ok ? "OK: Windows übernimmt die Werte." : "FEHLER: Windows übernimmt die Werte nicht.");
                code = ok ? 0 : 2;
            }
            finally
            {
                if (name != null) ProfileStore.Reset(d);
                if (!scope && ProfileStore.UsesUserScope(d)) ProfileStore.SetUserScope(d, false);
            }
            DisplayInfo after = DisplayInfo.Find(d.Device);
            float[] a = d.Values(), b = after.Values();
            bool reset = true;
            for (int i = 0; i < 11; i++) reset &= Math.Abs(a[i] - b[i]) < 0.002;
            if (!reset) code = 3;
            log.AppendLine(reset ? "OK: Ausgangswerte wiederhergestellt." : "FEHLER: Ausgangswerte nicht wiederhergestellt.");
            log.AppendLine("nachher: " + Show(after) + " aktiv=" + ProfileStore.Active(d) + " userScope=" + ProfileStore.UsesUserScope(d));
        }
        catch (Exception ex) { log.AppendLine("FEHLER: " + ex.Message); code = 1; }
        File.WriteAllText(file, log.ToString(), Encoding.UTF8);
        return code;
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using Microsoft.Win32;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using DSAudioNative;

// =====================================================================
//  CoreAudio (WASAPI) 端点音量读写
// =====================================================================
namespace DSAudioNative
{
    public enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    public enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY
    {
        public Guid fmtid;
        public int pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr p1;
        public IntPtr p2;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    // Windows 没有公开「修改默认播放设备」的 API，只有音频策略服务的这个内部接口能用。
    // 它在 Win7 → Win11（含 26H1 实测）都还生效；万一将来某天失效，程序会明确报错并退化为
    // 「托盘手动切换 + 系统设置」，不会静默把事情做坏。
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bDefault, out IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bDefault, out long pmftDefaultPeriod, out long pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref long pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ERole role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bVisible);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float level, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute(bool mute, ref Guid ctx);
        [PreserveSig] int GetMute(out bool mute);
        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);
        [PreserveSig] int VolumeStepUp(ref Guid ctx);
        [PreserveSig] int VolumeStepDown(ref Guid ctx);
        [PreserveSig] int QueryHardwareSupport(out uint mask);
        [PreserveSig] int GetVolumeRange(out float min, out float max, out float inc);
    }

    public class Endpoint
    {
        public string Id;
        public string Name;
        public float Volume;
        public bool Mute;
    }

    public static class AudioCore
    {
        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pv);

        public static IMMDeviceEnumerator NewEnumerator()
        {
            return (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
        }

        public static string FriendlyName(IMMDevice dev)
        {
            try
            {
                IPropertyStore store;
                if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return "";
                PROPERTYKEY key = new PROPERTYKEY();
                key.fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
                key.pid = 14;
                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) != 0) return "";
                string s = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p1) : "";
                try { PropVariantClear(ref pv); } catch { }
                return s == null ? "" : s;
            }
            catch { return ""; }
        }

        public static IAudioEndpointVolume VolumeOf(IMMDevice dev)
        {
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object o;
            int hr = dev.Activate(ref iid, 0x17, IntPtr.Zero, out o);
            if (hr != 0) throw new COMException("Activate 0x" + hr.ToString("X8"), hr);
            return (IAudioEndpointVolume)o;
        }

        public static List<Endpoint> ListRender(IMMDeviceEnumerator en, int stateMask)
        {
            List<Endpoint> list = new List<Endpoint>();
            IMMDeviceCollection coll;
            int hr = en.EnumAudioEndpoints(EDataFlow.eRender, stateMask, out coll);
            if (hr != 0) throw new COMException("EnumAudioEndpoints 0x" + hr.ToString("X8"), hr);
            uint count; coll.GetCount(out count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice dev; coll.Item(i, out dev);
                if (dev == null) continue;
                Endpoint ep = new Endpoint();
                ep.Name = FriendlyName(dev);
                dev.GetId(out ep.Id);
                try
                {
                    IAudioEndpointVolume vol = VolumeOf(dev);
                    float v; bool m;
                    vol.GetMasterVolumeLevelScalar(out v);
                    vol.GetMute(out m);
                    ep.Volume = v; ep.Mute = m;
                }
                catch { ep.Volume = -1f; ep.Mute = false; }
                list.Add(ep);
            }
            return list;
        }

        // 读一个 UINT 型端点属性（用于 FormFactor 等）
        public static int GetUIntProp(IMMDeviceEnumerator en, string id, Guid fmtid, int pid, int def)
        {
            try
            {
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0 || dev == null) return def;
                IPropertyStore store;
                if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return def;
                PROPERTYKEY key = new PROPERTYKEY();
                key.fmtid = fmtid;
                key.pid = pid;
                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) != 0) return def;
                int v = def;
                if (pv.vt == 19) v = (int)(long)pv.p1;   // VT_UI4
                try { PropVariantClear(ref pv); } catch { }
                return v;
            }
            catch { return def; }
        }

        // PKEY_AudioEndpoint_FormFactor：1=扬声器 3=耳机 5=耳麦 9=HDMI/DP
        public static int GetFormFactor(IMMDeviceEnumerator en, string id)
        {
            return GetUIntProp(en, id, new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0, 0);
        }

        // 只取端点数量，不读属性(name)，比完整枚举便宜一个量级
        public static int CountRender(IMMDeviceEnumerator en, int stateMask)
        {
            try
            {
                IMMDeviceCollection coll;
                if (en.EnumAudioEndpoints(EDataFlow.eRender, stateMask, out coll) != 0 || coll == null) return -1;
                uint n; coll.GetCount(out n);
                return (int)n;
            }
            catch { return -1; }
        }

        public static string GetDefaultId(IMMDeviceEnumerator en, ERole role)        {
            IMMDevice dev;
            if (en.GetDefaultAudioEndpoint(EDataFlow.eRender, role, out dev) != 0 || dev == null) return null;
            string id; dev.GetId(out id);
            return id;
        }

        // 切换默认播放设备：同时设 console 与 multimedia 两个角色（等价于系统设置里的操作）。
        // 刻意不动「通信设备」角色 —— 那是语音软件单独用的，改了会牵连 Discord/游戏语音。
        public static bool SetDefaultDevice(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            object o = null;
            try
            {
                o = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")));
                IPolicyConfig pc = (IPolicyConfig)o;
                int a = pc.SetDefaultEndpoint(id, ERole.eConsole);
                int b = pc.SetDefaultEndpoint(id, ERole.eMultimedia);
                return a == 0 || b == 0;
            }
            catch { return false; }
            finally { try { if (o != null) Marshal.ReleaseComObject(o); } catch { } }
        }

        // 端点是否还活着（存在且处于活动状态）
        public static bool IsActive(IMMDeviceEnumerator en, string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return false;
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0 || dev == null) return false;
                int st;
                return dev.GetState(out st) == 0 && (st & 0x1) != 0;
            }
            catch { return false; }
        }

        // 单个设备的显示名（比 ListRender 便宜得多，只读一个属性）
        public static string NameOf(IMMDeviceEnumerator en, string id)
        {
            try
            {
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0 || dev == null) return "";
                return FriendlyName(dev);
            }
            catch { return ""; }
        }

        public static float GetVolume(IMMDeviceEnumerator en, string id)
        {
            try
            {
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0 || dev == null) return -1f;
                IAudioEndpointVolume vol = VolumeOf(dev);
                float v; vol.GetMasterVolumeLevelScalar(out v);
                return v;
            }
            catch { return -1f; }
        }

        public static bool GetMute(IMMDeviceEnumerator en, string id)
        {
            try
            {
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0 || dev == null) return false;
                IAudioEndpointVolume vol = VolumeOf(dev);
                bool m; vol.GetMute(out m);
                return m;
            }
            catch { return false; }
        }

        // 手动模式用：直接把某个端点设成指定音量（不经过引擎的缓存和映射）
        public static bool SetVolume(IMMDeviceEnumerator en, string id, float v)
        {
            try
            {
                IMMDevice dev;
                if (en.GetDevice(id, out dev) != 0 || dev == null) return false;
                IAudioEndpointVolume vol = VolumeOf(dev);
                Guid ctx = Guid.Empty;
                float s = v < 0f ? 0f : (v > 1f ? 1f : v);
                return vol.SetMasterVolumeLevelScalar(s, ref ctx) == 0;
            }
            catch { return false; }
        }

        // 按名称正则找手柄端点，优先「扬声器/Speakers」形式的渲染端点
        public static Endpoint Resolve(IMMDeviceEnumerator en, string pattern, int stateMask)
        {
            List<Endpoint> all = ListRender(en, stateMask);
            System.Text.RegularExpressions.Regex re;
            try { re = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase); }
            catch { return null; }
            List<Endpoint> cands = new List<Endpoint>();
            foreach (Endpoint e in all)
            {
                if (e.Volume < 0) continue;
                if (e.Name != null && re.IsMatch(e.Name)) cands.Add(e);
            }
            if (cands.Count == 0) return null;
            foreach (Endpoint e in cands)
            {
                if (e.Name != null && System.Text.RegularExpressions.Regex.IsMatch(e.Name, "扬声器|Speakers",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return e;
            }
            return cands[0];
        }
    }
}

// =====================================================================
//  应用主体
// =====================================================================
namespace DualSync
{
    // ---------------- 音量映射曲线 ----------------
    // 曲线以 "x,y;x,y;..." 的归一化点串存储（x=系统音量，y=手柄输出，均为 0..1）。
    // 段间用保形单调三次插值（PCHIP）：既平滑，又不会像普通三次样条那样冲出
    // 控制点范围产生过冲，保证"画成什么样就是什么样"。
    public static class CurveMap
    {
        public const string Linear = "0,0;0.5,0.5;1,1";
        public const int MaxPoints = 16;

        private static string _cachedSpec;
        private static double[][] _cachedPts;
        private static double[] _cachedSlopes;

        public static double Clamp01(double v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        // 解析 + 规范化：裁剪到 0..1、按 x 排序、合并过近的点、至少保留 2 个
        public static double[][] Parse(string spec)
        {
            List<double[]> list = new List<double[]>();
            if (!string.IsNullOrEmpty(spec))
            {
                string[] segs = spec.Split(';');
                foreach (string seg in segs)
                {
                    string[] xy = seg.Split(',');
                    if (xy.Length != 2) continue;
                    double x, y;
                    if (!double.TryParse(xy[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x)) continue;
                    if (!double.TryParse(xy[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y)) continue;
                    list.Add(new double[] { Clamp01(x), Clamp01(y) });
                }
            }
            list.Sort(delegate(double[] a, double[] b) { return a[0].CompareTo(b[0]); });
            List<double[]> clean = new List<double[]>();
            foreach (double[] p in list)
            {
                if (clean.Count > 0 && Math.Abs(clean[clean.Count - 1][0] - p[0]) < 0.004) clean[clean.Count - 1] = p;
                else clean.Add(p);
            }
            if (clean.Count < 2)
            {
                clean.Clear();
                clean.Add(new double[] { 0, 0 });
                clean.Add(new double[] { 1, 1 });
            }
            return clean.ToArray();
        }

        public static string Serialize(double[][] pts)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < pts.Length; i++)
            {
                if (i > 0) sb.Append(';');
                sb.Append(Clamp01(pts[i][0]).ToString("0.###", CultureInfo.InvariantCulture))
                  .Append(',')
                  .Append(Clamp01(pts[i][1]).ToString("0.###", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static string Normalize(string spec) { return Serialize(Parse(spec)); }

        // 每段斜率 + PCHIP 切线（Fritsch–Carlson 加权调和平均，保证不过冲）
        private static double[] Slopes(double[][] p)
        {
            int n = p.Length;
            double[] h = new double[n - 1];
            double[] d = new double[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                h[i] = p[i + 1][0] - p[i][0];
                d[i] = h[i] > 1e-9 ? (p[i + 1][1] - p[i][1]) / h[i] : 0;
            }
            double[] m = new double[n];
            if (n == 2) { m[0] = d[0]; m[1] = d[0]; return m; }
            m[0] = d[0];
            m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++)
            {
                if (d[i - 1] * d[i] <= 0) m[i] = 0;
                else
                {
                    double w1 = 2 * h[i] + h[i - 1];
                    double w2 = h[i] + 2 * h[i - 1];
                    m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i]);
                }
            }
            return m;
        }

        public static double Evaluate(string spec, double x)
        {
            x = Clamp01(x);
            double[][] p = _cachedPts;
            double[] m = _cachedSlopes;
            if (spec != _cachedSpec || p == null)
            {
                p = Parse(spec);
                m = Slopes(p);
                _cachedPts = p;      // 先存点再存串，避免读到半成品
                _cachedSlopes = m;
                _cachedSpec = spec;
            }
            int n = p.Length;
            if (n < 2) return x;
            if (x <= p[0][0]) return p[0][1];
            if (x >= p[n - 1][0]) return p[n - 1][1];

            int k = 0;
            while (k < n - 2 && x > p[k + 1][0]) k++;
            double hh = p[k + 1][0] - p[k][0];
            if (hh <= 1e-9) return p[k][1];

            double t = (x - p[k][0]) / hh;
            double t2 = t * t, t3 = t2 * t;
            double y = (2 * t3 - 3 * t2 + 1) * p[k][1]
                     + (t3 - 2 * t2 + t) * hh * m[k]
                     + (-2 * t3 + 3 * t2) * p[k + 1][1]
                     + (t3 - t2) * hh * m[k + 1];
            return Clamp01(y);
        }

        // 线性映射（曲线关闭时使用）
        public static double Apply(Config cfg, double sv)
        {
            double mapped = cfg.CurveOn ? Evaluate(cfg.Curve, sv) : sv;
            return Clamp01(mapped * cfg.Scale);
        }
    }

    // ---------------- 配置 ----------------
    public class Config
    {
        public double Scale = 1.0;
        // 自定义映射曲线：CurveOn=false 时按 1:1 线性
        public bool CurveOn = false;
        public string Curve = CurveMap.Linear;
        public int IntervalMs = 150;
        public string Match = "DualSense|Wireless Controller";
        public bool Enforce = true;
        public bool MuteSync = true;
        public bool Autostart = false;
        // 耳机模式：0=自动(按端点形态判断) 1=强制静音手柄 2=关闭
        public int HeadphoneMode = 2;
        public int Port = 8791;
        // 开发者选项
        public bool LogToDisk = true;     // 关掉后日志只留在内存（界面仍可看），零磁盘写入
        public bool Verbose = false;      // 详细日志：每次配置变更、动作调用、非轮询请求

        // 把手柄本身设为默认播放设备时，记住你当时调到的音量；下次再设成默认设备就还原
        public bool RememberCtl = true;
        public double CtlMemo = -1;       // -1 = 还没有记忆值（界面不发送此项，由服务端维护）
        // 全局热键 Ctrl+Alt+P 切换暂停/恢复
        public bool Hotkey = true;

        // —— 默认设备守卫 ——
        // Windows 会记住「上次用的默认播放设备」。为了手柄耳机而把手柄设成默认设备之后，
        // 下次手柄一连上（哪怕没插耳机）系统又把它抢回默认，声音就跑到手柄喇叭上了。
        // 守卫只在这两个时刻各检查一次：手柄刚连上、手柄刚断开。平时绝不插手，
        // 免得和你「我要用手柄听」的手动选择打架。
        public bool GuardOn = true;
        public string GuardPref = "";       // 首选播放设备端点 ID（空 = 还没学到）
        public string GuardPrefName = "";   // 仅用于界面显示
        public bool GuardAuto = true;       // 首选设备自动跟随「上一次的非手柄默认设备」
        public bool ToggleKey = true;       // 全局热键：在手柄 ↔ 原设备之间切换默认播放设备
        public string Lang = "";            // 界面语言："" = 跟随系统，"zh" / "en"

        public static Config Default()
        {
            return new Config();
        }

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"scale\":").Append(Scale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(",\"curveOn\":").Append(CurveOn ? "true" : "false");
            sb.Append(",\"curve\":").Append(Json.Str(Curve));
            sb.Append(",\"intervalMs\":").Append(IntervalMs);
            sb.Append(",\"match\":").Append(Json.Str(Match));
            sb.Append(",\"enforce\":").Append(Enforce ? "true" : "false");
            sb.Append(",\"muteSync\":").Append(MuteSync ? "true" : "false");
            sb.Append(",\"autostart\":").Append(Autostart ? "true" : "false");
            sb.Append(",\"headphoneMode\":").Append(HeadphoneMode);
            sb.Append(",\"logToDisk\":").Append(LogToDisk ? "true" : "false");
            sb.Append(",\"verbose\":").Append(Verbose ? "true" : "false");
            sb.Append(",\"rememberCtl\":").Append(RememberCtl ? "true" : "false");
            sb.Append(",\"ctlMemo\":").Append(CtlMemo.ToString("0.####", CultureInfo.InvariantCulture));
            sb.Append(",\"hotkey\":").Append(Hotkey ? "true" : "false");
            sb.Append(",\"guardOn\":").Append(GuardOn ? "true" : "false");
            sb.Append(",\"guardAuto\":").Append(GuardAuto ? "true" : "false");
            sb.Append(",\"guardPref\":").Append(Json.Str(GuardPref));
            sb.Append(",\"guardPrefName\":").Append(Json.Str(GuardPrefName));
            sb.Append(",\"toggleKey\":").Append(ToggleKey ? "true" : "false");
            sb.Append(",\"port\":").Append(Port);
            sb.Append(",\"lang\":").Append(Json.Str(Lang));
            sb.Append("}");
            return sb.ToString();
        }

        public static Config FromJson(string text)
        {
            Config c = Default();
            Dictionary<string, string> d = Json.ParseObject(text);
            string v;
            if (d.TryGetValue("scale", out v)) { double x; if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) c.Scale = Clamp(x, 0.1, 4.0); }
            if (d.TryGetValue("curveOn", out v)) c.CurveOn = (v == "true");
            if (d.TryGetValue("curve", out v) && v.Length > 0) c.Curve = CurveMap.Normalize(v);
            if (d.TryGetValue("intervalMs", out v)) { int x; if (int.TryParse(v, out x)) c.IntervalMs = Clamp(x, 50, 2000); }
            if (d.TryGetValue("match", out v) && v.Length > 0) c.Match = v;
            if (d.TryGetValue("enforce", out v)) c.Enforce = (v == "true");
            if (d.TryGetValue("muteSync", out v)) c.MuteSync = (v == "true");
            if (d.TryGetValue("autostart", out v)) c.Autostart = (v == "true");
            if (d.TryGetValue("headphoneMode", out v)) { int x; if (int.TryParse(v, out x)) c.HeadphoneMode = (x < 0 ? 0 : (x > 2 ? 2 : x)); }
            // 兼容旧配置里的布尔项
            else if (d.TryGetValue("muteOnHeadphones", out v)) c.HeadphoneMode = (v == "true") ? 0 : 2;
            if (d.TryGetValue("lang", out v)) c.Lang = (v == "en" || v == "zh") ? v : "";
            if (d.TryGetValue("logToDisk", out v)) c.LogToDisk = (v == "true");
            if (d.TryGetValue("verbose", out v)) c.Verbose = (v == "true");
            if (d.TryGetValue("rememberCtl", out v)) c.RememberCtl = (v == "true");
            if (d.TryGetValue("hotkey", out v)) c.Hotkey = (v == "true");
            if (d.TryGetValue("guardOn", out v)) c.GuardOn = (v == "true");
            if (d.TryGetValue("guardAuto", out v)) c.GuardAuto = (v == "true");
            if (d.TryGetValue("guardPref", out v)) c.GuardPref = v ?? "";
            if (d.TryGetValue("guardPrefName", out v)) c.GuardPrefName = v ?? "";
            if (d.TryGetValue("toggleKey", out v)) c.ToggleKey = (v == "true");
            if (d.TryGetValue("ctlMemo", out v)) { double x; if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) c.CtlMemo = (x < 0 ? -1 : Clamp(x, 0, 1)); }
            if (d.TryGetValue("port", out v)) { int x; if (int.TryParse(v, out x)) c.Port = Clamp(x, 1024, 65535); }
            return c;
        }

        private static double Clamp(double x, double lo, double hi) { return x < lo ? lo : (x > hi ? hi : x); }
        private static int Clamp(int x, int lo, int hi) { return x < lo ? lo : (x > hi ? hi : x); }
    }

    // ---------------- 极简 JSON 工具 ----------------
    public static class Json
    {
        public static string Str(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append("\"");
            return sb.ToString();
        }

        // 只解析扁平对象 {"k":"v","k2":123}
        public static Dictionary<string, string> ParseObject(string s)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            if (s == null) return d;
            int i = 0;
            while (i < s.Length)
            {
                int k1 = s.IndexOf('"', i);
                if (k1 < 0) break;
                int k2 = s.IndexOf('"', k1 + 1);
                if (k2 < 0) break;
                string key = s.Substring(k1 + 1, k2 - k1 - 1);
                int colon = s.IndexOf(':', k2);
                if (colon < 0) break;
                int j = colon + 1;
                while (j < s.Length && char.IsWhiteSpace(s[j])) j++;
                string val;
                if (j < s.Length && s[j] == '"')
                {
                    StringBuilder sb = new StringBuilder();
                    int k = j + 1;
                    while (k < s.Length && s[k] != '"')
                    {
                        if (s[k] == '\\' && k + 1 < s.Length)
                        {
                            char nx = s[k + 1];
                            if (nx == 'n') sb.Append('\n');
                            else if (nx == 'r') sb.Append('\r');
                            else if (nx == 't') sb.Append('\t');
                            else if (nx == 'u' && k + 5 < s.Length)
                            {
                                int code;
                                if (int.TryParse(s.Substring(k + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                    k += 6;
                                    continue;
                                }
                            }
                            else sb.Append(nx);
                            k += 2;
                            continue;
                        }
                        sb.Append(s[k]);
                        k++;
                    }
                    val = sb.ToString();
                    i = k + 1;
                }
                else
                {
                    int e = j;
                    while (e < s.Length && s[e] != ',' && s[e] != '}') e++;
                    val = s.Substring(j, e - j).Trim();
                    i = e;
                }
                d[key] = val;
            }
            return d;
        }
    }

    // ---------------- 日志 ----------------
    public static class Log
    {
        // 单文件上限 256 KB，保留上一代 app.1.log → 磁盘占用硬上限 512 KB
        public const long MaxFileBytes = 256 * 1024;
        private const int RingSize = 240;        // 内存里保留的条数，界面用

        private static readonly object _lock = new object();
        private static readonly Queue<string> _recent = new Queue<string>();
        private static readonly StringBuilder _pending = new StringBuilder();
        private static DateTime _lastFlush = DateTime.MinValue;

        private static string _path, _pathOld;
        private static FileStream _fs;
        private static long _fileBytes;
        private static int _fileLines;

        /// <summary>是否写入磁盘。关掉后只保留内存环形缓冲，界面照常能看到日志。</summary>
        public static bool ToDisk = true;
        /// <summary>详细日志：记录每次配置变更、动作调用和非轮询的 HTTP 请求。</summary>
        public static bool Verbose = false;

        public static void Init(string path)
        {
            _path = path;
            _pathOld = Path.Combine(Path.GetDirectoryName(path), "app.1.log");
            // 先只读一次现有文件的大小/行数（诊断要显示），不打开写入句柄：
            // 句柄改为首次真正落盘时惰性打开，这样关掉磁盘日志时连文件都不会创建
            lock (_lock)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        _fileBytes = new FileInfo(path).Length;
                        _fileLines = CountLines(path);
                    }
                }
                catch { }
            }
        }

        /// <summary>写一条日志：zh 是中文模板，args 是参数；按当前界面语言渲染后再进内存/磁盘。</summary>
        public static void Write(string zh, params object[] args) { WriteLine(L.F(zh, args)); }

        /// <summary>写一条已经渲染好的文本（引擎状态 / API note），不再二次翻译。</summary>
        public static void WriteRaw(string msg) { WriteLine(msg); }

        private static void WriteLine(string msg)
        {
            // 一次取时间戳，避免跨秒/跨日两次取到不一致
            DateTime now = DateTime.Now;
            string line = now.ToString("HH:mm:ss") + "  " + msg;
            bool flushNow = false;
            lock (_lock)
            {
                _recent.Enqueue(line);
                while (_recent.Count > RingSize) _recent.Dequeue();

                if (ToDisk)
                {
                    // 磁盘写入按 500ms 合并：拖音量条时一秒能产生十几条，
                    // 每条都开关一次文件太浪费（实测占到交互期 CPU 的一半以上）
                    _pending.Append(now.ToString("yyyy-MM-dd ")).Append(line).Append(Environment.NewLine);
                    flushNow = (now - _lastFlush).TotalMilliseconds >= 500 || _pending.Length > 8192;
                    if (flushNow) _lastFlush = now;
                }
            }
            if (flushNow) Flush();
        }

        /// <summary>详细日志专用入口，Verbose 关闭时直接丢弃（模板连参数都不渲染）。</summary>
        public static void V(string zh, params object[] args) { if (Verbose) Write(zh, args); }

        // 把攒下的行一次性落盘。文件句柄全程复用，不再每次开关文件。
        public static void Flush()
        {
            lock (_lock)
            {
                if (_pending.Length == 0) return;
                string text = _pending.ToString();
                _pending.Length = 0;
                if (!ToDisk || _path == null) return;

                byte[] bytes = Encoding.UTF8.GetBytes(text);
                try
                {
                    if (_fs == null) OpenWriter();
                    if (_fs == null) return;
                    if (_fileBytes + bytes.Length > MaxFileBytes)
                    {
                        Rotate();
                        if (_fs == null) return;
                    }
                    _fs.Write(bytes, 0, bytes.Length);
                    _fs.Flush();
                    _fileBytes += bytes.Length;
                    for (int i = 0; i < bytes.Length; i++) if (bytes[i] == (byte)'\n') _fileLines++;
                }
                catch
                {
                    // 盘满 / 文件被占用：放弃这一批，别把同步主循环拖下水
                    Release();
                }
            }
        }

        // 满了就换一代：app.log → app.1.log（旧的一代丢掉），而不是把整个文件删掉
        private static void Rotate()
        {
            Release();
            try
            {
                if (File.Exists(_pathOld)) File.Delete(_pathOld);
                if (File.Exists(_path)) File.Move(_path, _pathOld);
            }
            catch { }
            _fileBytes = 0; _fileLines = 0;
            OpenWriter();
        }

        private static void OpenWriter()
        {
            try
            {
                string dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                // FileShare.Delete：清理进程能在本进程还开着文件时删掉数据目录
                _fs = new FileStream(_path, FileMode.Append, FileAccess.Write,
                                     FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None);
                _fileBytes = _fs.Length;
                _fileLines = CountLines(_path);
            }
            catch { _fs = null; }
        }

        private static void Release()
        {
            try { if (_fs != null) { _fs.Flush(); _fs.Dispose(); } } catch { }
            _fs = null;
        }

        private static int CountLines(string path)
        {
            try
            {
                if (!File.Exists(path)) return 0;
                int n = 0;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] buf = new byte[16 * 1024];
                    int got;
                    while ((got = fs.Read(buf, 0, buf.Length)) > 0)
                        for (int i = 0; i < got; i++) if (buf[i] == (byte)'\n') n++;
                }
                return n;
            }
            catch { return 0; }
        }

        // 切换「写入磁盘」：关掉时把攒着的写完并释放句柄，文件才允许被删除
        public static void SetDisk(bool on)
        {
            if (on)
            {
                ToDisk = true;
                lock (_lock) { if (_fs == null) OpenWriter(); }
            }
            else
            {
                lock (_lock)
                {
                    string text = _pending.ToString();
                    _pending.Length = 0;
                    if (text.Length > 0 && _fs != null)
                    {
                        try { byte[] b = Encoding.UTF8.GetBytes(text); _fs.Write(b, 0, b.Length); _fs.Flush(); _fileBytes += b.Length; } catch { }
                    }
                    ToDisk = false;
                    Release();
                }
            }
        }

        /// <summary>退出前调用：写完剩余的并释放句柄（清理进程要删目录）。</summary>
        public static void Close()
        {
            lock (_lock) { Flush(); Release(); }
        }

        // 诊断用
        public static long FileBytes { get { lock (_lock) { return _fileBytes; } } }
        public static int FileLines { get { lock (_lock) { return _fileLines; } } }
        public static string FilePath { get { return _path; } }
        public static bool Exists { get { return _path != null && File.Exists(_path); } }

        public static string[] Recent()
        {
            lock (_lock) { return _recent.ToArray(); }
        }
    }

    // ---------------- 同步引擎 ----------------
    public class SyncEngine
    {
        public Config Cfg;
        public volatile bool Running;
        public volatile bool Paused;

        public string SrcId = "";
        public string SrcName = "";
        public float SrcVol = -1f;
        public bool SrcMute;
        public int SrcForm = -1;      // 源设备形态：1=扬声器 3=耳机 5=耳麦 9=HDMI
        public bool HpActive;         // 当前是否因耳机模式而在静音手柄
        public bool HotkeyOk;         // 全局热键是否注册成功（诊断/界面提示用）
        public string HotkeyKey = "";  // 实际生效的组合键名，如 "Ctrl+Alt+F10"
        public bool ToggleKeyOk;      // 切换默认设备的热键是否注册成功
        public string ToggleKeyKey = "";
        public string CtlId = "";
        public string CtlName = "";
        public float CtlVol = -1f;
        public string LastNote = "";
        public long Ticks;              // 已执行的主循环轮次（诊断用）
        public double TickUs;           // 单轮平均耗时 µs（指数滑动平均，诊断用）
        public long TickErrors;         // 累计异常轮次（诊断用）
        public bool CtlLocked { get { return CtlId != null && CtlId.Length > 0; } }

        // —— 默认设备守卫的状态（只读，给界面/托盘用）——
        public string PrefName = "";
        public bool PrefIsDefault;
        public string LastGuard = "";

        private Thread _thread;
        private IMMDeviceEnumerator _en;
        private readonly Dictionary<string, IAudioEndpointVolume> _cache = new Dictionary<string, IAudioEndpointVolume>();
        private string _targetId;
        private float _lastSrc = -1f;
        private bool _lastMute;
        private string _lastSrcId;
        private string _nameForId;          // 已解析过名称的源设备 ID，避免反复枚举端点
        private string _srcId;              // 缓存的默认播放设备 ID（每 4 轮确认一次）
        private bool _srcStale;             // 读数失败，下一轮立刻重问默认设备
        private int _lastRenderCount = -1;
        private int _probeCounter;
        private volatile bool _invalidate;
        private volatile bool _forceSync;   // 用独立标志，避免与主循环写 _lastSrc 抢跑
        private volatile bool _rebuildCache;                    // 外部请求重建端点对象（线程安全标志）
        private DateTime _lastCacheBuild = DateTime.MinValue;  // 上次重建时间，30 秒兜底用
        private DateTime _crossCheckNotBefore = DateTime.MinValue; // 交叉校验冷静期，防刷屏
        // —— 记忆手柄音量 ——
        private bool _selfApplied;          // 本次"手柄=默认设备"状态里是否已还原过记忆值
        private DateTime _memoQuiet;        // 此时间之前不记录记忆值（还原后回读有延迟）
        private DateTime _selfDefaultSince = DateTime.MinValue; // 进入"手柄=默认设备"状态的时刻
        private float _selfDefaultInitial = -1f;               // 进入该状态时的音量，用于分辨用户是否主动调过
        // —— 默认设备守卫 ——
        private DateTime _guardUntil = DateTime.MinValue;   // 手柄刚连上的判定窗口
        private DateTime _restoreAt = DateTime.MinValue;    // 断开后延迟切回首选设备
        private DateTime _lastGuardTry = DateTime.MinValue;
        private int _guardTries;
        private bool _guardFailLogged;
        private bool _bootProbeDone;        // 启动后第一次探测完成（第一次不算"刚连上"）
        /// <summary>记忆值变化时回调，由外层做防抖落盘。</summary>
        public Action MemoChanged;

        public void InvalidateTarget() { _invalidate = true; }
        // 只置标志，不碰 _cache：这个方法从 HTTP / 托盘线程调用，Dictionary 不是线程安全的，
        // 真正的清缓存由主循环在开头执行。
        public void ForceResync() { _forceSync = true; _invalidate = true; _srcStale = true; _selfApplied = false; _rebuildCache = true; }

        public void Start()
        {
            if (Running) return;
            Running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "DualSync";
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Stop() { Running = false; }

        private IAudioEndpointVolume VolObj(string id)
        {
            IAudioEndpointVolume v;
            if (id != null && _cache.TryGetValue(id, out v) && v != null) return v;
            IMMDevice dev;
            if (_en.GetDevice(id, out dev) != 0 || dev == null) return null;
            v = AudioCore.VolumeOf(dev);
            if (id != null) _cache[id] = v;
            return v;
        }

        private void DropVolObj(string id) { if (id != null) _cache.Remove(id); }

        // 端点对象在设备重枚举 / 默认设备切换后可能失效：这些 COM 方法声明为 [PreserveSig] int，
        // 失败时**不抛异常**，只返回非 0 的 HRESULT，而 out 参数保持 CLR 默认值 0 / false。
        // 旧实现忽略返回码，于是把 0 当成「系统音量 0%」同步到手柄，既不报错也不重建对象 ——
        // 界面会一直显示 0%，重启程序前无法自愈。现在检查返回码，失败就丢弃该对象、立刻重建再试一次。
        private float ReadVol(string id)
        {
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    IAudioEndpointVolume v = VolObj(id);
                    if (v == null) return -1f;
                    float x;
                    if (v.GetMasterVolumeLevelScalar(out x) != 0) { DropVolObj(id); continue; }
                    return x;
                }
                catch { DropVolObj(id); }
            }
            return -1f;
        }

        private bool WriteVol(string id, float scalar)
        {
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    IAudioEndpointVolume v = VolObj(id);
                    if (v == null) return false;
                    Guid ctx = Guid.Empty;
                    float s = scalar < 0f ? 0f : (scalar > 1f ? 1f : scalar);
                    if (v.SetMasterVolumeLevelScalar(s, ref ctx) == 0) return true;
                    DropVolObj(id);
                }
                catch { DropVolObj(id); }
            }
            return false;
        }

        private bool ReadMute(string id)
        {
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    IAudioEndpointVolume v = VolObj(id);
                    if (v == null) return false;
                    bool m;
                    if (v.GetMute(out m) == 0) return m;
                    DropVolObj(id);
                }
                catch { DropVolObj(id); }
            }
            return false;
        }

        private void Loop()
        {
            int tick = 0, fail = 0;
            try
            {
                while (Running)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    try
                    {
                        if (_en == null)
                        {
                            _en = AudioCore.NewEnumerator();
                            Log.Write("音频引擎就绪");
                        }

                        // 兜底：即便每次调用的 HRESULT 都是 0，陈旧的端点对象也可能返回不可信的值。
                        // 每 30 秒无条件重建一次（两次 GetDevice + Activate，开销可忽略），
                        // 也响应「立即重新同步 / 重新探测端点」发来的重建请求。
                        if (_rebuildCache || (DateTime.Now - _lastCacheBuild).TotalSeconds >= 30)
                        {
                            _rebuildCache = false;
                            _lastCacheBuild = DateTime.Now;
                            _cache.Clear();
                        }

                        // 「当前默认设备是谁」要走一趟音频服务的策略求值，是一轮里最贵的一步
                        // （实测约占单轮 CPU 的四分之三）。设备切换是低频事件，不必每轮都问：
                        // 每 4 轮（约 600ms）确认一次；读不到音量说明设备没了，立即重问。
                        if (_srcId == null || _srcStale || (tick & 3) == 0)
                        {
                            string fresh = AudioCore.GetDefaultId(_en, ERole.eConsole);
                            if (fresh == null) throw new Exception("没有默认播放设备");
                            _srcId = fresh;
                            _srcStale = false;
                        }
                        string srcId = _srcId;

                        bool probe = false;
                        if (_targetId == null)
                        {
                            if (tick % 8 == 0)
                            {
                                // 先做极廉价的端点数量检查；数量变了、或累积 15 次(≈18 秒)兜底，
                                // 才做一次完整的名称匹配（全量枚举要读每个端点的属性，约 40ms）
                                int cnt = AudioCore.CountRender(_en, 0x1);
                                _probeCounter++;
                                if (cnt != _lastRenderCount || _probeCounter >= 15)
                                {
                                    _lastRenderCount = cnt;
                                    _probeCounter = 0;
                                    probe = true;
                                }
                            }
                        }
                        else if (tick % 200 == 0) probe = true;

                        if (_invalidate) { probe = true; _invalidate = false; }

                        if (probe)
                        {
                            Endpoint f = AudioCore.Resolve(_en, Cfg.Match, 0x1);
                            // 之前已经探测过 → 这次找到手柄就是「刚连上」；程序启动时的第一次不算
                            bool reappear = _bootProbeDone;
                            if (f != null && f.Id != _targetId)
                            {
                                _targetId = f.Id;
                                CtlId = f.Id;
                                CtlName = f.Name;
                                LastNote = L.F("锁定手柄端点");
                                _lastSrc = -1f;
                                _cache.Clear();
                                Log.Write("锁定手柄端点：{0}", f.Name);
                                // Windows 会记住上次的默认设备：重连时可能已经把默认设备抢回手柄，
                                // 这里开一个 8 秒窗口，看到默认设备落在手柄身上就切回首选设备
                                if (reappear && Cfg.GuardOn)
                                {
                                    _guardUntil = DateTime.Now.AddSeconds(8);
                                    _guardTries = 0;
                                    _guardFailLogged = false;
                                    Log.Write("手柄刚连接，检查默认播放设备是否被系统抢走");
                                }
                            }
                            else if (f == null && _targetId != null)
                            {
                                bool wasDefault = (srcId == _targetId);
                                _targetId = null;
                                CtlId = "";
                                CtlName = "";
                                _cache.Clear();
                                _lastRenderCount = -1;
                                _probeCounter = 0;
                                LastNote = L.F("手柄端点消失");
                                Log.Write("手柄端点消失（手柄已断开）");
                                if (wasDefault && Cfg.GuardOn)
                                {
                                    _restoreAt = DateTime.Now.AddMilliseconds(1200);
                                    Log.Write("手柄断开前是默认设备，稍后切回首选设备");
                                }
                            }
                            _bootProbeDone = true;
                        }

                        // 读取源设备实时状态
                        SrcId = srcId;
                        float sv = ReadVol(srcId);
                        bool sm = Cfg.MuteSync && ReadMute(srcId);

                        // 秒级自愈：音量从正常值突然归零时，用一次全新枚举交叉验证。
                        // 若新对象读到明显非 0，说明是缓存对象坏了而不是用户真的把音量拉到 0，
                        // 丢弃缓存、本轮直接用新读数（用户手动调到 0 时新枚举同样是 0，不会误判）。
                        if (sv <= 0.0001f && _lastSrc > 0.02f && DateTime.Now >= _crossCheckNotBefore)
                        {
                            _crossCheckNotBefore = DateTime.Now.AddSeconds(10);
                            try
                            {
                                List<Endpoint> all = AudioCore.ListRender(_en, 0x1);
                                foreach (Endpoint e in all)
                                {
                                    if (e.Id == srcId && e.Volume > 0.02f)
                                    {
                                        _cache.Clear();
                                        _lastCacheBuild = DateTime.Now;
                                        sv = e.Volume;
                                        Log.Write("端点读数异常，已重建音频对象");
                                        break;
                                    }
                                }
                            }
                            catch { }
                        }

                        if (sv < 0) { _srcStale = true; throw new Exception("读取系统音量失败"); }
                        SrcVol = sv;
                        SrcMute = sm;
                        // 只在源设备变更时解析一次显示名（手柄断开时 _lastSrcId 不更新，
                        // 若拿它判断会导致每轮都枚举全部端点，CPU 从 0.15% 涨到 3%+）
                        if (_nameForId != srcId)
                        {
                            _nameForId = srcId;
                            SrcName = "";
                            List<Endpoint> all = AudioCore.ListRender(_en, 0x1);
                            foreach (Endpoint e in all) if (e.Id == srcId) { SrcName = e.Name; break; }
                            SrcForm = AudioCore.GetFormFactor(_en, srcId);
                        }

                        // 耳机模式判定（与是否连着控制无关，UI 要能实时显示）
                        bool hpMute = (Cfg.HeadphoneMode == 1) ||
                                      (Cfg.HeadphoneMode == 0 && (SrcForm == 3 || SrcForm == 5));
                        HpActive = hpMute;

                        // 默认设备守卫：学到首选设备 / 手柄重连时抢回默认 / 断开后切回
                        bool guardSwitched = RunGuard(srcId);

                        if (guardSwitched)
                        {
                            // 守卫刚改了默认设备，本轮 srcId / sv 还是切换前的旧值：
                            // 不写任何音量、也不学习记忆值，下一轮重新查询默认设备后再处理。
                            _lastSrc = -1f;
                            _lastSrcId = null;
                            _selfDefaultSince = DateTime.MinValue;
                            _selfDefaultInitial = -1f;
                        }
                        else if (_targetId != null && _targetId == srcId)
                        {
                            // 只有「手柄已连接，且手柄自己就是默认播放设备」才能进这里：
                            // 这时"系统音量"就是手柄音量，同步逻辑整块跳过（避免自我引用），
                            // 只做记忆值的还原/记录。手柄断开时绝不能进来 —— 否则会把
                            // 手柄记忆音量写到外放上，导致系统音量突然跳到高音量。
                            if (_selfDefaultSince == DateTime.MinValue)
                            {
                                _selfDefaultSince = DateTime.Now;
                                _selfDefaultInitial = sv;
                            }
                            bool stable = (DateTime.Now - _selfDefaultSince).TotalMilliseconds >= 1500;
                            CtlVol = sv;
                            _lastSrc = sv;
                            _lastSrcId = srcId;
                            if (Cfg.RememberCtl && !Paused && sv >= 0f && stable)
                            {
                                if (!_selfApplied)
                                {
                                    _selfApplied = true;
                                    if (Math.Abs(sv - _selfDefaultInitial) > 0.01f)
                                    {
                                        // 稳定期内用户主动调过音量：记下他的选择，不还原覆盖
                                        Cfg.CtlMemo = sv;
                                        _memoQuiet = DateTime.Now.AddMilliseconds(900);
                                        if (MemoChanged != null) MemoChanged();
                                        LastNote = L.F("记住手柄音量 {0:0}%", sv * 100);
                                        Log.WriteRaw(LastNote);
                                    }
                                    else if (Cfg.CtlMemo >= 0 && Math.Abs(Cfg.CtlMemo - sv) > 0.01f)
                                    {
                                        // 有记忆值且与当前不同 → 还原成上次你调到的音量
                                        // 此时 srcId == _targetId，写的必定是手柄端点，不会动外放
                                        WriteVol(srcId, (float)Cfg.CtlMemo);
                                        CtlVol = (float)Cfg.CtlMemo;
                                        _lastSrc = (float)Cfg.CtlMemo;
                                        _memoQuiet = DateTime.Now.AddMilliseconds(900);
                                        LastNote = L.F("还原记忆音量 {0:0}% -> 手柄 {1:0}%",
                                            sv * 100, Cfg.CtlMemo * 100);
                                        Log.WriteRaw(LastNote);
                                    }
                                    else if (Cfg.CtlMemo < 0)
                                    {
                                        // 稳定 1.5 秒后才学基准，避开 Windows 刚连上给的 100% 瞬态
                                        Cfg.CtlMemo = sv;
                                        _memoQuiet = DateTime.Now.AddMilliseconds(300);
                                        if (MemoChanged != null) MemoChanged();
                                        LastNote = L.F("记住手柄音量 {0:0}%", sv * 100);
                                        Log.WriteRaw(LastNote);
                                    }
                                }
                                else if (DateTime.Now >= _memoQuiet && Math.Abs(sv - Cfg.CtlMemo) > 0.005f)
                                {
                                    // 状态期间你自己调了音量 → 更新记忆值
                                    Cfg.CtlMemo = sv;
                                    LastNote = L.F("记住手柄音量 {0:0}%", sv * 100);
                                    Log.WriteRaw(LastNote);
                                    if (MemoChanged != null) MemoChanged();
                                }
                            }
                        }
                        else if (_targetId != null)
                        {
                            // 正常同步：外放 → 手柄
                            _selfApplied = false;      // 离开了"手柄=默认设备"状态，下次进入要重新还原
                            _selfDefaultSince = DateTime.MinValue;
                            _selfDefaultInitial = -1f;
                            CtlVol = ReadVol(_targetId);
                            if (CtlVol < 0) { _targetId = null; CtlId = ""; _cache.Clear(); throw new Exception("目标端点失效"); }

                            // 耳机模式：强制 / 按形态自动判断 → 手柄输出 0
                            bool zeroOut = sm || hpMute;
                            // 映射：自定义曲线（或线性）→ 再乘音量倍数 → 封顶
                            float want = zeroOut ? 0f : (float)CurveMap.Apply(Cfg, sv);
                            bool switched = _lastSrcId != srcId;
                            bool muteChanged = _lastMute != zeroOut;
                            bool forced = _forceSync;
                            if (forced) _forceSync = false;

                            if (!Paused && (forced || _lastSrc < 0 || switched || muteChanged || Math.Abs(sv - _lastSrc) > 0.004f))
                            {
                                WriteVol(_targetId, want);
                                CtlVol = want;
                                _lastSrc = sv; _lastMute = zeroOut; _lastSrcId = srcId; fail = 0;
                                string why = sm ? "（系统静音）" : (hpMute ? "（默认设备是耳机）" : "");
                                LastNote = L.F("同步 {0:0}%{1} -> 手柄 {2:0}%", sv * 100, why, want * 100);
                                Log.WriteRaw(LastNote);
                            }
                            else if (!Paused && Cfg.Enforce && Math.Abs(CtlVol - want) > 0.012f)
                            {
                                WriteVol(_targetId, want);
                                CtlVol = want;
                                LastNote = L.F("纠正漂移 {0:0}% -> 手柄 {1:0}%", CtlVol * 100, want * 100);
                                Log.WriteRaw(LastNote);
                                _lastSrc = sv; _lastMute = zeroOut; _lastSrcId = srcId;
                            }
                            else
                            {
                                _lastSrc = sv; _lastMute = zeroOut; _lastSrcId = srcId;
                            }
                        }
                        else
                        {
                            // 手柄未连接 / 刚断开：只跟踪默认设备音量，绝不写任何音量
                            _selfApplied = false;
                            _selfDefaultSince = DateTime.MinValue;
                            _selfDefaultInitial = -1f;
                            CtlVol = -1f;
                            _lastSrc = sv; _lastMute = sm; _lastSrcId = srcId;
                        }
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        TickErrors++;
                        if (fail >= 5)
                        {
                            Log.Write("重置探测：{0}", ex.Message);
                            _en = null; _targetId = null; CtlId = ""; _cache.Clear();
                            _srcId = null; _srcStale = false; _nameForId = null;
                            _lastSrc = -1f; _lastSrcId = null; fail = 0;
                            Thread.Sleep(1200);
                        }
                    }

                    tick++;
                    Ticks++;
                    // 单轮耗时（墙钟，最近十几轮的滑动平均 —— 含 COM 调用等音频服务的时间，
                    // 所以它比 CPU 时间高一个量级，两者不能混用）。前两轮含初始化开销必须剔除
                    if (Ticks > 2)
                    {
                        double us = (Stopwatch.GetTimestamp() - t0) * 1000000.0 / Stopwatch.Frequency;
                        TickUs = TickUs <= 0 ? us : TickUs * 0.85 + us * 0.15;
                    }
                    Thread.Sleep(Cfg.IntervalMs);
                }
            }
            catch (Exception ex) { Log.Write("引擎停止：{0}", ex.Message); }
            finally { Running = false; }
        }

        // ---------------- 默认设备守卫 ----------------
        // Windows 会记住「上次用的默认播放设备」。为了用手柄耳机而把手柄设成默认之后，
        // 下次手柄一连上（哪怕没插耳机）系统就把默认设备抢回手柄，声音跑到手柄喇叭上。
        // 守卫只做两件事：刚连上时把默认设备抢回来、刚断开时确保回到首选设备。
        // 其余时间完全旁观 —— 你手动选的手柄默认不会被它推翻。
        private static readonly Regex VirtualHint =
            new Regex("virtual|broadcast|steam streaming|vb-audio|cable|虚拟|环回|loopback",
                      RegexOptions.IgnoreCase);

        private bool NameIsCtl(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try { return Regex.IsMatch(name, Cfg.Match, RegexOptions.IgnoreCase); }
            catch { return false; }
        }

        /// <returns>本轮是否真的切换了默认播放设备；为 true 时本轮后续代码必须跳过，因为 srcId 已过期。</returns>
        private bool RunGuard(string srcId)
        {
            DateTime now = DateTime.Now;

            // 1) 顺手学「首选设备」：此刻默认设备不是手柄，那它就是你的真实外放。
            //    只在你改了默认设备时才会走到这里，不增加每轮开销。
            //    虚拟端点（Steam Streaming / 虚拟声卡等）会被游戏临时切上来，不能学成首选。
            if (Cfg.GuardAuto && srcId != null && srcId.Length > 0 &&
                srcId != CtlId && srcId != Cfg.GuardPref)
            {
                string nm = AudioCore.NameOf(_en, srcId);
                if (nm.Length > 0 && !NameIsCtl(nm) && !VirtualHint.IsMatch(nm) &&
                    AudioCore.IsActive(_en, srcId))
                {
                    Cfg.GuardPref = srcId;
                    Cfg.GuardPrefName = nm;
                    PrefName = nm;
                    if (MemoChanged != null) MemoChanged();
                    Log.V("记住首选设备：{0}", nm);
                }
            }

            if (Cfg.GuardPrefName.Length > 0) PrefName = Cfg.GuardPrefName;
            PrefIsDefault = (Cfg.GuardPref.Length > 0 && srcId == Cfg.GuardPref);

            if (!Cfg.GuardOn) return false;

            // 2) 手柄刚连上：系统若把默认设备抢回手柄，这里切回去（最多试 3 次）
            if (_guardUntil > now)
            {
                if (_targetId != null && srcId == _targetId &&
                    (now - _lastGuardTry).TotalMilliseconds > 600)
                {
                    _lastGuardTry = now;
                    _guardTries++;
                    if (SwitchToPref("手柄重连后系统抢回了默认设备"))
                    {
                        _guardUntil = DateTime.MinValue;
                        _srcStale = true;
                        _nameForId = null;
                        return true;
                    }
                    else if (_guardTries >= 3)
                    {
                        _guardUntil = DateTime.MinValue;
                        if (!_guardFailLogged)
                        {
                            _guardFailLogged = true;
                            LastNote = L.F("自动切回失败，请用托盘菜单手动切换");
                            Log.WriteRaw(LastNote);
                        }
                    }
                }
                return false;
            }

            // 3) 手柄刚断开：延迟 1.2 秒等端点列表稳定，再确保回到首选设备
            if (_restoreAt != DateTime.MinValue && now >= _restoreAt)
            {
                _restoreAt = DateTime.MinValue;
                if (Cfg.GuardPref.Length > 0 && srcId != null && srcId != Cfg.GuardPref &&
                    SwitchToPref("手柄已断开"))
                {
                    _srcStale = true;
                    _nameForId = null;
                    return true;
                }
            }
            return false;
        }

        private bool SwitchToPref(string why)
        {
            string pref = ResolvePref();
            if (pref.Length == 0) { LastNote = L.F("没有可切回的首选设备"); return false; }
            if (pref == CtlId) return false;
            if (!AudioCore.SetDefaultDevice(pref))
            {
                LastNote = L.F("切换默认设备失败（系统接口拒绝）");
                Log.WriteRaw(LastNote);
                return false;
            }
            LastNote = L.F("{0} → 切回 {1}", why, PrefName);
            LastGuard = LastNote;
            Log.WriteRaw(LastNote);
            return true;
        }

        /// <summary>首选设备 ID；原来那台不在了就临时挑一台非手柄、非虚拟的扬声器顶上。</summary>
        public string ResolvePref()
        {
            try
            {
                if (Cfg.GuardPref.Length > 0 && AudioCore.IsActive(_en, Cfg.GuardPref)) return Cfg.GuardPref;
                string pick = PickFallback(_en, CtlId);
                if (pick.Length > 0)
                {
                    Cfg.GuardPref = pick;
                    Cfg.GuardPrefName = AudioCore.NameOf(_en, pick);
                    PrefName = Cfg.GuardPrefName;
                    if (MemoChanged != null) MemoChanged();
                    Log.Write("首选设备不可用，改用：{0}", Cfg.GuardPrefName);
                }
                return pick;
            }
            catch { return ""; }
        }

        private string PickFallback(IMMDeviceEnumerator en, string ctlId)
        {
            try
            {
                List<Endpoint> all = AudioCore.ListRender(en, 0x1);
                Endpoint best = null;
                foreach (Endpoint e in all)
                {
                    if (e.Id == ctlId || e.Volume < 0f) continue;
                    if (NameIsCtl(e.Name)) continue;
                    if (VirtualHint.IsMatch(e.Name ?? "")) continue;
                    if (best == null) best = e;
                    if (AudioCore.GetFormFactor(en, e.Id) == 1) { best = e; break; }
                }
                return best == null ? "" : best.Id;
            }
            catch { return ""; }
        }

        // ---------------- 一键开关：用手柄听 / 切回外放 ----------------
        /// <summary>当前默认设备是哪一类：1=手柄，0=首选外放，2=其它，-1=手柄不在。</summary>
        public int DefaultKind()
        {
            if (!CtlLocked) return -1;
            if (SrcId != null && SrcId == CtlId) return 1;
            if (Cfg.GuardPref.Length > 0 && SrcId == Cfg.GuardPref) return 0;
            return 2;
        }

        /// <summary>把默认播放设备切到手柄，并把音量还原成记忆值（插耳机听的一键开关）。</summary>
        public string EarphoneOn()
        {
            try
            {
                if (!CtlLocked) return L.F("手柄未连接");
                IMMDeviceEnumerator en = AudioCore.NewEnumerator();
                string cur = AudioCore.GetDefaultId(en, ERole.eConsole);
                if (cur != CtlId && !AudioCore.SetDefaultDevice(CtlId))
                    return L.F("切换默认设备失败（系统接口拒绝）");

                string note = L.F("用手柄听：{0}", CtlName);
                if (Cfg.RememberCtl && Cfg.CtlMemo >= 0)
                {
                    // 记忆音量是"一键"里最有价值的那一半：不用再手去拧
                    AudioCore.SetVolume(en, CtlId, (float)Cfg.CtlMemo);
                    CtlVol = (float)Cfg.CtlMemo;
                    _selfApplied = true;                        // 已还原过，别再让主循环做一次
                    _memoQuiet = DateTime.Now.AddMilliseconds(900);
                    note += L.F("，音量还原到 {0:0}%", Cfg.CtlMemo * 100);
                }
                else if (Cfg.RememberCtl)
                {
                    float v = AudioCore.GetVolume(en, CtlId);
                    if (v >= 0f) { Cfg.CtlMemo = v; _selfApplied = true; if (MemoChanged != null) MemoChanged(); }
                }
                // 这是你主动选的，撤掉守卫窗口，别让它立刻改回去
                _guardUntil = DateTime.MinValue;
                _restoreAt = DateTime.MinValue;
                LastNote = note;
                LastGuard = note;
                ForceResync();
                // ForceResync 会清 _selfApplied；必须在它之后重新置位，
                // 否则主循环下一轮会再按记忆值还原一次，覆盖掉刚应用的结果
                _selfApplied = true;
                _selfDefaultSince = DateTime.Now;
                _selfDefaultInitial = (float)Cfg.CtlMemo;
                return note;
            }
            catch (Exception ex) { return L.F("切换失败：{0}", ex.Message); }
        }

        /// <summary>把默认播放设备切回首选外放。</summary>
        public string EarphoneOff()
        {
            try
            {
                IMMDeviceEnumerator en = AudioCore.NewEnumerator();
                string cur = AudioCore.GetDefaultId(en, ERole.eConsole);
                string pref = Cfg.GuardPref;
                if (pref.Length == 0 || !AudioCore.IsActive(en, pref)) pref = PickFallback(en, CtlId);
                if (pref.Length == 0) return L.F("没有找到可以切回的播放设备");
                if (cur != pref && !AudioCore.SetDefaultDevice(pref))
                    return L.F("切换默认设备失败（系统接口拒绝）");
                string nm = Cfg.GuardPrefName.Length > 0 ? Cfg.GuardPrefName : AudioCore.NameOf(en, pref);
                _guardUntil = DateTime.MinValue;
                _restoreAt = DateTime.MinValue;
                LastNote = L.F("切回外放：{0}", nm);
                LastGuard = LastNote;
                ForceResync();
                return LastNote;
            }
            catch (Exception ex) { return L.F("切换失败：{0}", ex.Message); }
        }

        /// <summary>热键/旧接口用：按当前状态在两种模式间切。</summary>
        public string ToggleDefault()
        {
            return DefaultKind() == 1 ? EarphoneOff() : EarphoneOn();
        }

        /// <summary>立刻按「手柄刚连上」的规则检查一次（诊断面板/手动兜底用）。</summary>
        public string GuardCheckNow()
        {
            _guardUntil = DateTime.Now.AddSeconds(6);
            _guardTries = 0;
            _guardFailLogged = false;
            Log.Write("手动触发默认设备守卫检查");
            return L.F("已安排检查（6 秒内生效）");
        }

        public string StateJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"running\":").Append(Running ? "true" : "false");
            sb.Append(",\"ticks\":").Append(Ticks);
            sb.Append(",\"paused\":").Append(Paused ? "true" : "false");
            sb.Append(",\"srcName\":").Append(Json.Str(SrcName));
            sb.Append(",\"srcVol\":").Append(SrcVol < 0 ? "-1" : SrcVol.ToString("0.####", CultureInfo.InvariantCulture));
            sb.Append(",\"srcMute\":").Append(SrcMute ? "true" : "false");
            sb.Append(",\"srcForm\":").Append(SrcForm);
            sb.Append(",\"hpActive\":").Append(HpActive ? "true" : "false");
            sb.Append(",\"ctlName\":").Append(Json.Str(CtlName));
            sb.Append(",\"ctlVol\":").Append(CtlVol < 0 ? "-1" : CtlVol.ToString("0.####", CultureInfo.InvariantCulture));
            sb.Append(",\"ctlLocked\":").Append(CtlLocked ? "true" : "false");
            sb.Append(",\"lastNote\":").Append(Json.Str(LastNote));
            sb.Append(",\"tickUs\":").Append(TickUs.ToString("0.0", CultureInfo.InvariantCulture));
            sb.Append(",\"tickErrors\":").Append(TickErrors);
            // 手柄当前是不是就是默认播放设备（此时同步逻辑不工作，只在做记忆音量）
            sb.Append(",\"selfDefault\":").Append((CtlLocked && SrcId != null && SrcId == CtlId) ? "true" : "false");
            sb.Append(",\"hotkeyOk\":").Append(HotkeyOk ? "true" : "false");
            sb.Append(",\"hotkeyKey\":").Append(Json.Str(HotkeyKey));
            sb.Append(",\"toggleKeyOk\":").Append(ToggleKeyOk ? "true" : "false");
            sb.Append(",\"toggleKeyKey\":").Append(Json.Str(ToggleKeyKey));
            sb.Append(",\"prefName\":").Append(Json.Str(PrefName));
            sb.Append(",\"prefIsDefault\":").Append(PrefIsDefault ? "true" : "false");
            sb.Append(",\"lastGuard\":").Append(Json.Str(LastGuard));
            sb.Append(",\"logBytes\":").Append(Log.FileBytes);
            sb.Append(",\"logLines\":").Append(Log.FileLines);
            sb.Append(",\"logDisk\":").Append(Log.ToDisk ? "true" : "false");
            sb.Append(",\"memMB\":").Append((GC.GetTotalMemory(false) / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture));
            sb.Append(",\"cfg\":").Append(Cfg.ToJson());
            sb.Append(",\"log\":[");
            string[] lines = Log.Recent();
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(Json.Str(lines[i]));
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }

    // ---------------- 开机自启 ----------------
    // 两条通道同时挂：启动文件夹快捷方式 + HKCU 的 Run 键。
    // 单实例锁保证不会真的跑出两份，但任何一条通道可用就能起来 ——
    // 曾出现过一次"快捷方式在、目标有效、却整次登录都没被启动"的情况
    // （日志里一个字节都没有，说明 Windows 压根没执行），系统性原因没查出来，
    // 于是加第二条通道兜底，并在启动时自检补齐。详见 docs/DEVNOTES.md。
    public static class Autostart
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "DualSync";

        public static string ShortcutPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                                    "DualSync.lnk");
            }
        }

        /// <summary>注册表 Run 里登记的命令行（没有则 null）。</summary>
        public static string RunValue
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                    {
                        if (k == null) return null;
                        return k.GetValue(RunValueName) as string;
                    }
                }
                catch { return null; }
            }
        }

        public static bool IsEnabled { get { return File.Exists(ShortcutPath) || RunValue != null; } }

        private static object NewShell()
        {
            return Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        }

        private static object GetLnk(object shell, string path, bool create)
        {
            try
            {
                return shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                                                     new object[] { path });
            }
            catch { return null; }
        }

        public static string CurrentTarget()
        {
            // 快捷方式优先；只在有 Run 键时退回解析 Run 命令行
            if (File.Exists(ShortcutPath))
            {
                try
                {
                    object sh = NewShell();
                    object lnk = GetLnk(sh, ShortcutPath, false);
                    if (lnk != null)
                    {
                        object t = lnk.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, lnk, null);
                        Marshal.FinalReleaseComObject(lnk);
                        Marshal.FinalReleaseComObject(sh);
                        string s = t as string;
                        if (!string.IsNullOrEmpty(s)) return s;
                    }
                }
                catch { }
            }
            string run = RunValue;
            if (!string.IsNullOrEmpty(run))
            {
                string r = run.Trim();
                if (r.StartsWith("\""))
                {
                    int e = r.IndexOf('"', 1);
                    if (e > 1) return r.Substring(1, e - 1);
                }
                int sp = r.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (sp > 0) return r.Substring(0, sp + 4);
            }
            return null;
        }

        public static bool Enable(string exePath)
        {
            bool lnk = EnableShortcut(exePath);
            bool run = EnableRun(exePath);
            if (lnk && run) { Log.Write("已启用开机自启（快捷方式 + 注册表 Run 双通道）"); return true; }
            if (lnk) { Log.Write("已启用开机自启（只有启动文件夹快捷方式，注册表 Run 写入失败）"); return true; }
            if (run) { Log.Write("已启用开机自启（只有注册表 Run，快捷方式创建失败）"); return true; }
            Log.Write("启用自启失败：两条通道都没写成功");
            return false;
        }

        private static bool EnableShortcut(string exePath)
        {
            try
            {
                object sh = NewShell();
                object lnk = GetLnk(sh, ShortcutPath, true);
                if (lnk == null) return false;
                Type t = lnk.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { exePath });
                t.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { "--silent" });
                t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk,
                               new object[] { Path.GetDirectoryName(exePath) });
                t.InvokeMember("WindowStyle", BindingFlags.SetProperty, null, lnk, new object[] { 7 });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, lnk,
                               new object[] { "DualSync" });
                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { exePath + ",0" });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                Marshal.FinalReleaseComObject(lnk);
                Marshal.FinalReleaseComObject(sh);
                return true;
            }
            catch (Exception ex) { Log.Write("写快捷方式失败：{0}", ex.Message); return false; }
        }

        private static bool EnableRun(string exePath)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (k == null) return false;
                    k.SetValue(RunValueName, "\"" + exePath + "\" --silent", RegistryValueKind.String);
                }
                return true;
            }
            catch (Exception ex) { Log.Write("写注册表 Run 失败：{0}", ex.Message); return false; }
        }

        public static void Disable()
        {
            try
            {
                if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
            }
            catch (Exception ex) { Log.Write("删除快捷方式失败：{0}", ex.Message); }
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (k != null && k.GetValue(RunValueName) != null) k.DeleteValue(RunValueName, false);
                }
            }
            catch (Exception ex) { Log.Write("删除注册表 Run 失败：{0}", ex.Message); }
            Log.Write("已关闭开机自启");
        }

        /// <summary>自启开着但少了一条通道（或指向旧路径）时补齐。返回是否改动过。</summary>
        public static bool Repair(string exePath)
        {
            if (!IsEnabled) return false;
            bool changed = false;
            string lnkTarget = null;
            try
            {
                if (File.Exists(ShortcutPath)) lnkTarget = CurrentTarget();
            }
            catch { }
            if (lnkTarget == null || !lnkTarget.Equals(exePath, StringComparison.OrdinalIgnoreCase))
            {
                EnableShortcut(exePath);
                changed = true;
            }
            string run = RunValue;
            if (run == null || run.IndexOf(exePath, StringComparison.OrdinalIgnoreCase) < 0)
            {
                EnableRun(exePath);
                changed = true;
            }
            if (changed) Log.Write("已补齐开机自启（确保两条通道都指向当前程序位置）");
            return changed;
        }
    }

    // ---------------- 界面语言（托盘 / 对话框 / 日志 / 状态文本） ----------------
    // WebUI 不走这里：服务端按语言直接返回 ui.html 或 ui.en.html 资源。
    // 托盘项用 Tag 记住中文原文，这样中 ↔ 英可以来回切；音量倍数子项的 Tag 是数值，跳过。
    // 日志与引擎状态共用这份字典：模板 key 就是中文原文，带 {0} 的用 F() 填参数。
    // 新增日志请改中文模板 + 在这里补一条英文，tools/i18n_log.py 会在 CI 里核对。
    public static class L
    {
        public static string Cur = "zh";

        public static readonly Dictionary<string, string> En = new Dictionary<string, string>
        {
            // —— 托盘菜单 / 对话框 ——
            { "打开设置界面", "Open settings" },
            { "用手柄听（还原记忆音量）", "Listen on controller (restore volume)" },
            { "切回外放", "Switch back to speakers" },
            { "切回外放：", "Back to speakers: " },
            { "暂停同步", "Pause sync" },
            { "恢复同步", "Resume sync" },
            { "音量倍数", "Volume multiplier" },
            { "更多…", "More…" },
            { "手柄喇叭静音", "Mute controller speaker" },
            { "自动（按设备形态）", "Auto (by device form)" },
            { "强制静音", "Always mute" },
            { "关闭", "Off" },
            { "默认设备守卫", "Default-device guard" },
            { "开机自启", "Start with Windows" },
            { "恢复默认设置", "Restore defaults" },
            { "查看日志", "View log" },
            { "退出", "Exit" },
            { "无法在本地端口启动设置界面（8791-8800 都被占用）。", "Cannot start the local settings UI (ports 8791-8800 are all in use)." },
            { "已清理完成", "Cleanup complete" },
            { "剩下的只有这个 exe 本身，直接删掉即可。", "Only this exe remains — you can delete it directly." },

            // —— 短词：作为日志/状态模板的参数出现，F() 会自动翻译 ——
            { "自动", "Auto" },
            { "自定义", "Custom" },
            { "线性", "Linear" },
            { "开", "On" },
            { "关", "Off" },
            { "是", "Yes" },
            { "否", "No" },
            { "无", "none" },
            { "浅色", "Light" },
            { "深色", "Dark" },
            { "未就绪", "Not ready" },
            { "已重绘", "Redrawn" },
            { "已暂停同步", "Sync paused" },
            { "已恢复同步", "Sync resumed" },
            { "已恢复默认设置", "Settings restored to defaults" },
            { "缺少设备 id", "Missing device id" },
            { "音量无效", "Invalid volume" },
            { "（系统静音）", " (system muted)" },
            { "（默认设备是耳机）", " (default device is headphones)" },
            { "没有默认播放设备", "No default playback device" },
            { "读取系统音量失败", "Failed to read system volume" },
            { "目标端点失效", "Target endpoint is no longer valid" },

            // —— 引擎 / 状态文本（同时进日志、界面提示与诊断导出）——
            { "音频引擎就绪", "Audio engine ready" },
            { "端点读数异常，已重建音频对象", "Invalid endpoint reading; audio objects rebuilt" },
            { "锁定手柄端点", "Controller endpoint locked" },
            { "锁定手柄端点：{0}", "Controller endpoint locked: {0}" },
            { "手柄刚连接，检查默认播放设备是否被系统抢走", "Controller connected; checking whether Windows took over the default playback device" },
            { "手柄端点消失", "Controller endpoint disappeared" },
            { "手柄端点消失（手柄已断开）", "Controller endpoint disappeared (disconnected)" },
            { "手柄断开前是默认设备，稍后切回首选设备", "Controller was the default device; switching back to the preferred device shortly" },
            { "同步 {0:0}%{1} -> 手柄 {2:0}%", "Sync {0:0}%{1} -> controller {2:0}%" },
            { "纠正漂移 {0:0}% -> 手柄 {1:0}%", "Corrected drift {0:0}% -> controller {1:0}%" },
            { "还原记忆音量 {0:0}% -> 手柄 {1:0}%", "Restored remembered volume {0:0}% -> controller {1:0}%" },
            { "记住手柄音量 {0:0}%", "Remembered controller volume {0:0}%" },
            { "重置探测：{0}", "Resetting probe: {0}" },
            { "引擎停止：{0}", "Engine stopped: {0}" },
            { "记住首选设备：{0}", "Remembered preferred device: {0}" },
            { "手柄重连后系统抢回了默认设备", "Windows took back the default device after controller reconnect" },
            { "自动切回失败，请用托盘菜单手动切换", "Automatic switch-back failed; use the tray menu to switch manually" },
            { "手柄已断开", "Controller disconnected" },
            { "没有可切回的首选设备", "No preferred device to switch back to" },
            { "切换默认设备失败（系统接口拒绝）", "Failed to switch default device (system interface refused)" },
            { "{0} → 切回 {1}", "{0} → switched back to {1}" },
            { "首选设备不可用，改用：{0}", "Preferred device unavailable; using: {0}" },
            { "手动触发默认设备守卫检查", "Default-device guard check triggered manually" },
            { "已安排检查（6 秒内生效）", "Check scheduled (takes effect within 6 s)" },
            { "手柄未连接", "Controller not connected" },
            { "没有找到可以切回的播放设备", "No playback device to switch back to" },
            { "用手柄听：{0}", "Listening on controller: {0}" },
            { "，音量还原到 {0:0}%", ", volume restored to {0:0}%" },
            { "切回外放：{0}", "Back to speakers: {0}" },
            { "切换失败：{0}", "Switch failed: {0}" },

            // —— 自启 / 托盘 / 热键 ——
            { "已启用开机自启（快捷方式 + 注册表 Run 双通道）", "Autostart enabled (Startup shortcut + registry Run)" },
            { "已启用开机自启（只有启动文件夹快捷方式，注册表 Run 写入失败）", "Autostart enabled (Startup shortcut only; registry Run write failed)" },
            { "已启用开机自启（只有注册表 Run，快捷方式创建失败）", "Autostart enabled (registry Run only; shortcut creation failed)" },
            { "启用自启失败：两条通道都没写成功", "Failed to enable autostart: both channels failed" },
            { "写快捷方式失败：{0}", "Failed to write shortcut: {0}" },
            { "写注册表 Run 失败：{0}", "Failed to write registry Run: {0}" },
            { "删除快捷方式失败：{0}", "Failed to delete shortcut: {0}" },
            { "删除注册表 Run 失败：{0}", "Failed to delete registry Run: {0}" },
            { "已关闭开机自启", "Autostart disabled" },
            { "已补齐开机自启（确保两条通道都指向当前程序位置）", "Autostart repaired (both channels now point to the current exe)" },
            { "已把旧版开机自启项迁移为 DualSync", "Migrated the legacy autostart entry to DualSync" },
            { "托盘菜单就绪（左键打开界面）", "Tray menu ready (left-click opens the UI)" },
            { "托盘图标重绘：任务栏={0} 暂停={1}（注册表 SystemUsesLightTheme={2}）", "Tray icon redrawn: taskbar={0} paused={1} (registry SystemUsesLightTheme={2})" },
            { "手动重绘托盘图标（任务栏={0}）", "Tray icon redrawn manually (taskbar={0})" },
            { "全局热键 {0} 已注册（暂停/恢复）", "Global hotkey {0} registered (pause/resume)" },
            { "全局热键注册失败（候选组合都被占用），托盘和界面仍可暂停", "Failed to register global hotkey (all candidates in use); tray and UI can still pause" },
            { "热键注册异常：{0}", "Hotkey registration error: {0}" },
            { "全局热键已关闭", "Global hotkey disabled" },
            { "切换默认设备的热键已关闭", "Default-device hotkey disabled" },
            { "全局热键 {0} 已注册（切换默认播放设备）", "Global hotkey {0} registered (switch default playback device)" },
            { "切换默认设备的热键注册失败（候选组合都被占用）", "Failed to register default-device hotkey (all candidates in use)" },

            // —— 启动 / 配置 / 动作 ——
            { "进程已启动（参数：{0}）", "Process started (args: {0})" },
            { "启动 v{0}  端口={1}  界面={2}  日志写盘={3}", "Started v{0}  port={1}  UI={2}  disk log={3}" },
            { "耳机模式切换为：{0}", "Headphone mode set to: {0}" },
            { "音量倍数改为 {0:0.0}x", "Volume multiplier set to {0:0.0}x" },
            { "默认设备守卫已开启", "Default-device guard enabled" },
            { "默认设备守卫已关闭", "Default-device guard disabled" },
            { "保存配置失败：{0}", "Failed to save config: {0}" },
            { "设置已应用：倍数 {0:0.0}x  曲线 {1}  间隔 {2}ms  防篡改 {3}", "Settings applied: multiplier {0:0.0}x  curve {1}  interval {2}ms  anti-tamper {3}" },
            { "手动调节手柄音量，已自动暂停自动同步", "Manual controller volume adjustment; automatic sync paused" },
            { "动作：{0}", "Action: {0}" },
            { "界面语言切换为：{0}", "UI language switched to: {0}" },
            { "手动触发重新同步", "Resync triggered manually" },
            { "强制重新枚举音频端点", "Forced re-enumeration of audio endpoints" },
            { "开始清理", "Starting cleanup" },
            { "已退出", "Exited" }
        };

        public static string T(string zh)
        {
            if (Cur != "en") return zh;
            string v;
            return En.TryGetValue(zh, out v) ? v : zh;
        }

        // 日志/状态模板：按当前语言选模板，再填参数。
        // string 参数也过一次 T()，这样"浅色""自动""系统静音"和异常消息会一起翻译；
        // 设备名之类的未收录文本原样保留。数字格式用 InvariantCulture，避免区域设置改掉小数点。
        public static string F(string zh, params object[] args)
        {
            string t = T(zh);
            if (args == null || args.Length == 0) return t;
            object[] a = new object[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                string s = args[i] as string;
                a[i] = (s != null) ? T(s) : args[i];
            }
            return string.Format(CultureInfo.InvariantCulture, t, a);
        }

        // 长段落不做字典查表，直接给两份文本，避免把整段话当 key
        public static string Pick(string zh, string en) { return Cur == "en" ? en : zh; }
    }

    // ---------------- 内置 HTTP 服务（仅 127.0.0.1） ----------------
    public class WebServer
    {
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        public int Port { get; private set; }
        public Func<string, string, string, string> Handler; // method, path, body -> text
        private string _uiZh, _uiEn;
        public string Lang = "zh";       // 当前界面语言：zh / en
        public string Token = "";        // 每次启动随机生成，只注入主页，写操作必须携带

        public WebServer(string uiZh, string uiEn) { _uiZh = uiZh; _uiEn = uiEn; }

        public bool Start(int preferredPort)
        {
            for (int p = preferredPort; p < preferredPort + 10; p++)
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, p);
                    l.Start();
                    _listener = l;
                    Port = p;
                    _running = true;
                    _thread = new Thread(AcceptLoop);
                    _thread.IsBackground = true;
                    _thread.Name = "WebUI";
                    _thread.Start();
                    return true;
                }
                catch { }
            }
            return false;
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient c = null;
                try
                {
                    c = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, c);
                }
                catch { if (!_running) return; }
            }
        }

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                using (client)
                using (NetworkStream ns = client.GetStream())
                {
                    client.ReceiveTimeout = 4000;
                    string head = ReadHead(ns);
                    if (head == null) return;

                    string[] first = head.Split(new string[] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
                    string method = first.Length > 0 ? first[0] : "GET";
                    string path = first.Length > 1 ? first[1] : "/";   // 保留查询串，交给 Handler
                    string route = path;
                    int q = route.IndexOf('?');
                    if (q >= 0) route = route.Substring(0, q);

                    Dictionary<string, string> hdr = ParseHeaders(head);
                    // 只接受回环 Host：外部域名解析到 127.0.0.1 时，Host 会是那个域名（DNS rebinding）
                    if (!HostOk(GetHeader(hdr, "Host"))) { SendSimple(ns, 403, "Forbidden (Host)"); return; }

                    // 写操作三道门：必须 POST、Origin 同源、token 匹配。
                    // 关掉 GET 后，任意网页的 <img src=".../api/action?do=quit"> 就不再能触发动作。
                    bool write = route == "/api/action" || route == "/api/config" || route == "/api/manual";
                    if (write)
                    {
                        if (method != "POST") { SendSimple(ns, 405, "Method Not Allowed"); return; }
                        string origin = GetHeader(hdr, "Origin");
                        if (origin.Length > 0 && !OriginOk(origin)) { SendSimple(ns, 403, "Forbidden (Origin)"); return; }
                        if (Token.Length == 0 || GetHeader(hdr, "X-DualSync-Token") != Token)
                        { SendSimple(ns, 403, "Forbidden (Token)"); return; }
                    }

                    int contentLength = 0;
                    int.TryParse(GetHeader(hdr, "Content-Length"), out contentLength);

                    string body = "";
                    if (contentLength > 0)
                    {
                        byte[] buf = new byte[contentLength];
                        int read = 0;
                        while (read < contentLength)
                        {
                            int n = ns.Read(buf, read, contentLength - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        body = Encoding.UTF8.GetString(buf, 0, read);
                    }

                    byte[] payload;
                    string ctype = "application/json; charset=utf-8";
                    if (method == "GET" && (route == "/" || route == "/index.html"))
                    {
                        string ui = (Lang == "en" && _uiEn != null && _uiEn.Length > 0) ? _uiEn : _uiZh;
                        // 占位符只在同源页面里被替换；跨域页面读不到响应体，拿不到 token
                        ui = ui.Replace("__DS_TOKEN__", Token).Replace("__DS_LANG__", Lang);
                        payload = Encoding.UTF8.GetBytes(ui);
                        ctype = "text/html; charset=utf-8";
                    }
                    else
                    {
                        string res = Handler == null ? "{}" : Handler(method, path, body);
                        payload = Encoding.UTF8.GetBytes(res);
                    }

                    string extraHeader = "";
                    if (method == "GET" && route == "/api/config/export")
                        extraHeader = "Content-Disposition: attachment; filename=\"DualSync-config.json\"\r\n";
                    else if (method == "GET" && route == "/api/diag/export")
                        extraHeader = "Content-Disposition: attachment; filename=\"DualSync-diag.json\"\r\n";

                    string header = "HTTP/1.1 200 OK\r\nContent-Type: " + ctype +
                                    "\r\n" + extraHeader +
                                    "Content-Length: " + payload.Length +
                                    "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                    byte[] hb = Encoding.ASCII.GetBytes(header);
                    ns.Write(hb, 0, hb.Length);
                    ns.Write(payload, 0, payload.Length);
                    ns.Flush();
                }
            }
            catch { }
        }

        private static Dictionary<string, string> ParseHeaders(string head)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            for (int i = 1; i < lines.Length; i++)
            {
                int idx = lines[i].IndexOf(':');
                if (idx > 0) d[lines[i].Substring(0, idx).Trim()] = lines[i].Substring(idx + 1).Trim();
            }
            return d;
        }

        private static string GetHeader(Dictionary<string, string> h, string key)
        {
            string v;
            return h.TryGetValue(key, out v) ? v : "";
        }

        private static bool HostOk(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            int c = host.LastIndexOf(':');
            string h = (c > 0 ? host.Substring(0, c) : host).Trim('[', ']').ToLowerInvariant();
            return h == "127.0.0.1" || h == "localhost" || h == "::1";
        }

        private bool OriginOk(string origin)
        {
            try
            {
                Uri u = new Uri(origin);
                string h = u.Host.Trim('[', ']').ToLowerInvariant();
                return (u.Scheme == "http" || u.Scheme == "https") &&
                       (h == "127.0.0.1" || h == "localhost" || h == "::1") && u.Port == Port;
            }
            catch { return false; }
        }

        private static void SendSimple(NetworkStream ns, int code, string text)
        {
            string reason = code == 405 ? "Method Not Allowed" : "Forbidden";
            byte[] b = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"" + text + "\"}");
            string h = "HTTP/1.1 " + code + " " + reason +
                       "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + b.Length +
                       "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(h);
            ns.Write(hb, 0, hb.Length);
            ns.Write(b, 0, b.Length);
            ns.Flush();
        }

        private static string ReadHead(NetworkStream ns)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int n = ns.Read(one, 0, 1);
                if (n <= 0) break;
                sb.Append((char)one[0]);
                if (sb.Length >= 4 && sb[sb.Length - 1] == '\n' && sb[sb.Length - 2] == '\r' &&
                    sb[sb.Length - 3] == '\n' && sb[sb.Length - 4] == '\r') break;
                if (sb.Length > 16384) break;
            }
            return sb.Length == 0 ? null : sb.ToString();
        }
    }

    // ---------------- 浅色 / 深色主题 ----------------
    // Windows 把两个开关分开存：任务栏（SystemUsesLightTheme）、应用（AppsUseLightTheme）。
    // 托盘图标要跟任务栏，右键菜单要跟应用，两个都得读。只读不写。
    //
    // 读不到时的回退策略很关键：早期版本返回「浅色」，于是一旦注册表读失败/值暂时不存在，
    // 图标就会画成深色（黑），在深色任务栏上几乎看不见，而且看起来像"卡住"了。
    // 现在改成「沿用上一次读成功的结果」，初始值按 Win11 默认的深色算。
    public static class Theme
    {
        private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        private static volatile bool _lastSystem;   // 任务栏：默认深色
        private static volatile bool _lastApp;      // 应用：默认深色
        private static volatile string _rawSystem = "?";

        // 只有确实读到 DWORD 才算成功；键不存在、值缺失、类型不对、抛异常都算失败
        private static bool TryRead(string name, out bool light)
        {
            light = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null) return false;
                    object v = k.GetValue(name);
                    if (!(v is int)) return false;
                    light = (int)v != 0;
                    return true;
                }
            }
            catch { return false; }
        }

        public static bool TaskbarLight
        {
            get
            {
                bool v;
                if (TryRead("SystemUsesLightTheme", out v))
                {
                    _lastSystem = v;
                    _rawSystem = v ? "1" : "0";
                }
                else
                {
                    _rawSystem = "读取失败(沿用上次)";
                }
                return _lastSystem;
            }
        }

        public static bool AppLight
        {
            get
            {
                bool v;
                if (TryRead("AppsUseLightTheme", out v)) _lastApp = v;
                return _lastApp;
            }
        }

        /// <summary>诊断用：上一次任务栏主题的原始读数。</summary>
        public static string RawTaskbar { get { return _rawSystem; } }
    }

    // 单色托盘图标：Win11 任务栏里图标是纯色剪影，深色任务栏用白、浅色任务栏用近黑。
    // 暂停时额外的斜杠 + 降低不透明度，一眼能看出"现在没在同步"。
    public static class TrayIcon
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon Build(bool lightTaskbar, bool paused)
        {
            Bitmap bmp = null;
            try
            {
                bmp = new Bitmap(32, 32);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    Color fg = lightTaskbar ? Color.FromArgb(32, 32, 32) : Color.White;
                    // 三根圆头竖条（等化器剪影）。栏距刻意留足 4px（32px 画布），
                    // 缩到 16px 任务栏时才不会糊成一团
                    using (Pen p = new Pen(Color.FromArgb(paused ? 80 : 255, fg), 4f))
                    {
                        p.StartCap = LineCap.Round;
                        p.EndCap = LineCap.Round;
                        g.DrawLine(p, 8f, 13f, 8f, 19f);
                        g.DrawLine(p, 16f, 8f, 16f, 24f);
                        g.DrawLine(p, 24f, 11f, 24f, 21f);
                    }
                    if (paused)
                    {
                        using (Pen s = new Pen(fg, 2.6f))
                        {
                            s.StartCap = LineCap.Round;
                            s.EndCap = LineCap.Round;
                            g.DrawLine(s, 5.5f, 26.5f, 26.5f, 5.5f);
                        }
                    }
                }
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h)) { return (Icon)tmp.Clone(); }
                }
                finally { DestroyIcon(h); }
            }
            catch { return SystemIcons.Application; }
            finally { if (bmp != null) bmp.Dispose(); }
        }
    }

    // Win11 深色菜单配色（浅色模式仍交给系统默认渲染器，保持原生观感）
    public class DarkMenuColors : ProfessionalColorTable
    {
        public static readonly Color Bg = Color.FromArgb(43, 43, 43);
        public static readonly Color Sel = Color.FromArgb(60, 60, 60);
        public static readonly Color Line = Color.FromArgb(61, 61, 61);
        public static readonly Color Fg = Color.FromArgb(240, 240, 240);
        public static readonly Color FgDim = Color.FromArgb(128, 128, 128);
        public static readonly Color Sep = Color.FromArgb(74, 74, 74);

        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Line; } }
        public override Color MenuItemBorder { get { return Sel; } }
        public override Color MenuItemSelected { get { return Sel; } }
        public override Color MenuItemSelectedGradientBegin { get { return Sel; } }
        public override Color MenuItemSelectedGradientEnd { get { return Sel; } }
        public override Color SeparatorDark { get { return Sep; } }
        public override Color SeparatorLight { get { return Sep; } }
        public override Color ToolStripBorder { get { return Line; } }
        public override Color CheckBackground { get { return Sel; } }
        public override Color CheckSelectedBackground { get { return Sel; } }
        public override Color CheckPressedBackground { get { return Sel; } }
        public override Color MenuStripGradientBegin { get { return Bg; } }
        public override Color MenuStripGradientEnd { get { return Bg; } }
    }

    public class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? DarkMenuColors.Fg : DarkMenuColors.FgDim;
            base.OnRenderItemText(e);
        }

        // 默认的对勾是深色画笔，在深色底上几乎看不见，自己画一个
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(DarkMenuColors.Fg, 1.8f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                PointF[] pts = new PointF[3];
                pts[0] = new PointF(r.Left + r.Width * 0.20f, r.Top + r.Height * 0.52f);
                pts[1] = new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.74f);
                pts[2] = new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.26f);
                e.Graphics.DrawLines(p, pts);
            }
        }

        // 子菜单箭头同理，默认的也是深色
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = DarkMenuColors.Fg;
            base.OnRenderArrow(e);
        }
    }

    // ---------------- 托盘 ----------------
    public class Tray : ApplicationContext
    {
        private NotifyIcon _icon;
        private ContextMenuStrip _menu;
        private ToolStripMenuItem _pauseItem;
        private ToolStripMenuItem _earItem;      // 用手柄听（耳机模式）
        private ToolStripMenuItem _backItem;     // 切回外放
        private ToolStripMenuItem _autoItem;
        private ToolStripMenuItem[] _hpItems;
        private ToolStripMenuItem _guardItem;
        private ToolStripMenuItem[] _scaleItems;
        private Program.Hooks _hooks;
        private volatile bool _pending;
        private System.Windows.Forms.Timer _tick;
        private DateTime _themeAt = DateTime.MinValue;
        private bool _menuDark, _menuInit;
        private bool _iconLight, _iconPaused, _iconInit;
        // 图标自愈用：每隔一段时间无条件重建一次，防止任何"状态没变但其实画错了"而卡住
        private int _iconBuilds;
        private DateTime _iconAt = DateTime.MinValue;
        private DateTime _iconHealAt = DateTime.MinValue;
        private volatile bool _forceIcon;

        public Tray(Program.Hooks hooks)
        {
            _hooks = hooks;
            _icon = new NotifyIcon();
            // 注意：这里必须和 UpdateIcon 用同一个方向的颜色，早期版本写成了 !TaskbarLight，
            // 于是深色任务栏上画出来的是深色图标（黑），而且因为下面把 _iconInit 置成了 true，
            // UpdateIcon 会认为"状态没变"直接返回，这个错误颜色就一直留着 ——
            // 只有切换一次系统深浅色（或暂停状态）才会被重画纠正。
            bool light0 = Theme.TaskbarLight;
            _icon.Icon = TrayIcon.Build(light0, false);
            _iconInit = true;
            _iconLight = light0;
            _iconPaused = false;
            _iconBuilds++;
            _iconAt = DateTime.Now;
            _iconHealAt = DateTime.Now;      // 自愈计时从启动算起，别在启动瞬间多画一次
            _icon.Text = "DualSync";             // 托盘提示只要名字，不带中文后缀
            _icon.Visible = true;

            _menu = new ContextMenuStrip();
            _menu.ShowImageMargin = true;
            _menu.Items.Add("打开设置界面", null, delegate { _hooks.OpenUi(); });

            // —— 最常用的两个一键开关放最前面 ——
            _menu.Items.Add(new ToolStripSeparator());
            _earItem = new ToolStripMenuItem("用手柄听（还原记忆音量）", null, delegate
            {
                _hooks.SetMode(1);
                ApplyNow();
            });
            _menu.Items.Add(_earItem);

            _backItem = new ToolStripMenuItem("切回外放", null, delegate
            {
                _hooks.SetMode(0);
                ApplyNow();
            });
            _menu.Items.Add(_backItem);

            _pauseItem = new ToolStripMenuItem("暂停同步", null, delegate
            {
                _hooks.TogglePause();
                ApplyNow();
            });
            _menu.Items.Add(_pauseItem);

            _menu.Items.Add(new ToolStripSeparator());

            // 音量倍数：常用值一键切换，不用开浏览器
            ToolStripMenuItem scale = new ToolStripMenuItem("音量倍数");
            double[] scales = { 1.0, 1.25, 1.5, 2.0 };
            _scaleItems = new ToolStripMenuItem[scales.Length];
            for (int i = 0; i < scales.Length; i++)
            {
                double v = scales[i];
                _scaleItems[i] = new ToolStripMenuItem(v.ToString("0.00") + "×", null, delegate
                {
                    _hooks.SetScale(v);
                    ApplyNow();
                });
                _scaleItems[i].Tag = v;
                scale.DropDownItems.Add(_scaleItems[i]);
            }
            scale.DropDownItems.Add(new ToolStripSeparator());
            scale.DropDownItems.Add("更多…", null, delegate { _hooks.OpenUi(); });
            _menu.Items.Add(scale);

            // 这里指的是"手柄喇叭要不要静音"，和上面的「用手柄听」不是一回事，名字要区分开
            ToolStripMenuItem hp = new ToolStripMenuItem("手柄喇叭静音");
            _hpItems = new ToolStripMenuItem[3];
            string[] hpNames = { "自动（按设备形态）", "强制静音", "关闭" };
            for (int i = 0; i < 3; i++)
            {
                int mode = i;
                _hpItems[i] = new ToolStripMenuItem(hpNames[i], null, delegate
                {
                    _hooks.SetHeadphoneMode(mode);
                    ApplyNow();
                });
                hp.DropDownItems.Add(_hpItems[i]);
            }
            _menu.Items.Add(hp);

            _guardItem = new ToolStripMenuItem("默认设备守卫", null, delegate
            {
                _hooks.ToggleGuard();
                ApplyNow();
            });
            _menu.Items.Add(_guardItem);

            _autoItem = new ToolStripMenuItem("开机自启", null, delegate
            {
                _hooks.ToggleAutostart();
                ApplyNow();
            });
            _menu.Items.Add(_autoItem);

            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("恢复默认设置", null, delegate
            {
                if (MessageBox.Show(L.Pick("把所有设置恢复为出厂默认值？\n\n开机自启不受影响，当前曲线会被覆盖。",
                                           "Restore all settings to factory defaults?\n\nAutostart is not affected; your current curve will be overwritten."),
                        "DualSync", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                {
                    _hooks.RestoreDefaults();
                    ApplyNow();
                }
            });
            _menu.Items.Add("查看日志", null, delegate { _hooks.OpenLog(); });

            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("退出", null, delegate { _hooks.Quit(); Dispose(); ExitThread(); });

            _icon.ContextMenuStrip = _menu;
            _icon.DoubleClick += delegate { _hooks.OpenUi(); };
            // 左键单击也打开界面（原来左键没反应是遗漏，不是设计）
            _icon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) _hooks.OpenUi();
            };
            // 每次弹出前对一次主题：系统刚切深色/浅色时菜单能立刻跟着变
            _menu.Opening += delegate { ApplyTheme(true); };

            ApplyNow();     // 先铺一次初始状态
            ApplyTheme(true);
            Log.Write("托盘菜单就绪（左键打开界面）");

            // 外部线程（HTTP）只置位，真正的 UI 更新统一由主线程定时器做：
            // 每来一次设置请求就跨线程改菜单项既慢又不安全
            _tick = new System.Windows.Forms.Timer();
            _tick.Interval = 700;      // 只为刷动态菜单项/图标，不需要更快
            _tick.Tick += delegate
            {
                if (_pending) { _pending = false; ApplyNow(); }
                else RefreshDynamic();
                // 主题切换没有可靠通知（尤其是"仅任务栏深色"），低频轮询两个注册表值最稳
                if ((DateTime.Now - _themeAt).TotalSeconds >= 3)
                {
                    _themeAt = DateTime.Now;
                    ApplyTheme(false);
                }
                // 自愈：每 30 秒无条件重建一次图标（一张 32×32 位图 + 一次 NIM_MODIFY，成本可忽略）。
                // 作用是不管之前因为什么把图标画成了错的颜色（读表失败、资源管理器重载、
                // 状态机误判），最多 30 秒就会被重新画对，不用手动切一次深浅色。
                if (_forceIcon || (DateTime.Now - _iconHealAt).TotalSeconds >= 30)
                {
                    _forceIcon = false;
                    _iconHealAt = DateTime.Now;
                    UpdateIcon(true);
                }
            };
            _tick.Start();
            ApplyLanguage();
        }

        // 任意线程可调，只置脏位
        public void Sync() { _pending = true; }

        // 语言切换后重建菜单文字。Tag 记中文原文，所以中 ↔ 英可以来回切；
        // 音量倍数子项的 Tag 是 double（存数值），不能碰，只处理 Tag 为 string 的项。
        public void ApplyLanguage()
        {
            Walk(_menu.Items);
            ApplyNow();
        }

        private static void Walk(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                if (it.Tag == null) it.Tag = it.Text;
                if (it.Tag is string) it.Text = L.T((string)it.Tag);
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi != null && mi.DropDownItems.Count > 0) Walk(mi.DropDownItems);
            }
        }

        // 任意线程可调：下一个 tick 无条件重画托盘图标
        public void RepaintIcon() { _forceIcon = true; }

        // 诊断面板用：图标当前是哪个配色、画过几次、多久前画的
        public string IconStateJson()
        {
            double age = _iconAt == DateTime.MinValue ? -1 : (DateTime.Now - _iconAt).TotalSeconds;
            return "{\"light\":" + (_iconLight ? "true" : "false")
                 + ",\"paused\":" + (_iconPaused ? "true" : "false")
                 + ",\"builds\":" + _iconBuilds
                 + ",\"ageSec\":" + age.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                 + ",\"raw\":" + Json.Str(Theme.RawTaskbar) + "}";
        }

        // 只刷「会自己变」的菜单项：默认设备可能在被系统或热键改，文字要跟着走
        private void RefreshDynamic()
        {
            if (_hooks.CurrentMode == null) return;
            int mode = _hooks.CurrentMode();          // 1=手柄 0=外放 2=其它 -1=手柄不在

            if (_earItem != null)
            {
                _earItem.Enabled = (mode >= 0);
                bool on = (mode == 1);
                if (_earItem.Checked != on) _earItem.Checked = on;
            }
            if (_backItem != null)
            {
                string pref = _hooks.PrefNameText != null ? _hooks.PrefNameText() : "";
                string txt = pref.Length > 0 ? L.T("切回外放：") + ShortName(pref) : L.T("切回外放");
                if (_backItem.Text != txt) _backItem.Text = txt;
                _backItem.Enabled = (pref.Length > 0);
                bool on = (mode == 0);
                if (_backItem.Checked != on) _backItem.Checked = on;
            }
        }

        // "扬声器 (Steam Streaming Speakers)" → "Steam Streaming Speakers"，菜单里才不会撑爆
        private static string ShortName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            Match m = Regex.Match(s, "[（(]([^）)]*)[）)]");
            string t = m.Success ? m.Groups[1].Value.Trim() : s;
            if (t.Length > 24) t = t.Substring(0, 23) + "…";
            return t;
        }

        // 只能在主线程调用
        private void ApplyNow()
        {
            if (_pauseItem != null)
            {
                string hk = _hooks.HotkeyText != null ? _hooks.HotkeyText() : "";
                string tail = hk.Length > 0 ? "  (" + hk + ")" : "";
                _pauseItem.Text = (_hooks.IsPaused() ? L.T("恢复同步") : L.T("暂停同步")) + tail;
            }
            if (_autoItem != null) _autoItem.Checked = Autostart.IsEnabled;
            if (_guardItem != null) _guardItem.Checked = _hooks.GetGuardOn();
            if (_hpItems != null)
            {
                int m = _hooks.GetHeadphoneMode();
                for (int i = 0; i < _hpItems.Length; i++) _hpItems[i].Checked = (i == m);
            }
            if (_scaleItems != null && _hooks.GetScale != null)
            {
                double cur = _hooks.GetScale();
                for (int i = 0; i < _scaleItems.Length; i++)
                {
                    double v = _scaleItems[i].Tag is double ? (double)_scaleItems[i].Tag : -1;
                    _scaleItems[i].Checked = v > 0 && Math.Abs(v - cur) < 0.005;
                }
            }
            RefreshDynamic();
            ApplyTheme(false);
        }

        // ---------------- 主题 ----------------
        // 菜单跟"应用"主题，图标跟"任务栏"主题。force=true 用于菜单弹出前强制重刷。
        private void ApplyTheme(bool force)
        {
            bool dark = !Theme.AppLight;
            if (force || !_menuInit || dark != _menuDark)
            {
                _menuDark = dark;
                _menuInit = true;
                StyleMenu(_menu, dark);
            }
            UpdateIcon();
        }

        private void UpdateIcon()
        {
            UpdateIcon(false);
        }

        // force=true：即使算出来的状态和上次一样，也重新造一个图标塞给外壳。
        // 用于 30 秒自愈和「立即重绘图标」，能修复"外壳拿着旧句柄/没重绘"这类卡住的情况。
        private void UpdateIcon(bool force)
        {
            if (_icon == null) return;
            bool light = Theme.TaskbarLight;
            bool paused = _hooks.IsPaused();
            if (!force && _iconInit && light == _iconLight && paused == _iconPaused) return;

            bool changed = !_iconInit || light != _iconLight || paused != _iconPaused;
            _iconLight = light;
            _iconPaused = paused;
            _iconInit = true;
            _iconBuilds++;
            _iconAt = DateTime.Now;
            Icon old = _icon.Icon;
            _icon.Icon = TrayIcon.Build(light, paused);
            if (changed)
            {
                // 只在"该变"的时候记一笔：自愈重绘不刷日志
                Log.Write("托盘图标重绘：任务栏={0} 暂停={1}（注册表 SystemUsesLightTheme={2}）",
                    light ? "浅色" : "深色", paused ? "是" : "否", Theme.RawTaskbar);
            }
            if (old != null && !ReferenceEquals(old, SystemIcons.Application))
            {
                try { old.Dispose(); } catch { }
            }
        }

        private void StyleMenu(ToolStripDropDown m, bool dark)
        {
            try
            {
                if (dark)
                {
                    m.Renderer = new DarkMenuRenderer();
                    m.BackColor = DarkMenuColors.Bg;
                    m.ForeColor = DarkMenuColors.Fg;
                }
                else
                {
                    m.Renderer = new ToolStripProfessionalRenderer();
                    m.BackColor = SystemColors.Window;
                    m.ForeColor = SystemColors.ControlText;
                }
                foreach (ToolStripItem it in m.Items) StyleItem(it, dark);
            }
            catch { }
        }

        private void StyleItem(ToolStripItem it, bool dark)
        {
            it.BackColor = Color.Transparent;
            it.ForeColor = dark ? DarkMenuColors.Fg : SystemColors.ControlText;
            ToolStripMenuItem mi = it as ToolStripMenuItem;
            if (mi != null && mi.DropDown != null) StyleMenu(mi.DropDown, dark);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tick != null) { try { _tick.Stop(); _tick.Dispose(); } catch { } _tick = null; }
                if (_icon != null) { try { _icon.Visible = false; _icon.Dispose(); } catch { } _icon = null; }
                if (_menu != null) { try { _menu.Dispose(); } catch { } _menu = null; }
            }
            base.Dispose(disposing);
        }

        public void ShowToast(string title, string text)
        {
            try { _icon.ShowBalloonTip(2000, title, text, ToolTipIcon.None); } catch { }
        }
    }

    // ---------------- 全局热键 ----------------
    // 用消息专用窗口（HWND_MESSAGE）接 WM_HOTKEY：不占任务栏、不进 Alt-Tab，
    // 游戏全屏时也能收到（RegisterHotKey 是系统级注册，不依赖窗口焦点）
    public class HotKeyWindow : NativeWindow
    {
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_NOREPEAT = 0x4000;
        private const int ID = 0x4453;              // 'DS'

        public Action OnHotKey;
        public bool Registered;
        public string Caption = "DualSyncHotKey";   // 两个热键各用一个消息窗口，靠它区分

        public bool Register(uint modifiers, uint vk)
        {
            if (Registered) return true;
            try
            {
                if (Handle == IntPtr.Zero)
                {
                    CreateParams cp = new CreateParams();
                    cp.Caption = Caption;
                    cp.Parent = new IntPtr(-3);     // HWND_MESSAGE
                    CreateHandle(cp);
                }
                Registered = RegisterHotKey(Handle, ID, modifiers, vk);
                return Registered;
            }
            catch { return false; }
        }

        public void Unregister()
        {
            try { if (Handle != IntPtr.Zero && Registered) UnregisterHotKey(Handle, ID); } catch { }
            Registered = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == ID)
            {
                try { if (OnHotKey != null) OnHotKey(); } catch { }
                return;
            }
            base.WndProc(ref m);
        }

        public void Destroy()
        {
            try { Unregister(); if (Handle != IntPtr.Zero) DestroyHandle(); } catch { }
        }
    }

    // ---------------- 程序入口 ----------------
    public static class Program
    {
        public class Hooks
        {
            public Func<bool> IsPaused;
            public Action TogglePause;
            public Action ToggleAutostart;
            public Action OpenUi;
            public Action Quit;
            public Func<int> GetHeadphoneMode;
            public Action<int> SetHeadphoneMode;
            // 托盘扩展
            public Action RestoreDefaults;
            public Func<double> GetScale;
            public Action<double> SetScale;
            public Action OpenLog;
            public Action RepaintIcon;      // 无条件重画托盘图标（诊断面板用）
            public Func<string> HotkeyText;     // 例如 "Ctrl+Alt+P"，注册失败时为空
            // 默认设备守卫
            public Func<bool> GetGuardOn;
            public Action ToggleGuard;
            public Func<int> CurrentMode;               // 1=手柄是默认设备 0=外放 2=其它 -1=手柄不在
            public Func<int, string> SetMode;           // 1=用手柄听 0=切回外放
            public Func<string> PrefNameText;
            public Func<string> ToggleKeyText;
        }

        private static Config _cfg;
        private static SyncEngine _engine;
        private static DateTime _lastCfgLog = DateTime.MinValue;
        private static WebServer _server;
        private static string _exeDir, _dataDir, _cfgPath, _logPath, _lockPath, _portPath, _tokenPath;
        private static string _token = "";
        private static readonly DateTime _startTime = DateTime.Now;
        // CPU 采样：每 30 秒取一次进程 CPU 时间差（Windows 的 CPU 计时精度只有 15.6ms，
        // 10 秒窗口误差高达 ±50%，30 秒能压到 ±5%）。单轮耗时只能反映"墙钟"（含等音频服务），
        // 真实 CPU 占用必须从进程计时器算，两者差得很远，不能混为一谈
        private static double _cpuPct = -1;
        private static TimeSpan _cpuLast;
        private static DateTime _cpuAt = DateTime.MinValue;
        private static System.Threading.Timer _cpuTimer;
        private static System.Threading.Timer _logTimer;
        private static HotKeyWindow _hotkey;
        private static string _hotkeyKey = "";      // 实际注册成功的组合键名，空 = 没注册上

        // 候选快捷键：组合键可能已被别的程序占用（RegisterHotKey 返回 1409），
        // 所以按顺序试，用第一个能注册上的，并在界面/托盘里显示实际生效的那个，
        // 绝不静默失败
        private static readonly string[] HotkeyNames = { "Ctrl+Alt+P", "Ctrl+Alt+F10", "Ctrl+Shift+F10", "Ctrl+Alt+F9" };
        private static readonly uint[] HotkeyMods =
        {
            MOD_CONTROL | MOD_ALT | MOD_NOREPEAT,
            MOD_CONTROL | MOD_ALT | MOD_NOREPEAT,
            MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT,
            MOD_CONTROL | MOD_ALT | MOD_NOREPEAT
        };
        private static readonly uint[] HotkeyVks = { 0x50, 0x79, 0x79, 0x78 };
        private const uint MOD_CONTROL = 0x0002, MOD_ALT = 0x0001, MOD_SHIFT = 0x0004, MOD_NOREPEAT = 0x4000;

        // 第二个热键：在手柄与外放之间切默认播放设备（D 键，冲突时依次退）
        private static HotKeyWindow _hotkey2;
        private static string _hotkey2Key = "";
        private static readonly string[] ToggleKeyNames = { "Ctrl+Alt+D", "Ctrl+Shift+D", "Ctrl+Alt+F8", "Ctrl+Alt+F7" };
        private static readonly uint[] ToggleKeyMods =
        {
            MOD_CONTROL | MOD_ALT | MOD_NOREPEAT,
            MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT,
            MOD_CONTROL | MOD_ALT | MOD_NOREPEAT,
            MOD_CONTROL | MOD_ALT | MOD_NOREPEAT
        };
        private static readonly uint[] ToggleKeyVks = { 0x44, 0x44, 0x77, 0x76 };

        // 暂停/恢复：托盘菜单、热键、界面按钮共用一套逻辑
        private static void TogglePause()
        {
            if (_engine == null) return;
            _engine.Paused = !_engine.Paused;
            if (!_engine.Paused) _engine.ForceResync();
            Log.Write(_engine.Paused ? "已暂停同步" : "已恢复同步");
            if (_tray != null) _tray.Sync();
        }

        // 恢复出厂默认（唯一实现，界面 action 和托盘菜单都走这里）
        private static string RestoreDefaults()
        {
            Config d = Config.Default();
            d.Port = _cfg.Port;                       // 端口是运行参数，不能重置
            d.Autostart = Autostart.IsEnabled;        // 自启属于系统状态，不跟着重置
            _cfg = d;
            _engine.Cfg = d;
            _engine.ForceResync();
            Log.SetDisk(d.LogToDisk);
            Log.Verbose = d.Verbose;
            ApplyHotkeySetting();                     // 热键开关也跟着复位
            SaveConfig();
            if (_tray != null) _tray.Sync();
            Log.Write("已恢复默认设置");
            return d.ToJson();
        }

        // ---------------- 全局热键 ----------------
        private static void RegisterHotkey()
        {
            try
            {
                if (_hotkey == null)
                {
                    _hotkey = new HotKeyWindow();
                    _hotkey.OnHotKey = delegate { TogglePause(); };
                }
                if (_hotkey.Registered) { SyncHotkeyState(); return; }

                for (int i = 0; i < HotkeyNames.Length; i++)
                {
                    if (_hotkey.Register(HotkeyMods[i], HotkeyVks[i]))
                    {
                        _hotkeyKey = HotkeyNames[i];
                        SyncHotkeyState();
                        Log.Write("全局热键 {0} 已注册（暂停/恢复）", _hotkeyKey);
                        return;
                    }
                }
                _hotkeyKey = "";
                SyncHotkeyState();
                Log.Write("全局热键注册失败（候选组合都被占用），托盘和界面仍可暂停");
            }
            catch (Exception ex) { Log.Write("热键注册异常：{0}", ex.Message); }
        }

        private static void SyncHotkeyState()
        {
            if (_engine != null)
            {
                _engine.HotkeyOk = (_hotkey != null && _hotkey.Registered);
                _engine.HotkeyKey = _hotkeyKey;
            }
            if (_tray != null) _tray.Sync();
        }

        private static void ApplyHotkeySetting()
        {
            if (_cfg != null && _cfg.Hotkey) RegisterHotkey();
            else if (_hotkey != null)
            {
                _hotkey.Unregister();
                _hotkeyKey = "";
                SyncHotkeyState();
                Log.Write("全局热键已关闭");
            }

            if (_cfg != null && _cfg.ToggleKey) RegisterToggleHotkey();
            else if (_hotkey2 != null)
            {
                _hotkey2.Unregister();
                _hotkey2Key = "";
                SyncToggleState();
                Log.Write("切换默认设备的热键已关闭");
            }
        }

        // ---------------- 切换默认播放设备（热键 / 托盘 / 界面共用） ----------------
        private static void RegisterToggleHotkey()
        {
            try
            {
                if (_hotkey2 == null)
                {
                    _hotkey2 = new HotKeyWindow();
                    _hotkey2.Caption = "DualSyncToggleHotKey";
                    _hotkey2.OnHotKey = delegate { SwitchDefaultDevice(true); };
                }
                if (_hotkey2.Registered) { SyncToggleState(); return; }

                for (int i = 0; i < ToggleKeyNames.Length; i++)
                {
                    if (_hotkey2.Register(ToggleKeyMods[i], ToggleKeyVks[i]))
                    {
                        _hotkey2Key = ToggleKeyNames[i];
                        SyncToggleState();
                        Log.Write("全局热键 {0} 已注册（切换默认播放设备）", _hotkey2Key);
                        return;
                    }
                }
                _hotkey2Key = "";
                SyncToggleState();
                Log.Write("切换默认设备的热键注册失败（候选组合都被占用）");
            }
            catch (Exception ex) { Log.Write("热键注册异常：{0}", ex.Message); }
        }

        private static void SyncToggleState()
        {
            if (_engine != null)
            {
                _engine.ToggleKeyOk = (_hotkey2 != null && _hotkey2.Registered);
                _engine.ToggleKeyKey = _hotkey2Key;
            }
            if (_tray != null) _tray.Sync();
        }

        private static string SwitchDefaultDevice(bool toast)
        {
            if (_engine == null) return L.F("未就绪");
            return SetMode(_engine.DefaultKind() == 1 ? 0 : 1, toast);
        }

        // 一键开关：1=用手柄听（切默认设备 + 还原记忆音量） 0=切回外放
        private static string SetMode(int mode, bool toast)
        {
            if (_engine == null) return L.F("未就绪");
            string note = mode == 1 ? _engine.EarphoneOn() : _engine.EarphoneOff();
            Log.WriteRaw(note);
            if (toast && _tray != null) _tray.ShowToast("DualSync", note);
            if (_tray != null) _tray.Sync();
            return note;
        }
        private static FileStream _lock;
        private static Tray _tray;
        private static bool _silent;

        [STAThread]
        public static int Main(string[] args)
        {
            try { Application.EnableVisualStyles(); } catch { }
            // .NET 默认把线程池最小线程数设成 CPU 核数（这台 16 核），一次并发请求就能
            // 立刻铺出十几条常驻线程：实测空闲时线程数会从 13 涨到 23-25。本程序的 HTTP
            // 服务基本是"一次一个请求"的节奏，把下限压到 4 就够；真的并发上来了，
            // 线程池仍会按需增开，不会卡住请求。
            try { ThreadPool.SetMinThreads(4, 4); } catch { }

            _exeDir = Path.GetDirectoryName(Application.ExecutablePath);
            _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DualSync");
            _cfgPath = Path.Combine(_exeDir, "config.json");
            _logPath = Path.Combine(_dataDir, "app.log");
            _lockPath = Path.Combine(_dataDir, "app.lock");
            _portPath = Path.Combine(_dataDir, "port.txt");
            _tokenPath = Path.Combine(_dataDir, "token");
            MigrateLegacy();
            // 语言必须在第一行日志之前定下来，否则「进程已启动」永远按默认中文输出。
            // 此时 _cfg 还没加载（单实例探测在后面），ResolveLang 会临时从 config.json 读 lang。
            L.Cur = ResolveLang();
            Log.Init(_logPath);
            // 开机自启到底有没有被执行，只能靠这一行判断：后面任何一步（端口占用、
            // 单实例探测、启动界面失败）都可能直接 return 而什么都不留。
            Log.Write("进程已启动（参数：{0}）", args.Length == 0 ? "无" : string.Join(" ", args));

            foreach (string a in args)
            {
                string x = a.TrimStart('-').ToLowerInvariant();
                if (x == "silent") _silent = true;
                if (x == "uninstall") { DoUninstall(); return 0; }
                if (x == "purge") { return DoPurge(); }
                if (x == "help") { ShowHelp(); return 0; }
            }

            try { Directory.CreateDirectory(_dataDir); } catch { }

            // 已有实例在跑？先只看 port.txt，避免在副本目录里多写文件
            int existing = ProbePortFile();
            if (existing > 0)
            {
                if (!_silent) OpenUrl("http://127.0.0.1:" + existing + "/");
                return 0;
            }

            _cfg = LoadConfig();
            // 配置一读出来就套用日志开关：磁盘日志关掉时连 app.log 都不会被创建
            Log.ToDisk = _cfg.LogToDisk;
            Log.Verbose = _cfg.Verbose;

            // 旧版自启项会在 MigrateLegacy 里被清掉，这里按新路径补回来
            if (_legacyAutostart)
            {
                _cfg.Autostart = Autostart.Enable(Application.ExecutablePath);
                SaveConfig();
                Log.Write("已把旧版开机自启项迁移为 DualSync");
            }

            existing = ProbePortRange(_cfg.Port);
            if (existing > 0)
            {
                if (!_silent) OpenUrl("http://127.0.0.1:" + existing + "/");
                return 0;
            }

            // 抢占独占锁，防止两份同时跑（含被移动到别的目录的副本）
            try
            {
                _lock = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch
            {
                existing = FindExisting();
                if (existing > 0 && !_silent) OpenUrl("http://127.0.0.1:" + existing + "/");
                return 0;
            }

            // 自启开着就把两条通道都补齐（指向当前程序位置、缺一条就补上）
            if (Autostart.IsEnabled)
            {
                Autostart.Repair(Application.ExecutablePath);
                _cfg.Autostart = true;
            }
            else if (_cfg.Autostart)
            {
                // 配置里开着但快捷方式被删了 → 以实际状态为准
                _cfg.Autostart = false;
                SaveConfig();
            }

            string uiZh = LoadResource("ui.html");
            string uiEn = LoadResource("ui.en.html");
            _token = MakeToken();
            try { File.WriteAllText(_tokenPath, _token); } catch { }
            _server = new WebServer(uiZh, uiEn);
            _server.Token = _token;
            _server.Lang = ResolveLang();
            L.Cur = _server.Lang;
            if (!_server.Start(_cfg.Port))
            {
                MessageBox.Show(L.T("无法在本地端口启动设置界面（8791-8800 都被占用）。"), "DualSync");
                return 1;
            }
            _server.Handler = HandleApi;
            try { File.WriteAllText(_portPath, _server.Port.ToString()); } catch { }

            _engine = new SyncEngine();
            _engine.Cfg = _cfg;
            _engine.Start();
            _cpuTimer = new System.Threading.Timer(SampleCpu, null, 30000, 30000);
            // 日志攒在内存里等 500ms 合并，但如果之后没有新事件，最后几行会一直不落盘
            // （启动那几条就是这样丢的）。补一个 1 秒的兜底刷盘：没内容时只是一次长度判断
            _logTimer = new System.Threading.Timer(delegate { Log.Flush(); }, null, 1000, 1000);
            Log.Write("启动 v{0}  端口={1}  界面={2}  日志写盘={3}",
                      Version, _server.Port, "http://127.0.0.1:" + _server.Port + "/", Log.ToDisk ? "开" : "关");

            if (!_silent) OpenUrl("http://127.0.0.1:" + _server.Port + "/");

            Hooks hooks = new Hooks();
            hooks.IsPaused = delegate { return _engine.Paused; };
            hooks.TogglePause = delegate { TogglePause(); };
            hooks.ToggleAutostart = delegate
            {
                if (Autostart.IsEnabled) { Autostart.Disable(); _cfg.Autostart = false; }
                else { _cfg.Autostart = Autostart.Enable(Application.ExecutablePath); }
                SaveConfig();
            };
            hooks.OpenUi = delegate { OpenUrl("http://127.0.0.1:" + _server.Port + "/"); };
            hooks.Quit = delegate { Shutdown(); };
            hooks.RepaintIcon = delegate { if (_tray != null) _tray.RepaintIcon(); };
            hooks.GetHeadphoneMode = delegate { return _cfg.HeadphoneMode; };
            hooks.SetHeadphoneMode = delegate(int m)
            {
                _cfg.HeadphoneMode = (m < 0 ? 0 : (m > 2 ? 2 : m));
                SaveConfig();
                _engine.ForceResync();
                Log.Write("耳机模式切换为：{0}", new string[] { "自动", "强制静音", "关闭" }[_cfg.HeadphoneMode]);
            };
            hooks.RestoreDefaults = delegate { RestoreDefaults(); if (_tray != null) _tray.Sync(); };
            hooks.GetScale = delegate { return _cfg.Scale; };
            hooks.SetScale = delegate(double v)
            {
                _cfg.Scale = v < 0.1 ? 0.1 : (v > 4.0 ? 4.0 : v);
                SaveConfig();
                _engine.ForceResync();
                Log.Write("音量倍数改为 {0:0.0}x", _cfg.Scale);
                if (_tray != null) _tray.Sync();
            };
            hooks.OpenLog = delegate
            {
                Log.Flush();
                try
                {
                    if (Log.Exists) Process.Start("explorer.exe", "/select,\"" + _logPath + "\"");
                    else Process.Start("explorer.exe", "\"" + _dataDir + "\"");
                }
                catch { }
            };
            hooks.HotkeyText = delegate { return (_hotkey != null && _hotkey.Registered) ? _hotkeyKey : ""; };
            hooks.GetGuardOn = delegate { return _cfg.GuardOn; };
            hooks.ToggleGuard = delegate
            {
                _cfg.GuardOn = !_cfg.GuardOn;
                SaveConfig();
                _engine.ForceResync();
                Log.Write(_cfg.GuardOn ? "默认设备守卫已开启" : "默认设备守卫已关闭");
            };
            hooks.SetMode = delegate(int m) { return SetMode(m, true); };
            hooks.CurrentMode = delegate { return _engine.DefaultKind(); };
            hooks.PrefNameText = delegate { return _cfg.GuardPrefName; };
            hooks.ToggleKeyText = delegate { return (_hotkey2 != null && _hotkey2.Registered) ? _hotkey2Key : ""; };

            // 记忆到的手柄音量 → 防抖落盘（SaveConfig 内部已经 500ms 合并）
            _engine.MemoChanged = delegate { SaveConfig(); };

            if (_cfg.Hotkey || _cfg.ToggleKey) ApplyHotkeySetting();

            try
            {
                _tray = new Tray(hooks);
                Application.Run(_tray);
            }
            catch
            {
                // 无托盘环境（如无桌面会话）：只跑引擎
                try { Application.Run(); } catch { }
            }

            Shutdown();
            return 0;
        }

        private static void Shutdown()
        {
            try { if (_hotkey != null) { _hotkey.Destroy(); _hotkey = null; } } catch { }
            try { if (_hotkey2 != null) { _hotkey2.Destroy(); _hotkey2 = null; } } catch { }
            try { if (_logTimer != null) { _logTimer.Dispose(); _logTimer = null; } } catch { }
            try { if (_cpuTimer != null) { _cpuTimer.Dispose(); _cpuTimer = null; } } catch { }
            try { if (_engine != null) _engine.Stop(); } catch { }
            FlushConfig();      // 先落盘再释放单实例锁：清理进程是靠抢这把锁判断"可以删了"
            try { if (_server != null) _server.Stop(); } catch { }
            try { if (_tray != null) { _tray.Dispose(); } } catch { }
            try { if (File.Exists(_portPath)) File.Delete(_portPath); } catch { }
            try { if (File.Exists(_tokenPath)) File.Delete(_tokenPath); } catch { }
            // 日志必须在释放独占锁之前写完并关句柄：--purge 进程正是靠抢这把锁
            // 判断"可以删数据目录了"，此时目录里不能还有被占用的文件
            Log.Write("已退出");
            Log.Close();
            try { if (_lock != null) { _lock.Dispose(); _lock = null; } } catch { }
            try { Application.Exit(); } catch { }
        }

        private static void DoUninstall()
        {
            int p = FindExisting();
            if (p > 0) HttpPostJson("http://127.0.0.1:" + p + "/api/action",
                                    "{\"do\":\"quit\"}", ReadToken(), 1500);

            Autostart.Disable();
            DoPurge();

            MessageBox.Show(L.Pick(
                "已清理完成：\n\n" +
                "· 开机自启快捷方式已删除\n" +
                "· 运行数据目录已删除（%LOCALAPPDATA%\\DualSync）\n" +
                "· 同目录下的 config.json 已删除\n\n" +
                "剩下的只有这个 exe 本身，直接删掉即可。",

                "Cleanup complete:\n\n" +
                "- Autostart shortcut removed\n" +
                "- Data directory removed (%LOCALAPPDATA%\\DualSync)\n" +
                "- config.json removed\n\n" +
                "Only this exe remains — you can delete it directly."),
                "DualSync", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // 静默清理：等前一个实例释放锁后，删数据目录与配置
        private static int DoPurge()
        {
            for (int i = 0; i < 40; i++)
            {
                try
                {
                    using (FileStream fs = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) { }
                    break;
                }
                catch { Thread.Sleep(250); }
            }
            if (File.Exists(_cfgPath)) { try { File.Delete(_cfgPath); } catch { } }
            // 目录里可能还有日志/锁的句柄在关，多试几次
            for (int i = 0; i < 8; i++)
            {
                if (TryDeleteDir(_dataDir)) break;
                Thread.Sleep(250);
            }
            return 0;
        }

        private static bool TryDeleteDir(string dir)        {
            try
            {
                if (!Directory.Exists(dir)) return true;
                Directory.Delete(dir, true);
                return true;
            }
            catch { return false; }
        }

        private static void ShowHelp()
        {
            string tail = L.Pick(
                "  双击运行         启动并打开设置界面\n" +
                "  --silent         只启动，不开浏览器（自启用）\n" +
                "  --uninstall      关闭自启 + 清理全部数据\n\n" +
                "绿色运行：配置在 exe 同目录的 config.json，\n" +
                "开启开机自启后会写 HKCU\\...\\Run 与启动文件夹快捷方式，\n" +
                "可用 --uninstall 全部清理。移动文件夹后设置跟着走。",

                "  Double-click     Start and open the settings UI\n" +
                "  --silent         Start without opening a browser (autostart)\n" +
                "  --uninstall      Disable autostart and remove all data\n\n" +
                "Portable: settings live in config.json next to the exe.\n" +
                "Enabling autostart writes HKCU\\...\\Run and a Startup folder shortcut.\n" +
                "Use --uninstall to remove everything. Moving the folder keeps your settings.");
            MessageBox.Show("DualSync v" + Version + "\n\n" + tail, L.Pick("关于", "About"));
        }

        // ---------------- 从旧名字迁移 ----------------
        // 老版本叫 DualSenseSync（商标风险），数据目录与自启项都带旧名。
        // 首次以新名字启动时把数据目录搬过来、旧自启项清掉（随后按新路径重建）。
        private static bool _legacyAutostart;

        private static void MigrateLegacy()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string oldDir = Path.Combine(root, "DualSenseVolumeSync");
                if (Directory.Exists(oldDir))
                {
                    if (!Directory.Exists(_dataDir)) { try { Directory.Move(oldDir, _dataDir); } catch { } }
                    if (Directory.Exists(oldDir) && Directory.Exists(_dataDir))
                    {
                        try { Directory.Delete(oldDir, true); } catch { }
                    }
                }
            }
            catch { }

            try
            {
                string oldLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                                             "DualSense 音量同步.lnk");
                if (File.Exists(oldLnk)) { File.Delete(oldLnk); _legacyAutostart = true; }
            }
            catch { }
        }

        // ---------------- 配置读写 ----------------
        private static Config LoadConfig()
        {
            try
            {
                if (File.Exists(_cfgPath))
                {
                    string raw = File.ReadAllText(_cfgPath, Encoding.UTF8);
                    Config loaded = Config.FromJson(raw);
                    // 记下"磁盘上已经是什么"，避免启动后第一次 SaveConfig 又把同样的内容写一遍
                    try { _savedJson = loaded.ToJson(); } catch { }
                    return loaded;
                }
            }
            catch { }
            Config c = Config.Default();
            try { File.WriteAllText(_cfgPath, c.ToJson(), new UTF8Encoding(false)); } catch { }
            try { _savedJson = c.ToJson(); } catch { }
            return c;
        }

        // 配置写盘：内容没变就不写；短时间内的连续修改（拖滑块/曲线）合并成一次
        private static readonly object _saveLock = new object();
        private static string _savedJson;
        private static string _pendingJson;
        private static DateTime _lastSave = DateTime.MinValue;
        private static System.Threading.Timer _saveTimer;
        private static volatile bool _purged;   // 已进入卸载清理流程，不再写配置

        private static void SaveConfig()
        {
            string json;
            try { json = _cfg.ToJson(); } catch { return; }

            bool immediate;
            lock (_saveLock)
            {
                if (json == _savedJson) return;      // 与上次落盘内容一致，直接跳过
                _pendingJson = json;
                immediate = (DateTime.Now - _lastSave).TotalMilliseconds >= 500;
            }

            if (immediate) { FlushConfig(); return; }

            lock (_saveLock)
            {
                if (_saveTimer == null)
                    _saveTimer = new System.Threading.Timer(delegate { FlushConfig(); }, null, 600, Timeout.Infinite);
                else
                    _saveTimer.Change(600, Timeout.Infinite);
            }
        }

        private static void FlushConfig()
        {
            if (_purged) return;
            string json;
            lock (_saveLock)
            {
                json = _pendingJson;
                _pendingJson = null;
                if (json == null || json == _savedJson) return;
                _savedJson = json;
                _lastSave = DateTime.Now;
            }
            try { File.WriteAllText(_cfgPath, json, new UTF8Encoding(false)); }
            catch (Exception ex) { Log.Write("保存配置失败：{0}", ex.Message); }
        }

        // ---------------- 单实例 ----------------
        private static int ProbePortFile()
        {
            int port;
            try
            {
                if (File.Exists(_portPath) && int.TryParse(File.ReadAllText(_portPath).Trim(), out port))
                {
                    string body = HttpGet("http://127.0.0.1:" + port + "/api/ping", 400);
                    if (body != null && body.IndexOf("DualSync", StringComparison.Ordinal) >= 0) return port;
                }
            }
            catch { }
            return 0;
        }

        private static int ProbePortRange(int start)
        {
            for (int p = start; p < start + 10; p++)
            {
                string body = HttpGet("http://127.0.0.1:" + p + "/api/ping", 200);
                if (body != null && body.IndexOf("DualSync", StringComparison.Ordinal) >= 0) return p;
            }
            return 0;
        }

        private static int FindExisting()
        {
            int p = ProbePortFile();
            if (p > 0) return p;
            return _cfg != null ? ProbePortRange(_cfg.Port) : 0;
        }

        private static string HttpGet(string url, int timeoutMs)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null;            // 关键：绕开系统代理，否则 127.0.0.1 会被转发出去
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Method = "GET";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }

        private static void HttpPostJson(string url, string body, string token, int timeoutMs)
        {
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(body);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Headers["X-DualSync-Token"] = token;
                req.ContentLength = b.Length;
                using (Stream s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { }
            }
            catch { }
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { try { Process.Start(url); } catch { } }
        }

        private static string LoadResource(string name)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string n in asm.GetManifestResourceNames())
            {
                if (n.EndsWith(name, StringComparison.OrdinalIgnoreCase))
                {
                    using (Stream s = asm.GetManifestResourceStream(n))
                    using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
            return "<h1>UI resource missing</h1>";
        }

        // 版本号只有一个事实源：根目录 VERSION 文件，build.ps1 把它嵌成 version.txt 资源。
        // 程序、诊断、导出、关于框都从这里读，不再到处写死。
        public static string Version
        {
            get
            {
                try
                {
                    string s = LoadResource("version.txt");
                    if (!string.IsNullOrEmpty(s) && s.Length < 40) return s.Trim();
                }
                catch { }
                return "0.0.0";
            }
        }

        private static string MakeToken()
        {
            // 每次启动换一个，写操作必须携带；只存在本机数据目录里，不进 config、不上传
            return Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        }

        private static string ReadToken()
        {
            try { return File.ReadAllText(_tokenPath).Trim(); } catch { return ""; }
        }

        private static string ResolveLang()
        {
            string lang = _cfg != null ? _cfg.Lang : ReadLangFromDisk();
            if (lang == "zh" || lang == "en") return lang;
            try { return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "zh" : "en"; }
            catch { return "zh"; }
        }

        // 配置还没加载时的轻量探测：只读 config.json 的 lang，不创建文件、不写日志。
        // 让第一行启动日志就能用上用户固定过的语言，而不是等 WebServer 起来才生效。
        private static string ReadLangFromDisk()
        {
            try
            {
                if (!File.Exists(_cfgPath)) return "";
                Dictionary<string, string> d = Json.ParseObject(File.ReadAllText(_cfgPath, Encoding.UTF8));
                string v;
                if (d.TryGetValue("lang", out v) && (v == "zh" || v == "en")) return v;
            }
            catch { }
            return "";
        }

        // ---------------- API ----------------
        // ---------------- 诊断 ----------------
        // 进程 CPU 占比（单核百分比）。30 秒采样一次，读数滞后但准确，
        // 且不会被"本轮耗时"这类墙钟指标误导
        private static void SampleCpu(object _)
        {
            try
            {
                Process p = Process.GetCurrentProcess();
                p.Refresh();
                DateTime now = DateTime.Now;
                if (_cpuAt != DateTime.MinValue)
                {
                    double dt = (now - _cpuAt).TotalSeconds;
                    if (dt > 0.5)
                    {
                        double used = (p.TotalProcessorTime - _cpuLast).TotalSeconds;
                        _cpuPct = used / dt * 100.0;
                    }
                }
                _cpuLast = p.TotalProcessorTime;
                _cpuAt = now;
            }
            catch { }
        }

        // 一次性把「跑得怎么样」全打出来：进程资源、引擎状态、日志占用、所有渲染端点。
        // 端点列表尤其有用——换手柄时能直接看出正则该写什么。
        private static string DiagJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"app\":\"DualSync\",\"ver\":\"" + Version + "\"");
            sb.Append(",\"time\":").Append(Json.Str(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            sb.Append(",\"uptimeSec\":").Append((long)(DateTime.Now - _startTime).TotalSeconds);
            sb.Append(",\"pid\":").Append(Process.GetCurrentProcess().Id);

            // 进程资源
            try
            {
                Process p = Process.GetCurrentProcess();
                p.Refresh();
                sb.Append(",\"threads\":").Append(p.Threads.Count);
                sb.Append(",\"workMB\":").Append((p.WorkingSet64 / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture));
                sb.Append(",\"privMB\":").Append((p.PrivateMemorySize64 / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture));
                sb.Append(",\"cpuSec\":").Append(p.TotalProcessorTime.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture));
            }
            catch { }
            sb.Append(",\"cpuPct\":").Append(_cpuPct < 0 ? "-1" : _cpuPct.ToString("0.000", CultureInfo.InvariantCulture));
            // 托盘图标状态：排查"图标变黑/不跟着主题走"时看这四个值
            sb.Append(",\"icon\":").Append(_tray != null ? _tray.IconStateJson() : "null");
            // 自启两条通道的实际状态：排查"开机没起来"时先看这里
            sb.Append(",\"auto\":{\"lnk\":").Append(File.Exists(Autostart.ShortcutPath) ? "true" : "false")
              .Append(",\"run\":").Append(Json.Str(Autostart.RunValue))
              .Append(",\"target\":").Append(Json.Str(Autostart.CurrentTarget()))
              .Append(",\"exe\":").Append(Json.Str(Application.ExecutablePath)).Append("}");

            // 引擎
            sb.Append(",\"engine\":{");
            sb.Append("\"running\":").Append(_engine.Running ? "true" : "false");
            sb.Append(",\"paused\":").Append(_engine.Paused ? "true" : "false");
            sb.Append(",\"ticks\":").Append(_engine.Ticks);
            sb.Append(",\"tickUs\":").Append(_engine.TickUs.ToString("0.0", CultureInfo.InvariantCulture));
            sb.Append(",\"tickErrors\":").Append(_engine.TickErrors);
            sb.Append(",\"intervalMs\":").Append(_cfg.IntervalMs);
            // 占空比：本轮在一轮周期里占掉多少时间（含阻塞等待音频服务的时间）
            sb.Append(",\"dutyPct\":").Append((_engine.TickUs / (_cfg.IntervalMs * 10.0)).ToString("0.00", CultureInfo.InvariantCulture));
            sb.Append("}");

            // 设备
            sb.Append(",\"src\":{\"name\":").Append(Json.Str(_engine.SrcName))
              .Append(",\"vol\":").Append(_engine.SrcVol.ToString("0.###", CultureInfo.InvariantCulture))
              .Append(",\"mute\":").Append(_engine.SrcMute ? "true" : "false")
              .Append(",\"form\":").Append(_engine.SrcForm).Append("}");
            sb.Append(",\"ctl\":{\"name\":").Append(Json.Str(_engine.CtlName))
              .Append(",\"vol\":").Append(_engine.CtlVol.ToString("0.###", CultureInfo.InvariantCulture))
              .Append(",\"locked\":").Append(_engine.CtlLocked ? "true" : "false")
              .Append(",\"hpActive\":").Append(_engine.HpActive ? "true" : "false").Append("}");

            // 默认设备守卫
            sb.Append(",\"guard\":{\"on\":").Append(_cfg.GuardOn ? "true" : "false")
              .Append(",\"auto\":").Append(_cfg.GuardAuto ? "true" : "false")
              .Append(",\"prefName\":").Append(Json.Str(_engine.PrefName))
              .Append(",\"prefIsDefault\":").Append(_engine.PrefIsDefault ? "true" : "false")
              .Append(",\"last\":").Append(Json.Str(_engine.LastGuard)).Append("}");


            // 日志占用
            sb.Append(",\"log\":{\"toDisk\":").Append(Log.ToDisk ? "true" : "false")
              .Append(",\"verbose\":").Append(Log.Verbose ? "true" : "false")
              .Append(",\"bytes\":").Append(Log.FileBytes)
              .Append(",\"lines\":").Append(Log.FileLines)
              .Append(",\"maxBytes\":").Append(Log.MaxFileBytes)
              .Append(",\"path\":").Append(Json.Str(Log.FilePath)).Append("}");

            // 全部渲染端点 + 谁命中当前正则、谁是系统默认
            sb.Append(",\"endpoints\":[");
            try
            {
                IMMDeviceEnumerator en = AudioCore.NewEnumerator();
                string defId = AudioCore.GetDefaultId(en, ERole.eConsole);
                Regex rx = null;
                try { rx = new Regex(_cfg.Match, RegexOptions.IgnoreCase); } catch { }
                List<Endpoint> all = AudioCore.ListRender(en, 0x1);
                for (int i = 0; i < all.Count; i++)
                {
                    Endpoint e = all[i];
                    if (i > 0) sb.Append(",");
                    sb.Append("{\"name\":").Append(Json.Str(e.Name))
                      .Append(",\"vol\":").Append(e.Volume.ToString("0.###", CultureInfo.InvariantCulture))
                      .Append(",\"mute\":").Append(e.Mute ? "true" : "false")
                      .Append(",\"form\":").Append(AudioCore.GetFormFactor(en, e.Id))
                      .Append(",\"match\":").Append(rx != null && rx.IsMatch(e.Name ?? "") ? "true" : "false")
                      .Append(",\"default\":").Append(e.Id == defId ? "true" : "false")
                      .Append(",\"id\":").Append(Json.Str(e.Id)).Append("}");
                }
            }
            catch (Exception ex) { sb.Append("{\"error\":").Append(Json.Str(ex.Message)).Append("}"); }
            sb.Append("]");

            // 内存里的最近日志（与写不写盘无关）
            sb.Append(",\"logTail\":[");
            string[] tail = Log.Recent();
            for (int i = 0; i < tail.Length; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(Json.Str(tail[i]));
            }
            sb.Append("]}");
            return sb.ToString();
        }

        // 端点清单（界面选「首选设备」用）
        private static string DevicesJson()
        {
            StringBuilder sb = new StringBuilder();
            IMMDeviceEnumerator en = null;
            sb.Append("{\"ok\":true,\"endpoints\":[");
            try
            {
                en = AudioCore.NewEnumerator();
                string def = AudioCore.GetDefaultId(en, ERole.eConsole);
                Regex rx = null;
                try { rx = new Regex(_cfg.Match, RegexOptions.IgnoreCase); } catch { }
                List<Endpoint> all = AudioCore.ListRender(en, 0x1);
                for (int i = 0; i < all.Count; i++)
                {
                    Endpoint e = all[i];
                    if (i > 0) sb.Append(",");
                    sb.Append("{\"id\":").Append(Json.Str(e.Id))
                      .Append(",\"name\":").Append(Json.Str(e.Name))
                      .Append(",\"vol\":").Append(e.Volume.ToString("0.###", CultureInfo.InvariantCulture))
                      .Append(",\"form\":").Append(AudioCore.GetFormFactor(en, e.Id))
                      .Append(",\"match\":").Append(rx != null && rx.IsMatch(e.Name ?? "") ? "true" : "false")
                      .Append(",\"default\":").Append(e.Id == def ? "true" : "false").Append("}");
                }
            }
            catch (Exception ex) { sb.Append("{\"error\":").Append(Json.Str(ex.Message)).Append("}"); }
            sb.Append("]}");
            return sb.ToString();
        }

        private static string HandleApi(string method, string path, string body)
        {
            try
            {
                string route = path;
                string query = "";
                int qm = route.IndexOf('?');
                if (qm >= 0) { query = route.Substring(qm + 1); route = route.Substring(0, qm); }

                if (route == "/api/ping") return "{\"app\":\"DualSync\",\"ver\":\"" + Version + "\"}";
                if (route == "/api/state") return _engine.StateJson();
                // 供界面下拉框用的端点清单（只在用户打开/刷新时请求一次）
                if (route == "/api/devices") return DevicesJson();

                if (route == "/api/diag" || route == "/api/diag/export") return DiagJson();

                // 导出：把当前配置拼成一个带标识的文件（导入时用它判断来源）
                if (route == "/api/config/export")
                {
                    string cfg = _cfg.ToJson();
                    return "{\"app\":\"DualSync\",\"ver\":\"" + Version + "\"," + cfg.Substring(1);
                }

                if (route == "/api/config" && method == "POST")
                {
                    Config c = Config.FromJson(body);
                    Config old = _cfg;
                    bool autoChanged = (c.Autostart != Autostart.IsEnabled);

                    c.Port = _cfg.Port;
                    // 记忆值是服务端自己学出来的，界面从不下发；不保留就会被每次改设置清掉
                    c.CtlMemo = _cfg.CtlMemo;
                    // 首选设备同理：界面只有在「手动指定」时才带这个字段
                    Dictionary<string, string> sent = Json.ParseObject(body);
                    if (!sent.ContainsKey("guardPref"))
                    {
                        c.GuardPref = _cfg.GuardPref;
                        c.GuardPrefName = _cfg.GuardPrefName;
                    }
                    _cfg = c;
                    _engine.Cfg = c;
                    _engine.ForceResync();

                    // 日志开关：写盘开关要立刻作用于文件句柄，不能等下一轮
                    if (c.LogToDisk != Log.ToDisk) Log.SetDisk(c.LogToDisk);
                    Log.Verbose = c.Verbose;
                    if (c.Hotkey != old.Hotkey || c.ToggleKey != old.ToggleKey) ApplyHotkeySetting();

                    if (autoChanged)
                    {
                        if (c.Autostart) c.Autostart = Autostart.Enable(Application.ExecutablePath);
                        else { Autostart.Disable(); c.Autostart = false; }
                    }
                    SaveConfig();
                    if (_tray != null) _tray.Sync();
                    // 拖动曲线/滑块会连续下发几十次，只在"真正换了项目"或距上次超过 1.2 秒时记日志
                    bool shapeOnly = (Math.Abs(old.Scale - c.Scale) > 1e-6 || old.CurveOn != c.CurveOn ||
                                      old.Curve != c.Curve) &&
                                     old.IntervalMs == c.IntervalMs && old.Match == c.Match &&
                                     old.Enforce == c.Enforce && old.MuteSync == c.MuteSync &&
                                     old.HeadphoneMode == c.HeadphoneMode;
                    if (!shapeOnly || Log.Verbose || (DateTime.Now - _lastCfgLog).TotalMilliseconds > 1200)
                    {
                        _lastCfgLog = DateTime.Now;
                        Log.Write("设置已应用：倍数 {0:0.0}x  曲线 {1}  间隔 {2}ms  防篡改 {3}",
                            c.Scale, c.CurveOn ? "自定义" : "线性", c.IntervalMs, c.Enforce ? "开" : "关");
                    }
                    return "{\"ok\":true,\"cfg\":" + c.ToJson() + "}";
                }

                // 手动模式：直接把指定端点的音量写成给定值（不经过曲线/倍数映射）
                if (route == "/api/manual" && method == "POST")
                {
                    Dictionary<string, string> d = Json.ParseObject(body);
                    string id, vs;
                    if (!d.TryGetValue("id", out id) || string.IsNullOrEmpty(id))
                        return "{\"ok\":false,\"error\":" + Json.Str(L.F("缺少设备 id")) + "}";
                    double v;
                    if (!d.TryGetValue("vol", out vs) ||
                        !double.TryParse(vs, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                        return "{\"ok\":false,\"error\":" + Json.Str(L.F("音量无效")) + "}";

                    IMMDeviceEnumerator en = AudioCore.NewEnumerator();
                    bool ok = AudioCore.SetVolume(en, id, (float)v);
                    float now = AudioCore.GetVolume(en, id);

                    // 调的就是同步目标、而且自动同步还在跑 → 150ms 内会被写回去，先暂停
                    if (ok && _engine != null && id == _engine.CtlId &&
                        _engine.SrcId != _engine.CtlId && !_engine.Paused)
                    {
                        _engine.Paused = true;
                        if (_tray != null) _tray.Sync();
                        Log.Write("手动调节手柄音量，已自动暂停自动同步");
                    }
                    return "{\"ok\":" + (ok ? "true" : "false") + ",\"vol\":" +
                           now.ToString("0.###", CultureInfo.InvariantCulture) + "}";
                }

                if (route == "/api/action")
                {
                    string what = "";
                    if (body != null && body.Trim().Length > 0)
                    {
                        Dictionary<string, string> d = Json.ParseObject(body);
                        d.TryGetValue("do", out what);
                    }
                    if (string.IsNullOrEmpty(what))
                    {
                        int i = query.IndexOf("do=");
                        if (i >= 0)
                        {
                            what = query.Substring(i + 3);
                            int amp = what.IndexOf('&');
                            if (amp >= 0) what = what.Substring(0, amp);
                        }
                    }
                    if (what == null) what = "";

                    Log.V("动作：{0}", what);
                    if (what == "setlang")
                    {
                        Dictionary<string, string> dl = Json.ParseObject(body ?? "");
                        string l;
                        dl.TryGetValue("lang", out l);
                        if (l != "zh" && l != "en") l = (ResolveLang() == "zh" ? "en" : "zh");
                        _cfg.Lang = l;
                        _server.Lang = ResolveLang();
                        L.Cur = _server.Lang;
                        SaveConfig();
                        if (_tray != null) _tray.ApplyLanguage();
                        Log.Write("界面语言切换为：{0}", _server.Lang);
                        return "{\"ok\":true,\"lang\":\"" + _server.Lang + "\"}";
                    }
                    if (what == "pause") { _engine.Paused = true; Log.Write("已暂停同步"); }
                    else if (what == "resume") { _engine.Paused = false; _engine.ForceResync(); Log.Write("已恢复同步"); }
                    else if (what == "resync") { _engine.ForceResync(); Log.Write("手动触发重新同步"); }
                    else if (what == "defaults")
                    {
                        return "{\"ok\":true,\"cfg\":" + RestoreDefaults() + "}";
                    }
                    else if (what == "reprobe") { _engine.ForceResync(); Log.Write("强制重新枚举音频端点"); }
                    else if (what == "switchdefault") { return "{\"ok\":true,\"note\":" + Json.Str(SwitchDefaultDevice(false)) + "}"; }
                    else if (what == "earphone-on") { return "{\"ok\":true,\"note\":" + Json.Str(SetMode(1, false)) + "}"; }
                    else if (what == "earphone-off") { return "{\"ok\":true,\"note\":" + Json.Str(SetMode(0, false)) + "}"; }
                    else if (what == "guardcheck") { return "{\"ok\":true,\"note\":" + Json.Str(_engine.GuardCheckNow()) + "}"; }
                    else if (what == "repainticon")
                    {
                        if (_tray != null) _tray.RepaintIcon();
                        Log.Write("手动重绘托盘图标（任务栏={0}）", Theme.TaskbarLight ? "浅色" : "深色");
                        return "{\"ok\":true,\"note\":" + Json.Str(L.F("已重绘")) + ",\"icon\":" + (_tray != null ? _tray.IconStateJson() : "null") + "}";
                    }
                    else if (what == "flushlog") { Log.Flush(); }
                    else if (what == "autostart-on") { _cfg.Autostart = Autostart.Enable(Application.ExecutablePath); SaveConfig(); }
                    else if (what == "autostart-off") { Autostart.Disable(); _cfg.Autostart = false; SaveConfig(); }
                    else if (what == "openlog")
                    {
                        Log.Flush();
                        // 关掉磁盘日志时文件可能不存在，退回到数据目录
                        try
                        {
                            if (Log.Exists) Process.Start("explorer.exe", "/select,\"" + _logPath + "\"");
                            else Process.Start("explorer.exe", "\"" + _dataDir + "\"");
                        }
                        catch { }
                    }
                    else if (what == "quit") { ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(300); Shutdown(); }); }
                    else if (what == "uninstall")
                    {
                        Autostart.Disable();
                        _cfg.Autostart = false;
                        SaveConfig();
                        _purged = true;         // 之后的 Shutdown 不要再把 config.json 写回来
                        Log.Write("开始清理");
                        try
                        {
                            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--purge");
                            psi.UseShellExecute = false;
                            psi.CreateNoWindow = true;
                            Process.Start(psi);
                        }
                        catch { }
                        ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(400); Shutdown(); });
                    }
                    else return "{\"ok\":false,\"error\":\"unknown action\"}";

                    if (_tray != null) _tray.Sync();
                    return "{\"ok\":true}";
                }

                return "{\"ok\":false,\"error\":\"not found\"}";
            }
            catch (Exception ex) { return "{\"ok\":false,\"error\":" + Json.Str(ex.Message) + "}"; }
        }
    }
}

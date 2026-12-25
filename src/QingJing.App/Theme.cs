using System;
using System.Drawing;
using Microsoft.Win32;

namespace QingJing.App
{
    /// <summary>
    /// Windows 11 Fluent 风格配色（浅色/深色）。
    /// 中性灰背景、白色/深灰卡片、细分隔线与系统蓝强调色；整体克制、清晰、易读。
    /// </summary>
    public class Palette
    {
        public bool IsDark;
        public Color Sidebar1, Sidebar2, SidebarBorder, SidebarActive;
        public Color Bg1, Bg2, WindowBorder;
        public Color Card, CardAlt, CardHover, CardBorder, CardBorderHover, Divider;
        public Color TextPrimary, TextSecondary, TextTertiary, TextOnAccent, TextDisabled;
        public Color Accent, AccentHover, AccentPressed, AccentSoft, AccentSoft2, AccentBorder;
        public Color Success, SuccessSoft, Warning, WarningSoft, Danger, DangerSoft, DangerText;
        public Color Track, TrackSoft, SwitchOff;
        public Color Glow1, Glow2;
        public Color[] TileBg;
        public Color[] TileFg;
        public Color Overlay;
        public Color Shadow;
        public Color ModalBg;
        public Color InputBg;
        public Color TrafficRed, TrafficYellow, TrafficGreen, TrafficSymbol;

        public static Color Hex(string hex)
        {
            return ColorTranslator.FromHtml(hex);
        }

        public static Palette Light()
        {
            Palette p = new Palette();
            p.IsDark = false;
            // 窗口与导航区：Windows 11 中性浅灰（纯色，不再使用渐变）
            p.Bg1 = Hex("#F3F3F3");
            p.Bg2 = Hex("#F3F3F3");
            p.WindowBorder = Hex("#DADADA");
            p.Sidebar1 = Hex("#F3F3F3");
            p.Sidebar2 = Hex("#F3F3F3");
            p.SidebarBorder = Hex("#E5E5E5");
            p.SidebarActive = Hex("#E7E7E7");
            // 卡片
            p.Card = Hex("#FFFFFF");
            p.CardAlt = Hex("#FAFAFA");
            p.CardHover = Hex("#FCFCFC");
            p.CardBorder = Hex("#E2E2E2");
            p.CardBorderHover = Hex("#C8C8C8");
            p.Divider = Hex("#EAEAEA");
            // 文本
            p.TextPrimary = Hex("#1A1A1A");
            p.TextSecondary = Hex("#5D5D5D");
            p.TextTertiary = Hex("#6F6F6F");
            p.TextOnAccent = Hex("#FFFFFF");
            p.TextDisabled = Hex("#A6A6A6");
            // 强调色：Windows 11 系统蓝
            p.Accent = Hex("#0067C0");
            p.AccentHover = Hex("#005FB8");
            p.AccentPressed = Hex("#005A9E");
            p.AccentSoft = Hex("#E5F1FB");
            p.AccentSoft2 = Hex("#D3E8FA");
            p.AccentBorder = Hex("#9CC5E8");
            // 语义色
            p.Success = Hex("#0F7B0F");
            p.SuccessSoft = Hex("#DFF6DD");
            p.Warning = Hex("#9D5D00");
            p.WarningSoft = Hex("#FFF4CE");
            p.Danger = Hex("#C42B1C");
            p.DangerSoft = Hex("#FDE7E9");
            p.DangerText = Hex("#A80000");
            p.Track = Hex("#E0E0E0");
            p.TrackSoft = Hex("#F0F0F0");
            p.SwitchOff = Hex("#C5C5C5");
            // 关闭 macOS 式光晕
            p.Glow1 = Color.FromArgb(0, 243, 243, 243);
            p.Glow2 = Color.FromArgb(0, 243, 243, 243);
            p.Overlay = Color.FromArgb(96, 0, 0, 0);
            p.Shadow = Color.FromArgb(16, 0, 0, 0);
            p.ModalBg = Hex("#FFFFFF");
            p.InputBg = Hex("#F5F5F5");
            p.TileBg = new Color[]
            {
                Hex("#E5F1FB"), // 系统临时文件：蓝
                Hex("#DFF6DD"), // 用户临时文件：绿
                Hex("#EDE7F6"), // 浏览器缓存：紫
                Hex("#FFF4CE"), // 缩略图缓存：黄
                Hex("#EEEEEE"), // 日志文件：灰
                Hex("#DDF3F2"), // 更新残留：青
                Hex("#FDE7E9")  // 回收站：红
            };
            p.TileFg = new Color[]
            {
                Hex("#0067C0"),
                Hex("#0F7B0F"),
                Hex("#6B3FA0"),
                Hex("#9D5D00"),
                Hex("#5D5D5D"),
                Hex("#038387"),
                Hex("#C42B1C")
            };
            p.TrafficRed = Hex("#FF5F57");
            p.TrafficYellow = Hex("#FEBC2E");
            p.TrafficGreen = Hex("#28C840");
            p.TrafficSymbol = Color.FromArgb(120, 0, 0, 0);
            return p;
        }

        public static Palette Dark()
        {
            Palette p = new Palette();
            p.IsDark = true;
            p.Bg1 = Hex("#202020");
            p.Bg2 = Hex("#202020");
            p.WindowBorder = Hex("#383838");
            p.Sidebar1 = Hex("#202020");
            p.Sidebar2 = Hex("#202020");
            p.SidebarBorder = Hex("#2E2E2E");
            p.SidebarActive = Hex("#2E2E2E");
            p.Card = Hex("#2B2B2B");
            p.CardAlt = Hex("#262626");
            p.CardHover = Hex("#323232");
            p.CardBorder = Hex("#3A3A3A");
            p.CardBorderHover = Hex("#5A5A5A");
            p.Divider = Hex("#343434");
            p.TextPrimary = Hex("#FFFFFF");
            p.TextSecondary = Hex("#C8C8C8");
            p.TextTertiary = Hex("#B0B0B0");
            p.TextOnAccent = Hex("#0A1A24");
            p.TextDisabled = Hex("#6A6A6A");
            p.Accent = Hex("#60CDFF");
            p.AccentHover = Hex("#7BD4FF");
            p.AccentPressed = Hex("#4CC2F1");
            p.AccentSoft = Hex("#1E3A4C");
            p.AccentSoft2 = Hex("#27495E");
            p.AccentBorder = Hex("#3C6E8F");
            p.Success = Hex("#6CCB5F");
            p.SuccessSoft = Hex("#1E3A1E");
            p.Warning = Hex("#F2C97D");
            p.WarningSoft = Hex("#3E3416");
            p.Danger = Hex("#FF99A4");
            p.DangerSoft = Hex("#442726");
            p.DangerText = Hex("#FFB3BA");
            p.Track = Hex("#3A3A3A");
            p.TrackSoft = Hex("#2A2A2A");
            p.SwitchOff = Hex("#4D4D4D");
            p.Glow1 = Color.FromArgb(0, 32, 32, 32);
            p.Glow2 = Color.FromArgb(0, 32, 32, 32);
            p.Overlay = Color.FromArgb(130, 0, 0, 0);
            p.Shadow = Color.FromArgb(80, 0, 0, 0);
            p.ModalBg = Hex("#2B2B2B");
            p.InputBg = Hex("#2A2A2A");
            p.TileBg = new Color[]
            {
                Hex("#1B3A52"),
                Hex("#1E3A1E"),
                Hex("#33264D"),
                Hex("#3E3416"),
                Hex("#333333"),
                Hex("#1B3636"),
                Hex("#442726")
            };
            p.TileFg = new Color[]
            {
                Hex("#7CC7FF"),
                Hex("#6CCB5F"),
                Hex("#C7A8FF"),
                Hex("#F2C97D"),
                Hex("#C8C8C8"),
                Hex("#5DD3D0"),
                Hex("#FF99A4")
            };
            p.TrafficRed = Hex("#FF5F57");
            p.TrafficYellow = Hex("#FEBC2E");
            p.TrafficGreen = Hex("#28C840");
            p.TrafficSymbol = Color.FromArgb(120, 0, 0, 0);
            return p;
        }

        public Color TileBgFor(int index)
        {
            if (TileBg == null || TileBg.Length == 0) return AccentSoft;
            return TileBg[((index % TileBg.Length) + TileBg.Length) % TileBg.Length];
        }

        public Color TileFgFor(int index)
        {
            if (TileFg == null || TileFg.Length == 0) return Accent;
            return TileFg[((index % TileFg.Length) + TileFg.Length) % TileFg.Length];
        }
    }

    /// <summary>
    /// 全局界面缩放口径：
    /// 1) 100% DPI 下也按 1.45 倍绘制，保证大屏笔记本上看起来足够大；
    /// 2) 窗口越大（尤其是最大化 / 全屏）自动进一步提高缩放，逻辑视口最多约 1280×780，
    ///    这样全屏时字体和卡片会同步变大，而不是把界面摊得又稀又小。
    /// </summary>
    public static class UiMetrics
    {
        public const float MinScale = 1.45f;
        public const float MaxLogicalWidth = 1280f;
        public const float MaxLogicalHeight = 780f;

        /// <summary>
        /// 用户可选的「界面文字倍率」（标准/大/更大）。倍率是相对旧版稳定字号基准的微调：
        /// 旧版布局按原字号校准，过大的默认倍率会导致卡片文字被省略或挤压，因此保守取值。
        /// 该值只作用于文字，不影响命中区域坐标。
        /// </summary>
        private static float _userFontScale = 1.03f;
        public static float UserFontScale
        {
            get { return _userFontScale; }
            set { _userFontScale = value > 0.75f && value < 1.25f ? value : 1.03f; }
        }
        public static string FontScaleMode { get; private set; }

        public static float FontScaleFor(string mode)
        {
            if (mode == "large") return 1.03f;
            if (mode == "xlarge") return 1.10f;
            return 0.94f;
        }

        public static void SetFontScale(string mode)
        {
            string m = (mode == "large" || mode == "xlarge") ? mode : "normal";
            FontScaleMode = m;
            _userFontScale = FontScaleFor(m);
        }

        public static float ScaleForDpi(int dpi)
        {
            float s = dpi / 96f;
            if (s < MinScale) s = MinScale;
            return s;
        }

        public static float ComputeScale(int dpi, float clientWidth, float clientHeight)
        {
            float s = ScaleForDpi(dpi);
            if (clientWidth > 0)
            {
                float sw = clientWidth / MaxLogicalWidth;
                if (sw > s) s = sw;
            }
            if (clientHeight > 0)
            {
                float sh = clientHeight / MaxLogicalHeight;
                if (sh > s) s = sh;
            }
            if (s > 3.2f) s = 3.2f;
            return s;
        }
    }

    public static class ThemeManager
    {
        public static bool IsSystemDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) == 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static string Resolve(string setting)
        {
            if (setting == "dark") return "dark";
            if (setting == "light") return "light";
            return IsSystemDark() ? "dark" : "light";
        }

        public static Palette PaletteFor(string resolved)
        {
            return resolved == "dark" ? Palette.Dark() : Palette.Light();
        }
    }
}
using System;
using System.Globalization;

namespace QingJing.Core
{
    public static class Fmt
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Bytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes.ToString(Inv) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return (kb < 10 ? kb.ToString("0.0", Inv) : kb.ToString("0", Inv)) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return (mb < 10 ? mb.ToString("0.00", Inv) : mb.ToString("0.0", Inv)) + " MB";
            double gb = mb / 1024.0;
            if (gb < 1024) return (gb < 10 ? gb.ToString("0.00", Inv) : gb.ToString("0.0", Inv)) + " GB";
            double tb = gb / 1024.0;
            return tb.ToString("0.00", Inv) + " TB";
        }

        public static string BytesShort(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes.ToString(Inv) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0", Inv) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return (mb < 100 ? mb.ToString("0.0", Inv) : mb.ToString("0", Inv)) + " MB";
            double gb = mb / 1024.0;
            return (gb < 100 ? gb.ToString("0.00", Inv) : gb.ToString("0.0", Inv)) + " GB";
        }

        public static string Count(int count)
        {
            return count.ToString("N0", Inv);
        }

        public static string Percent(double ratio)
        {
            if (double.IsNaN(ratio) || double.IsInfinity(ratio)) return "0%";
            return Math.Max(0, Math.Min(999, ratio * 100.0)).ToString("0", Inv) + "%";
        }

        public static string FriendlyTime(string stored)
        {
            DateTime t;
            if (!DateTime.TryParseExact(stored, "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out t))
            {
                return string.IsNullOrEmpty(stored) ? "时间未知" : stored;
            }
            DateTime now = DateTime.Now;
            if (t.Year == now.Year) return t.ToString("M月d日 HH:mm", Inv);
            return t.ToString("yyyy年M月d日 HH:mm", Inv);
        }

        public static string FriendlyTime(DateTime t)
        {
            return FriendlyTime(t.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        }

        public static string Elide(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= max) return text;
            return text.Substring(0, Math.Max(0, max - 1)) + "…";
        }
    }
}
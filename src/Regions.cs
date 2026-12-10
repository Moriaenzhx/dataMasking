using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace ScreenPrivacy
{
    internal enum FieldKind { Number, Text, Manual }
    internal enum Method { RandomDigits, Substitute, Cover }

    internal sealed class DigitAliases : IDisposable
    {
        private readonly RandomNumberGenerator random = RandomNumberGenerator.Create();
        private readonly byte[] buffer = new byte[128];
        private int position = 128;
        private static readonly Regex Letters = new Regex(@"[\p{L}\p{M}]+", RegexOptions.Compiled);
        private static readonly Regex CalendarDate = new Regex(
            @"(?<![0-9])(?<y>[0-9]{4})(?<a>[-./·年])(?<m>[0-9]{1,2})(?<b>[-./·月])(?<d>[0-9]{1,2})(?![0-9])");
        private static readonly Regex ClockTime = new Regex(
            @"(?<![0-9])(?<h>[0-9]{1,2}):(?<m>[0-9]{2})(?::(?<s>[0-9]{2}))?(?![0-9])");
        private static readonly HashSet<string> Units = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "元", "万元", "亿元", "万", "亿", "千", "人", "人次", "万人", "位", "个", "台", "辆", "户",
            "次", "件", "单", "笔", "套", "家", "座", "吨", "米", "千米", "公里", "平方米", "平方公里",
            "年", "月", "日", "天", "时", "分", "秒", "小时", "分钟", "秒钟", "度", "倍", "页",
            "ms", "s", "min", "h", "km", "m", "cm", "mm", "kg", "g", "t", "L", "mL",
            "kW", "kWh", "MW", "W", "GB", "MB", "KB", "TB", "Mbps", "Gbps", "Hz",
            "K", "M", "B", "CNY", "RMB", "USD", "EUR", "C", "F"
        };

        internal static bool IsUnit(string text) { return Units.Contains(text); }

        private int Choose(int count)
        {
            byte value;
            int limit = 256 - 256 % count;
            do
            {
                if (position == buffer.Length) { random.GetBytes(buffer); position = 0; }
                value = buffer[position++];
            } while (value >= limit);
            return value % count;
        }

        private int OtherDigit(int old)
        {
            int n = Choose(9);
            return n >= old ? n + 1 : n;
        }

        internal string Create(string original)
        {
            // A mixed identifier can carry a sensitive prefix as well as digits.
            string safe = Letters.Replace(original, delegate(Match m)
            {
                if (IsUnit(m.Value)) return m.Value;
                return new string(m.Value[0] < 128 ? 'X' : '某', m.Length);
            });
            // The Chinese recognizer commonly returns full-width punctuation and a middle dot for a decimal point.
            safe = safe.Replace('，', ',').Replace('．', '.').Replace('％', '%').Replace('：', ':');
            safe = Regex.Replace(safe, @"(?<=[A-Za-z])·(?=\d)", "-");
            var result = new StringBuilder(safe.Length);
            foreach (char c in safe)
            {
                int old = CharUnicodeInfo.GetDecimalDigitValue(c);
                result.Append(old < 0 ? c : (char)(c - old + OtherDigit(old)));
            }
            foreach (Match date in CalendarDate.Matches(safe))
            {
                var parts = date.Groups;
                int y = Int32.Parse(parts["y"].Value), m = Int32.Parse(parts["m"].Value), d = Int32.Parse(parts["d"].Value);
                if (y < 1 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) continue;
                y = ReplaceWithin(result, parts["y"], 1900, 2099);
                m = ReplaceWithin(result, parts["m"], 1, 12);
                ReplaceWithin(result, parts["d"], 1, DateTime.DaysInMonth(y, m));
                if (parts["a"].Value == "·") result[parts["a"].Index] = '-';
                if (parts["b"].Value == "·") result[parts["b"].Index] = '-';
            }
            foreach (Match time in ClockTime.Matches(safe))
            {
                var parts = time.Groups;
                if (Int32.Parse(parts["h"].Value) > 23 || Int32.Parse(parts["m"].Value) > 59 ||
                    parts["s"].Success && Int32.Parse(parts["s"].Value) > 59) continue;
                ReplaceWithin(result, parts["h"], 0, 23);
                ReplaceWithin(result, parts["m"], 0, 59);
                if (parts["s"].Success) ReplaceWithin(result, parts["s"], 0, 59);
            }
            return Regex.Replace(result.ToString(), @"(?<=\d)·(?=\d)", ".");
        }

        private int ReplaceWithin(StringBuilder output, Group original, int min, int max)
        {
            var valid = new List<string>();
            for (int value = min; value <= max; value++)
            {
                var digits = value.ToString("D" + original.Length, CultureInfo.InvariantCulture);
                if (digits.Length != original.Length) continue;
                int i = 0;
                while (i < digits.Length && digits[i] != original.Value[i]) i++;
                if (i == digits.Length) valid.Add(digits);
            }
            if (valid.Count == 0)
            {
                // A historical year may share a digit with every year in the preferred range.
                if (output[original.Index] == '0') output[original.Index] = original.Value[0] == '1' ? '2' : '1';
                return Int32.Parse(output.ToString(original.Index, original.Length));
            }
            string chosen = valid[Choose(valid.Count)];
            for (int i = 0; i < chosen.Length; i++) output[original.Index + i] = chosen[i];
            return Int32.Parse(chosen);
        }
        public void Dispose() { random.Dispose(); }
    }

    internal sealed class Field : INotifyPropertyChanged
    {
        private bool enabled = true;
        private Method? methodOverride;
        private string displayText;
        internal Int32Rect Ink { get; private set; }
        internal Int32Rect Bounds { get; private set; }
        internal FieldKind Kind { get; private set; }
        internal string Alias { get; set; }
        internal bool ManuallyAdded { get; set; }
        internal Color Background { get; private set; }
        internal Color Foreground { get; private set; }
        public string Original { get; private set; }
        public string DisplayText { get { return displayText ?? Original; } }
        internal void ShowText(string value)
        {
            if (displayText == value) return;
            displayText = value;
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs("DisplayText"));
        }
        internal Method Resolve(Method numbers, Method words)
        {
            return Kind == FieldKind.Manual ? Method.Cover : Override ?? (Kind == FieldKind.Number ? numbers : words);
        }
        internal string Label(Method method, string substitute)
        {
            return method == Method.Cover ? null : method == Method.RandomDigits ? Alias : substitute;
        }
        public string Category
        {
            get { return Kind == FieldKind.Number ? "数字" : Kind == FieldKind.Text ? "文字" : "手动"; }
        }
        public string Badge
        {
            get
            {
                if (methodOverride == Method.Cover) return "遮盖";
                if (methodOverride == Method.Substitute) return "替换";
                if (methodOverride == Method.RandomDigits) return "改数";
                return Category;
            }
        }
        internal Method? Override
        {
            get { return methodOverride; }
            set
            {
                if (methodOverride == value) return;
                methodOverride = value;
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs("Badge"));
            }
        }
        public bool Enabled
        {
            get { return enabled; }
            set
            {
                if (enabled == value) return;
                enabled = value;
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs("Enabled"));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;

        internal static List<Field> MergeDetections(IEnumerable<Field> prior, IEnumerable<Field> detections)
        {
            var kept = prior.Where(f => !f.ManuallyAdded).ToLookup(f => Tuple.Create(f.Original, f.Bounds));
            var result = detections.Select(f => kept[Tuple.Create(f.Original, f.Bounds)].FirstOrDefault() ?? f).ToList();
            var manual = prior.Where(f => f.ManuallyAdded).ToList();
            foreach (var f in result)
                if (manual.Any(m => m.Kind == FieldKind.Number && CoversMiddle(m.Bounds, f.Ink))) f.Enabled = false;
            result.AddRange(manual);
            return result;
        }
        internal static bool CoversMiddle(Int32Rect a, Int32Rect b)
        {
            int x = b.X + b.Width / 2, y = b.Y + b.Height / 2;
            return x >= a.X && x < a.X + a.Width && y >= a.Y && y < a.Y + a.Height;
        }

        internal static Field FromNumber(Picture image, Int32Rect ink, Int32Rect bounds, string text, DigitAliases aliases)
        {
            Color background, foreground;
            image.SampleColors(bounds, ink, out background, out foreground);
            return new Field { Kind = FieldKind.Number, Original = text, Ink = ink, Bounds = bounds,
                Alias = aliases.Create(text), Background = background, Foreground = foreground };
        }

        internal static Field FromText(Picture image, Int32Rect ink, string original, DigitAliases aliases)
        {
            bool numeric = false;
            foreach (char c in original) if (char.IsDigit(c)) { numeric = true; break; }
            int px = Math.Max(2, Math.Min(12, (int)Math.Ceiling(ink.Height * .14)));
            int py = Math.Max(2, Math.Min(10, (int)Math.Ceiling(ink.Height * .13)));
            var area = image.Clip(ink.X - px, ink.Y - py, ink.X + ink.Width + px, ink.Y + ink.Height + py);
            Color background, foreground;
            image.SampleColors(area, ink, out background, out foreground);
            return new Field
            {
                Kind = numeric ? FieldKind.Number : FieldKind.Text,
                Original = original, Ink = ink, Bounds = area,
                Alias = numeric ? aliases.Create(original) : null,
                Background = background, Foreground = foreground
            };
        }

        internal static Field FromSelection(Int32Rect area, int index)
        {
            return new Field
            {
                Kind = FieldKind.Manual, ManuallyAdded = true, Original = "手动区域 " + index,
                Ink = area, Bounds = area, Background = Painter.CoverColor
            };
        }
    }

    internal sealed class Edit
    {
        internal Int32Rect Bounds, Ink;
        internal string Label;
        internal Color Background, Foreground;
        internal bool Numeric;

        internal static List<Edit> Capture(IEnumerable<Field> fields, Method numbers, Method words, string substitute)
        {
            var edits = new List<Edit>();
            foreach (var field in fields)
            {
                if (!field.Enabled) continue;
                Method method = field.Resolve(numbers, words);
                edits.Add(new Edit
                {
                    Bounds = field.Bounds, Ink = field.Ink,
                    Label = field.Label(method, substitute),
                    Background = method == Method.Cover ? Painter.CoverColor : field.Background,
                    Foreground = field.Foreground, Numeric = field.Kind == FieldKind.Number
                });
            }
            return edits;
        }
    }
}

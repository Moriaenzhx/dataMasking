using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;

namespace ScreenPrivacy
{
    internal static class DigitReader
    {
        internal sealed class Line
        {
            internal Int32Rect Crop, Core;
            internal bool Truncated;
            internal float Score;
        }
        internal sealed class Symbol
        {
            internal string Text;
            internal double Position;
            internal float Score;
        }
        internal sealed class Number
        {
            internal string Text;
            internal Int32Rect Ink, Area;
            internal double Score;
        }

        internal static List<Field> Read(Picture image, Action<int, int> progress, CancellationToken token)
        {
            var lines = new List<Line>();
            var xs = Starts(image.Width, 736); var ys = Starts(image.Height, 608);
            int tiles = xs.Count * ys.Count, step = 0;
            using (var detector = new DigitNetwork("digits.det.onnx"))
            {
                foreach (int y in ys)
                foreach (int x in xs)
                {
                    token.ThrowIfCancellationRequested();
                    if (progress != null) progress(-++step, tiles);
                    var tile = image.Clip(x, y, x + 736, y + 608);
                    Detect(image, tile, detector, lines, token);
                }
            }
            var numbers = new List<Number>();
            using (var reader = new DigitNetwork("digits.rec.onnx"))
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (i % 8 == 0 && progress != null) progress(i + 1, lines.Count);
                    var line = lines[i];
                    var symbols = Recognize(image, line.Crop, reader, 1.55);
                    foreach (var number in DigitLayout.Numbers(image, line.Crop, symbols))
                        AddNumber(numbers, number);
                }
                ReadAlignedGaps(image, reader, numbers, token);
            }
            using (var aliases = new DigitAliases())
                return numbers.OrderBy(n => n.Ink.Y).ThenBy(n => n.Ink.X)
                    .Select(n => Field.FromNumber(image, n.Ink, n.Area, n.Text, aliases)).ToList();
        }

        private static List<int> Starts(int length, int size)
        {
            var origins = new List<int> { 0 };
            if (length <= size) return origins;
            int count = (int)Math.Ceiling((length - size) / (double)(size - 100));
            for (int i = 1; i <= count; i++) origins.Add((int)Math.Round(i * (length - size) / (double)count));
            return origins;
        }

        private static void Detect(Picture image, Int32Rect tile, DigitNetwork detector, List<Line> lines, CancellationToken token)
        {
            if (IsUniform(image, tile)) return;
            int w = Math.Max(32, (int)Math.Round(tile.Width * 1.8 / 32) * 32);
            int h = Math.Max(32, (int)Math.Round(tile.Height * 1.4 / 32) * 32);
            int[] shape;
            var scores = detector.Evaluate(DigitNetwork.Pixels(image, tile, w, h, true), w, h, out shape);
            int dw = shape[shape.Length - 1], dh = shape[shape.Length - 2];
            var queue = new int[dw * dh];
            for (int i = 0; i < scores.Length; i++)
            {
                if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                if (scores[i] < .25f) continue;
                int from = 0, end = 1, l = i % dw, r = l, t = i / dw, b = t;
                double sum = scores[i]; queue[0] = i; scores[i] = 0;
                while (from < end)
                {
                    int p = queue[from++], px = p % dw, py = p / dw;
                    l = Math.Min(l, px); r = Math.Max(r, px); t = Math.Min(t, py); b = Math.Max(b, py);
                    for (int yy = Math.Max(0, py - 1); yy <= Math.Min(dh - 1, py + 1); yy++)
                    for (int xx = Math.Max(0, px - 1); xx <= Math.Min(dw - 1, px + 1); xx++)
                    {
                        int j = yy * dw + xx;
                        if (scores[j] < .25f) continue;
                        sum += scores[j]; scores[j] = 0; queue[end++] = j;
                    }
                }
                int cw = ++r - l, ch = ++b - t;
                if (end < 6 || cw < 2 || ch < 3 || sum / end < .49) continue;
                double expand = 1.6 * cw * ch / (2.0 * (cw + ch));
                double sx = (double)tile.Width / dw, sy = (double)tile.Height / dh;
                var core = image.Clip(tile.X + (int)Math.Floor(l * sx), tile.Y + (int)Math.Floor(t * sy),
                    tile.X + (int)Math.Ceiling(r * sx), tile.Y + (int)Math.Ceiling(b * sy));
                var crop = image.Clip(tile.X + (int)Math.Floor((l - expand) * sx), tile.Y + (int)Math.Floor((t - expand) * sy),
                    tile.X + (int)Math.Ceiling((r + expand) * sx), tile.Y + (int)Math.Ceiling((b + expand) * sy));
                if (crop.Height < 4 || crop.Width < 2) continue;
                bool edge = l <= 2 && tile.X > 0 || t <= 2 && tile.Y > 0 ||
                    r >= dw - 2 && tile.X + tile.Width < image.Width || b >= dh - 2 && tile.Y + tile.Height < image.Height;
                var line = new Line { Core = core, Crop = crop, Score = (float)(sum / end), Truncated = edge };
                int match = lines.FindIndex(other => Overlap(core, other.Core) > .72 &&
                    (edge || other.Truncated || OverlapLarge(core, other.Core) > .52));
                if (match < 0) lines.Add(line);
                else if (lines[match].Truncated != edge ? !edge : line.Score > lines[match].Score) lines[match] = line;
            }
        }

        private static bool IsUniform(Picture image, Int32Rect tile)
        {
            int first = (tile.Y * image.Width + tile.X) * 4;
            var bytes = image.Pixels;
            for (int y = 0; y < tile.Height; y++)
            {
                int start = first + y * image.Width * 4, end = start + tile.Width * 4;
                for (int i = start; i < end; i += 4)
                    if (bytes[i] != bytes[first] || bytes[i + 1] != bytes[first + 1] || bytes[i + 2] != bytes[first + 2]) return false;
            }
            return true;
        }

        internal static List<Symbol> Recognize(Picture image, Int32Rect crop, DigitNetwork reader, double aspect)
        {
            const int h = 48;
            int w = Math.Max(16, Math.Min(2048, (int)Math.Ceiling((double)crop.Width / crop.Height * h * aspect)));
            int[] shape;
            var scores = reader.Evaluate(DigitNetwork.Pixels(image, crop, w, h, false), w, h, out shape);
            int steps = shape[1], classes = shape[2], prior = -1;
            var result = new List<Symbol>();
            for (int t = 0; t < steps; t++)
            {
                int offset = t * classes, best = 0;
                for (int k = 1; k < classes; k++) if (scores[offset + k] > scores[offset + best]) best = k;
                if (best > 0 && best < reader.Alphabet.Length)
                {
                    float score = scores[offset + best];
                    if (best != prior) result.Add(new Symbol { Text = reader.Alphabet[best], Score = score, Position = (t + .5) / steps });
                    else if (score > result[result.Count - 1].Score)
                    {
                        result[result.Count - 1].Score = score;
                        result[result.Count - 1].Position = (t + .5) / steps;
                    }
                }
                prior = best;
            }
            return result;
        }

        private static int Intersection(Int32Rect a, Int32Rect b)
        {
            return Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X)) *
                Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y));
        }
        private static void ReadAlignedGaps(Picture image, DigitNetwork reader, List<Number> numbers, CancellationToken token)
        {
            // An isolated tick such as 0 is easy for a text-line detector to skip. Use regular
            // column spacing only to propose crops. Values must be read back from the pixels.
            var proposals = new List<Int32Rect>();
            foreach (var seed in numbers)
            {
                int right = seed.Ink.X + seed.Ink.Width, height = seed.Ink.Height;
                var column = numbers.Where(n => Math.Abs(n.Ink.X + n.Ink.Width - right) <= Math.Max(2, height * .35) &&
                    n.Ink.Height >= height * .72 && n.Ink.Height <= height * 1.4).OrderBy(n => n.Ink.Y).ToList();
                int j = column.IndexOf(seed);
                if (j == 0 || j + 1 >= column.Count) continue;
                var a = column[j - 1].Ink; var b = seed.Ink; var c = column[j + 1].Ink;
                double ya = a.Y + a.Height / 2.0, yb = b.Y + b.Height / 2.0, yc = c.Y + c.Height / 2.0;
                double first = yb - ya, last = yc - yb, gap = Math.Min(first, last);
                if (gap < height * 1.4 || gap > height * 12) continue;
                int multiple = (int)Math.Round(Math.Max(first, last) / gap);
                if (multiple > 2 || Math.Abs(Math.Max(first, last) - gap * multiple) > height * .42) continue;
                int width = Math.Max(a.Width, Math.Max(b.Width, c.Width));
                var centers = new List<double> { ya - gap, yc + gap };
                if (multiple == 2) centers.Add(first > last ? ya + gap : yb + gap);
                foreach (double center in centers)
                {
                    if (center < 0 || center > image.Height || column.Any(n =>
                        Math.Abs(n.Ink.Y + n.Ink.Height / 2.0 - center) < height)) continue;
                    var rect = image.Clip((int)Math.Floor(right - width - height * .52), (int)Math.Floor(center - height * .85),
                        (int)Math.Ceiling(right + height * .5), (int)Math.Ceiling(center + height * .85));
                    if (rect.Width > 2 && rect.Height > 3 && !proposals.Any(p => Overlap(p, rect) > .7)) proposals.Add(rect);
                }
            }
            foreach (var rect in proposals)
            {
                token.ThrowIfCancellationRequested();
                var symbols = Recognize(image, rect, reader, 1.65);
                if (symbols.Any(s => s.Text.Any(Char.IsLetter))) continue;
                foreach (var hit in DigitLayout.Numbers(image, rect, symbols))
                    if (hit.Score >= .9 && hit.Ink.Height >= rect.Height * .35 &&
                        Math.Abs(hit.Ink.Y + hit.Ink.Height * .5 - rect.Y - rect.Height * .5) <= rect.Height * .22) AddNumber(numbers, hit);
            }
        }
        private static double Overlap(Int32Rect a, Int32Rect b)
        {
            return Intersection(a, b) / (double)Math.Min(a.Width * a.Height, b.Width * b.Height);
        }
        private static double OverlapLarge(Int32Rect a, Int32Rect b)
        {
            return Intersection(a, b) / (double)Math.Max(a.Width * a.Height, b.Width * b.Height);
        }
        private static void AddNumber(List<Number> numbers, Number number)
        {
            int i = numbers.FindIndex(n => Overlap(n.Ink, number.Ink) > .65);
            if (i < 0) { numbers.Add(number); return; }
            var old = numbers[i];
            if (number.Text.Length > old.Text.Length && number.Score >= old.Score - .12 ||
                number.Text.Length == old.Text.Length && number.Score > old.Score) numbers[i] = number;
        }
    }
}

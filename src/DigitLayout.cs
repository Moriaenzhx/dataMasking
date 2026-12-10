using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;

namespace ScreenPrivacy
{
    // CTC gives a character position, not a rectangle. Snap cuts between characters to
    // gaps in the actual image so an adjoining unit or identifier prefix keeps its pixels.
    internal sealed class DigitLayout
    {
        private readonly Int32Rect crop;
        private readonly byte[] ink;
        private readonly short[] contrast;
        private readonly int[] columns;

        private DigitLayout(Picture image, Int32Rect crop)
        {
            this.crop = crop;
            int w = crop.Width, h = crop.Height;
            ink = new byte[w * h]; contrast = new short[w * h * 3]; columns = new int[w];
            int[] histogram = new int[256];
            var pixels = image.Pixels;
            for (int x = 0; x < w; x++)
            {
                int top = (crop.Y * image.Width + crop.X + x) * 4, bottom = top + (h - 1) * image.Width * 4;
                for (int y = 0; y < h; y++)
                {
                    int p = top + y * image.Width * 4, d = 0;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        int bg = (pixels[top + ch] * (h - 1 - y) + pixels[bottom + ch] * y) / Math.Max(1, h - 1);
                        int change = pixels[p + ch] - bg;
                        contrast[(y * w + x) * 3 + ch] = (short)change;
                        d = Math.Max(d, Math.Abs(change));
                    }
                    ink[y * w + x] = (byte)d; histogram[d]++;
                }
            }
            int q = 0, total = 0;
            while (q < 255 && (total += histogram[q]) < w * h * .94) q++;
            int threshold = Math.Max(13, Math.Min(64, q / 4));
            for (int i = 0; i < ink.Length; i++)
            {
                ink[i] = (byte)(ink[i] >= threshold ? 1 : 0);
                columns[i % w] += ink[i];
            }
        }

        private static bool Digit(DigitReader.Symbol s) { return s.Text.Length == 1 && Char.IsDigit(s.Text[0]); }
        private static bool Separator(DigitReader.Symbol s)
        {
            return s.Text.Length == 1 && ".,:/-·，．：／－".IndexOf(s.Text[0]) >= 0;
        }
        private static double WidthOf(string text)
        {
            if (text.Length == 1 && ".,:·，．：".Contains(text)) return .28;
            return text.Length == 1 && text[0] < 256 ? .58 : 1;
        }

        internal static IEnumerable<DigitReader.Number> Numbers(Picture image, Int32Rect crop, List<DigitReader.Symbol> symbols)
        {
            if (!symbols.Any(Digit)) yield break;
            var layout = new DigitLayout(image, crop);
            int[] cuts = new int[symbols.Count + 1]; cuts[symbols.Count] = crop.Width;
            for (int i = 1; i < symbols.Count; i++)
                cuts[i] = Math.Max(cuts[i - 1], layout.Boundary(symbols[i - 1], symbols[i]));
            for (int i = 0; i < symbols.Count;)
            {
                if (!Digit(symbols[i])) { i++; continue; }
                int start = i, count = 0; double confidence = 0;
                var value = new StringBuilder();
                while (i < symbols.Count)
                {
                    if (Digit(symbols[i])) { count++; confidence += symbols[i].Score; }
                    else if (!Separator(symbols[i]) || i + 1 >= symbols.Count || !Digit(symbols[i + 1])) break;
                    value.Append(symbols[i++].Text);
                }
                confidence /= count;
                if (confidence < (count == 1 ? .86 : .70)) continue;
                int left = cuts[start], right = cuts[i];
                if (left >= right) continue;
                left = layout.OuterEdge(symbols[start].Position, left, right, -1);
                right = layout.OuterEdge(symbols[i - 1].Position, left, right, 1) + 1;
                var box = layout.TightBox(left, right);
                if (box.Width < 1 || box.Height < 3) continue;
                var area = image.Clip(Math.Max(crop.X + cuts[start], box.X - 1), Math.Max(crop.Y, box.Y - 1),
                    Math.Min(crop.X + cuts[i], box.X + box.Width + 1), Math.Min(crop.Y + crop.Height, box.Y + box.Height + 1));
                yield return new DigitReader.Number { Ink = box, Area = area, Text = value.ToString(), Score = confidence };
            }
        }

        private int Boundary(DigitReader.Symbol a, DigitReader.Symbol b)
        {
            double l = a.Position * crop.Width, r = b.Position * crop.Width;
            double goal = l + (r - l) * WidthOf(a.Text) / (WidthOf(a.Text) + WidthOf(b.Text));
            int from = Math.Max(1, (int)Math.Floor(l + (r - l) * .06));
            int to = Math.Min(crop.Width - 1, (int)Math.Ceiling(r - (r - l) * .06));
            int best = Math.Max(0, Math.Min(crop.Width, (int)Math.Round(goal)));
            double cost = Double.PositiveInfinity;
            double[] colors = Digit(a) != Digit(b) ? ColourBoundaryCosts(from, to, l, r) : null;
            for (int x = from; x <= to; x++)
            {
                int crossed = 0;
                for (int y = 0; y < crop.Height; y++)
                    crossed += ink[y * crop.Width + x - 1] & ink[y * crop.Width + x];
                double score = (crossed + .22 * Math.Min(columns[x - 1], columns[x])) / Math.Max(3, crop.Height * .36) +
                    2 * Math.Abs(x - goal) / Math.Max(1, r - l);
                if (colors != null) score += colors[x - from];
                if (score < cost) { cost = score; best = x; }
            }
            return best;
        }

        private double[] ColourBoundaryCosts(int from, int to, double left, double right)
        {
            if (from >= to) return null;
            double radius = Math.Max(1, (right - left) * .29);
            var a = StrokeDirection(left, radius); var b = StrokeDirection(right, radius);
            if (a == null || b == null) return null;
            double separation = 1 - (a[0] * b[0] + a[1] * b[1] + a[2] * b[2]);
            if (separation < .07) return null;
            // Move the cut across each column. Putting a unit-coloured pixel on the digit
            // side costs more; antialiased edges share the colour direction of the solid stroke.
            var costs = new double[to - from + 1];
            for (int x = from; x < to; x++)
            {
                double change = 0;
                for (int y = 0; y < crop.Height; y++)
                {
                    int index = y * crop.Width + x;
                    if (ink[index] == 0) continue;
                    int p = index * 3;
                    double v0 = contrast[p], v1 = contrast[p + 1], v2 = contrast[p + 2];
                    double norm = Math.Sqrt(v0 * v0 + v1 * v1 + v2 * v2);
                    double d = ((b[0] - a[0]) * v0 + (b[1] - a[1]) * v1 + (b[2] - a[2]) * v2) / norm;
                    change += Math.Max(-1, Math.Min(1, d / separation));
                }
                costs[x - from + 1] = costs[x - from] + change;
            }
            return costs;
        }

        private double[] StrokeDirection(double center, double radius)
        {
            var sum = new double[3];
            for (int x = Math.Max(0, (int)Math.Floor(center - radius)); x < Math.Min(crop.Width, center + radius); x++)
            for (int y = 0; y < crop.Height; y++)
            {
                int p = y * crop.Width + x;
                if (ink[p] != 0) for (int ch = 0; ch < 3; ch++) sum[ch] += contrast[p * 3 + ch];
            }
            double norm = Math.Sqrt(sum[0] * sum[0] + sum[1] * sum[1] + sum[2] * sum[2]);
            if (norm < 1) return null;
            for (int ch = 0; ch < 3; ch++) sum[ch] /= norm;
            return sum;
        }

        private int OuterEdge(double position, int left, int right, int direction)
        {
            int center = Math.Max(left, Math.Min(right - 1, (int)Math.Floor(position * crop.Width)));
            int start = center;
            for (int d = 0; d < right - left; d++)
            {
                if (center - d >= left && columns[center - d] > 0) { start = center - d; break; }
                if (center + d < right && columns[center + d] > 0) { start = center + d; break; }
            }
            int edge = start, allowableGap = Math.Min(3, Math.Max(1, crop.Height / 14));
            for (int x = start + direction; x >= left && x < right; x += direction)
            {
                if (columns[x] > 0) edge = x;
                else if (Math.Abs(x - edge) > allowableGap) break;
            }
            return edge;
        }

        private Int32Rect TightBox(int left, int right)
        {
            int l = right, r = left, t = crop.Height, b = 0;
            for (int x = left; x < right; x++)
            {
                if (columns[x] == 0) continue;
                l = Math.Min(l, x); r = Math.Max(r, x + 1);
                for (int y = 0; y < crop.Height; y++)
                    if (ink[y * crop.Width + x] != 0) { t = Math.Min(t, y); b = Math.Max(b, y + 1); }
            }
            return r <= l || b <= t ? Int32Rect.Empty : new Int32Rect(crop.X + l, crop.Y + t, r - l, b - t);
        }
    }
}

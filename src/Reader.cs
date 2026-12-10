using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Foundation;
using Windows.Storage.Streams;
using Rect = System.Windows.Rect;

namespace ScreenPrivacy
{
    internal static class Reader
    {
        internal static Task<List<Field>> ScanAsync(Picture picture, bool numbersOnly, Action<int, int> progress, CancellationToken token)
        {
            return numbersOnly ? Task.Run(() => DigitReader.Read(picture, progress, token), token) :
                Task.Run(() => ReadAsync(picture, progress, token), token);
        }

        private sealed class Hit
        {
            internal Int32Rect Box;
            internal string Text;
        }

        internal static async Task<List<Field>> ReadAsync(Picture image, Action<int, int> progress, CancellationToken token)
        {
            var languages = OcrEngine.AvailableRecognizerLanguages;
            var chinese = languages.FirstOrDefault(l => l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
            var engine = chinese == null ? OcrEngine.TryCreateFromUserProfileLanguages() : OcrEngine.TryCreateFromLanguage(chinese);
            if (engine == null && languages.Count > 0) engine = OcrEngine.TryCreateFromLanguage(languages[0]);
            if (engine == null)
                throw new InvalidOperationException("本机缺少 OCR 语言包。可先手动框选，或在 Windows 语言选项中安装光学字符识别后重新识别。");

            var hits = new List<Hit>();
            int limit = (int)OcrEngine.MaxImageDimension;
            int tw = Math.Min(image.Width, Math.Min(2200, limit));
            int th = Math.Min(image.Height, Math.Min(1600, limit));
            var xs = Starts(image.Width, tw); var ys = Starts(image.Height, th);
            int index = 0;
            foreach (int y in ys)
            foreach (int x in xs)
            {
                token.ThrowIfCancellationRequested();
                if (progress != null) progress(++index, xs.Count * ys.Count);
                var tile = new Int32Rect(x, y, tw, th);
                double scale = Math.Min(1.6, (double)limit / Math.Max(tw, th));
                using (var bitmap = PrepareTile(image, tile, scale))
                {
                    var result = await Recognize(engine, bitmap, token).ConfigureAwait(false);
                    var found = GroupWords(image, tile, bitmap.PixelWidth, bitmap.PixelHeight, result);
                    MergeTile(hits, found);
                }
            }
            var fields = new List<Field>();
            using (var aliases = new DigitAliases())
            {
                foreach (var hit in hits.OrderBy(h => h.Box.Y).ThenBy(h => h.Box.X))
                {
                    token.ThrowIfCancellationRequested();
                    fields.Add(Field.FromText(image, hit.Box, hit.Text, aliases));
                }
            }
            return fields;
        }

        private static List<int> Starts(int length, int tile)
        {
            var starts = new List<int> { 0 };
            if (length <= tile) return starts;
            int count = (int)Math.Ceiling((double)(length - tile) / Math.Max(1, tile - 180));
            for (int i = 1; i <= count; i++)
                starts.Add((int)Math.Round((double)i * (length - tile) / count));
            return starts;
        }

        private static SoftwareBitmap PrepareTile(Picture image, Int32Rect tile, double scale)
        {
            BitmapSource source = new CroppedBitmap(image.Image, tile);
            if (Math.Abs(scale - 1) > .001)
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            var gray = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
            int w = gray.PixelWidth, h = gray.PixelHeight;
            var pixels = new byte[w * h];
            gray.CopyPixels(pixels, w, 0);
            int[] histogram = new int[256];
            for (int i = 0; i < pixels.Length; i += 7) histogram[pixels[i]]++;
            int total = (pixels.Length + 6) / 7;
            int low = Quantile(histogram, Math.Max(1, total / 100));
            int high = Quantile(histogram, Math.Max(1, total * 99 / 100));
            bool dark = Quantile(histogram, Math.Max(1, total / 2)) < 112;
            var lut = new byte[256];
            int span = Math.Max(50, high - low);
            for (int i = 0; i < lut.Length; i++)
            {
                int v = Math.Max(0, Math.Min(255, (i - low) * 255 / span));
                lut[i] = (byte)(dark ? 255 - v : v);
            }
            for (int i = 0; i < pixels.Length; i++) pixels[i] = lut[pixels[i]];
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Gray8, w, h, BitmapAlphaMode.Ignore);
            }
        }

        private static async Task<OcrResult> Recognize(OcrEngine engine, SoftwareBitmap bitmap, CancellationToken token)
        {
            var operation = engine.RecognizeAsync(bitmap);
            var completion = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Completed = (op, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Canceled) completion.TrySetCanceled();
                    else completion.TrySetResult(op.GetResults());
                }
                catch (Exception e) { completion.TrySetException(e); }
            };
            try
            {
                using (token.Register(operation.Cancel)) return await completion.Task.ConfigureAwait(false);
            }
            finally { operation.Close(); }
        }

        private static int Quantile(int[] histogram, int target)
        {
            int count = 0;
            for (int i = 0; i < histogram.Length; i++)
            {
                count += histogram[i];
                if (count >= target) return i;
            }
            return 255;
        }

        private static int WordType(string text)
        {
            if (text.Any(Char.IsDigit)) return 1;
            if (DigitAliases.IsUnit(text) || text.All(c => Char.IsPunctuation(c) || Char.IsSymbol(c))) return 0;
            return 2;
        }

        private static List<Hit> GroupWords(Picture image, Int32Rect tile, int w, int h, OcrResult result)
        {
            var found = new List<Hit>();
            double angle = (result.TextAngle ?? 0) * Math.PI / 180;
            foreach (var line in result.Lines)
            {
                var text = new StringBuilder();
                Rect group = Rect.Empty, previous = Rect.Empty;
                int type = 0;
                foreach (var word in line.Words)
                {
                    string part = word.Text.Trim();
                    if (part.Length == 0) continue;
                    var b = word.BoundingRect;
                    var box = new Rect(b.X, b.Y, b.Width, b.Height);
                    if (box.Width <= 0 || box.Height <= 0) continue;
                    int nextType = WordType(part);
                    double gap = previous.IsEmpty ? 0 : box.Left - previous.Right;
                    double height = previous.IsEmpty ? box.Height : Math.Max(previous.Height, box.Height);
                    bool code = type == 2 && nextType == 1 && gap < height * .35 && CodePrefix(text.ToString());
                    bool separate = !previous.IsEmpty && (gap > height * (type == 1 && nextType == 1 ? .38 : .65)
                        || gap < -height * .65 || (type != 0 && nextType != 0 && type != nextType && !code));
                    if (separate)
                    {
                        AddHit(found, image, tile, w, h, angle, group, text.ToString());
                        text.Clear(); group = Rect.Empty; type = 0;
                    }
                    if (text.Length > 0 && gap > height * .13 && IsLatinLetter(text[text.Length - 1]) && IsLatinLetter(part[0]))
                        text.Append(' ');
                    text.Append(part); group.Union(box);
                    if (nextType != 0) type = nextType;
                    previous = box;
                }
                if (text.Length > 0) AddHit(found, image, tile, w, h, angle, group, text.ToString());
            }
            return found;
        }

        private static bool IsLatinLetter(char c) { return c <= 127 && Char.IsLetter(c); }

        private static bool CodePrefix(string text)
        {
            return text.Length > 0 && text.Length <= 12 && text.Any(IsLatinLetter) &&
                text.All(c => IsLatinLetter(c) || c == '-' || c == '_' || c == '·');
        }

        private static void AddHit(List<Hit> list, Picture image, Int32Rect tile, int w, int h,
            double angle, Rect b, string text)
        {
            var rotation = new RotateTransform(angle * 180 / Math.PI, w / 2.0, h / 2.0);
            b = rotation.TransformBounds(b);
            double sx = (double)tile.Width / w, sy = (double)tile.Height / h;
            var box = image.Clip(tile.X + (int)Math.Floor(b.Left * sx), tile.Y + (int)Math.Floor(b.Top * sy),
                tile.X + (int)Math.Ceiling(b.Right * sx), tile.Y + (int)Math.Ceiling(b.Bottom * sy));
            if (box.Width > 0 && box.Height > 0) list.Add(new Hit { Box = box, Text = text });
        }

        private static void MergeTile(List<Hit> hits, List<Hit> found)
        {
            int previousTiles = hits.Count;
            foreach (var hit in found)
            {
                bool merged = false;
                for (int i = 0; i < previousTiles; i++)
                {
                    var a = hits[i].Box; var b = hit.Box;
                    int left = Math.Max(a.X, b.X), top = Math.Max(a.Y, b.Y);
                    int iw = Math.Min(a.X + a.Width, b.X + b.Width) - left;
                    int ih = Math.Min(a.Y + a.Height, b.Y + b.Height) - top;
                    if (iw <= 0 || ih <= 0 || iw * ih < .72 * Math.Min(a.Width * a.Height, b.Width * b.Height)) continue;
                    if (b.Width * b.Height > a.Width * a.Height) hits[i].Text = hit.Text;
                    left = Math.Min(a.X, b.X); top = Math.Min(a.Y, b.Y);
                    hits[i].Box = new Int32Rect(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left,
                        Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
                    merged = true;
                    break;
                }
                if (!merged) hits.Add(hit);
            }
        }
    }
}

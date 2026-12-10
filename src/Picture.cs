using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Drawing.Color;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using FontFamily = System.Drawing.FontFamily;
using Matrix = System.Drawing.Drawing2D.Matrix;
using Rectangle = System.Drawing.Rectangle;

namespace ScreenPrivacy
{
    internal sealed class Picture
    {
        internal int Width { get; private set; }
        internal int Height { get; private set; }
        internal byte[] Pixels { get; private set; }
        internal BitmapSource Image { get; private set; }
        internal string Name { get; private set; }
        internal string InputPath { get; private set; }

        internal static Picture Open(string path)
        {
            var full = Path.GetFullPath(path);
            using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // Decode while the stream is open. OnDemand lets us check dimensions before copying pixels.
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                var result = FromBitmap(decoder.Frames[0], Path.GetFileName(full));
                result.InputPath = full;
                return result;
            }
        }

        internal static Picture FromBitmap(BitmapSource input, string name)
        {
            int w = input.PixelWidth, h = input.PixelHeight;
            if (w < 1 || h < 1 || w > 24000 || h > 24000 || (long)w * h > 40000000L)
                throw new InvalidDataException("单张截图支持 4000 万像素以内，最长边可到 24000 像素。");
            var pixels = new byte[checked(w * h * 4)];
            var source = input.Format == PixelFormats.Bgra32 ? input :
                new FormatConvertedBitmap(input, PixelFormats.Bgra32, null, 0);
            source.CopyPixels(pixels, w * 4, 0);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int a = pixels[i + 3];
                if (a == 255) continue;
                for (int j = i; j < i + 3; j++)
                    pixels[j] = (byte)((pixels[j] * a + 255 * (255 - a) + 127) / 255);
                pixels[i + 3] = 255;
            }
            return new Picture { Width = w, Height = h, Pixels = pixels, Name = name, Image = MakeBitmap(w, h, pixels) };
        }

        internal static BitmapSource MakeBitmap(int w, int h, byte[] pixels)
        {
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            bitmap.Freeze();
            return bitmap;
        }

        internal Int32Rect Clip(int left, int top, int right, int bottom)
        {
            left = Math.Max(0, Math.Min(Width, left)); top = Math.Max(0, Math.Min(Height, top));
            right = Math.Max(left, Math.Min(Width, right)); bottom = Math.Max(top, Math.Min(Height, bottom));
            return new Int32Rect(left, top, right - left, bottom - top);
        }

        private Color Pixel(int x, int y)
        {
            int i = (y * Width + x) * 4;
            return Color.FromArgb(Pixels[i + 2], Pixels[i + 1], Pixels[i]);
        }

        internal void SampleColors(Int32Rect area, Int32Rect ink, out Color background, out Color foreground)
        {
            var samples = new List<Color>();
            int x2 = area.X + area.Width - 1, y2 = area.Y + area.Height - 1;
            for (int x = area.X; x <= x2; x += Math.Max(1, area.Width / 40))
            {
                samples.Add(Pixel(x, area.Y)); samples.Add(Pixel(x, y2));
            }
            for (int y = area.Y; y <= y2; y += Math.Max(1, area.Height / 12))
            {
                samples.Add(Pixel(area.X, y)); samples.Add(Pixel(x2, y));
            }
            // The median border colour resists a neighbouring grid line or isolated glyph.
            var red = new List<int>(); var green = new List<int>(); var blue = new List<int>();
            foreach (var c in samples) { red.Add(c.R); green.Add(c.G); blue.Add(c.B); }
            red.Sort(); green.Sort(); blue.Sort();
            int mid = samples.Count / 2;
            background = Color.FromArgb(red[mid], green[mid], blue[mid]);
            var bg = background;
            var inkColors = new List<Color>();
            for (int y = ink.Y; y < ink.Y + ink.Height; y += Math.Max(1, ink.Height / 28))
                for (int x = ink.X; x < ink.X + ink.Width; x += Math.Max(1, ink.Width / 64))
                    inkColors.Add(Pixel(x, y));
            inkColors.Sort((a, b) => Distance(a, bg).CompareTo(Distance(b, bg)));
            foreground = inkColors[inkColors.Count * 95 / 100];
            if (Distance(foreground, bg) < 1800)
                foreground = bg.GetBrightness() < .5 ? Color.WhiteSmoke : Color.FromArgb(28, 42, 48);
        }

        private static int Distance(Color a, Color b)
        {
            int r = a.R - b.R, g = a.G - b.G, blue = a.B - b.B;
            return r * r + g * g + blue * blue;
        }
    }

    internal static class Painter
    {
        internal static readonly Color CoverColor = Color.FromArgb(44, 58, 73);

        internal static BitmapSource Render(Picture image, IList<Edit> edits, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var pixels = (byte[])image.Pixels.Clone();
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                using (var bitmap = new Bitmap(image.Width, image.Height, image.Width * 4,
                    DrawingPixelFormat.Format32bppArgb, pin.AddrOfPinnedObject()))
                using (var g = Graphics.FromImage(bitmap))
                using (var family = new FontFamily("Microsoft YaHei UI"))
                {
                    // All covered pixels are replaced with fully opaque colour, including the glyph edges.
                    foreach (var edit in edits)
                    {
                        token.ThrowIfCancellationRequested();
                        var r = edit.Bounds;
                        using (var brush = new SolidBrush(edit.Background))
                            g.FillRectangle(brush, r.X, r.Y, r.Width, r.Height);
                    }
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    foreach (var edit in edits)
                    {
                        token.ThrowIfCancellationRequested();
                        if (String.IsNullOrWhiteSpace(edit.Label)) continue;
                        DrawLabel(g, family, edit);
                    }
                    // Manual/solid covers take priority even when a field is inside the selected rectangle.
                    g.SmoothingMode = SmoothingMode.None;
                    foreach (var edit in edits)
                    {
                        if (edit.Label != null) continue;
                        var r = edit.Bounds;
                        using (var brush = new SolidBrush(CoverColor)) g.FillRectangle(brush, r.X, r.Y, r.Width, r.Height);
                    }
                }
            }
            finally { pin.Free(); }
            token.ThrowIfCancellationRequested();
            return Picture.MakeBitmap(image.Width, image.Height, pixels);
        }

        private static void DrawLabel(Graphics g, FontFamily font, Edit edit)
        {
            using (var path = new GraphicsPath())
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                path.AddString(edit.Label, font, (int)(edit.Numeric ? System.Drawing.FontStyle.Bold : System.Drawing.FontStyle.Regular),
                    64, PointF.Empty, format);
                var glyph = path.GetBounds();
                if (glyph.Width < .1f || glyph.Height < .1f) return;
                var box = edit.Ink;
                float sx = box.Width / glyph.Width, sy = box.Height / glyph.Height;
                if (!edit.Numeric) sx = sy = Math.Min(sx, sy);
                float dy = box.Y + (box.Height - glyph.Height * sy) / 2;
                using (var matrix = new Matrix(sx, 0, 0, sy, box.X - glyph.X * sx, dy - glyph.Y * sy))
                using (var brush = new SolidBrush(edit.Foreground))
                {
                    path.Transform(matrix);
                    var state = g.Save();
                    g.SetClip(new Rectangle(box.X, box.Y, box.Width, box.Height));
                    g.FillPath(brush, path);
                    g.Restore(state);
                }
            }
        }

        internal static void SavePng(BitmapSource image, string target, string inputPath)
        {
            SavePng(image, target, inputPath, true);
        }

        internal static string PngHash(Stream stream)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        internal static string SavePng(BitmapSource image, string target, string inputPath, bool allowReplace)
        {
            target = Path.GetFullPath(target);
            if (inputPath != null && String.Equals(target, Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择新的文件名，保留原始截图。");
            string temporary = Path.Combine(Path.GetDirectoryName(target), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                string digest = null;
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image, null, null, null));
                    png.Save(stream);
                    if (!allowReplace) { stream.Position = 0; digest = PngHash(stream); }
                }
                if (allowReplace && File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
                return digest;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScreenPrivacy
{
    internal static class Checks
    {
        [STAThread]
        private static int Main()
        {
            int exit = 1;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            string work = Path.Combine(Path.GetTempPath(), "ScreenPrivacy-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            app.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await Run(work); exit = 0; }
                catch (Exception e) { Console.Error.WriteLine(e); }
                finally { app.Shutdown(); }
            }));
            app.Run();
            foreach (string path in Directory.GetFiles(work)) File.Delete(path);
            Directory.Delete(work);
            return exit;
        }

        internal static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
        internal static byte[] Bytes(BitmapSource bitmap)
        {
            var bgra = bitmap.Format == PixelFormats.Bgra32 ? bitmap :
                new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(bytes, bgra.PixelWidth * 4, 0);
            return bytes;
        }
        internal static void Snapshot(Window window, string name)
        {
            string dir = Environment.GetEnvironmentVariable("SCREENPRIVACY_QA_DIR");
            if (String.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            image.Render(root); image.Freeze();
            Painter.SavePng(image, Path.Combine(dir, name + ".png"), null);
        }
        internal static async Task WaitForPreview(Workbench ui)
        {
            for (int i = 0; i < 200 && ui.Surface.Output == null; i++) await Task.Delay(25);
            Check(ui.Surface.Output != null, "Preview was not rendered.");
        }

        private static async Task Run(string work)
        {
            using (var random = new DigitAliases())
            {
                const string original = "009,876.54%";
                for (int n = 0; n < 128; n++)
                {
                    string alias = random.Create(original);
                    for (int i = 0; i < original.Length; i++)
                        Check(Char.IsDigit(original[i]) ? Char.IsDigit(alias[i]) && alias[i] != original[i] :
                            alias[i] == original[i], "Digit or punctuation replacement failed.");
                }
                var mixed = random.Create("AB-１２３万元");
                Check(mixed.StartsWith("XX-") && mixed.EndsWith("万元") && mixed[3] != '１', "Mixed identifier not anonymized.");
                foreach (string date in new[] { "2024-02-29 23:59:59", "1999-12-31 00:00:00", "1008-01-09 12:01:10" })
                    for (int n = 0; n < 30; n++)
                    {
                        string next = random.Create(date);
                        DateTime parsed;
                        Check(DateTime.TryParseExact(next, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out parsed), "Invalid randomized calendar or clock value.");
                        Check(!date.Where((c, i) => Char.IsDigit(c) && c == next[i]).Any(), "Calendar digit remained unchanged.");
                    }
            }
            Console.WriteLine("PASS  Digit substitution, separators, units and mixed identifiers");

            var ui = Program.CreateWindow(); var window = ui.Window;
            window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -20000; window.Top = -20000;
            window.ShowActivated = false; window.ShowInTaskbar = false; window.Width = 1180; window.Height = 750;
            window.Show(); window.UpdateLayout();
            Snapshot(window, "welcome");
            var sample = Demo.Create();
            string originalPath = Path.Combine(work, "input.png");
            Painter.SavePng(sample.Image, originalPath, null);
            var originalFile = File.ReadAllBytes(originalPath);
            await ui.ImportFileAsync(originalPath);
            var numbers = ui.Fields.Where(f => f.Kind == FieldKind.Number).ToList();
            Check(numbers.Count >= 3 && ui.Fields.All(f => f.Kind == FieldKind.Number &&
                !f.Original.Any(Char.IsLetter)), "Default scope included text or missed the dashboard values.");
            Check(ui.Fields.All(f => f.Enabled), "Some recognized regions were skipped by default.");
            Check(numbers.Any(f => new string(f.Original.Where(Char.IsDigit).ToArray()) == "8643250"), "KPI not recognized.");
            Console.WriteLine("PASS  Offline numeric OCR on dark dashboard: " + numbers.Count + " numeric regions");
            Snapshot(window, "review");

            ((RadioButton)window.FindName("PreviewTab")).IsChecked = true;
            await WaitForPreview(ui);
            var preview = Bytes(ui.Surface.Output);
            Check(numbers.All(f => f.DisplayText == f.Alias), "Preview list showed original numbers.");
            string output = Path.Combine(work, "output.png");
            Check(await ui.ExportToAsync(output), "PNG export failed.");
            var exported = Picture.Open(output);
            Check(exported.Width == sample.Width && exported.Height == sample.Height && exported.Pixels.SequenceEqual(preview),
                "Export differs from the full-resolution preview.");
            Check(!preview.SequenceEqual(sample.Pixels), "Export was unchanged.");
            Snapshot(window, "preview");
            var previous = numbers.Select(f => f.Alias).ToArray();
            ((Button)window.FindName("Reroll")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitForPreview(ui);
            Check(numbers.Select((f, i) => f.Alias != previous[i]).All(v => v), "Reroll reused a displayed value.");
            Check(!Bytes(ui.Surface.Output).SequenceEqual(preview), "Reroll did not update preview pixels.");
            Check(!await ui.ExportToAsync(originalPath) && File.ReadAllBytes(originalPath).SequenceEqual(originalFile),
                "Original overwrite guard failed.");
            Console.WriteLine("PASS  Stable preview/export, reroll and original-file protection");

            ((RadioButton)window.FindName("ReviewTab")).IsChecked = true;
            var scope = (ComboBox)window.FindName("Scope");
            scope.SelectedIndex = 1; await ScanFinished(window);
            Check(ui.Fields.Any(f => f.Kind == FieldKind.Text), "Explicit text scope did not restore text review.");
            numbers = ui.Fields.Where(f => f.Kind == FieldKind.Number).ToList();
            ((ComboBox)window.FindName("NumberMethod")).SelectedIndex = 2;
            ((ComboBox)window.FindName("TextMethod")).SelectedIndex = 1;
            numbers[0].Override = Method.RandomDigits;
            var edits = Edit.Capture(ui.Fields, Method.Cover, Method.Cover, "示例");
            Check(edits.Count(e => e.Label != null) == 1 && edits.Single(e => e.Label != null).Label == numbers[0].Alias,
                "Per-region override lost to global setting.");
            Check(await ui.ExportToAsync(output), "Category and per-region settings failed to export.");
            var coverOutput = Picture.Open(output).Pixels;
            var textBox = ui.Fields.First(f => f.Kind == FieldKind.Text).Ink;
            var middle = 4 * ((textBox.Y + textBox.Height / 2) * sample.Width + textBox.X + textBox.Width / 2);
            Check(coverOutput[middle] == Painter.CoverColor.B && coverOutput[middle + 1] == Painter.CoverColor.G &&
                coverOutput[middle + 2] == Painter.CoverColor.R, "Text method did not change the exported pixels.");
            foreach (var field in ui.Fields) field.Enabled = false;
            Check(!((Button)window.FindName("ExportButton")).IsEnabled && !await ui.ExportToAsync(output), "Empty selection exported.");
            window.UpdateLayout();
            double sx = ui.Surface.ActualWidth / sample.Width, sy = ui.Surface.ActualHeight / sample.Height;
            var area = ui.Surface.ToImageArea(new Point(460.4 * sx, 410.5 * sy), new Point(10.1 * sx, 99.2 * sy));
            Check(area == new Int32Rect(10, 99, 451, 312), "Reverse drag did not map back to full-resolution pixels.");
            ui.AddManual(area);
            Check(await ui.ExportToAsync(output), "Manual-only export failed.");
            var actual = Picture.Open(output).Pixels;
            for (int y = 0; y < sample.Height; y++)
            for (int x = 0; x < sample.Width; x++)
            {
                bool inside = x >= area.X && x < area.X + area.Width && y >= area.Y && y < area.Y + area.Height;
                int i = (y * sample.Width + x) * 4;
                if (inside)
                    Check(actual[i] == Painter.CoverColor.B && actual[i + 1] == Painter.CoverColor.G &&
                        actual[i + 2] == Painter.CoverColor.R && actual[i + 3] == 255, "Manual mask retained source pixels.");
                else
                    for (int j = 0; j < 4; j++) Check(actual[i + j] == sample.Pixels[i + j], "Unselected pixel changed.");
            }
            await ui.ScanAsync();
            Check(ui.Fields.Count(f => f.Enabled) == 1 && ui.Fields.Single(f => f.Enabled).Kind == FieldKind.Manual,
                "Rescan discarded manual edits or selection.");
            Console.WriteLine("PASS  Category controls, per-region override, scaled manual selection and opaque output");

            var clear = Picture.FromBitmap(Picture.MakeBitmap(1, 1, new byte[] { 12, 67, 129, 0 }), "透明像素");
            Check(clear.Pixels.All(b => b == 255), "Hidden transparent RGB leaked.");
            Check(await ui.ExportToAsync(output), "Replacing an existing export failed.");
            var png = File.ReadAllBytes(output);
            for (int pos = 8; pos + 12 <= png.Length;)
            {
                string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
                Check(type != "eXIf" && type != "tEXt" && type != "iTXt" && type != "zTXt", "Metadata in PNG.");
                int size = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                pos += 12 + size;
            }
            Console.WriteLine("PASS  PNG metadata and transparent-pixel sanitization");

            scope.SelectedIndex = 0; await ScanFinished(window);
            Check(ui.Fields.All(f => f.Kind != FieldKind.Text), "Returning to numbers-only retained text edits.");
            var manualDigits = new Int32Rect(202, 365, 52, 19);
            ui.AddManualNumber(manualDigits, "045.8");
            var entered = ui.Fields.Single(f => f.ManuallyAdded && f.Kind == FieldKind.Number);
            Check(entered.Enabled && entered.Override == Method.RandomDigits && entered.Alias != entered.Original &&
                entered.Alias[3] == '.', "Manual number did not produce a stable numeric alias.");
            await ui.ScanAsync();
            Check(ui.Fields.Contains(entered) && ui.Fields.Any(f => f.Kind == FieldKind.Manual), "Rescan lost manual numbers or covers.");
            Console.WriteLine("PASS  Scope changes, manual numeric entry and rescan preservation");

            foreach (var encoder in new BitmapEncoder[] { new BmpBitmapEncoder(), new JpegBitmapEncoder() })
            {
                var path = Path.Combine(work, encoder is BmpBitmapEncoder ? "input.bmp" : "input.jpg");
                encoder.Frames.Add(BitmapFrame.Create(sample.Image));
                using (var stream = File.Create(path)) encoder.Save(stream);
                var file = Picture.Open(path);
                Check(file.Width == sample.Width && file.Height == sample.Height, "Image file import failed.");
            }
            using (var gate = new ManualResetEventSlim(false))
            using (var stream = new MemoryStream(originalFile))
            {
                var delayed = ui.ImportAsync(() => { gate.Wait(); return clear; });
                var clipboard = new DataObject("PNG", stream);
                try { await ui.ImportClipboardAsync(clipboard); }
                finally { gate.Set(); }
                await delayed;
                Check(ui.Document.Name == "剪贴板截图" && ui.Document.InputPath == null && ui.Document.Pixels.SequenceEqual(sample.Pixels),
                    "Stale import replaced the pasted screenshot.");
                Check(ui.Fields.All(f => f.Kind != FieldKind.Manual), "Manual regions leaked across documents.");
            }
            Console.WriteLine("PASS  PNG/JPEG/BMP import, clipboard image data and concurrent document changes");

            const int wide = 3840, tall = 2160, dx = 1618, dy = 1140;
            var pixels = new byte[wide * tall * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            { pixels[i] = 45; pixels[i + 1] = 33; pixels[i + 2] = 18; pixels[i + 3] = 255; }
            for (int y = 0; y < sample.Height; y++)
                Buffer.BlockCopy(sample.Pixels, y * sample.Width * 4, pixels, ((y + dy) * wide + dx) * 4, sample.Width * 4);
            var large = Picture.FromBitmap(Picture.MakeBitmap(wide, tall, pixels), "4K");
            int tiles = 0;
            var largeFields = await Task.Run(() => DigitReader.Read(large, (i, n) => { if (i < 0) tiles = n; }, CancellationToken.None));
            var kpi = largeFields.Where(f => f.Kind == FieldKind.Number && f.Bounds.X < dx + 190 &&
                f.Bounds.X + f.Bounds.Width > dx + 190 && f.Bounds.Y < dy + 209 && f.Bounds.Y + f.Bounds.Height > dy + 209).ToList();
            Check(tiles > 1 && kpi.Count == 1, "Tiled OCR coordinates or duplicate handling failed.");
            Console.WriteLine("PASS  3840 x 2160 tiled OCR, seam deduplication and full-resolution coordinates");
            await CheckMixedText();
            await BatchChecks.Run(ui, work, sample);
            window.Close();
        }

        private static async Task ScanFinished(Window window)
        {
            var again = (Button)window.FindName("Rescan");
            for (int i = 0; i < 1000 && !again.IsEnabled; i++) await Task.Delay(30);
            Check(again.IsEnabled, "Scan did not finish.");
        }

        private static async Task CheckMixedText()
        {
            var art = new DrawingVisual();
            using (var dc = art.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 27, 49)), null, new Rect(0, 0, 430, 180));
                dc.PushTransform(new ScaleTransform(.68, 1));
                string[] captions = { "项目AB-7081件", "完成率48.6%", "月度资源统计" };
                string[] values = { "7081", "48.6", "" };
                for (int i = 0; i < captions.Length; i++)
                {
                    var line = new FormattedText(captions[i], System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                        FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), i == 1 ? 18 : 27, Brushes.White, 1);
                    if (values[i].Length != 0) line.SetForegroundBrush(Brushes.Yellow, captions[i].IndexOf(values[i]), values[i].Length);
                    dc.DrawText(line, new Point(25, 14 + 48 * i));
                }
                dc.Pop();
            }
            var target = new RenderTargetBitmap(430, 180, 96, 96, PixelFormats.Pbgra32);
            target.Render(art); target.Freeze();
            var pic = Picture.FromBitmap(target, "混排");
            var fields = await Task.Run(() => DigitReader.Read(pic, null, CancellationToken.None));
            Check(fields.Any(f => f.Original == "7081") && fields.Any(f => f.Original == "48.6") &&
                fields.Count == 2, "Mixed CJK/identifier/percentage numbers were not isolated.");
            var output = Bytes(Painter.Render(pic, Edit.Capture(fields, Method.Cover, Method.Cover, ""), CancellationToken.None));
            int missed = 0, changedText = 0;
            for (int i = 0; i < pic.Pixels.Length; i += 4)
            {
                int b = pic.Pixels[i], g = pic.Pixels[i + 1], r = pic.Pixels[i + 2];
                if (r > 120 && g > 120 && b < g * .6 && output[i + 2] == r && output[i + 1] == g) missed++;
                if (b > 120 && Math.Abs(r - b) < 35 && Math.Abs(g - b) < 35 &&
                    (output[i] != b || output[i + 1] != g || output[i + 2] != r)) changedText++;
            }
            Check(missed == 0 && changedText == 0, "Mixed pixel check: missed numeric ink " + missed + ", changed nonnumeric ink " + changedText);
            Console.WriteLine("PASS  Mixed-run export preserves CJK, identifier prefix, percent and unit pixels");
        }
    }
}

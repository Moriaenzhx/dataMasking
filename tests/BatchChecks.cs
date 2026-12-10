using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ScreenPrivacy
{
    internal static class BatchChecks
    {
        private static void Click(Window window, string name)
        {
            ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        private static void Offscreen(Window window)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.ShowInTaskbar = false; window.ShowActivated = false;
            window.Left = -20000; window.Top = -20000;
        }

        internal static async Task Run(Workbench main, string work, Picture sample)
        {
            var before = main.Document;
            var singleAliases = main.Fields.Select(f => f.Alias).ToArray();
            var singleMode = main.CurrentSettings().Numbers;
            string first = Path.Combine(work, "脱敏截图-001.png");
            string other = Directory.CreateDirectory(Path.Combine(work, "second-source")).FullName;
            string second = Path.Combine(other, Path.GetFileName(first));
            string corrupt = Path.Combine(work, "坏图.png"), blank = Path.Combine(work, "空白.png");
            string occupied = Path.Combine(work, "脱敏截图-002.png");
            var sentinel = new byte[] { 7, 3, 11, 29 };
            var original = File.ReadAllBytes(Path.Combine(work, "input.png"));
            var desk = await main.OpenBatchAsync(null);
            Offscreen(desk.Window);
            try
            {
                File.WriteAllBytes(first, original); File.WriteAllBytes(second, original);
                File.WriteAllBytes(occupied, sentinel); File.WriteAllBytes(corrupt, sentinel);
                var white = Enumerable.Repeat((byte)255, 160 * 64 * 4).ToArray();
                Painter.SavePng(Picture.MakeBitmap(160, 64, white), blank, null);
                var mode = (ComboBox)desk.Window.FindName("DefaultNumbers");
                mode.SelectedIndex = (int)Method.RandomDigits;
                var loading = desk.AddFilesAsync(new[] { first, first });
                mode.SelectedIndex = (int)Method.Cover;
                await main.ImportClipboardAsync(new DataObject(DataFormats.FileDrop, new[] { second, corrupt, blank }));
                await loading;
                Checks.Check(desk.Items.Count == 4 && main.Window.OwnedWindows.Count == 1, "Multi-file entry or path deduplication failed.");
                var one = desk.Items[0]; var two = desk.Items[1]; var bad = desk.Items[2]; var empty = desk.Items[3];
                Checks.Check(one.CanExport && two.CanExport && one.Fields.Count >= 3 && two.Fields.Count == one.Fields.Count &&
                    one.Filename == two.Filename && one.InputPath != two.InputPath, "Two same-named source files were not recognized independently.");
                Checks.Check(one.Settings.NumbersOnly && one.Fields.All(f => f.Kind == FieldKind.Number) &&
                    one.Settings.Numbers == Method.RandomDigits && two.Settings.Numbers == Method.Cover, "New file defaults leaked to queued images.");
                Checks.Check(bad.Stage == BatchStage.FileError && empty.Stage == BatchStage.Ready && !empty.CanExport && empty.CanReview,
                    "Bad or empty input blocked the queue or became exportable.");
                var untouched = two.Fields.Select(f => f.Alias).ToArray();
                var detail = await desk.CreateEditorAsync(one, true);
                Offscreen(detail.Window); detail.Window.Show();
                ((RadioButton)detail.Window.FindName("ReviewTab")).IsChecked = true;
                ((ComboBox)detail.Window.FindName("NumberMethod")).SelectedIndex = (int)Method.Substitute;
                ((TextBox)detail.Window.FindName("Substitute")).Text = "样本";
                detail.Fields[0].Override = Method.RandomDigits;
                detail.Fields[1].Enabled = false;
                detail.AddManual(new Int32Rect(20, 30, 63, 28));
                detail.AddManualNumber(new Int32Rect(220, 380, 70, 20), "045.8");
                ((RadioButton)detail.Window.FindName("PreviewTab")).IsChecked = true;
                await Checks.WaitForPreview(detail);
                var preview = Checks.Bytes(detail.Surface.Output);
                var alias = detail.Fields.Last().Alias;
                string individual = Path.Combine(work, "individual-review.png");
                Checks.Check(await detail.ExportToAsync(individual), "Per-image export failed.");
                Checks.Snapshot(detail.Window, "batch-review");
                Checks.Check(!await detail.ExportToAsync(second), "Individual review overwrote another source in the queue.");
                Click(detail.Window, "BatchBack"); desk.CommitEditor(one, detail);
                Checks.Check(!one.Reviewed && one.Settings.Numbers == Method.Substitute && one.Settings.Substitute == "样本" &&
                    one.Fields.Count(f => f.ManuallyAdded) == 2 && !one.Fields[1].Enabled &&
                    two.Fields.All(f => f.Enabled && !f.ManuallyAdded) && two.Fields.Select(f => f.Alias).SequenceEqual(untouched),
                    "Returning to the queue lost per-image work or changed another source.");

                var report = await desk.ExportAsync(work);
                Checks.Check(report.Written == 2 && report.Skipped == 2 && report.Failed == 0 && empty.LastOutput == null &&
                    bad.LastOutput == null && one.LastOutput != first && two.LastOutput != occupied, "Batch export count or collision handling failed.");
                var exported = Picture.Open(one.LastOutput);
                Checks.Check(exported.Width == sample.Width && exported.Height == sample.Height && exported.Pixels.SequenceEqual(preview) &&
                    Picture.Open(individual).Pixels.SequenceEqual(preview), "Batch, preview and individual exports differ at full resolution.");
                Checks.Check(File.ReadAllBytes(first).SequenceEqual(original) && File.ReadAllBytes(second).SequenceEqual(original) &&
                    File.ReadAllBytes(occupied).SequenceEqual(sentinel), "An input or preexisting output was overwritten.");
                Console.WriteLine("PASS  Batch numeric OCR, duplicate names, input protection, bad/blank files and exact preview/single/batch pixels");

                empty.Included = false; bad.Included = false;
                var navigation = CheckDialogs(desk, alias);
                Click(desk.Window, "StartReview");
                await navigation;
                Checks.Check(one.Reviewed && two.Reviewed, "Sequential review did not mark both items complete.");
                report = await desk.ExportAsync(work);
                Checks.Check(report.Existing == 2 && report.Written == 0 && report.Skipped == 0, "Unchanged reviewed files were exported again.");
                two.Included = false;
                var earlierOutput = one.LastOutput;
                File.WriteAllBytes(earlierOutput, sentinel);
                report = await desk.ExportAsync(work);
                Checks.Check(report.Written == 1 && report.Existing == 0 && one.LastOutput != earlierOutput &&
                    File.ReadAllBytes(earlierOutput).SequenceEqual(sentinel) && Picture.Open(one.LastOutput).Pixels.SequenceEqual(preview),
                    "Selected file export replaced an external file or reused edited output.");

                two.Included = true;
                var modified = (byte[])sample.Pixels.Clone(); modified[0] ^= 127;
                Painter.SavePng(Picture.MakeBitmap(sample.Width, sample.Height, modified), second, null);
                report = await desk.ExportAsync(work);
                Checks.Check(report.Existing == 1 && report.Failed == 1 && two.Stage == BatchStage.Changed, "Changed input used stale coordinates.");
                File.WriteAllBytes(corrupt, original);
                var retrying = desk.RetryAsync();
                navigation = CheckDialogs(desk, alias);
                Click(desk.Window, "StartReview");
                await navigation; await retrying;
                Checks.Check(two.CanExport && bad.CanExport && two.Fingerprint != one.Fingerprint, "Retry failed to recognize updated or repaired inputs.");
                File.Delete(second);
                report = await desk.ExportAsync(work);
                Checks.Check(report.Existing == 1 && report.Failed == 1 && two.Stage == BatchStage.FileError &&
                    ((Button)desk.Window.FindName("Retry")).IsEnabled, "An unavailable source did not become retryable.");
                File.WriteAllBytes(second, original);
                await desk.RetryAsync();
                one.Included = false; two.Included = false; empty.Included = true;
                var repair = await desk.CreateEditorAsync(empty, false); Offscreen(repair.Window); repair.Window.Show();
                repair.AddManual(new Int32Rect(10, 10, 18, 20)); Click(repair.Window, "BatchFinish"); desk.CommitEditor(empty, repair);
                report = await desk.ExportAsync(work);
                var small = Picture.Open(empty.LastOutput);
                Checks.Check(report.Written == 1 && small.Width == 160 && small.Height == 64 && !small.Pixels.SequenceEqual(white),
                    "Manual recovery or independent source dimensions failed.");
                Checks.Snapshot(desk.Window, "batch");
                Checks.Check(main.Document == before && main.Fields.Select(f => f.Alias).SequenceEqual(singleAliases) &&
                    main.CurrentSettings().Numbers == singleMode, "Batch activity modified the active single-image workspace.");
                Console.WriteLine("PASS  Per-image settings, next-image navigation, resume, retries, changed sources, independent dimensions and single-workbench isolation");
            }
            finally
            {
                desk.Window.Close();
                if (File.Exists(second)) File.Delete(second);
                Directory.Delete(other);
            }
        }

        private static async Task CheckDialogs(BatchDesk desk, string alias)
        {
            Window previous = null;
            for (int i = 0; i < 2; i++)
            {
                Window editor = null;
                for (int j = 0; j < 350 && editor == null; j++)
                {
                    await Task.Delay(30);
                    editor = desk.Window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w != previous);
                }
                Checks.Check(editor != null, "Sequential review window did not open.");
                Offscreen(editor);
                var finish = (Button)editor.FindName("BatchFinish");
                if (i == 0)
                {
                    var fields = ((ListBox)editor.FindName("FieldList")).Items.Cast<Field>().ToList();
                    Checks.Check((string)finish.Content == "完成并下一张" && fields.Last().Alias == alias && !fields[1].Enabled &&
                        fields[0].Override == Method.RandomDigits && fields.Count(f => f.ManuallyAdded) == 2, "Reopened review lost edits.");
                }
                else Checks.Check((string)finish.Content == "完成复核", "Last image did not finish the review.");
                previous = editor;
                Click(editor, "BatchFinish");
            }
            for (int i = 0; i < 100 && !desk.Items[1].Reviewed; i++) await Task.Delay(20);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ScreenPrivacy
{
    internal sealed class BatchReport
    {
        internal int Written, Existing, Skipped, Failed;
        internal bool Cancelled;
    }

    internal sealed class BatchDesk
    {
        internal readonly Window Window;
        internal readonly ObservableCollection<BatchItem> Items = new ObservableCollection<BatchItem>();
        internal bool Exporting { get { return exportJob != null; } }
        private readonly DataGrid table;
        private readonly ComboBox scope, numbers, words;
        private readonly TextBox substitute;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private Task worker = Task.FromResult(0);
        private CancellationTokenSource exportJob;
        private bool scanning, reviewing, closed, closeAfterExport, changingChecks;
        private int sequence;
        private T C<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
        private Button B(string name) { return C<Button>(name); }
        private void Status(string value) { C<TextBlock>("BatchStatus").Text = value; }

        internal BatchDesk(Window owner, ReviewSettings defaults)
        {
            Window = Program.LoadWindow("Batch.xaml"); Window.Owner = owner;
            Window.Resources.MergedDictionaries.Add(owner.Resources);
            table = C<DataGrid>("Queue"); table.ItemsSource = Items;
            scope = C<ComboBox>("DefaultScope"); numbers = C<ComboBox>("DefaultNumbers");
            words = C<ComboBox>("DefaultWords"); substitute = C<TextBox>("DefaultSub");
            scope.SelectedIndex = defaults.NumbersOnly ? 0 : 1; numbers.SelectedIndex = (int)defaults.Numbers;
            words.SelectedIndex = defaults.Words == Method.Cover ? 1 : 0; substitute.Text = defaults.Substitute;
            scope.SelectionChanged += (s, e) => Refresh(); numbers.SelectionChanged += (s, e) => Refresh();
            words.SelectionChanged += (s, e) => Refresh();
            table.SelectionChanged += (s, e) => Refresh();
            table.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(ReviewClick));
            table.MouseDoubleClick += async (s, e) =>
            {
                var row = ItemsControl.ContainerFromElement(table, e.OriginalSource as DependencyObject) as DataGridRow;
                if (row != null) await ReviewAsync(row.Item as BatchItem);
            };
            B("AddFiles").Click += async (s, e) => await ChooseFilesAsync();
            B("StartReview").Click += async (s, e) => await ReviewAsync(FirstReview());
            B("Retry").Click += async (s, e) => await RetryAsync();
            B("Remove").Click += (s, e) =>
            {
                var item = table.SelectedItem as BatchItem;
                if (item == null || item.Stage == BatchStage.Reading || Exporting || reviewing) return;
                Items.Remove(item); Refresh();
            };
            C<CheckBox>("CheckAll").Click += (s, e) =>
            {
                bool value = !Items.All(item => item.Included);
                changingChecks = true;
                try { foreach (var item in Items) item.Included = value; }
                finally { changingChecks = false; Refresh(); }
            };
            B("Export").Click += async (s, e) => await ChooseDirectoryAsync();
            B("Stop").Click += (s, e) => { if (exportJob != null) exportJob.Cancel(); };
            Window.PreviewDragOver += (s, e) =>
            {
                e.Effects = !Exporting && !reviewing && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Window.PreviewDrop += async (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Handled = true;
                await AddFilesAsync(e.Data.GetData(DataFormats.FileDrop) as string[]);
            };
            Window.PreviewKeyDown += async (s, e) =>
            {
                if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; await ChooseFilesAsync(); }
            };
            Window.Closing += (s, e) =>
            {
                if (!Exporting) return;
                e.Cancel = true; closeAfterExport = true;
                exportJob.Cancel(); Status("正在停止导出…");
            };
            Window.Closed += (s, e) => { closed = true; lifetime.Cancel(); if (!scanning) lifetime.Dispose(); };
            Refresh();
        }

        private async Task ChooseFilesAsync()
        {
            if (Exporting || reviewing || closed) return;
            var dialog = new OpenFileDialog { Title = "批量添加截图", Multiselect = true, CheckFileExists = true,
                Filter = "截图 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp" };
            if (dialog.ShowDialog(Window) == true) await AddFilesAsync(dialog.FileNames);
        }
        internal Task AddFilesAsync(IEnumerable<string> paths)
        {
            if (closed || Exporting || reviewing || paths == null) return Task.FromResult(0);
            var known = new HashSet<string>(Items.Select(i => i.InputPath), StringComparer.OrdinalIgnoreCase);
            var settings = new ReviewSettings(scope.SelectedIndex == 0, (Method)numbers.SelectedIndex,
                words.SelectedIndex == 1 ? Method.Cover : Method.Substitute, substitute.Text.Trim());
            int added = 0, skipped = 0;
            foreach (var path in paths)
            {
                string full;
                try { full = Path.GetFullPath(path); }
                catch (ArgumentException) { skipped++; continue; }
                catch (NotSupportedException) { skipped++; continue; }
                catch (PathTooLongException) { skipped++; continue; }
                string ext = Path.GetExtension(full).ToLowerInvariant();
                if (!(ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp") || !known.Add(full))
                { skipped++; continue; }
                var item = new BatchItem(full, ++sequence, settings);
                item.PropertyChanged += (s, e) => { if (!changingChecks && !closed) Refresh(); };
                Items.Add(item); added++;
            }
            Status("已添加 " + added + " 张" + (skipped == 0 ? "。" : "，已略过 " + skipped + " 个重复或不支持的文件。"));
            Refresh();
            return StartQueue();
        }

        private Task StartQueue()
        {
            if (!scanning && Items.Any(i => i.Stage == BatchStage.Waiting)) worker = ProcessQueueAsync();
            return worker;
        }
        internal Task RetryAsync()
        {
            if (closed || Exporting || reviewing) return Task.FromResult(0);
            foreach (var item in Items.Where(i => i.Stage == BatchStage.OcrError || i.Stage == BatchStage.FileError || i.Stage == BatchStage.Changed))
            {
                item.Stage = BatchStage.Waiting; item.Error = null; item.ExportError = null; item.Notify();
            }
            return StartQueue();
        }
        private async Task ProcessQueueAsync()
        {
            scanning = true;
            var token = lifetime.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var item = Items.FirstOrDefault(i => i.Stage == BatchStage.Waiting);
                    if (item == null) break;
                    item.Stage = BatchStage.Reading; item.Notify();
                    Status("正在识别 " + item.Filename);
                    await ScanItemAsync(item, token);
                }
                if (!closed) Status("识别结束。可逐张复核，或直接导出已勾选且有选区的图片。");
            }
            catch (OperationCanceledException) { }
            finally { scanning = false; if (closed) lifetime.Dispose(); else Refresh(); }
        }
        private static async Task ScanItemAsync(BatchItem item, CancellationToken token)
        {
            bool decoded = false;
            try
            {
                var picture = await Task.Run(() => Picture.Open(item.InputPath), token);
                var id = await Task.Run(() => BatchItem.Identify(picture), token);
                token.ThrowIfCancellationRequested();
                if (item.Fingerprint != id)
                {
                    item.Fields.Clear(); item.ManualCount = 0; item.Reviewed = false;
                }
                item.Fingerprint = id; item.Size = picture.Width + " × " + picture.Height;
                decoded = true;
                var fields = await Reader.ScanAsync(picture, item.Settings.NumbersOnly, null, token);
                token.ThrowIfCancellationRequested();
                item.Fields = Field.MergeDetections(item.Fields, fields);
                item.Stage = BatchStage.Ready; item.Error = null; item.ExportError = null; item.Reviewed = false;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                item.Stage = decoded ? BatchStage.OcrError : BatchStage.FileError;
                item.Error = e.GetBaseException().Message;
            }
            item.Revision++; item.Notify();
        }

        private async void ReviewClick(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (button == null || !Object.Equals(button.Tag, "Review")) return;
            e.Handled = true; await ReviewAsync(button.DataContext as BatchItem);
        }
        private BatchItem FirstReview()
        {
            return Items.FirstOrDefault(i => i.Included && i.CanReview && !i.Reviewed) ??
                Items.FirstOrDefault(i => i.Included && i.CanReview);
        }
        internal async Task<Workbench> CreateEditorAsync(BatchItem item, bool hasNext)
        {
            var picture = await Task.Run(() => item.OpenVerified());
            if (closed) return null;
            var editor = Program.CreateWindow(); editor.Window.Owner = Window;
            editor.Window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            editor.LoadBatchReview(picture, item, Items.IndexOf(item) + 1, Items.Count, hasNext, Items.Select(i => i.InputPath));
            return editor;
        }
        internal void CommitEditor(BatchItem item, Workbench editor)
        {
            item.Settings = editor.CurrentSettings(); item.Fields = editor.Fields.ToList(); item.ManualCount = editor.ManualCount;
            if (editor.ReviewChanged) { item.Revision++; item.Reviewed = false; item.ExportError = null; }
            if (editor.FinishedReview) item.Reviewed = true;
            bool manualReview = editor.FinishedReview && item.Fields.Any(f => f.Enabled && f.ManuallyAdded);
            item.Error = manualReview ? null : editor.ScanProblem;
            item.Stage = item.Error == null ? BatchStage.Ready : BatchStage.OcrError;
            item.Notify();
        }
        private async Task ReviewAsync(BatchItem item)
        {
            if (reviewing || Exporting || closed || item == null || !item.CanReview) return;
            reviewing = true; Refresh();
            try
            {
                while (!closed && item != null)
                {
                    table.SelectedItem = item; table.ScrollIntoView(item);
                    if (item.Pending)
                    {
                        Status("正在等待「" + item.Filename + "」完成识别…");
                        await item.WaitForScanAsync(lifetime.Token);
                        if (closed) break;
                    }
                    var next = Items.Skip(Items.IndexOf(item) + 1).FirstOrDefault(i => i.Included && (i.CanReview || i.Pending));
                    if (!item.CanReview) { item = next; continue; }
                    Workbench editor;
                    try { editor = await CreateEditorAsync(item, next != null); }
                    catch (Exception e)
                    {
                        item.Stage = e is SourceChangedException ? BatchStage.Changed : BatchStage.FileError;
                        item.Error = e.GetBaseException().Message; item.Notify(); break;
                    }
                    if (editor == null) break;
                    editor.Window.ShowDialog();
                    CommitEditor(item, editor);
                    item = editor.FinishedReview && editor.AdvanceReview ? next : null;
                }
            }
            catch (OperationCanceledException) { if (!closed) throw; }
            finally { reviewing = false; if (!closed) Refresh(); }
        }

        private sealed class DialogOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal DialogOwner(Window w) { Handle = new WindowInteropHelper(w).Handle; }
        }
        private async Task ChooseDirectoryAsync()
        {
            if (closed || Exporting || scanning || reviewing) return;
            using (var dialog = new Forms.FolderBrowserDialog { Description = "选择脱敏 PNG 的输出文件夹", ShowNewFolderButton = true })
            {
                if (dialog.ShowDialog(new DialogOwner(Window)) == Forms.DialogResult.OK)
                    await ExportAsync(dialog.SelectedPath);
            }
        }
        internal async Task<BatchReport> ExportAsync(string directory)
        {
            var report = new BatchReport();
            if (closed || Exporting || scanning || reviewing) return report;
            var selected = Items.Where(i => i.Included).ToList();
            var sources = new HashSet<string>(Items.Select(i => i.InputPath), StringComparer.OrdinalIgnoreCase);
            var job = new CancellationTokenSource(); exportJob = job; Refresh();
            try
            {
                for (int n = 0; n < selected.Count; n++)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var item = selected[n];
                    if (!item.CanExport) { report.Skipped++; continue; }
                    Status("正在导出 " + (n + 1) + " / " + selected.Count + "  ·  " + item.Filename);
                    var edits = item.Capture();
                    try
                    {
                        var file = await Task.Run(() => WriteItem(item, edits, directory, sources, job.Token));
                        if (file == null) report.Existing++;
                        else
                        {
                            item.LastOutput = file.Item1; item.OutputHash = file.Item2;
                            item.ExportedRevision = item.Revision; report.Written++;
                        }
                        item.ExportError = null;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (SourceChangedException e) { item.Stage = BatchStage.Changed; item.Error = e.Message; report.Failed++; }
                    catch (SourceReadException e) { item.Stage = BatchStage.FileError; item.Error = e.Message; report.Failed++; }
                    catch (Exception e) { item.ExportError = e.GetBaseException().Message; report.Failed++; }
                    item.Notify();
                }
            }
            catch (OperationCanceledException) { report.Cancelled = true; }
            finally
            {
                exportJob = null; job.Dispose(); Refresh();
                Status((report.Cancelled ? "已停止" : "导出结束") + "。已写入 " + report.Written + " 张，已在此目录 " +
                    report.Existing + " 张，跳过 " + report.Skipped + " 张，失败 " + report.Failed + " 张。");
                if (closeAfterExport) Window.Close();
            }
            return report;
        }
        private static string OutputHash(string path)
        {
            using (var stream = File.OpenRead(path))
                return Painter.PngHash(stream);
        }
        private static Tuple<string, string> WriteItem(BatchItem item, List<Edit> edits, string directory,
            HashSet<string> sources, CancellationToken token)
        {
            // Verify and render the same decoded pixels. Only the current image needs to be resident.
            var picture = item.OpenVerified(); token.ThrowIfCancellationRequested();
            directory = Path.GetFullPath(directory);
            if (item.ExportedRevision == item.Revision && item.LastOutput != null &&
                String.Equals(item.LastOutput, Path.Combine(directory, Path.GetFileName(item.LastOutput)),
                    StringComparison.OrdinalIgnoreCase) && File.Exists(item.LastOutput) && OutputHash(item.LastOutput) == item.OutputHash)
                return null;
            var bitmap = Painter.Render(picture, edits, token);
            string stem = "脱敏截图-" + item.Sequence.ToString("D3");
            for (int suffix = 1; ; suffix++)
            {
                token.ThrowIfCancellationRequested();
                string name = suffix == 1 ? stem : stem + " (" + suffix + ")";
                var path = Path.Combine(directory, name + ".png");
                if (sources.Contains(path) || File.Exists(path) || Directory.Exists(path)) continue;
                try { return Tuple.Create(path, Painter.SavePng(bitmap, path, item.InputPath, false)); }
                catch (IOException) { if (File.Exists(path) || Directory.Exists(path)) continue; throw; }
            }
        }

        private void Refresh()
        {
            bool free = !reviewing && !Exporting;
            var current = table.SelectedItem as BatchItem;
            int count = Items.Count, included = Items.Count(i => i.Included), eligible = Items.Count(i => i.Included && i.CanExport);
            int done = Items.Count(i => !i.Pending);
            C<TextBlock>("QueueTitle").Text = count == 0 ? "图片列表" : "图片列表  ·  " + count + " 张";
            C<StackPanel>("Empty").Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("DefaultWordsRow").Visibility = scope.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("DefaultSubRow").Visibility = numbers.SelectedIndex == 1 || scope.SelectedIndex == 1 && words.SelectedIndex == 0 ?
                Visibility.Visible : Visibility.Collapsed;
            C<WrapPanel>("Defaults").IsEnabled = free; table.IsEnabled = free;
            B("AddFiles").IsEnabled = free; B("Remove").IsEnabled = free && current != null && current.Stage != BatchStage.Reading;
            B("Retry").IsEnabled = free && Items.Any(i => i.Stage == BatchStage.Changed || i.Stage == BatchStage.FileError || i.Stage == BatchStage.OcrError);
            B("StartReview").IsEnabled = free && FirstReview() != null;
            B("Export").IsEnabled = free && !scanning && eligible > 0;
            B("Stop").Visibility = Exporting ? Visibility.Visible : Visibility.Collapsed;
            var all = C<CheckBox>("CheckAll"); all.IsEnabled = count > 0 && free;
            all.IsChecked = included == 0 ? false : included == count ? (bool?)true : null;
            C<TextBlock>("Summary").Text = count == 0 ? "等待添加图片" : "已处理 " + done + " / " + count +
                " 张  ·  已勾选 " + included + " 张  ·  可导出 " + eligible + " 张";
        }
    }
}

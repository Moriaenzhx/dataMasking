using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScreenPrivacy
{
    internal sealed class Workbench
    {
        internal readonly Window Window;
        internal readonly ReviewSurface Surface = new ReviewSurface { ClipToBounds = true };
        internal Picture Document { get; private set; }
        internal ObservableCollection<Field> Fields { get; private set; }
        private readonly ListBox list;
        private readonly ScrollViewer viewport;
        private readonly ComboBox numberMethod, textMethod, scope;
        private readonly TextBox substitute;
        private readonly RadioButton reviewTab, previewTab;
        private bool scanning, loading, saving, bulk, fit = true, closed;
        private bool enteringNumber;
        private BatchDesk batch;
        private HashSet<string> batchInputs;
        private bool batchReview, restoring;
        private int initialReviewRevision;
        internal bool FinishedReview { get; private set; }
        internal bool AdvanceReview { get; private set; }
        internal bool ReviewChanged { get { return revision != initialReviewRevision; } }
        internal int ManualCount { get { return manualCount; } }
        internal string ScanProblem { get; private set; }
        private bool NumbersOnly { get { return scope.SelectedIndex == 0; } }
        private int importVersion, revision, cachedRevision = -1, manualCount;
        private double zoom = 1;
        private string scanProgress = "", emptyMessage = "等待识别";
        private BitmapSource cached;
        private CancellationTokenSource scanJob, previewJob;
        private T Control<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
        private Button Button(string name) { return Control<Button>(name); }
        private void Status(string text) { Control<TextBlock>("Status").Text = text; }

        internal Workbench(Window window)
        {
            Window = window;
            list = Control<ListBox>("FieldList");
            viewport = Control<ScrollViewer>("Viewport");
            numberMethod = Control<ComboBox>("NumberMethod"); textMethod = Control<ComboBox>("TextMethod");
            scope = Control<ComboBox>("Scope");
            substitute = Control<TextBox>("Substitute");
            reviewTab = Control<RadioButton>("ReviewTab"); previewTab = Control<RadioButton>("PreviewTab");
            Fields = new ObservableCollection<Field>();
            list.ItemsSource = Fields; Surface.Fields = Fields;
            Control<ContentControl>("SurfaceHost").Content = Surface;
            Surface.AddArea = bounds =>
            {
                if (enteringNumber) PromptNumber(bounds);
                else AddManual(bounds);
            };
            Surface.SelectField = field =>
            {
                list.SelectedItem = field;
                if (field != null) list.ScrollIntoView(field);
            };
            list.SelectionChanged += (s, e) =>
            {
                Surface.Selected = list.SelectedItem as Field;
                Surface.InvalidateVisual();
                if (Surface.Selected != null && !fit)
                {
                    var r = Surface.Selected.Bounds;
                    Surface.BringIntoView(new Rect(r.X * zoom, r.Y * zoom, r.Width * zoom, r.Height * zoom));
                }
            };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(FieldMenuClick));
            Button("OpenStart").Click += OpenFile; Button("OpenTop").Click += OpenFile;
            Button("PasteStart").Click += async (s, e) => await PasteAsync();
            Button("PasteTop").Click += async (s, e) => await PasteAsync();
            Button("DemoButton").Click += async (s, e) => await ImportAsync(Demo.Create);
            Button("BatchOpen").Click += async (s, e) => await OpenBatchAsync(null);
            Button("BatchBack").Click += (s, e) => Window.Close();
            Button("BatchFinish").Click += (s, e) => { FinishedReview = true; Window.Close(); };
            Button("Rescan").Click += async (s, e) => await ScanAsync();
            Button("Reroll").Click += (s, e) => Reroll();
            Button("DrawButton").Click += (s, e) => SetDrawing(!Surface.Drawing || enteringNumber);
            Button("DrawNumber").Click += (s, e) => SetDrawing(!Surface.Drawing || !enteringNumber, true);
            Button("SelectMenu").Click += (s, e) => OpenSelectionMenu();
            Button("ExportButton").Click += async (s, e) => await ChooseExportAsync();
            Button("FitButton").Click += (s, e) => { fit = true; SizeSurface(); };
            Button("ZoomOut").Click += (s, e) => ZoomBy(1 / 1.35);
            Button("ZoomIn").Click += (s, e) => ZoomBy(1.35);
            viewport.SizeChanged += (s, e) => { if (fit) SizeSurface(); };
            viewport.PreviewMouseWheel += (s, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
                ZoomBy(e.Delta > 0 ? 1.2 : 1 / 1.2); e.Handled = true;
            };
            reviewTab.Checked += (s, e) => ChangeView(false);
            previewTab.Checked += (s, e) => ChangeView(true);
            numberMethod.SelectionChanged += (s, e) => EditsChanged();
            textMethod.SelectionChanged += (s, e) => EditsChanged();
            scope.SelectionChanged += async (s, e) =>
            {
                if (Document == null || loading || saving || restoring) return;
                // Remove results from the previous scope immediately, including if the new scan fails.
                reviewTab.IsChecked = true;
                ReplaceFields(Fields.Where(f => f.ManuallyAdded).ToList());
                await ScanAsync();
            };
            substitute.TextChanged += (s, e) => EditsChanged();
            window.PreviewKeyDown += OnKey;
            window.PreviewDragOver += (s, e) =>
            {
                e.Effects = !batchReview && !saving && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            window.PreviewDrop += async (s, e) =>
            {
                if (batchReview || saving || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Handled = true;
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length == 1) await ImportFileAsync(files[0]);
                else if (files != null && files.Length > 1) await OpenBatchAsync(files);
            };
            window.Closed += (s, e) =>
            {
                closed = true; importVersion++;
                if (scanning) ScanProblem = "识别已中断，可重新识别。";
                CancelScan(); CancelPreview();
                foreach (var f in Fields) f.PropertyChanged -= FieldChanged;
            };
            window.Closing += (s, e) =>
            {
                if (saving || batch != null && batch.Exporting)
                { e.Cancel = true; Status("正在写入脱敏副本，完成后即可关闭。"); }
            };
            RefreshControls();
        }

        private async void OpenFile(object sender, RoutedEventArgs e)
        {
            if (saving) return;
            var dialog = new OpenFileDialog { Title = "选择大屏截图", Filter = "截图 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
                CheckFileExists = true, Multiselect = true };
            if (dialog.ShowDialog(Window) != true) return;
            var files = dialog.FileNames;
            if (files.Length == 1) await ImportFileAsync(files[0]);
            else if (files.Length > 1) await OpenBatchAsync(files);
        }
        internal Task ImportFileAsync(string path) { return ImportAsync(() => Picture.Open(path)); }

        internal async Task<BatchDesk> OpenBatchAsync(string[] paths)
        {
            if (batchReview || closed || saving) return null;
            if (batch == null)
            {
                batch = new BatchDesk(Window, CurrentSettings());
                batch.Window.Closed += (s, e) => batch = null;
                batch.Window.Show();
            }
            var desk = batch;
            if (desk.Window.WindowState == WindowState.Minimized) desk.Window.WindowState = WindowState.Normal;
            desk.Window.Activate();
            if (paths != null) await desk.AddFilesAsync(paths);
            return desk;
        }

        private async Task PasteAsync()
        {
            if (saving) return;
            try
            {
                await ImportClipboardAsync(Clipboard.GetDataObject());
            }
            catch (Exception e) { Status("读取剪贴板失败，请重新复制图片。" + e.GetBaseException().Message); }
        }

        internal async Task ImportClipboardAsync(IDataObject data)
        {
            if (data == null) { Status("剪贴板为空，请先复制一张截图。"); return; }
            var png = data.GetData("PNG", false) as MemoryStream;
            if (png != null)
            {
                var bytes = png.ToArray();
                await ImportAsync(() =>
                {
                    using (var stream = new MemoryStream(bytes, false))
                    {
                        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnDemand);
                        return Picture.FromBitmap(decoder.Frames[0], "剪贴板截图");
                    }
                });
                return;
            }
            var bitmap = data.GetData(DataFormats.Bitmap, true) as BitmapSource;
            if (bitmap != null)
            {
                bitmap.Freeze();
                await ImportAsync(() => Picture.FromBitmap(bitmap, "剪贴板截图"));
                return;
            }
            var files = data.GetData(DataFormats.FileDrop, true) as string[];
            if (files != null && files.Length == 1) await ImportFileAsync(files[0]);
            else if (files != null && files.Length > 1) await OpenBatchAsync(files);
            else Status("剪贴板中没有可用的图片，请先截屏或复制图片。");
        }

        internal async Task ImportAsync(Func<Picture> decode)
        {
            if (saving || closed) return;
            int version = ++importVersion;
            CancelScan(); CancelPreview();
            loading = true;
            SetDrawing(false);
            RefreshControls(); Status("正在打开图片…");
            Picture picture;
            try { picture = await Task.Run(decode); }
            catch (Exception e)
            {
                if (version == importVersion)
                {
                    loading = false; RefreshControls();
                    Status("无法打开图片。" + e.GetBaseException().Message);
                    if (Surface.Preview) QueuePreview();
                }
                return;
            }
            if (closed || version != importVersion) return;
            loading = false;
            AttachPicture(picture, new List<Field>(), 0);
            await ScanAsync();
        }

        private void AttachPicture(Picture picture, IList<Field> fields, int counter)
        {
            SetDrawing(false);
            Document = picture; Surface.Document = picture;
            reviewTab.IsChecked = true;
            fit = true; manualCount = counter;
            ReplaceFields(fields);
            Control<Grid>("Welcome").Visibility = Visibility.Collapsed;
            Control<Grid>("Editor").Visibility = Visibility.Visible;
            Control<StackPanel>("FileTools").Visibility = batchReview ? Visibility.Collapsed : Visibility.Visible;
            Control<TextBlock>("DocumentName").Text = picture.Name;
            Control<TextBlock>("Dimensions").Text = picture.Width + " × " + picture.Height + " px";
            Window.UpdateLayout();
            SizeSurface();
        }

        internal ReviewSettings CurrentSettings() { return new ReviewSettings(NumbersOnly, NumberMode, WordMode, substitute.Text.Trim()); }

        internal void LoadBatchReview(Picture picture, BatchItem item, int index, int count, bool next, IEnumerable<string> inputPaths)
        {
            batchInputs = new HashSet<string>(inputPaths, StringComparer.OrdinalIgnoreCase);
            batchReview = true; restoring = true;
            try
            {
                scope.SelectedIndex = item.Settings.NumbersOnly ? 0 : 1;
                numberMethod.SelectedIndex = (int)item.Settings.Numbers;
                textMethod.SelectedIndex = item.Settings.Words == Method.Cover ? 1 : 0;
                substitute.Text = item.Settings.Substitute;
            }
            finally { restoring = false; }
            Control<Button>("BatchOpen").Visibility = Visibility.Collapsed;
            Control<StackPanel>("BatchReviewTools").Visibility = Visibility.Visible;
            Control<TextBlock>("BatchPosition").Text = "第 " + index + " / " + count + " 张";
            Button("BatchFinish").Content = next ? "完成并下一张" : "完成复核";
            AdvanceReview = next;
            Window.Title = "屏隐 · 批量复核";
            Control<TextBlock>("ShortcutHint").Text = "修改会随本张图片保存到批量列表";
            ScanProblem = item.Stage == BatchStage.OcrError ? item.Error : null;
            emptyMessage = ScanProblem ?? "暂无识别区域，可补录数字或手动框选。";
            AttachPicture(picture, item.Fields, item.ManualCount);
            if (Fields.Any(f => f.Enabled)) previewTab.IsChecked = true;
            Status(ScanProblem ?? "可切换「区域复核」调整本张图片。");
            initialReviewRevision = revision;
        }

        private void CancelScan()
        {
            var old = scanJob; scanJob = null; scanning = false;
            if (old != null) old.Cancel();
        }

        internal async Task ScanAsync()
        {
            if (Document == null || loading || saving || closed) return;
            CancelScan();
            var job = new CancellationTokenSource();
            scanJob = job; scanning = true; scanProgress = "正在本机识别…";
            reviewTab.IsChecked = true;
            var picture = Document;
            bool justDigits = NumbersOnly;
            RefreshControls(); Status(justDigits ? "正在本机定位并读取数字…" : "正在本机识别文字和数字…");
            try
            {
                Action<int, int> progress = (index, total) =>
                {
                    Window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (scanJob != job) return;
                        scanProgress = justDigits ? (index < 0 ? "正在定位数字  " + -index + " / " + total :
                            "正在读取数字  " + index + " / " + total) : "正在识别图块 " + index + " / " + total;
                        ShowProgress();
                    }));
                };
                var detected = await Reader.ScanAsync(picture, justDigits, progress, job.Token);
                if (scanJob != job || closed) return;
                ScanProblem = null;
                var next = Field.MergeDetections(Fields, detected);
                emptyMessage = justDigits ? "未识别到数字。点击「补录数字」可框选并输入原数。" :
                    "未识别到文字，可手动框选。";
                ReplaceFields(next);
                Status(detected.Count == 0 ? emptyMessage : justDigits ? "已识别 " + detected.Count +
                    " 处数字。请复核原图，可用「补录数字」处理漏项。" : "已识别 " + detected.Count + " 个区域，请复核原图。");
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (scanJob == job && !closed)
                {
                    emptyMessage = "自动识别未完成，可手动框选或重新识别。";
                    ScanProblem = e.GetBaseException().Message;
                    Status(emptyMessage + " " + e.GetBaseException().Message);
                }
            }
            finally
            {
                if (scanJob == job) { scanJob = null; scanning = false; RefreshControls(); }
                job.Dispose();
            }
        }

        private void ReplaceFields(IList<Field> next)
        {
            var selected = list.SelectedItem as Field;
            foreach (var f in Fields) f.PropertyChanged -= FieldChanged;
            Fields = new ObservableCollection<Field>(next);
            foreach (var f in Fields) f.PropertyChanged += FieldChanged;
            Surface.Fields = Fields; list.ItemsSource = Fields;
            if (selected != null && Fields.Contains(selected)) list.SelectedItem = selected;
            EditsChanged();
        }
        private void FieldChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!bulk && e.PropertyName != "DisplayText") EditsChanged();
        }
        internal void AddManual(Int32Rect bounds)
        {
            if (Document == null || saving || loading || bounds.Width <= 0 || bounds.Height <= 0) return;
            var field = Field.FromSelection(bounds, ++manualCount);
            field.PropertyChanged += FieldChanged; Fields.Add(field);
            list.SelectedItem = field; list.ScrollIntoView(field);
            EditsChanged();
            Status("已添加实色遮盖框。可继续框选，或按 Esc 结束。");
        }
        private void PromptNumber(Int32Rect area)
        {
            var value = NumberEntry.Show(Window, Document, area);
            if (value != null) AddManualNumber(area, value);
        }
        internal void AddManualNumber(Int32Rect area, string value)
        {
            if (Document == null || saving || loading || !NumberEntry.Valid(value)) return;
            Field field;
            using (var aliases = new DigitAliases())
                field = Field.FromNumber(Document, area, area, value.Trim(), aliases);
            field.ManuallyAdded = true;
            field.Override = Method.RandomDigits;
            bulk = true;
            try
            {
                foreach (var f in Fields.Where(f => f.Kind == FieldKind.Number && Field.CoversMiddle(area, f.Ink))) f.Enabled = false;
            }
            finally { bulk = false; }
            field.PropertyChanged += FieldChanged; Fields.Add(field);
            list.SelectedItem = field; list.ScrollIntoView(field);
            EditsChanged(); Status("已补录数字，可在脱敏预览中检查。");
        }
        private void RemoveManual()
        {
            var field = list.SelectedItem as Field;
            if (field == null || !field.ManuallyAdded || saving) return;
            field.PropertyChanged -= FieldChanged;
            Fields.Remove(field);
            EditsChanged(); Status("已移除所选手动框。");
        }

        private void OpenSelectionMenu()
        {
            var menu = new ContextMenu { PlacementTarget = Button("SelectMenu"), Placement = PlacementMode.Bottom };
            Action<string, Func<Field, bool>> add = (label, predicate) =>
            {
                var item = new MenuItem { Header = label };
                item.Click += (s, e) =>
                {
                    bulk = true;
                    try { foreach (var f in Fields) f.Enabled = predicate(f); }
                    finally { bulk = false; }
                    EditsChanged();
                };
                menu.Items.Add(item);
            };
            add("全选", f => true);
            add("仅选含数字区域", f => f.Kind == FieldKind.Number);
            if (!NumbersOnly) add("仅选纯文字区域", f => f.Kind == FieldKind.Text);
            add("清空选择", f => false);
            menu.Items.Add(new Separator());
            var selected = list.SelectedItem as Field;
            var remove = new MenuItem { Header = "移除所选手动框", InputGestureText = "Del",
                IsEnabled = selected != null && selected.ManuallyAdded };
            remove.Click += (s, e) => RemoveManual(); menu.Items.Add(remove);
            menu.IsOpen = true;
        }

        private void FieldMenuClick(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (button == null || !Object.Equals(button.Tag, "FieldMethod")) return;
            var field = button.DataContext as Field;
            if (field == null) return;
            list.SelectedItem = field;
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            if (field.Kind == FieldKind.Manual)
            {
                var remove = new MenuItem { Header = "移除这个遮盖框" };
                remove.Click += (s, args) => RemoveManual(); menu.Items.Add(remove);
            }
            else
            {
                Action<string, Method?> add = (caption, method) =>
                {
                    var item = new MenuItem { Header = caption, IsCheckable = true, IsChecked = field.Override == method };
                    item.Click += (s, args) => field.Override = method;
                    menu.Items.Add(item);
                };
                add("跟随通用设置", null);
                if (field.Kind == FieldKind.Number) add("随机改数", Method.RandomDigits);
                add("替换文字", Method.Substitute);
                add("实色遮盖", Method.Cover);
                if (field.ManuallyAdded)
                {
                    var remove = new MenuItem { Header = "移除补录数字" };
                    remove.Click += (s, args) => RemoveManual(); menu.Items.Add(remove);
                }
            }
            menu.IsOpen = true; e.Handled = true;
        }

        private void Reroll()
        {
            using (var aliases = new DigitAliases())
                foreach (var f in Fields.Where(f => f.Kind == FieldKind.Number))
                {
                    string next;
                    do { next = aliases.Create(f.Original); } while (next == f.Alias);
                    f.Alias = next;
                }
            EditsChanged(); Status("已生成新数字，预览和导出使用同一组。");
        }
        private Method NumberMode
        {
            get { return numberMethod.SelectedIndex == 0 ? Method.RandomDigits : numberMethod.SelectedIndex == 1 ? Method.Substitute : Method.Cover; }
        }
        private Method WordMode { get { return textMethod.SelectedIndex == 0 ? Method.Substitute : Method.Cover; } }
        private List<Edit> Capture() { return Edit.Capture(Fields, NumberMode, WordMode, substitute.Text.Trim()); }

        private void EditsChanged()
        {
            if (restoring) return;
            revision++; cached = null; cachedRevision = -1; Surface.Output = null;
            Surface.InvalidateVisual(); RefreshControls();
            if (Surface.Preview) QueuePreview();
        }
        private void SetDrawing(bool active, bool digits = false)
        {
            if (active && (Document == null || loading || saving)) return;
            if (active) reviewTab.IsChecked = true;
            Surface.EndDrag();
            Surface.Drawing = active;
            enteringNumber = active && digits;
            Surface.Cursor = active ? Cursors.Cross : Cursors.Arrow;
            Button("DrawButton").Background = active && !digits ? new SolidColorBrush(Color.FromRgb(215, 240, 230)) : Brushes.White;
            Button("DrawNumber").Content = enteringNumber ? "结束补录" : "补录数字";
            Control<TextBlock>("DrawCaption").Text = active && !digits ? "结束框选" : "框选遮盖";
            if (active) Status(digits ? "在原图上框紧数字，松开鼠标后输入原数。按 Esc 结束补录。" :
                "在原图上按住并拖动，框住要遮盖的内容。按 Esc 结束框选。");
        }
        private void ChangeView(bool preview)
        {
            Surface.Preview = preview;
            SetDrawing(false);
            if (Document != null) Control<TextBlock>("DocumentName").Text = preview ? "脱敏副本预览" : Document.Name;
            RefreshControls();
            if (preview) QueuePreview();
            else
            {
                CancelPreview(); ShowProgress();
                if (Document != null) Status("区域复核 · 点击方框可定位清单中的条目。");
            }
            Surface.InvalidateVisual();
        }
        private void CancelPreview()
        {
            var old = previewJob; previewJob = null;
            if (old != null) old.Cancel();
        }
        private async void QueuePreview()
        {
            CancelPreview();
            if (closed || loading || saving || !Surface.Preview || Document == null) { ShowProgress(); return; }
            if (cached != null && cachedRevision == revision)
            {
                Surface.Output = cached; Surface.InvalidateVisual(); ShowProgress(); return;
            }
            var picture = Document; var edits = Capture(); int version = revision;
            var job = new CancellationTokenSource(); previewJob = job;
            ShowProgress();
            try
            {
                await Task.Delay(65, job.Token);
                var result = await Task.Run(() => Painter.Render(picture, edits, job.Token));
                if (previewJob != job || version != revision || closed) return;
                cached = result; cachedRevision = version; Surface.Output = result;
                Surface.InvalidateVisual();
                Status(edits.Count == 0 ? "尚未勾选区域，请选择要处理的内容。" : "脱敏预览已就绪，导出使用相同的像素。");
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (previewJob == job) Status("生成预览失败。" + e.GetBaseException().Message); }
            finally
            {
                if (previewJob == job) { previewJob = null; ShowProgress(); }
                job.Dispose();
            }
        }

        private async Task ChooseExportAsync()
        {
            if (Document == null || loading || saving || scanning || !Fields.Any(f => f.Enabled)) return;
            var dialog = new SaveFileDialog { Title = "保存脱敏副本", Filter = "PNG 图片 (*.png)|*.png",
                FileName = "脱敏截图.png", AddExtension = true, DefaultExt = ".png", OverwritePrompt = true };
            if (dialog.ShowDialog(Window) == true) await ExportToAsync(dialog.FileName);
        }
        internal async Task<bool> ExportToAsync(string target)
        {
            if (Document == null || loading || saving || scanning || !Fields.Any(f => f.Enabled)) return false;
            var picture = Document; var edits = Capture();
            BitmapSource result = cachedRevision == revision ? cached : null;
            CancelPreview(); saving = true; RefreshControls(); Status("正在写入脱敏副本…");
            try
            {
                if (batchInputs != null && batchInputs.Contains(Path.GetFullPath(target)))
                    throw new IOException("请选择新的文件名，保留批量列表中的原始截图。");
                if (result == null) result = await Task.Run(() => Painter.Render(picture, edits, CancellationToken.None));
                cached = result; cachedRevision = revision; Surface.Output = result;
                Surface.InvalidateVisual();
                await Task.Run(() => Painter.SavePng(result, target, picture.InputPath));
                Status("已导出 " + Path.GetFileName(target) + "  ·  " + edits.Count + " 个区域已处理。");
                return true;
            }
            catch (Exception e) { Status("导出失败。" + e.GetBaseException().Message); return false; }
            finally { saving = false; RefreshControls(); }
        }

        private void ZoomBy(double factor)
        {
            if (Document == null) return;
            fit = false; zoom = Math.Max(.025, Math.Min(6, zoom * factor));
            SizeSurface();
        }
        private void SizeSurface()
        {
            if (Document == null || viewport.ActualWidth < 2 || viewport.ActualHeight < 2) return;
            if (fit) zoom = Math.Max(.001, Math.Min(2, Math.Min((viewport.ActualWidth - 28) / Document.Width,
                (viewport.ActualHeight - 28) / Document.Height)));
            Surface.Width = Document.Width * zoom; Surface.Height = Document.Height * zoom;
            Control<TextBlock>("ZoomLabel").Text = (zoom * 100).ToString("0") + "%";
            Surface.InvalidateVisual();
        }
        private void ShowProgress()
        {
            string text = saving ? "正在导出…" : loading ? "正在打开图片…" :
                scanning ? scanProgress : previewJob != null ? "正在生成脱敏预览…" :
                Surface.Preview && !Fields.Any(f => f.Enabled) ? "尚未选择脱敏区域" : null;
            Control<Border>("ProgressBadge").Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            Control<TextBlock>("ProgressText").Text = text ?? "";
        }
        private void RefreshControls()
        {
            bool active = Document != null && !loading && !saving;
            int enabled = Fields.Count(f => f.Enabled);
            var replacement = substitute.Text.Trim();
            foreach (var f in Fields)
            {
                string displayed = null;
                if (Surface.Preview)
                {
                    displayed = f.Enabled ? f.Label(f.Resolve(NumberMode, WordMode), replacement) ?? "实色遮盖" : "保留原文";
                    if (displayed.Length == 0) displayed = "擦除文字";
                }
                f.ShowText(displayed);
            }
            Control<Grid>("Editor").IsEnabled = !loading && !saving;
            Control<Grid>("Welcome").IsEnabled = !loading;
            Control<StackPanel>("FileTools").IsEnabled = !saving;
            Button("BatchOpen").IsEnabled = !saving;
            Button("BatchBack").IsEnabled = !saving;
            Button("BatchFinish").IsEnabled = active && !scanning;
            Button("ExportButton").IsEnabled = active && !scanning && enabled > 0;
            Button("Rescan").IsEnabled = active && !scanning;
            previewTab.IsEnabled = active && !scanning;
            Button("Reroll").IsEnabled = active && !scanning && Fields.Any(f => f.Enabled && f.Kind == FieldKind.Number &&
                (f.Override == Method.RandomDigits || !f.Override.HasValue && numberMethod.SelectedIndex == 0));
            Button("SelectMenu").IsEnabled = active && Fields.Count > 0;
            textMethod.Visibility = NumbersOnly ? Visibility.Collapsed : Visibility.Visible;
            Control<TextBlock>("TextMethodLabel").Visibility = textMethod.Visibility;
            Control<TextBlock>("ReviewHint").Text = NumbersOnly ? "漏掉的数字可以框选补录，再随机改写。" : "走势、地图点位及漏识内容请手动框选。";
            Control<Grid>("SubstituteRow").Visibility = numberMethod.SelectedIndex == 1 || !NumbersOnly && textMethod.SelectedIndex == 0 ||
                Fields.Any(f => f.Override == Method.Substitute) ?
                Visibility.Visible : Visibility.Collapsed;
            Control<TextBlock>("Counter").Text = "已勾选 " + enabled + " / " + Fields.Count + " 个区域";
            var empty = Control<TextBlock>("ListEmpty");
            empty.Visibility = Fields.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = scanning ? (NumbersOnly ? "正在定位并读取数字…" : "正在识别文字和数字…") : emptyMessage;
            ShowProgress();
        }
        private async void OnKey(object sender, KeyEventArgs e)
        {
            if (saving) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool editing = e.OriginalSource is TextBoxBase || Keyboard.FocusedElement is TextBoxBase;
            if (ctrl && e.Key == Key.O) { e.Handled = true; if (!batchReview) OpenFile(sender, e); }
            else if (ctrl && e.Key == Key.V && !editing) { e.Handled = true; if (!batchReview) await PasteAsync(); }
            else if (ctrl && e.Key == Key.S) { e.Handled = true; await ChooseExportAsync(); }
            else if (!editing && !ctrl && e.Key == Key.R && Document != null)
            { e.Handled = true; SetDrawing(!Surface.Drawing); }
            else if (e.Key == Key.Escape && Surface.Drawing)
            { e.Handled = true; SetDrawing(false); Status("已结束手动框选。"); }
            else if (!editing && e.Key == Key.Delete && list.SelectedItem is Field)
            { e.Handled = true; RemoveManual(); }
        }
    }
}

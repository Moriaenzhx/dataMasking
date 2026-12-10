using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenPrivacy
{
    internal sealed class ReviewSettings
    {
        internal readonly bool NumbersOnly;
        internal readonly Method Numbers, Words;
        internal readonly string Substitute;

        internal ReviewSettings(bool numbersOnly, Method numbers, Method words, string substitute)
        {
            NumbersOnly = numbersOnly; Numbers = numbers; Words = words; Substitute = substitute;
        }
    }

    internal enum BatchStage { Waiting, Reading, Ready, OcrError, FileError, Changed }

    internal sealed class BatchItem : INotifyPropertyChanged
    {
        internal readonly string InputPath;
        internal readonly int Sequence;
        internal ReviewSettings Settings;
        internal List<Field> Fields = new List<Field>();
        internal BatchStage Stage;
        internal string Fingerprint, Error, LastOutput, OutputHash, ExportError;
        internal int ManualCount, Revision, ExportedRevision = -1;
        internal bool Reviewed;
        private bool included = true;
        public string Filename { get { return Path.GetFileName(InputPath); } }
        public string Location { get { return InputPath; } }
        public bool CanOpen { get { return CanReview; } }
        public string Size { get; internal set; }
        public bool Included
        {
            get { return included; }
            set { if (included != value) { included = value; Notify(); } }
        }
        public string Regions
        {
            get { return CanReview ? Fields.Count(f => f.Enabled) + " / " + Fields.Count : "—"; }
        }
        public string StateText
        {
            get
            {
                switch (Stage)
                {
                    case BatchStage.Waiting: return "等待识别";
                    case BatchStage.Reading: return "识别中…";
                    case BatchStage.FileError: return "读取失败";
                    case BatchStage.Changed: return "原图已变更";
                    case BatchStage.OcrError: return "识别未完成";
                }
                if (!String.IsNullOrEmpty(ExportError)) return "导出失败";
                if (Fields.Count == 0) return "可手动补录";
                if (!Fields.Any(f => f.Enabled)) return "未勾选区域";
                if (ExportedRevision == Revision) return "已导出";
                return Reviewed ? "已复核" : "待复核";
            }
        }
        public string ResultText
        {
            get
            {
                if (!String.IsNullOrEmpty(Error)) return Error;
                if (!String.IsNullOrEmpty(ExportError)) return ExportError;
                if (ExportedRevision == Revision && LastOutput != null) return Path.GetFileName(LastOutput);
                return Stage == BatchStage.Ready && !CanExport ? "补录或勾选区域后可导出" : "";
            }
        }
        public string ResultTip
        {
            get { return Error == null && ExportError == null && ExportedRevision == Revision ? LastOutput : ResultText; }
        }
        internal bool CanReview { get { return Fingerprint != null && (Stage == BatchStage.Ready || Stage == BatchStage.OcrError); } }
        internal bool CanExport { get { return Stage == BatchStage.Ready && Fields.Any(f => f.Enabled); } }
        internal bool Pending { get { return Stage == BatchStage.Waiting || Stage == BatchStage.Reading; } }
        internal BatchItem(string path, int sequence, ReviewSettings settings)
        {
            InputPath = path; Sequence = sequence; Settings = settings; Size = "—";
        }
        internal static string Identify(Picture picture)
        {
            using (var hash = SHA256.Create())
                return picture.Width + "x" + picture.Height + "/" + Convert.ToBase64String(hash.ComputeHash(picture.Pixels));
        }
        internal Picture OpenVerified()
        {
            Picture picture;
            try { picture = Picture.Open(InputPath); }
            catch (Exception e) { throw new SourceReadException(e); }
            if (Identify(picture) != Fingerprint) throw new SourceChangedException();
            return picture;
        }
        internal List<Edit> Capture() { return Edit.Capture(Fields, Settings.Numbers, Settings.Words, Settings.Substitute); }
        internal async Task WaitForScanAsync(CancellationToken token)
        {
            if (!Pending) return;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            PropertyChangedEventHandler handler = (s, e) => { if (!Pending) done.TrySetResult(true); };
            PropertyChanged += handler;
            try { using (token.Register(() => done.TrySetCanceled())) await done.Task; }
            finally { PropertyChanged -= handler; }
        }
        internal void Notify()
        {
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs(null));
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class SourceChangedException : IOException
    {
        internal SourceChangedException() : base("请重新识别变更后的原图。") { }
    }
    internal sealed class SourceReadException : IOException
    {
        internal SourceReadException(Exception cause) : base("无法读取原图。" + cause.GetBaseException().Message, cause) { }
    }
}

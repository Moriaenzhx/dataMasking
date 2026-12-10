using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Windows.AI.MachineLearning;
using Windows.Storage.Streams;

namespace ScreenPrivacy
{
    // Both PP-OCR networks run on the Windows ML CPU device. Only model bytes enter this stream.
    internal sealed class DigitNetwork : IDisposable
    {
        private readonly LearningModel model;
        private readonly LearningModelSession session;
        private readonly string inputName, outputName;
        internal readonly string[] Alphabet;

        internal DigitNetwork(string resource)
        {
            using (var input = typeof(DigitNetwork).Assembly.GetManifestResourceStream(resource))
            using (var memory = new InMemoryRandomAccessStream())
            using (var writer = new DataWriter(memory))
            {
                if (input == null) throw new InvalidDataException("程序中缺少本地数字识别模型。");
                using (var reader = new BinaryReader(input)) writer.WriteBytes(reader.ReadBytes(checked((int)input.Length)));
                var write = writer.StoreAsync();
                using (var done = new ManualResetEventSlim())
                {
                    write.Completed = (operation, status) => done.Set();
                    done.Wait();
                    try { write.GetResults(); } finally { write.Close(); }
                }
                writer.DetachStream(); memory.Seek(0);
                model = LearningModel.LoadFromStream(RandomAccessStreamReference.CreateFromStream(memory));
            }
            try
            {
                session = new LearningModelSession(model, new LearningModelDevice(LearningModelDeviceKind.Cpu));
                inputName = model.InputFeatures[0].Name; outputName = model.OutputFeatures[0].Name;
                string dictionary;
                if (model.Metadata.TryGetValue("character", out dictionary))
                    Alphabet = new[] { "" }.Concat(dictionary.TrimEnd('\n', '\r').Split('\n').Select(s => s.TrimEnd('\r')))
                        .Concat(new[] { " " }).ToArray();
            }
            catch { Dispose(); throw; }
        }

        internal float[] Evaluate(float[] input, int width, int height, out int[] shape)
        {
            using (var tensor = TensorFloat.CreateFromArray(new long[] { 1, 3, height, width }, input))
            {
                var binding = new LearningModelBinding(session);
                binding.Bind(inputName, tensor);
                var result = session.Evaluate(binding, "");
                using (var output = (TensorFloat)result.Outputs[outputName])
                {
                    shape = output.Shape.Select(n => checked((int)n)).ToArray();
                    return output.GetAsVectorView().ToArray();
                }
            }
        }

        internal static float[] Pixels(Picture image, Int32Rect crop, int w, int h, bool detector)
        {
            var tensor = new float[w * h * 3];
            // The exported Paddle models use BGR channel order.
            float[] mean = detector ? new[] { .485f, .456f, .406f } : new[] { .5f, .5f, .5f };
            float[] std = detector ? new[] { .229f, .224f, .225f } : new[] { .5f, .5f, .5f };
            var left = new int[w]; var right = new int[w]; var fx = new float[w];
            for (int x = 0; x < w; x++)
            {
                double sx = Math.Max(0, Math.Min(crop.Width - 1, (x + .5) * crop.Width / w - .5));
                int a = (int)sx; fx[x] = (float)(sx - a);
                left[x] = (crop.X + a) * 4; right[x] = (crop.X + Math.Min(crop.Width - 1, a + 1)) * 4;
            }
            var raw = image.Pixels;
            for (int y = 0; y < h; y++)
            {
                double sy = Math.Max(0, Math.Min(crop.Height - 1, (y + .5) * crop.Height / h - .5));
                int row = (int)sy; float fy = (float)(sy - row);
                int top = (crop.Y + row) * image.Width * 4, bottom = (crop.Y + Math.Min(crop.Height - 1, row + 1)) * image.Width * 4;
                for (int ch = 0; ch < 3; ch++)
                {
                    int offset = (ch * h + y) * w, a = top + ch, b = bottom + ch;
                    float gain = 1f / (255f * std[ch]), bias = mean[ch] / std[ch];
                    for (int x = 0; x < w; x++)
                    {
                        int l = left[x], r = right[x]; float u = fx[x];
                        float upper = raw[a + l] + u * (raw[a + r] - raw[a + l]);
                        float lower = raw[b + l] + u * (raw[b + r] - raw[b + l]);
                        tensor[offset + x] = (upper + fy * (lower - upper)) * gain - bias;
                    }
                }
            }
            return tensor;
        }

        public void Dispose()
        {
            if (session != null) session.Dispose();
            if (model != null) model.Dispose();
        }
    }
}

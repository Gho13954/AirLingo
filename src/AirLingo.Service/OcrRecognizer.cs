using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace AirLingo.Service
{
    // Used only by the short-lived OCR worker. No ONNX session is created in the UI process.
    public static class OcrRecognizer
    {
        private sealed record TextBox(float X, float Y, float Width, float Height, float Angle);

        public static string Recognize(byte[] png, string models)
        {
            using var data = SKData.CreateCopy(png);
            using var codec = SKCodec.Create(data) ?? throw new IOException("截图格式无效。");
            if ((long)codec.Info.Width * codec.Info.Height > 32_000_000)
                throw new IOException("截图范围过大，请缩小范围。");
            using var decoded = SKBitmap.Decode(codec) ?? throw new IOException("无法读取截图。");
            float scale = Math.Min(1f, 2048f / Math.Max(decoded.Width, decoded.Height));
            using var image = Resize(decoded, Math.Max(1, (int)(decoded.Width * scale)), Math.Max(1, (int)(decoded.Height * scale)));
            List<TextBox> boxes;
            using (var detector = Session(Path.Combine(models, "det.onnx")))
                boxes = Detect(image, detector);
            if (boxes.Count == 0) return "";
            if (boxes.Count > 200) throw new IOException("截图文字过多，请分区域截图。");
            using var recognizer = Session(Path.Combine(models, "rec.onnx"));
            using var classifier = Session(Path.Combine(models, "cls.onnx"));
            if (!recognizer.ModelMetadata.CustomMetadataMap.TryGetValue("character", out string? dictionary))
                throw new IOException("内置识字模型缺少字典。");
            string[] characters = ["", .. dictionary.TrimEnd('\r', '\n').Split('\n').Select(x => x.TrimEnd('\r')), " "];
            var lines = new List<(TextBox Box, string Text)>();
            foreach (var box in boxes.OrderBy(x => x.Y - x.Height / 2).ThenBy(x => x.X))
            {
                using var crop = Crop(image, box);
                using var oriented = Orient(crop, classifier);
                string text = ReadLine(oriented, recognizer, characters);
                if (!string.IsNullOrWhiteSpace(text)) lines.Add((box, text.Trim()));
            }
            // Cluster fragments from the same visual line, then use left-to-right reading order.
            var output = new StringBuilder();
            while (lines.Count > 0)
            {
                var first = lines[0];
                var row = lines.Where(x => Math.Abs(x.Box.Y - first.Box.Y) < Math.Min(x.Box.Height, first.Box.Height) * .5f).OrderBy(x => x.Box.X).ToArray();
                output.AppendLine(string.Join(" ", row.Select(x => x.Text)));
                foreach (var item in row) lines.Remove(item);
            }
            return output.ToString().Trim();
        }

        private static InferenceSession Session(string path)
        {
            using var options = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), InterOpNumThreads = 1,
                EnableCpuMemArena = false, EnableMemoryPattern = false,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
            };
            return new InferenceSession(path, options);
        }

        private static SKBitmap Resize(SKBitmap image, int width, int height)
        {
            var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            using var source = SKImage.FromBitmap(image);
            canvas.DrawImage(source, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
            return bitmap;
        }

        // Paddle's exported models consume BGR NCHW, normalized to [-1, 1].
        private static DenseTensor<float> Normalize(SKBitmap image, int height, int width, bool preserveRatio)
        {
            int resizedWidth = preserveRatio ? Math.Min(width, Math.Max(1, (int)Math.Ceiling(image.Width * height / (double)image.Height))) : width;
            using var resized = Resize(image, resizedWidth, height);
            byte[] pixels = resized.Bytes;
            var input = new DenseTensor<float>(new[] { 1, 3, height, width });
            Span<float> values = input.Buffer.Span;
            int plane = height * width;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < resizedWidth; x++)
                {
                    int pixel = y * resized.RowBytes + x * 4, index = y * width + x;
                    values[index] = pixels[pixel] / 127.5f - 1;
                    values[plane + index] = pixels[pixel + 1] / 127.5f - 1;
                    values[2 * plane + index] = pixels[pixel + 2] / 127.5f - 1;
                }
            return input;
        }

        private static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(InferenceSession session, DenseTensor<float> input) =>
            session.Run([NamedOnnxValue.CreateFromTensor(session.InputNames[0], input)]);

        private static List<TextBox> Detect(SKBitmap image, InferenceSession detector)
        {
            float scale = Math.Min(1, 960f / Math.Max(image.Width, image.Height));
            int width = Math.Max(32, (int)Math.Round(image.Width * scale / 32) * 32);
            int height = Math.Max(32, (int)Math.Round(image.Height * scale / 32) * 32);
            using var result = Run(detector, Normalize(image, height, width, false));
            var tensor = result.First().AsTensor<float>();
            height = tensor.Dimensions[^2]; width = tensor.Dimensions[^1];
            float[] scores = tensor.ToArray();
            var visited = new bool[scores.Length];
            var queue = new int[scores.Length];
            var boxes = new List<TextBox>();
            for (int seed = 0; seed < scores.Length; seed++)
            {
                if (visited[seed] || scores[seed] < .3f) continue;
                int start = 0, end = 1;
                queue[0] = seed; visited[seed] = true;
                float sum = 0;
                var boundary = new List<SKPoint>();
                while (start < end)
                {
                    int index = queue[start++], x = index % width, y = index / width;
                    sum += scores[index];
                    bool edge = false;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || nx >= width || ny < 0 || ny >= height) { edge = true; continue; }
                            int next = ny * width + nx;
                            if (scores[next] < .3f) { edge = true; continue; }
                            if (!visited[next]) { visited[next] = true; queue[end++] = next; }
                        }
                    if (edge) boundary.Add(new SKPoint(x, y));
                }
                if (end < 6 || sum / end < .55f || boundary.Count < 3) continue;
                var box = MinimumBox(boundary);
                if (Math.Min(box.Width, box.Height) < 2) continue;
                float padding = box.Width * box.Height * 1.6f / (2 * (box.Width + box.Height));
                float sx = image.Width / (float)width, sy = image.Height / (float)height;
                boxes.Add(new TextBox(box.X * sx, box.Y * sy, (box.Width + padding * 2 + 2) * sx, (box.Height + padding * 2 + 2) * sy, box.Angle));
                if (boxes.Count > 200) break;
            }
            return boxes;
        }

        private static TextBox MinimumBox(List<SKPoint> points)
        {
            var sorted = points.Distinct().OrderBy(x => x.X).ThenBy(x => x.Y).ToArray();
            var hull = new List<SKPoint>();
            static float Cross(SKPoint a, SKPoint b, SKPoint c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            foreach (var p in sorted)
            {
                while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lower = hull.Count;
            for (int i = sorted.Length - 2; i >= 0; i--)
            {
                while (hull.Count > lower && Cross(hull[^2], hull[^1], sorted[i]) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(sorted[i]);
            }
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            float area = float.MaxValue;
            TextBox best = new(0, 0, 0, 0, 0);
            for (int i = 0; i < hull.Count; i++)
            {
                var a = hull[i]; var b = hull[(i + 1) % hull.Count];
                float angle = MathF.Atan2(b.Y - a.Y, b.X - a.X), c = MathF.Cos(angle), s = MathF.Sin(angle);
                float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
                foreach (var p in hull)
                {
                    float x = p.X * c + p.Y * s, y = -p.X * s + p.Y * c;
                    left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
                float w = right - left, h = bottom - top;
                if (w * h >= area) continue;
                area = w * h;
                float cx = (left + right) / 2, cy = (top + bottom) / 2;
                if (w < h) { (w, h) = (h, w); angle += MathF.PI / 2; }
                while (angle > MathF.PI / 2) angle -= MathF.PI;
                while (angle < -MathF.PI / 2) angle += MathF.PI;
                best = new TextBox(cx * c - cy * s, cx * s + cy * c, w, h, angle);
            }
            return best;
        }

        private static SKBitmap Crop(SKBitmap image, TextBox box)
        {
            var crop = new SKBitmap(Math.Clamp((int)Math.Ceiling(box.Width), 1, 3000), Math.Clamp((int)Math.Ceiling(box.Height), 1, 2048), SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(crop);
            canvas.Clear(SKColors.White);
            canvas.Translate(crop.Width / 2f, crop.Height / 2f);
            canvas.RotateRadians(-box.Angle);
            canvas.Translate(-box.X, -box.Y);
            canvas.DrawBitmap(image, 0, 0);
            return crop;
        }

        private static SKBitmap Orient(SKBitmap image, InferenceSession classifier)
        {
            int[] shape = classifier.InputMetadata[classifier.InputNames[0]].Dimensions;
            using var result = Run(classifier, Normalize(image, shape[2], shape[3], true));
            var scores = result.First().AsTensor<float>();
            var bitmap = image.Copy();
            if (scores.Length >= 2 && scores.GetValue(1) > .9f)
            {
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(SKColors.White);
                canvas.Translate(bitmap.Width, bitmap.Height); canvas.RotateDegrees(180);
                canvas.DrawBitmap(image, 0, 0);
            }
            return bitmap;
        }

        private static string ReadLine(SKBitmap image, InferenceSession recognizer, string[] characters)
        {
            int width = Math.Clamp((int)Math.Ceiling(48d * image.Width / image.Height), 320, 2048);
            using var result = Run(recognizer, Normalize(image, 48, width, true));
            var tensor = result.First().AsTensor<float>();
            int count = tensor.Dimensions[^1], steps = tensor.Dimensions[^2];
            if (count != characters.Length) throw new IOException("内置识字模型字典不匹配。");
            ReadOnlySpan<float> values = tensor is DenseTensor<float> dense ? dense.Buffer.Span : tensor.ToArray();
            var text = new StringBuilder();
            int last = -1, accepted = 0; float confidence = 0;
            for (int t = 0; t < steps; t++)
            {
                int best = 0, offset = t * count;
                for (int c = 1; c < count; c++) if (values[offset + c] > values[offset + best]) best = c;
                if (best > 0 && best != last) { text.Append(characters[best]); confidence += values[offset + best]; accepted++; }
                last = best;
            }
            return accepted > 0 && confidence / accepted >= .5f ? text.ToString() : "";
        }
    }
}

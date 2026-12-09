using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AirLingo.Common;

namespace AirLingo.Service
{
    public sealed class OcrRuntime(AppPaths paths) : IDisposable
    {
        private readonly CancellationTokenSource _lifetime = new();
        private Process? _process;
        private int _active;
        public long WorkingSetBytes
        {
            get
            {
                try { var process = _process; if (process == null || process.HasExited) return 0; process.Refresh(); return process.WorkingSet64; }
                catch (InvalidOperationException) { return 0; }
                catch (System.ComponentModel.Win32Exception) { return 0; }
            }
        }

        public async Task<string> RecognizeAsync(byte[] png, CancellationToken token)
        {
            if (Interlocked.Exchange(ref _active, 1) != 0) throw new InvalidOperationException("截图识字正在进行。");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                token = timeout.Token;
                token.ThrowIfCancellationRequested();
                string models = Path.Combine(paths.BundledAssets, "ocr");
                if (!Directory.Exists(models))
                {
                    // Development checkout only; installed builds always use their bundled resources.
                    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
                        if (File.Exists(Path.Combine(directory.FullName, "AirLingo.slnx")))
                        { models = Path.Combine(directory.FullName, "artifacts/ocr-assets"); break; }
                }
                foreach (string name in new[] { "det.onnx", "rec.onnx", "cls.onnx" })
                    if (!File.Exists(Path.Combine(models, name))) throw new IOException("内置识字资源不完整，请重新安装完整发布包。");
                if (png.Length > 32 * 1024 * 1024) throw new IOException("截图范围过大，请缩小范围。");
                var start = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
                start.ArgumentList.Add("--ocr-worker"); start.ArgumentList.Add(models);
                using var process = new Process { StartInfo = start };
                _process = process;
                if (!process.Start()) throw new IOException("无法启动截图识字。");
                using var cancel = token.Register(() => Kill(process));
                Task<string> output = ReadBoundedAsync(process.StandardOutput, 750000, token);
                Task<string> error = ReadBoundedAsync(process.StandardError, 8000, token);
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(png, token);
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(token);
                    string response = await output;
                    await error; // Drain native diagnostics; never echo potentially sensitive OCR text.
                    if (process.ExitCode != 0) throw new IOException("截图识字失败，请缩小截图范围后重试。");
                    return JsonSerializer.Deserialize<string>(response) ?? "";
                }
                catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
                finally
                {
                    Kill(process);
                    await process.WaitForExitAsync(CancellationToken.None);
                    try { await Task.WhenAll(output, error); } catch (OperationCanceledException) { }
                }
            }
            finally { _process = null; Volatile.Write(ref _active, 0); }
        }

        private static async Task<string> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken token)
        {
            var text = new System.Text.StringBuilder(); char[] buffer = new char[2048];
            int count;
            while ((count = await reader.ReadAsync(buffer, token)) > 0)
                if (text.Length < limit) text.Append(buffer, 0, Math.Min(count, limit - text.Length));
            return text.ToString();
        }

        public static int RunWorker(string models)
        {
            try
            {
                using var input = Console.OpenStandardInput();
                using var data = new MemoryStream();
                byte[] buffer = new byte[65536]; int count;
                while ((count = input.Read(buffer)) > 0)
                {
                    if (data.Length + count > 32 * 1024 * 1024) return 2;
                    data.Write(buffer, 0, count);
                }
                string text = OcrRecognizer.Recognize(data.ToArray(), models);
                if (text.Length > 100000) return 2;
                Console.Write(JsonSerializer.Serialize(text));
                return 0;
            }
            catch (Exception) { return 1; }
        }

        private static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        public void Dispose() { _lifetime.Cancel(); if (_process != null) Kill(_process); }
    }
}

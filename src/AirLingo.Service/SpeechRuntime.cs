using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AirLingo.Common;
using AirLingo.Interface;
using AirLingo.Model.Dto;
using AirLingo.Model.Entity;

namespace AirLingo.Service
{
    public sealed class SpeechRuntime : ISpeechRuntime
    {
        public static readonly string[] Extensions = [".wav", ".mp3", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wma", ".aiff", ".aif", ".mp4", ".mov", ".mkv", ".avi", ".webm"];
        public static bool Supports(string name) => Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
        private readonly string _python, _worker, _models;
        private readonly CancellationTokenSource _lifetime = new();
        private Process? _process;
        private int _active, _stopRequested;
        public long WorkingSetBytes
        {
            get
            {
                try { var process = _process; if (process == null || process.HasExited) return 0; process.Refresh(); return process.WorkingSet64; }
                catch (InvalidOperationException) { return 0; }
                catch (System.ComponentModel.Win32Exception) { return 0; }
            }
        }

        public SpeechRuntime(AppPaths paths)
        {
            string assets = paths.BundledAssets;
            _python = Path.Combine(assets, "runtime", OperatingSystem.IsWindows() ? "python.exe" : "bin/python3.12");
            _worker = Path.Combine(assets, "speech_worker.py");
            _models = Path.Combine(assets, "models/speech");
            if (File.Exists(_worker)) return;
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (!File.Exists(Path.Combine(directory.FullName, "AirLingo.slnx"))) continue;
                string rid = OperatingSystem.IsWindows() ? "win-x64" : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
                _python = Path.Combine(directory.FullName, "artifacts/ct2-assets/runtime", rid, OperatingSystem.IsWindows() ? "python.exe" : "bin/python3.12");
                _worker = Path.Combine(directory.FullName, "src/AirLingo.Inference/speech_worker.py");
                _models = Path.Combine(directory.FullName, "artifacts/speech-assets");
                break;
            }
        }

        public async IAsyncEnumerable<SpeechUpdate> RecognizeAsync(string? file, string language, [EnumeratorCancellation] CancellationToken token)
        {
            if (Interlocked.Exchange(ref _active, 1) != 0) throw new InvalidOperationException("语音识别正在进行。");
            Volatile.Write(ref _stopRequested, 0);
            try
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                token = lifetime.Token;
                token.ThrowIfCancellationRequested();
                if (!SpeechLanguage.All.Any(x => x.Code == language)) throw new ArgumentException("不支持的识别语言。");
                if (file != null && (!Supports(file) || !File.Exists(file))) throw new InvalidDataException("请选择支持的音频或视频文件。");
                if (file != null && new FileInfo(file).Length > 8L * 1024 * 1024 * 1024) throw new InvalidDataException("文件超过 8 GB，请分段导入。");
                if (!File.Exists(_python) || !File.Exists(_worker) || new[] { "model.int8.onnx", "tokens.txt", "silero_vad.onnx" }.Any(x => !File.Exists(Path.Combine(_models, x))))
                    throw new IOException("内置语音资源不完整，请使用完整发布包。");
                var start = new ProcessStartInfo(_python)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                foreach (string arg in new[] { "-I", "-B", "-X", "utf8", "-u", _worker, "--assets", _models, "--language", language }) start.ArgumentList.Add(arg);
                if (file != null) { start.ArgumentList.Add("--file"); start.ArgumentList.Add(Path.GetFullPath(file)); }
                start.Environment["OMP_NUM_THREADS"] = "2";
                start.Environment["OPENBLAS_NUM_THREADS"] = "1";
                using var process = new Process { StartInfo = start };
                if (!process.Start()) throw new IOException("无法启动离线语音识别。");
                _process = process;
                using var cancel = token.Register(() => Kill(process));
                Task diagnostics = DrainAsync(process.StandardError);
                bool complete = false;
                try
                {
                    if (Volatile.Read(ref _stopRequested) != 0) await StopAsync();
                    while (true)
                    {
                        using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        responseTimeout.CancelAfter(TimeSpan.FromSeconds(90));
                        string? line;
                        try { line = await ReadLineAsync(process.StandardOutput, responseTimeout.Token); }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("语音识别响应超时，请重试。"); }
                        if (line == null) break;
                        var update = JsonSerializer.Deserialize<SpeechUpdate>(line, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new IOException("语音识别返回无效结果。");
                        if (update.Kind == "error") throw new IOException(update.Text ?? "语音识别失败。");
                        if (update.Kind == "done") complete = true;
                        yield return update;
                    }
                    await process.WaitForExitAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (!complete || process.ExitCode != 0) throw new IOException("语音识别意外退出，已识别内容已保留。");
                }
                finally
                {
                    Kill(process);
                    await process.WaitForExitAsync(CancellationToken.None);
                    await diagnostics;
                }
            }
            finally { _process = null; Volatile.Write(ref _active, 0); }
        }

        public async Task StopAsync()
        {
            Volatile.Write(ref _stopRequested, 1);
            try { if (_process is { HasExited: false } process) { await process.StandardInput.WriteLineAsync("stop"); await process.StandardInput.FlushAsync(); } }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        }
        private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken token)
        {
            var text = new StringBuilder(); char[] buffer = new char[1];
            while (await reader.ReadAsync(buffer, token) != 0)
            {
                if (buffer[0] == '\n') return text.ToString();
                if (text.Length >= 400000) throw new IOException("语音识别结果过长。");
                text.Append(buffer[0]);
            }
            return text.Length == 0 ? null : text.ToString();
        }
        private static async Task DrainAsync(StreamReader reader)
        {
            char[] buffer = new char[2048];
            while (await reader.ReadAsync(buffer) > 0) { }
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

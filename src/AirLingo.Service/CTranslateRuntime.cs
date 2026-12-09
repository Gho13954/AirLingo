using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AirLingo.Common;
using AirLingo.Interface;
using AirLingo.Model.Dto;
using AirLingo.Model.Entity;

namespace AirLingo.Service
{
    // The worker owns all native model memory. Cancelling or retiring it releases that memory
    // to the OS, including native allocator caches, without blocking Avalonia's UI thread.
    public sealed class CTranslateRuntime : IModelRuntime, ITranslationEngine
    {
        private readonly string _assets;
        private readonly object _sync = new();
        private readonly SemaphoreSlim _queue = new(1, 1);
        private readonly Timer _idleTimer;
        private readonly Queue<string> _errors = new();
        private Process? _process;
        private bool _active;
        private bool _disposed;
        private long _lastUse = Environment.TickCount64;
        private int _requests;
        public event Action<string>? StatusChanged;

        public long ModelWorkingSetBytes
        {
            get
            {
                long bytes = 0;
                lock (_sync)
                {
                    try
                    {
                        if (_process is { HasExited: false }) { _process.Refresh(); bytes += _process.WorkingSet64; }
                    }
                    catch (InvalidOperationException) { }
                }
                return bytes;
            }
        }

        public long WorkingSetBytes
        {
            get { using var current = Process.GetCurrentProcess(); return current.WorkingSet64 + ModelWorkingSetBytes; }
        }

        public CTranslateRuntime(AppPaths paths, string? assets = null)
        {
            _assets = assets ?? paths.BundledAssets;
            _idleTimer = new Timer(_ => ReleaseWhenIdle(), null, 5000, 5000);
        }

        private string Python => Path.Combine(_assets, "runtime", OperatingSystem.IsWindows() ? "python.exe" : "bin/python3.12");

        public Task EnsureReadyAsync(AppSettings settings, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var required = new List<string> { Python, Path.Combine(_assets, "worker.py") };
            foreach (string pair in new[] { "zh-en", "en-zh", "ja-en", "en-ja" })
                foreach (string file in new[] { "model.bin", "config.json", "source.spm", "target.spm" })
                    required.Add(Path.Combine(_assets, "models", pair, file));
            if (required.Any(file => !File.Exists(file)))
                throw new FileNotFoundException("内置翻译资源不完整，请重新安装完整的 AirLingo 安装包。");
            return Task.CompletedTask;
        }

        private async Task<Process> StartAsync(CancellationToken token)
        {
            Process process;
            bool started = false;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_process is { HasExited: false }) return _process;
                _process?.Dispose();
                _errors.Clear();
                var info = new ProcessStartInfo(Python)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = _assets
                };
                foreach (string arg in new[] { "-I", "-B", "-X", "utf8", "-u", Path.Combine(_assets, "worker.py"), Path.Combine(_assets, "models") }) info.ArgumentList.Add(arg);
                info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
                info.Environment["PYTHONUTF8"] = "1";
                info.Environment["OMP_NUM_THREADS"] = "2";
                info.Environment["OPENBLAS_NUM_THREADS"] = "1";
                process = new Process { StartInfo = info };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    lock (_sync) { _errors.Enqueue(e.Data.Length > 500 ? e.Data[..500] : e.Data); while (_errors.Count > 8) _errors.Dequeue(); }
                };
                if (!process.Start()) { process.Dispose(); throw new IOException("翻译引擎启动失败。"); }
                _process = process;
                process.BeginErrorReadLine();
                _requests = 0;
                started = true;
            }
            if (started)
            {
                StatusChanged?.Invoke("准备中…");
                string? ready = await process.StandardOutput.ReadLineAsync(token);
                if (ready == null || !ready.Contains("\"ready\"", StringComparison.Ordinal)) throw WorkerError();
            }
            return process;
        }

        public async IAsyncEnumerable<string> StreamAsync(TextChunk chunk, TranslationRequest request, AppSettings settings,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await _queue.WaitAsync(cancellationToken);
            bool completed = false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                lock (_sync) _active = true;
                await EnsureReadyAsync(settings, timeout.Token);
                // Bound the lifetime of native caches, even when the app runs for days.
                if (_requests >= 64) Stop();
                var process = await StartAsync(timeout.Token);
                string id = Guid.NewGuid().ToString("N");
                var message = JsonSerializer.Serialize(new
                {
                    id, text = chunk.Text, source = request.SourceLanguage, target = request.TargetLanguage,
                    detectionText = request.Text[..Math.Min(request.Text.Length, 2000)]
                });
                await process.StandardInput.WriteLineAsync(message.AsMemory(), timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                StatusChanged?.Invoke("翻译中…");
                while (true)
                {
                    string? line = await process.StandardOutput.ReadLineAsync(timeout.Token);
                    if (line == null) throw WorkerError();
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    if (root.GetProperty("id").GetString() != id) throw new IOException("翻译引擎响应不匹配。");
                    string? type = root.GetProperty("type").GetString();
                    if (type == "text")
                    {
                        timeout.CancelAfter(TimeSpan.FromMinutes(2));
                        yield return root.GetProperty("text").GetString() ?? "";
                    }
                    else if (type == "done") { completed = true; _requests++; break; }
                    else if (type == "error") throw new IOException("翻译失败：" + root.GetProperty("message").GetString());
                    else throw new IOException("无法识别翻译引擎响应。");
                }
            }
            finally
            {
                if (!completed) Stop();
                else
                {
                    // Some CPU allocators retain a second model's buffers after a language
                    // switch. Retire that worker at a request boundary, never mid-sentence.
                    bool retire;
                    lock (_sync)
                    {
                        _process?.Refresh();
                        retire = _process is { HasExited: false, WorkingSet64: > 268435456 };
                    }
                    if (retire) Stop();
                }
                lock (_sync) { _active = false; _lastUse = Environment.TickCount64; }
                _queue.Release();
                StatusChanged?.Invoke(completed ? "就绪" : "待机");
            }
        }

        private IOException WorkerError()
        {
            lock (_sync) return new IOException("翻译引擎意外退出。" + (_errors.Count > 0 ? "\n" + _errors.Last() : ""));
        }

        private void ReleaseWhenIdle()
        {
            lock (_sync)
            {
                if (_active || _process == null || Environment.TickCount64 - _lastUse < 30000) return;
                Stop();
            }
            StatusChanged?.Invoke("待机");
        }

        public void Stop()
        {
            Process? process;
            lock (_sync) { process = _process; _process = null; }
            if (process == null) return;
            try { if (!process.HasExited) { process.Kill(entireProcessTree: true); if (!process.WaitForExit(5000)) throw new IOException("翻译引擎未能退出。"); } }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
        }

        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; }
            _idleTimer.Dispose();
            Stop();
        }
    }
}

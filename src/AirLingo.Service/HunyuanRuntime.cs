using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AirLingo.Common;
using AirLingo.Interface;
using AirLingo.Model.Dto;
using AirLingo.Model.Entity;

namespace AirLingo.Service
{
    public sealed class HunyuanRuntime : IModelRuntime, ITranslationEngine
    {
        private readonly string _assets;
        private readonly object _sync = new();
        private readonly SemaphoreSlim _queue = new(1, 1);
        private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        private readonly Timer _idleTimer;
        private readonly Queue<string> _errors = new();
        private Process? _process;
        private Uri? _endpoint;
        private bool _active;
        private bool _disposed;
        private long _lastUse = Environment.TickCount64;
        public event Action<string>? StatusChanged;

        public HunyuanRuntime(AppPaths paths, string? assets = null)
        {
            _assets = Path.Combine(assets ?? paths.BundledAssets, "hunyuan");
            _idleTimer = new Timer(_ => ReleaseWhenIdle(), null, 5000, 5000);
        }

        private string Server => Path.Combine(_assets, "runtime", OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
        private string Model => Path.Combine(_assets, "HY-MT1.5-1.8B-Q4_K_M.gguf");
        public long ModelWorkingSetBytes
        {
            get
            {
                lock (_sync)
                {
                    try { if (_process is { HasExited: false }) { _process.Refresh(); return _process.WorkingSet64; } }
                    catch (InvalidOperationException) { }
                    return 0;
                }
            }
        }

        public Task EnsureReadyAsync(AppSettings settings, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!File.Exists(Server) || !File.Exists(Model))
                throw new FileNotFoundException("内置 HY 翻译资源不完整，请重新安装完整的 AirLingo 安装包。");
            return Task.CompletedTask;
        }

        private async Task StartAsync(CancellationToken token)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_process is { HasExited: false }) return;
                _process?.Dispose();
                using var port = new TcpListener(IPAddress.Loopback, 0);
                port.Start();
                int number = ((IPEndPoint)port.LocalEndpoint).Port;
                port.Stop();
                _endpoint = new Uri($"http://127.0.0.1:{number}/");
                string key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
                var info = new ProcessStartInfo(Server)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(Server)!
                };
                foreach (string arg in new[] { "-m", Model, "--host", "127.0.0.1", "--port", number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--api-key", key, "--ctx-size", "4096", "--parallel", "1", "--gpu-layers", OperatingSystem.IsMacOS() ? "-1" : "0",
                    "--threads", Math.Min(4, Environment.ProcessorCount).ToString(System.Globalization.CultureInfo.InvariantCulture), "--no-webui" }) info.ArgumentList.Add(arg);
                _errors.Clear();
                _process = new Process { StartInfo = info };
                _process.ErrorDataReceived += OnLog;
                _process.OutputDataReceived += OnLog;
                if (!_process.Start()) throw new IOException("HY 翻译引擎启动失败。");
                _process.BeginErrorReadLine();
                _process.BeginOutputReadLine();
            }
            StatusChanged?.Invoke("加载中…");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                lock (_sync)
                {
                    if (_process == null || _process.HasExited)
                        throw new IOException("HY 翻译引擎未能启动。" + (_errors.Count > 0 ? _errors.Last() : ""));
                }
                try
                {
                    using var response = await _http.GetAsync(new Uri(_endpoint!, "health"), timeout.Token);
                    if (response.IsSuccessStatusCode) return;
                }
                catch (HttpRequestException) { }
                await Task.Delay(100, timeout.Token);
            }
        }

        private void OnLog(object? sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (_sync) { _errors.Enqueue(e.Data.Length > 500 ? e.Data[..500] : e.Data); while (_errors.Count > 8) _errors.Dequeue(); }
        }

        public async IAsyncEnumerable<string> StreamAsync(TextChunk chunk, TranslationRequest request, AppSettings settings,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await _queue.WaitAsync(cancellationToken);
            bool completed = false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                lock (_sync) _active = true;
                await EnsureReadyAsync(settings, timeout.Token);
                await StartAsync(timeout.Token);
                string target = Language.Find(request.TargetLanguage).Name;
                string prompt = $"将以下文本翻译为{target}，注意只需要输出翻译后的结果，不要额外解释：\n\n{chunk.Text}";
                using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint!, "v1/chat/completions"))
                {
                    Content = JsonContent.Create(new
                    {
                        model = "HY-MT1.5-1.8B", messages = new[] { new { role = "user", content = prompt } },
                        stream = true, cache_prompt = true, id_slot = 0, max_tokens = 1536,
                        temperature = 0.7, top_p = 0.6, top_k = 20, repeat_penalty = 1.05
                    })
                };
                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var reader = new StreamReader(stream);
                StatusChanged?.Invoke("翻译中…");
                bool stopped = false;
                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line[5..].Trim();
                    if (data == "[DONE]") { completed = stopped; break; }
                    if (data.Length == 0) continue;
                    using var json = JsonDocument.Parse(data);
                    if (!json.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
                    var choice = choices[0];
                    if (choice.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    {
                        timeout.CancelAfter(TimeSpan.FromMinutes(2));
                        yield return content.GetString() ?? "";
                    }
                    if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
                    {
                        if (finish.GetString() != "stop") throw new IOException("当前段落的翻译未完整输出，请缩短文本后重试。");
                        stopped = true;
                    }
                }
                if (!completed) throw new IOException("翻译连接中断，请重试。");
            }
            finally
            {
                if (!completed) Stop();
                lock (_sync) { _active = false; _lastUse = Environment.TickCount64; }
                _queue.Release();
                StatusChanged?.Invoke(completed ? "就绪" : "待机");
            }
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
            try { if (!process.HasExited) { process.Kill(entireProcessTree: true); if (!process.WaitForExit(5000)) throw new IOException("HY 翻译引擎未能退出。"); } }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
        }

        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; }
            _idleTimer.Dispose(); Stop(); _http.Dispose();
        }
    }
}

using System.Diagnostics;
using System.Runtime.CompilerServices;
using AirLingo.Common;
using AirLingo.Interface;
using AirLingo.Model.Dto;
using AirLingo.Model.Entity;

namespace AirLingo.Service
{
    // Only the selected backend exists. The queue also serializes switches with inference.
    public sealed class TranslationRuntime(AppPaths paths, string? assets = null) : IModelRuntime, ITranslationEngine
    {
        private readonly SemaphoreSlim _queue = new(1, 1);
        private IModelRuntime? _runtime;
        private string? _modelID;
        private bool _disposed;
        public event Action<string>? StatusChanged;
        public long ModelWorkingSetBytes => _runtime switch
        {
            CTranslateRuntime opus => opus.ModelWorkingSetBytes,
            HunyuanRuntime hy => hy.ModelWorkingSetBytes,
            _ => 0
        };
        public long ApplicationWorkingSetBytes
        {
            get { using var process = Process.GetCurrentProcess(); return process.WorkingSet64; }
        }

        public async Task EnsureReadyAsync(AppSettings settings, CancellationToken cancellationToken)
        {
            await _queue.WaitAsync(cancellationToken);
            try { await SelectAsync(settings, cancellationToken); }
            finally { _queue.Release(); }
        }

        private async Task SelectAsync(AppSettings settings, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string id = TranslationModel.Find(settings.ModelID).ID;
            if (_modelID == id && _runtime != null) return;
            IModelRuntime candidate = id == "hunyuan" ? new HunyuanRuntime(paths, assets) : new CTranslateRuntime(paths, assets);
            try { await candidate.EnsureReadyAsync(settings, token); }
            catch { candidate.Dispose(); throw; }
            var previous = _runtime;
            try { if (previous != null) await Task.Run(previous.Dispose, CancellationToken.None); }
            catch { candidate.Dispose(); throw; }
            _runtime = candidate;
            _modelID = id;
            if (candidate is CTranslateRuntime opus) opus.StatusChanged += ForwardStatus;
            if (candidate is HunyuanRuntime hy) hy.StatusChanged += ForwardStatus;
            StatusChanged?.Invoke("待机");
        }

        private void ForwardStatus(string status) { if (!_disposed) StatusChanged?.Invoke(status); }

        public async IAsyncEnumerable<string> StreamAsync(TextChunk chunk, TranslationRequest request, AppSettings settings,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await _queue.WaitAsync(cancellationToken);
            try
            {
                await SelectAsync(settings, cancellationToken);
                await foreach (string text in ((ITranslationEngine)_runtime!).StreamAsync(chunk, request, settings, cancellationToken))
                    yield return text;
            }
            finally { _queue.Release(); }
        }

        public void Stop() => _runtime?.Stop();
        public void Dispose() { _disposed = true; _runtime?.Dispose(); _runtime = null; }
    }
}

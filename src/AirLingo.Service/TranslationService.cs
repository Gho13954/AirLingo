using System.Diagnostics;
using System.Runtime.CompilerServices;
using AirLingo.Interface;
using AirLingo.Model.Dto;
using AirLingo.Model.Entity;

namespace AirLingo.Service
{
    public sealed class TranslationService(ITranslationEngine engine) : ITranslationService
    {
        private readonly SemaphoreSlim _queue = new(1, 1);

        public async IAsyncEnumerable<TranslationUpdate> TranslateAsync(TranslationRequest request, AppSettings settings,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.Text)) throw new ArgumentException("请输入需要翻译的文本。");
            if (request.Text.Length > 100000) throw new ArgumentException("单次最多支持 100,000 个字符。");
            if (request.TargetLanguage == "auto" || !Language.All.Any(x => x.Code == request.TargetLanguage))
                throw new ArgumentException("请选择目标语言。");
            if (request.SourceLanguage == request.TargetLanguage)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new(0, 1, request.Text, true, 0, 0);
                yield break;
            }
            await _queue.WaitAsync(cancellationToken);
            try
            {
                var watch = Stopwatch.StartNew();
                double? firstToken = null;
                var chunks = TextChunker.Split(request.Text, request.ChunkSize);
                foreach (var chunk in chunks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return new(chunk.Index, chunks.Count, "", false, watch.Elapsed.TotalSeconds, firstToken);
                    if (!string.IsNullOrWhiteSpace(chunk.Text))
                    {
                        await foreach (string token in engine.StreamAsync(chunk, request, settings, cancellationToken))
                        {
                            if (token.Length == 0) continue;
                            firstToken ??= watch.Elapsed.TotalSeconds;
                            yield return new(chunk.Index, chunks.Count, token, false, watch.Elapsed.TotalSeconds, firstToken);
                        }
                    }
                    yield return new(chunk.Index, chunks.Count, chunk.Separator, true, watch.Elapsed.TotalSeconds, firstToken);
                }
            }
            finally { _queue.Release(); }
        }
    }
}

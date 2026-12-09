using AirLingo.Model.Dto;
using AirLingo.Model.Entity;

namespace AirLingo.Interface
{
    public interface ITranslationService
    {
        IAsyncEnumerable<TranslationUpdate> TranslateAsync(TranslationRequest request, AppSettings settings, CancellationToken cancellationToken);
    }

    public interface ITranslationEngine
    {
        IAsyncEnumerable<string> StreamAsync(TextChunk chunk, TranslationRequest request, AppSettings settings, CancellationToken cancellationToken);
    }

    public interface ILocalStore
    {
        Task<AppSettings> GetSettingsAsync(CancellationToken cancellationToken = default);
        Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<TranslationRecord>> GetHistoryAsync(CancellationToken cancellationToken = default);
        Task AddHistoryAsync(TranslationRecord record, CancellationToken cancellationToken = default);
        Task DeleteHistoryAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);
    }

    public interface IModelRuntime : IDisposable
    {
        Task EnsureReadyAsync(AppSettings settings, CancellationToken cancellationToken);
        void Stop();
    }
}

using AirLingo.Model.Dto;

namespace AirLingo.Interface
{
    public interface ISpeechRuntime : IDisposable
    {
        long WorkingSetBytes { get; }
        IAsyncEnumerable<SpeechUpdate> RecognizeAsync(string? file, string language, CancellationToken token);
        Task StopAsync();
    }
}

namespace AirLingo.Model.Dto
{
    public sealed record TextChunk(int Index, string Text, string Separator);
    public sealed record TranslationRequest(string Text, string SourceLanguage, string TargetLanguage, int ChunkSize);
    public sealed record TranslationUpdate(int ChunkIndex, int TotalChunks, string Text, bool ChunkCompleted, double ElapsedSeconds, double? FirstTokenSeconds);
    public sealed record SetupProgress(string Message, double Percent);
}

namespace AirLingo.Model.Dto
{
    public sealed record SpeechUpdate(string Kind, string? Text = null, double Seconds = 0, bool Stopped = false);
}

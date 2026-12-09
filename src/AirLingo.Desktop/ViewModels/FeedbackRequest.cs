namespace AirLingo.Desktop.ViewModels
{
    public enum FeedbackOperation
    {
        General,
        Save,
        Delete
    }

    public enum FeedbackKind
    {
        Success,
        Notice,
        Error
    }

    public sealed record FeedbackRequest(string Message, FeedbackKind Kind, bool IsToast, FeedbackOperation Action = FeedbackOperation.General)
    {
        public bool IsError => Kind == FeedbackKind.Error;
    }
}

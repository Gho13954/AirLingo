namespace AirLingo.Interface
{
    public interface IGlobalShortcut : IDisposable
    {
        event Action? Pressed;
        IShortcutChange Prepare(string shortcut);
        void Suspend();
        void Resume();
    }

    // A prepared shortcut reserves the new key while retaining the old registration.
    // Disposing without Commit rolls back without leaving the old shortcut unregistered.
    public interface IShortcutChange : IDisposable
    {
        void Commit();
    }
}

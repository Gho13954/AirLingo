using AirLingo.Common;
using AirLingo.Interface;
using AirLingo.Model.Entity;

namespace AirLingo.Service
{
    public sealed class LocalStore(AppPaths paths) : ILocalStore
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private AppSettings? _settings;
        private List<TranslationRecord>? _history;

        private async Task LoadAsync(CancellationToken token)
        {
            _settings ??= await AtomicJsonFile.ReadAsync<AppSettings>(paths.Settings, token) ?? new AppSettings();
            _settings = _settings with
            {
                ModelID = TranslationModel.Find(_settings.ModelID).ID,
                HistoryLimit = Math.Clamp(_settings.HistoryLimit, 0, 1000), ChunkSize = Math.Clamp(_settings.ChunkSize, 300, 500),
                ScreenshotShortcut = string.IsNullOrWhiteSpace(_settings.ScreenshotShortcut) ? new AppSettings().ScreenshotShortcut : _settings.ScreenshotShortcut,
                MinimizeShortcut = string.IsNullOrWhiteSpace(_settings.MinimizeShortcut) ? "Escape" : _settings.MinimizeShortcut,
                ShowShortcut = string.IsNullOrWhiteSpace(_settings.ShowShortcut) ? new AppSettings().ShowShortcut : _settings.ShowShortcut
            };
            _history ??= (await AtomicJsonFile.ReadAsync<List<TranslationRecord>>(paths.History, token) ?? [])
                .OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.ID).Take(_settings.HistoryLimit).ToList();
        }

        public async Task<AppSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try { await LoadAsync(cancellationToken); return _settings!; }
            finally { _gate.Release(); }
        }

        public async Task<IReadOnlyList<TranslationRecord>> GetHistoryAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try { await LoadAsync(cancellationToken); return _history!.ToArray(); }
            finally { _gate.Release(); }
        }

        public async Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            if (settings.HistoryLimit is < 0 or > 1000 || settings.ChunkSize is < 300 or > 500)
                throw new ArgumentException("历史条数应为 0–1000，分段长度应为 300–500。");
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await LoadAsync(cancellationToken);
                if (_settings == settings) return;
                if (_history!.Count > settings.HistoryLimit)
                {
                    var retained = _history.Take(settings.HistoryLimit).ToList();
                    await AtomicJsonFile.WriteAsync(paths.History, retained, cancellationToken);
                    _history = retained;
                }
                await AtomicJsonFile.WriteAsync(paths.Settings, settings, cancellationToken);
                _settings = settings;
            }
            finally { _gate.Release(); }
        }

        public async Task AddHistoryAsync(TranslationRecord record, CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await LoadAsync(cancellationToken);
                var updated = _history!.Where(x => x.ID != record.ID).Prepend(record)
                    .OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.ID).Take(_settings!.HistoryLimit).ToList();
                await AtomicJsonFile.WriteAsync(paths.History, updated, cancellationToken);
                _history = updated;
            }
            finally { _gate.Release(); }
        }

        public async Task DeleteHistoryAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
        {
            var selected = ids.ToHashSet();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await LoadAsync(cancellationToken);
                var updated = _history!.Where(x => !selected.Contains(x.ID)).ToList();
                await AtomicJsonFile.WriteAsync(paths.History, updated, cancellationToken);
                _history = updated;
            }
            finally { _gate.Release(); }
        }
    }
}

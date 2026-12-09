using System.Text.Json;
using System.Text.Json.Serialization;

namespace AirLingo.Common
{
    public static class AtomicJsonFile
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            IgnoreReadOnlyProperties = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken)
        {
            if (!File.Exists(path)) return default;
            try
            {
                await using var stream = File.OpenRead(path);
                return await JsonSerializer.DeserializeAsync<T>(stream, Options, cancellationToken);
            }
            catch (JsonException)
            {
                // Preserve a damaged file for recovery instead of silently overwriting it.
                File.Move(path, path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
                return default;
            }
        }

        public static async Task WriteAsync<T>(string path, T value, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, value, Options, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}

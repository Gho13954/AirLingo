using System.Text;

namespace AirLingo.Service
{
    public static class TextFileImport
    {
        public const int MaximumCharacters = 100000;
        public static bool Supports(string name) => Path.GetExtension(name).ToLowerInvariant() is ".txt" or ".md";

        public static async Task<string> ReadAsync(string name, Stream stream, CancellationToken token = default)
        {
            if (!Supports(name)) throw new InvalidDataException("仅支持 TXT、Markdown 文本文件。");
            // Bound both reads and decoded text; renaming a binary file does not make it text.
            byte[] bytes = new byte[MaximumCharacters * 4 + 5];
            int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: token);
            if (length == bytes.Length) throw new InvalidDataException("单次最多支持 100,000 个字符，请拆分文本后导入。");
            Encoding encoding = new UTF8Encoding(false, true);
            int offset = 0;
            if (bytes.AsSpan(0, length).StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) { encoding = new UTF32Encoding(false, true, true); offset = 4; }
            else if (bytes.AsSpan(0, length).StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) { encoding = new UTF32Encoding(true, true, true); offset = 4; }
            else if (bytes.AsSpan(0, length).StartsWith(new byte[] { 0xff, 0xfe })) { encoding = new UnicodeEncoding(false, true, true); offset = 2; }
            else if (bytes.AsSpan(0, length).StartsWith(new byte[] { 0xfe, 0xff })) { encoding = new UnicodeEncoding(true, true, true); offset = 2; }
            else if (bytes.AsSpan(0, length).StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) offset = 3;
            string text;
            try { text = encoding.GetString(bytes, offset, length - offset); }
            catch (DecoderFallbackException) { throw new InvalidDataException("文件不是有效文本，请使用 UTF-8 或带 BOM 的 Unicode 编码。"); }
            if (text.StartsWith("%PDF-", StringComparison.Ordinal) || text.StartsWith("PK\u0003\u0004", StringComparison.Ordinal) ||
                text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')))
                throw new InvalidDataException("文件内容不是纯文本，无法导入。");
            if (text.Length > MaximumCharacters) throw new InvalidDataException("单次最多支持 100,000 个字符，请拆分文本后导入。");
            return text;
        }
    }
}

using System.Globalization;
using AirLingo.Model.Dto;

namespace AirLingo.Service
{
    public static class TextChunker
    {
        public static IReadOnlyList<TextChunk> Split(string text, int maximum = 400)
        {
            if (maximum is < 300 or > 500) throw new ArgumentOutOfRangeException(nameof(maximum));
            var chunks = new List<TextChunk>();
            // Text elements keep surrogate pairs, combining characters and emoji intact.
            int[] offsets = StringInfo.ParseCombiningCharacters(text);
            int position = 0;
            while (position < offsets.Length)
            {
                int end = Math.Min(position + maximum, offsets.Length);
                int preferred = -1;
                for (int i = position; i < end; i++)
                {
                    char value = text[offsets[i]];
                    if (value is '\r' or '\n') { preferred = i + 1; break; }
                    if (i - position >= 299 && (value is '。' or '！' or '？' or '!' or '?' or ';' or '；' ||
                        value == '.' && (i + 1 == offsets.Length || char.IsWhiteSpace(text[offsets[i + 1]])))) preferred = i + 1;
                }
                if (preferred > position) end = preferred;
                else if (end < offsets.Length)
                {
                    for (int i = end - 1; i >= position + 299; i--)
                    {
                        if (char.IsWhiteSpace(text[offsets[i]])) { end = i + 1; break; }
                    }
                }
                int startOffset = offsets[position];
                int endOffset = end == offsets.Length ? text.Length : offsets[end];
                string segment = text[startOffset..endOffset];
                int contentEnd = segment.Length;
                while (contentEnd > 0 && char.IsWhiteSpace(segment[contentEnd - 1])) contentEnd--;
                string content = segment[..contentEnd];
                string separator = segment[contentEnd..];
                // Blank lines belong to the preceding segment and never invoke the model.
                if (string.IsNullOrWhiteSpace(content) && chunks.Count > 0)
                    chunks[^1] = chunks[^1] with { Separator = chunks[^1].Separator + segment };
                else chunks.Add(new TextChunk(chunks.Count, content, separator));
                position = end;
            }
            return chunks;
        }
    }
}

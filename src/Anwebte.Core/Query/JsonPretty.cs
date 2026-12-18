using System.Text;
using System.Text.Json;

namespace Anwebte.Core.Query;

/// <summary>Indents JSON while copying every token exactly as it appears (escapes, big numbers, emoji).</summary>
public static class JsonPretty
{
    public static bool TryFormat(string json, out string pretty)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var sb = new StringBuilder(json.Length + json.Length / 4);
        var depth = 0;
        var first = true;
        var afterName = false;
        try
        {
            while (reader.Read())
            {
                var t = reader.TokenType;
                if (t is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    depth--;
                    if (!first) { sb.Append('\n'); Indent(sb, depth); }
                    sb.Append(t == JsonTokenType.EndObject ? '}' : ']');
                    first = false;
                    continue;
                }
                if (!afterName)
                {
                    if (!first && depth > 0) sb.Append(',');
                    if (depth > 0) { sb.Append('\n'); Indent(sb, depth); }
                }
                afterName = false;
                first = false;
                switch (t)
                {
                    case JsonTokenType.StartObject: sb.Append('{'); depth++; first = true; break;
                    case JsonTokenType.StartArray: sb.Append('['); depth++; first = true; break;
                    case JsonTokenType.PropertyName:
                        sb.Append('"').Append(Encoding.UTF8.GetString(reader.ValueSpan)).Append("\": ");
                        afterName = true;
                        first = false;
                        break;
                    case JsonTokenType.String:
                        sb.Append('"').Append(Encoding.UTF8.GetString(reader.ValueSpan)).Append('"');
                        break;
                    default:
                        sb.Append(Encoding.UTF8.GetString(reader.ValueSpan));
                        break;
                }
                if (t == JsonTokenType.PropertyName) continue;
            }
            pretty = sb.ToString();
            return reader.BytesConsumed > 0;
        }
        catch (JsonException)
        {
            pretty = json;
            return false;
        }
    }

    static void Indent(StringBuilder sb, int depth) => sb.Append(' ', depth * 2);
}

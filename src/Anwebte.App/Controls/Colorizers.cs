using Anwebte.Core.Variables;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Anwebte.App.Controls;

internal static class ThemeBrushes
{
    public static IBrush Get(string key, IBrush? fallback = null) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) == true && v is IBrush b
            ? b
            : fallback ?? Brushes.Gray;
}

/// <summary>Colors <c>{{variables}}</c>: known ones in the variable color, unknown ones red and underlined.</summary>
public sealed class VariableColorizer(Func<VariableScopes?> scopes) : DocumentColorizingTransformer
{
    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        if (!text.Contains("{{", StringComparison.Ordinal)) return;
        var s = scopes() ?? new VariableScopes();
        foreach (var use in VariableResolver.Scan(text, s))
        {
            var known = use.Value is not null;
            var brush = ThemeBrushes.Get(known ? "SynVariable" : "StatusServerError");
            ChangeLinePart(line.Offset + use.Start, line.Offset + use.Start + use.Length, el =>
            {
                el.TextRunProperties.SetForegroundBrush(brush);
                if (!known) el.TextRunProperties.SetTextDecorations(TextDecorations.Underline);
            });
        }
    }
}

/// <summary>A small JSON tokenizer that colors keys, strings, numbers, literals and punctuation from the theme.</summary>
public sealed class JsonColorizer : DocumentColorizingTransformer
{
    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (ch == '"')
            {
                var start = i++;
                while (i < text.Length && text[i] != '"') i += text[i] == '\\' ? 2 : 1;
                i = Math.Min(i + 1, text.Length);
                var j = i;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                var isKey = j < text.Length && text[j] == ':';
                Paint(line, start, i, isKey ? "SynKey" : "SynString");
            }
            else if (ch == '-' || char.IsDigit(ch))
            {
                var start = i++;
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] is '.' or 'e' or 'E' or '+' or '-')) i++;
                Paint(line, start, i, "SynNumber");
            }
            else if (char.IsLetter(ch))
            {
                var start = i;
                while (i < text.Length && char.IsLetter(text[i])) i++;
                var word = text[start..i];
                if (word is "true" or "false" or "null") Paint(line, start, i, "SynBool");
            }
            else
            {
                if (ch is '{' or '}' or '[' or ']' or ':' or ',') Paint(line, i, i + 1, "SynPunct");
                i++;
            }
        }
    }

    void Paint(DocumentLine line, int start, int end, string key)
    {
        var brush = ThemeBrushes.Get(key);
        ChangeLinePart(line.Offset + start, line.Offset + end, el => el.TextRunProperties.SetForegroundBrush(brush));
    }
}

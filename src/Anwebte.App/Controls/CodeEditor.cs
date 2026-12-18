using Anwebte.Core.Variables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;

namespace Anwebte.App.Controls;

/// <summary>
/// AvaloniaEdit with a bindable <see cref="Text"/>, theme colors, and syntax by <see cref="Language"/>
/// (json, xml, html, javascript, graphql, text). <see cref="SingleLine"/> turns it into a field that never takes a newline.
/// </summary>
public class CodeEditor : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(Text), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string> LanguageProperty = AvaloniaProperty.Register<CodeEditor, string>(nameof(Language), "text");
    public static readonly StyledProperty<bool> IsReadOnlyProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(IsReadOnly));
    public static readonly StyledProperty<bool> SingleLineProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(SingleLine));
    public static readonly StyledProperty<bool> ShowLineNumbersProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(ShowLineNumbers), true);
    public static readonly StyledProperty<bool> WordWrapProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(WordWrap));
    public static readonly StyledProperty<Func<VariableScopes?>?> ScopesProperty =
        AvaloniaProperty.Register<CodeEditor, Func<VariableScopes?>?>(nameof(Scopes));

    /// <summary>Describes a {{variable}} for the hover tip (value, scope, and after a send its trace).</summary>
    public static readonly StyledProperty<Func<string, string?>?> VariableInfoProperty =
        AvaloniaProperty.Register<CodeEditor, Func<string, string?>?>(nameof(VariableInfo));

    /// <summary>Suggestions at a cursor (GraphQL fields, arguments, types); shown while typing and on Ctrl+Space.</summary>
    public static readonly StyledProperty<Func<string, int, IReadOnlyList<Anwebte.Core.GraphQL.CompletionItem>>?> CompletionProviderProperty =
        AvaloniaProperty.Register<CodeEditor, Func<string, int, IReadOnlyList<Anwebte.Core.GraphQL.CompletionItem>>?>(nameof(CompletionProvider));

    readonly TextEditor _editor;
    string? _tipName;
    AvaloniaEdit.CodeCompletion.CompletionWindow? _completion;
    readonly JsonColorizer _json = new();
    bool _pushing;

    /// <summary>Raised when Enter is pressed in a single-line editor.</summary>
    public event EventHandler? Submitted;

    public CodeEditor()
    {
        _editor = new TextEditor
        {
            FontSize = 13,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Padding = new Thickness(6, 4),
        };
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 2;
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.AllowScrollBelowDocument = false;
        _editor[!TextEditor.FontFamilyProperty] = this.GetResourceObservable("Mono").ToBinding();
        _editor[!TextEditor.ForegroundProperty] = this.GetResourceObservable("PageInk").ToBinding();
        _editor[!TextEditor.LineNumbersForegroundProperty] = this.GetResourceObservable("FaintInk").ToBinding();
        _editor.Background = Brushes.Transparent;
        _editor.TextArea.TextView.LineTransformers.Add(new VariableColorizer(() => Scopes?.Invoke()));
        _editor.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xF2, 0xC2, 0x30));
        _editor.TextArea.TextEntering += (_, e) =>
        {
            if (SingleLine && e.Text is { } t && (t.Contains('\n') || t.Contains('\r'))) e.Handled = true;
        };
        _editor.TextArea.KeyDown += (_, e) =>
        {
            if (SingleLine && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                Submitted?.Invoke(this, EventArgs.Empty);
            }
        };
        _editor.Document.TextChanged += (_, _) =>
        {
            if (_pushing) return;
            _pushing = true;
            SetCurrentValue(TextProperty, _editor.Document.Text);
            _pushing = false;
        };
        _editor.TextArea.TextEntered += (_, e) =>
        {
            if (CompletionProvider is null || e.Text is not { Length: 1 } t) return;
            if (char.IsLetter(t[0]) || t[0] is '{' or '(' or ' ' or ':' or '_') ShowCompletion(automatic: true);
        };
        _editor.TextArea.KeyDown += (_, e) =>
        {
            if (CompletionProvider is not null && e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; ShowCompletion(automatic: false); }
        };
        _editor.TextArea.TextView.PointerMoved += (_, e) => UpdateVariableTip(e.GetPosition(_editor));
        _editor.TextArea.TextView.PointerExited += (_, _) => HideVariableTip();
        Content = _editor;
        if (Application.Current is { } app) app.ResourcesChanged += (_, _) => _editor.TextArea.TextView.Redraw();
        ApplyLanguage();
        ApplyMode();
    }

    public TextEditor Editor => _editor;

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Language { get => GetValue(LanguageProperty); set => SetValue(LanguageProperty, value); }
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public bool SingleLine { get => GetValue(SingleLineProperty); set => SetValue(SingleLineProperty, value); }
    public bool ShowLineNumbers { get => GetValue(ShowLineNumbersProperty); set => SetValue(ShowLineNumbersProperty, value); }
    public bool WordWrap { get => GetValue(WordWrapProperty); set => SetValue(WordWrapProperty, value); }
    public Func<VariableScopes?>? Scopes { get => GetValue(ScopesProperty); set => SetValue(ScopesProperty, value); }
    public Func<string, string?>? VariableInfo { get => GetValue(VariableInfoProperty); set => SetValue(VariableInfoProperty, value); }
    public Func<string, int, IReadOnlyList<Anwebte.Core.GraphQL.CompletionItem>>? CompletionProvider
    {
        get => GetValue(CompletionProviderProperty);
        set => SetValue(CompletionProviderProperty, value);
    }

    void ShowCompletion(bool automatic)
    {
        if (CompletionProvider is not { } provider || _completion is not null) return;
        var items = provider(_editor.Document.Text, _editor.CaretOffset);
        if (items.Count == 0) return;
        // A letter typed mid-word only reopens the list for the first letter of a word.
        var caret = _editor.CaretOffset;
        var start = caret;
        while (start > 0 && (char.IsLetterOrDigit(_editor.Document.GetCharAt(start - 1)) || _editor.Document.GetCharAt(start - 1) == '_')) start--;
        if (automatic && caret - start > 1) return;
        var window = new AvaloniaEdit.CodeCompletion.CompletionWindow(_editor.TextArea) { StartOffset = start, EndOffset = caret };
        foreach (var i in items) window.CompletionList.CompletionData.Add(new CompletionEntry(i));
        window.Closed += (_, _) => _completion = null;
        _completion = window;
        window.Show();
    }

    sealed class CompletionEntry(Anwebte.Core.GraphQL.CompletionItem item) : AvaloniaEdit.CodeCompletion.ICompletionData
    {
        public Avalonia.Media.IImage? Image => null;
        public string Text => item.Label;
        public object Content => item.Label;
        public object Description => item.Detail;
        public double Priority => item.Kind == "field" ? 1 : 0;
        public void Complete(AvaloniaEdit.Editing.TextArea textArea, AvaloniaEdit.Document.ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            textArea.Document.Replace(completionSegment, item.Label);
    }

    /// <summary>The {{name}} at a character offset, or null.</summary>
    public static string? VariableAt(string text, int offset)
    {
        if (offset < 0 || offset > text.Length) return null;
        var start = text.LastIndexOf("{{", Math.Min(offset, text.Length - 1) is var o && o < 0 ? 0 : o, StringComparison.Ordinal);
        if (start < 0) return null;
        var end = text.IndexOf("}}", start + 2, StringComparison.Ordinal);
        if (end < 0 || offset > end + 2) return null;
        var name = text[(start + 2)..end].Trim();
        return name.Length == 0 || name.Contains('{') ? null : name;
    }

    void UpdateVariableTip(Point point)
    {
        if (VariableInfo is not { } info) return;
        var pos = _editor.GetPositionFromPoint(point);
        var name = pos is { } p ? VariableAt(_editor.Document.Text, _editor.Document.GetOffset(p.Location)) : null;
        if (name is null) { HideVariableTip(); return; }
        if (name == _tipName) return;
        _tipName = name;
        ToolTip.SetTip(this, info(name));
        ToolTip.SetIsOpen(this, true);
    }

    void HideVariableTip()
    {
        if (_tipName is null) return;
        _tipName = null;
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, null);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty && !_pushing)
        {
            var text = Text ?? "";
            if (_editor.Document.Text != text)
            {
                _pushing = true;
                var caret = _editor.CaretOffset;
                _editor.Document.Text = text;
                _editor.CaretOffset = Math.Min(caret, text.Length);
                _pushing = false;
            }
        }
        else if (change.Property == LanguageProperty) ApplyLanguage();
        else if (change.Property == IsReadOnlyProperty) _editor.IsReadOnly = IsReadOnly;
        else if (change.Property == SingleLineProperty || change.Property == ShowLineNumbersProperty || change.Property == WordWrapProperty) ApplyMode();
        else if (change.Property == ScopesProperty) _editor.TextArea.TextView.Redraw();
    }

    void ApplyMode()
    {
        _editor.ShowLineNumbers = ShowLineNumbers && !SingleLine;
        _editor.WordWrap = WordWrap && !SingleLine;
        _editor.VerticalScrollBarVisibility = SingleLine ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _editor.HorizontalScrollBarVisibility = SingleLine ? Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _editor.Padding = SingleLine ? new Thickness(10, 6, 10, 4) : new Thickness(6, 4);
    }

    void ApplyLanguage()
    {
        var transformers = _editor.TextArea.TextView.LineTransformers;
        transformers.Remove(_json);
        _editor.SyntaxHighlighting = null;
        switch (Language.ToLowerInvariant())
        {
            case "json" or "graphql":
                transformers.Insert(0, _json);
                break;
            case "xml":
                _editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("XML");
                break;
            case "html":
                _editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("HTML");
                break;
            case "javascript" or "js":
                _editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("JavaScript");
                break;
        }
        _editor.TextArea.TextView.Redraw();
    }

    public void Focus() => _editor.TextArea.Focus();
}

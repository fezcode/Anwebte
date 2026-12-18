using Anwebte.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed partial class BodyEditorViewModel : ObservableObject
{
    bool _loading;

    public BodyEditorViewModel()
    {
        UrlEncoded.Changed += () => Changed?.Invoke();
        FormData.Changed += () => Changed?.Invoke();
    }

    public event Action? Changed;

    public static IReadOnlyList<BodyMode> Modes { get; } = Enum.GetValues<BodyMode>();
    public static IReadOnlyList<RawLanguage> Languages { get; } = Enum.GetValues<RawLanguage>();

    [ObservableProperty] BodyMode _mode;
    [ObservableProperty] RawLanguage _language = RawLanguage.Json;
    [ObservableProperty] string _raw = "";
    [ObservableProperty] string _binaryFile = "";
    [ObservableProperty] string _graphQLQuery = "";
    [ObservableProperty] string _graphQLVariables = "";

    public KeyValueTableViewModel UrlEncoded { get; } = new();
    public KeyValueTableViewModel FormData { get; } = new();

    public bool IsNone => Mode == BodyMode.None;
    public bool IsRaw => Mode == BodyMode.Raw;
    public bool IsUrlEncoded => Mode == BodyMode.UrlEncoded;
    public bool IsFormData => Mode == BodyMode.FormData;
    public bool IsBinary => Mode == BodyMode.Binary;
    public bool IsGraphQL => Mode == BodyMode.GraphQL;

    partial void OnModeChanged(BodyMode value)
    {
        OnPropertyChanged(nameof(IsNone));
        OnPropertyChanged(nameof(IsRaw));
        OnPropertyChanged(nameof(IsUrlEncoded));
        OnPropertyChanged(nameof(IsFormData));
        OnPropertyChanged(nameof(IsBinary));
        OnPropertyChanged(nameof(IsGraphQL));
        Notify();
    }

    partial void OnLanguageChanged(RawLanguage value) => Notify();
    partial void OnRawChanged(string value) => Notify();
    partial void OnBinaryFileChanged(string value) => Notify();
    partial void OnGraphQLQueryChanged(string value) => Notify();
    partial void OnGraphQLVariablesChanged(string value) => Notify();
    partial void OnGraphQLOperationChanged(string value) => Notify();

    // ---- GraphQL schema (set by the request tab) ----

    [ObservableProperty] string _graphQLOperation = "";
    [ObservableProperty] Core.GraphQL.GqlSchema? _schema;
    [ObservableProperty] string _schemaStatus = "No schema yet: Fetch schema asks the server (introspection) for completion.";
    [ObservableProperty] bool _isFetchingSchema;
    public IReadOnlyList<Core.GraphQL.GqlType> SchemaTypes => Schema?.UserTypes.Where(t => t.Kind is "OBJECT" or "INTERFACE").ToList() ?? [];

    /// <summary>Asks the request tab to fetch the schema.</summary>
    public Func<Task>? FetchSchema { get; set; }

    partial void OnSchemaChanged(Core.GraphQL.GqlSchema? value)
    {
        OnPropertyChanged(nameof(SchemaTypes));
        if (value is not null) SchemaStatus = $"Schema: {value.UserTypes.Count()} types · completion on";
    }

    public IReadOnlyList<Core.GraphQL.CompletionItem> Complete(string text, int cursor) =>
        Schema is { } s ? Core.GraphQL.Completion.At(s, text, cursor) : CustomCompleter?.Invoke(text, cursor) ?? [];

    /// <summary>Completion for other bodies (a gRPC message's fields); set by the request tab.</summary>
    public Func<string, int, IReadOnlyList<Core.GraphQL.CompletionItem>>? CustomCompleter { get; set; }

    public Func<string, int, IReadOnlyList<Core.GraphQL.CompletionItem>> Completer => Complete;

    void Notify()
    {
        if (!_loading) Changed?.Invoke();
    }

    public void Load(RequestBody b)
    {
        _loading = true;
        Mode = b.Mode;
        Language = b.Language;
        Raw = b.Raw;
        BinaryFile = b.BinaryFile ?? "";
        GraphQLQuery = b.GraphQLQuery;
        GraphQLVariables = b.GraphQLVariables;
        GraphQLOperation = b.GraphQLOperation;
        UrlEncoded.Load(b.UrlEncoded);
        FormData.LoadForm(b.FormData);
        _loading = false;
    }

    public RequestBody ToBody() => new()
    {
        Mode = Mode,
        Language = Language,
        Raw = Raw,
        UrlEncoded = UrlEncoded.ToRows(),
        FormData = FormData.ToFormRows(),
        BinaryFile = BinaryFile.Length == 0 ? null : BinaryFile,
        GraphQLQuery = GraphQLQuery,
        GraphQLVariables = GraphQLVariables,
        GraphQLOperation = GraphQLOperation,
    };
}

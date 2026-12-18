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
    };
}

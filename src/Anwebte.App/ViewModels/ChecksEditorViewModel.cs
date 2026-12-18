using System.Collections.ObjectModel;
using Anwebte.Core.Model;
using Anwebte.Core.Variables;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed partial class AssertionRowViewModel : ObservableObject
{
    [ObservableProperty] bool _enabled = true;
    [ObservableProperty] AssertionSource _source = AssertionSource.Status;
    [ObservableProperty] string _property = "";
    [ObservableProperty] AssertionOp _op = AssertionOp.Equals;
    [ObservableProperty] string _expected = "";

    public bool NeedsProperty => Source is AssertionSource.Header or AssertionSource.JsonPath or AssertionSource.XPath;
    public bool NeedsExpected => Op is not (AssertionOp.Exists or AssertionOp.NotExists);
    public string PropertyHint => Source switch { AssertionSource.Header => "Header name", AssertionSource.JsonPath => "$.path", AssertionSource.XPath => "//xpath", _ => "" };
    public string ExpectedHint => Source == AssertionSource.Schema ? "JSON Schema" : "Expected";
    partial void OnSourceChanged(AssertionSource value) { OnPropertyChanged(nameof(NeedsProperty)); OnPropertyChanged(nameof(PropertyHint)); OnPropertyChanged(nameof(ExpectedHint)); }
    partial void OnOpChanged(AssertionOp value) => OnPropertyChanged(nameof(NeedsExpected));

    public Assertion ToModel() => new(Source, NeedsProperty ? Property.Trim() : "", Op, NeedsExpected ? Expected : "", Enabled);
}

public sealed partial class CaptureRowViewModel : ObservableObject
{
    [ObservableProperty] bool _enabled = true;
    [ObservableProperty] CaptureSource _source = CaptureSource.JsonPath;
    [ObservableProperty] string _expression = "";
    [ObservableProperty] string _variable = "";
    [ObservableProperty] VariableScope _scope = VariableScope.Environment;

    public bool NeedsExpression => Source != CaptureSource.Status;
    public string ExpressionHint => Source switch { CaptureSource.Header => "Header name", CaptureSource.Regex => "Regex (group 1)", CaptureSource.XPath => "//xpath", _ => "$.path" };
    partial void OnSourceChanged(CaptureSource value) { OnPropertyChanged(nameof(NeedsExpression)); OnPropertyChanged(nameof(ExpressionHint)); }

    public Capture ToModel() => new(Source, NeedsExpression ? Expression.Trim() : "", Variable.Trim(), Scope, Enabled);
}

/// <summary>The request's assertion and capture tables.</summary>
public sealed class ChecksEditorViewModel
{
    bool _loading;

    public static IReadOnlyList<AssertionSource> AssertionSources { get; } = Enum.GetValues<AssertionSource>();
    public static IReadOnlyList<AssertionOp> AssertionOps { get; } = Enum.GetValues<AssertionOp>();
    public static IReadOnlyList<CaptureSource> CaptureSources { get; } = Enum.GetValues<CaptureSource>();
    public static IReadOnlyList<VariableScope> CaptureScopes { get; } = [VariableScope.Environment, VariableScope.Collection, VariableScope.Global, VariableScope.Local];

    public ObservableCollection<AssertionRowViewModel> Assertions { get; } = new();
    public ObservableCollection<CaptureRowViewModel> Captures { get; } = new();
    public event Action? Changed;

    public int Count => Assertions.Count(a => a.Enabled) + Captures.Count(c => c.Enabled);

    public void Load(IEnumerable<Assertion> assertions, IEnumerable<Capture> captures)
    {
        _loading = true;
        foreach (var a in Assertions) a.PropertyChanged -= RowChanged;
        foreach (var c in Captures) c.PropertyChanged -= RowChanged;
        Assertions.Clear();
        Captures.Clear();
        foreach (var a in assertions) Add(new AssertionRowViewModel { Enabled = a.Enabled, Source = a.Source, Property = a.Property, Op = a.Op, Expected = a.Expected });
        foreach (var c in captures) Add(new CaptureRowViewModel { Enabled = c.Enabled, Source = c.Source, Expression = c.Expression, Variable = c.Variable, Scope = c.Scope });
        _loading = false;
    }

    void Add(AssertionRowViewModel r) { r.PropertyChanged += RowChanged; Assertions.Add(r); }
    void Add(CaptureRowViewModel r) { r.PropertyChanged += RowChanged; Captures.Add(r); }

    public AssertionRowViewModel AddAssertion()
    {
        var r = new AssertionRowViewModel { Expected = "200" };
        Add(r);
        Changed?.Invoke();
        return r;
    }

    public CaptureRowViewModel AddCapture()
    {
        var r = new CaptureRowViewModel();
        Add(r);
        Changed?.Invoke();
        return r;
    }

    public void Remove(object row)
    {
        if (row is AssertionRowViewModel a && Assertions.Remove(a)) a.PropertyChanged -= RowChanged;
        else if (row is CaptureRowViewModel c && Captures.Remove(c)) c.PropertyChanged -= RowChanged;
        else return;
        Changed?.Invoke();
    }

    public List<Assertion> ToAssertions() => Assertions.Select(a => a.ToModel()).ToList();
    public List<Capture> ToCaptures() => Captures.Where(c => c.Variable.Trim().Length > 0).Select(c => c.ToModel()).ToList();

    void RowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_loading && e.PropertyName is not (nameof(AssertionRowViewModel.NeedsProperty) or nameof(AssertionRowViewModel.NeedsExpected)
                or nameof(AssertionRowViewModel.PropertyHint) or nameof(AssertionRowViewModel.ExpectedHint)
                or nameof(CaptureRowViewModel.NeedsExpression) or nameof(CaptureRowViewModel.ExpressionHint)))
            Changed?.Invoke();
    }
}

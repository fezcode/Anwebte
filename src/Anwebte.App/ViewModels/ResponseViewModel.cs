using Anwebte.Core.Http;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>A response as the response pane shows it.</summary>
public sealed partial class ResponseViewModel : ObservableObject, IDisposable
{
    public ResponseViewModel(ResponseResult result)
    {
        Result = result;
    }

    public ResponseResult Result { get; }

    public string StatusText => Result.ErrorKind switch
    {
        ErrorKind.None => $"{Result.Status} {Result.Reason}".Trim(),
        ErrorKind.Cancelled => "Cancelled",
        ErrorKind.Timeout => "Timed out",
        _ => "Error",
    };

    public void Dispose() => Result.Body?.Dispose();
}

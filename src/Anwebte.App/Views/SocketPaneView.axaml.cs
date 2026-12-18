using Anwebte.App.ViewModels;
using Avalonia.Controls;

namespace Anwebte.App.Views;

public partial class SocketPaneView : UserControl
{
    public SocketPaneView()
    {
        InitializeComponent();
        // Follow new messages: one scroll per batch (the timeline adds in ranges).
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SocketPaneViewModel vm)
                vm.Messages.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && vm.Messages.Count > 0)
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => Timeline.ScrollIntoView(vm.Messages.Count - 1));
                };
        };
    }
}

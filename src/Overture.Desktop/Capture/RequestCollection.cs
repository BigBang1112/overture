using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Overture.Desktop.Capture;

/// <summary>The listed requests, which a new filter replaces in one change instead of one per row.</summary>
internal sealed class RequestCollection : ObservableCollection<RequestViewModel>
{
    public void ReplaceAll(IEnumerable<RequestViewModel> requests)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var request in requests)
        {
            Items.Add(request);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

namespace MarketDeskAI.Core.ViewModels;

public enum PageContentState
{
    Loading,
    Empty,
    Error
}

public sealed class PageStateViewModel : ObservableObject
{
    private PageContentState _state = PageContentState.Empty;
    private string _title = "Nothing to show yet";
    private string _message = "This area is ready for content.";

    public PageContentState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool IsLoading => State == PageContentState.Loading;

    public void ShowLoading(string message = "Preparing this section...")
    {
        State = PageContentState.Loading;
        Title = "Loading";
        Message = message;
        OnPropertyChanged(nameof(IsLoading));
    }

    public void ShowEmpty(string title, string message)
    {
        State = PageContentState.Empty;
        Title = title;
        Message = message;
        OnPropertyChanged(nameof(IsLoading));
    }

    public void ShowError(string message)
    {
        State = PageContentState.Error;
        Title = "Something went wrong";
        Message = message;
        OnPropertyChanged(nameof(IsLoading));
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FridayAI.Mobile.ViewModels;

public partial class SessionsViewModel : ObservableObject
{
    private readonly FridayApiService _api;
    private readonly ChatViewModel _chatVm;

    public ObservableCollection<ChatSessionSummaryDto> Sessions { get; } = new();

    [ObservableProperty]
    public partial DashboardSummaryDto? Summary { get; set; }

    [ObservableProperty]
    public partial string GreetingLine { get; set; } = "FRIDAY Overview";

    [ObservableProperty]
    public partial int TodayTasksCount { get; set; }

    [ObservableProperty]
    public partial int OverdueTasksCount { get; set; }

    [ObservableProperty]
    public partial int ActiveProjectsCount { get; set; }

    [ObservableProperty]
    public partial int UpcomingEventsCount { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial string ErrorBanner { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasErrorBanner { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public SessionsViewModel(FridayApiService api, ChatViewModel chatVm)
    {
        _api = api;
        _chatVm = chatVm;
    }

    [RelayCommand]
    public async Task LoadAllAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        HasErrorBanner = false;

        try
        {
            var summaryTask = _api.GetSummaryAsync();
            var sessionsTask = _api.GetSessionsAsync();
            await Task.WhenAll(summaryTask, sessionsTask);

            if (summaryTask.Result.Success && summaryTask.Result.Data is not null)
            {
                var s = summaryTask.Result.Data;
                Summary = s;
                GreetingLine = string.IsNullOrWhiteSpace(s.GreetingName)
                    ? "FRIDAY Workspace Overview"
                    : $"Workspace for {s.GreetingName}";
                TodayTasksCount = s.TodayTasksCount;
                OverdueTasksCount = s.OverdueTasksCount;
                ActiveProjectsCount = s.ActiveProjectsCount;
                UpcomingEventsCount = s.UpcomingEventsCount;
            }

            if (!sessionsTask.Result.Success || sessionsTask.Result.Data is null)
            {
                ErrorBanner = sessionsTask.Result.ErrorMessage ?? "Could not load conversation history.";
                HasErrorBanner = true;
                return;
            }

            Sessions.Clear();
            foreach (var item in sessionsTask.Result.Data)
            {
                Sessions.Add(item);
            }
            IsEmpty = Sessions.Count == 0;
        }
        finally
        {
            IsBusy = false;
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    public async Task OpenSessionAsync(ChatSessionSummaryDto? session)
    {
        if (session is null) return;
        await _chatVm.LoadSessionAsync(session.Id);
        await Shell.Current.GoToAsync("//chat");
    }

    [RelayCommand]
    public async Task StartNewChatAsync()
    {
        await _chatVm.StartNewConversationAsync();
        await Shell.Current.GoToAsync("//chat");
    }

    [RelayCommand]
    public async Task DeleteSessionAsync(ChatSessionSummaryDto? session)
    {
        if (session is null) return;
        var res = await _api.DeleteSessionAsync(session.Id);
        if (!res.Success)
        {
            ErrorBanner = res.ErrorMessage ?? "Could not delete conversation.";
            HasErrorBanner = true;
            return;
        }
        Sessions.Remove(session);
        IsEmpty = Sessions.Count == 0;
    }
}


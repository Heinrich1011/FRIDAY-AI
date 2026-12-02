using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FridayAI.Mobile.ViewModels;

public partial class TasksViewModel : ObservableObject
{
    private readonly FridayApiService _api;

    public ObservableCollection<MobileTaskItemDto> Tasks { get; } = new();

    public IReadOnlyList<string> PriorityOptions { get; } = new[] { "Low", "Medium", "High", "Critical" };

    [ObservableProperty]
    public partial string SelectedFilter { get; set; } = "open";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial int PendingCount { get; set; }

    [ObservableProperty]
    public partial int OverdueCount { get; set; }

    [ObservableProperty]
    public partial int TodayCount { get; set; }

    [ObservableProperty]
    public partial int CompletedCount { get; set; }

    [ObservableProperty]
    public partial int HighPriorityCount { get; set; }

    [ObservableProperty]
    public partial string NewTaskTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedPriority { get; set; } = "Medium";

    [ObservableProperty]
    public partial string NewTaskCategory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeDueDate { get; set; } = true;

    [ObservableProperty]
    public partial DateTime NewTaskDueDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string StatusBanner { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasStatusBanner { get; set; }

    [ObservableProperty]
    public partial Color StatusBannerColor { get; set; } = MobileThemeColors.CyanAccent;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    private bool _lastBannerIsError;

    public TasksViewModel(FridayApiService api)
    {
        _api = api;
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += (_, _) =>
                MainThread.BeginInvokeOnMainThread(() =>
                    StatusBannerColor = _lastBannerIsError ? MobileThemeColors.StatusErrorSoft : MobileThemeColors.CyanAccent);
        }
    }

    [RelayCommand]
    public async Task LoadTasksAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        HasStatusBanner = false;

        try
        {
            var res = await _api.GetTasksAsync(SelectedFilter);
            if (!res.Success || res.Data is null)
            {
                _lastBannerIsError = true;
                StatusBanner = res.ErrorMessage ?? "Could not load tasks from FRIDAY backend.";
                StatusBannerColor = MobileThemeColors.StatusErrorSoft;
                HasStatusBanner = true;
                return;
            }

            PendingCount = res.Data.PendingCount;
            OverdueCount = res.Data.OverdueCount;
            TodayCount = res.Data.TodayCount;
            CompletedCount = res.Data.CompletedCount;
            HighPriorityCount = res.Data.HighPriorityCount;

            Tasks.Clear();
            foreach (var item in res.Data.Tasks)
            {
                Tasks.Add(item);
            }
            IsEmpty = Tasks.Count == 0;
        }
        finally
        {
            IsBusy = false;
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    public async Task ChangeFilterAsync(string filter)
    {
        SelectedFilter = (filter ?? "all").Trim().ToLowerInvariant();
        await LoadTasksAsync();
    }

    [RelayCommand]
    public async Task AddTaskAsync()
    {
        var title = (NewTaskTitle ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            _lastBannerIsError = true;
            StatusBanner = "Enter a task title first.";
            StatusBannerColor = MobileThemeColors.StatusErrorSoft;
            HasStatusBanner = true;
            return;
        }

        IsBusy = true;
        HasStatusBanner = false;
        try
        {
            DateTime? dueUtc = IncludeDueDate
                ? DateTime.SpecifyKind(NewTaskDueDate.Date.AddHours(18), DateTimeKind.Local).ToUniversalTime()
                : null;

            var res = await _api.CreateTaskAsync(new CreateTaskRequestDto
            {
                Title = title,
                Priority = SelectedPriority,
                Category = string.IsNullOrWhiteSpace(NewTaskCategory) ? null : NewTaskCategory.Trim(),
                DueDateUtc = dueUtc
            });

            if (!res.Success)
            {
                _lastBannerIsError = true;
                StatusBanner = res.ErrorMessage ?? "Failed to create task.";
                StatusBannerColor = MobileThemeColors.StatusErrorSoft;
                HasStatusBanner = true;
                return;
            }

            NewTaskTitle = string.Empty;
            NewTaskCategory = string.Empty;
            _lastBannerIsError = false;
            StatusBanner = $"Added \"{title}\" ({SelectedPriority}).";
            StatusBannerColor = MobileThemeColors.CyanAccent;
            HasStatusBanner = true;
        }
        finally
        {
            IsBusy = false;
        }

        await LoadTasksAsync();
    }

    [RelayCommand]
    public async Task ToggleTaskAsync(MobileTaskItemDto? task)
    {
        if (task is null) return;
        var res = await _api.ToggleTaskAsync(task.Id);
        if (!res.Success)
        {
            _lastBannerIsError = true;
            StatusBanner = res.ErrorMessage ?? "Failed to update task.";
            StatusBannerColor = MobileThemeColors.StatusErrorSoft;
            HasStatusBanner = true;
            return;
        }
        await LoadTasksAsync();
    }

    [RelayCommand]
    public async Task DeleteTaskAsync(MobileTaskItemDto? task)
    {
        if (task is null) return;
        var res = await _api.DeleteTaskAsync(task.Id);
        if (!res.Success)
        {
            _lastBannerIsError = true;
            StatusBanner = res.ErrorMessage ?? "Failed to delete task.";
            StatusBannerColor = MobileThemeColors.StatusErrorSoft;
            HasStatusBanner = true;
            return;
        }
        await LoadTasksAsync();
    }
}


using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>实时日志页显示模型。</summary>
public sealed partial class LogsPageViewModel : ObservableObject
{
    private readonly ObservableLogStore _logStore;
    private INotifyCollectionChanged? _entriesNotifier;

    [ObservableProperty]
    public partial bool AutoScroll { get; set; }

    /// <summary>创建日志页显示模型。</summary>
    /// <param name="logStore">UI 日志存储。</param>
    /// <param name="logDirectory">JSONL 日志目录。</param>
    public LogsPageViewModel(ObservableLogStore logStore, string logDirectory)
    {
        ArgumentNullException.ThrowIfNull(logStore);
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        _logStore = logStore;
        LogDirectory = logDirectory;
        AutoScroll = true;

        foreach (var entry in logStore.Entries)
        {
            Items.Add(new LogItemViewModel(entry));
        }
    }

    /// <summary>日志项。</summary>
    public ObservableCollection<LogItemViewModel> Items { get; } = [];

    /// <summary>日志目录。</summary>
    public string LogDirectory { get; }

    /// <summary>空状态可见性。</summary>
    public Visibility EmptyVisibility
        => Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>开始监听实时日志。</summary>
    public void Attach()
    {
        Detach();
        _entriesNotifier = _logStore.Entries;
        _entriesNotifier.CollectionChanged += OnEntriesChanged;
    }

    /// <summary>停止监听，避免页面释放后仍被日志集合引用。</summary>
    public void Detach()
    {
        if (_entriesNotifier is not null)
        {
            _entriesNotifier.CollectionChanged -= OnEntriesChanged;
            _entriesNotifier = null;
        }
    }

    /// <summary>清空 UI 日志。</summary>
    [RelayCommand]
    private void Clear()
    {
        _logStore.Clear();
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Add when args.NewItems is not null:
                foreach (var entry in args.NewItems.Cast<LogEntry>())
                {
                    Items.Add(new LogItemViewModel(entry));
                }

                break;

            case NotifyCollectionChangedAction.Remove
                when args.OldStartingIndex >= 0
                    && args.OldStartingIndex < Items.Count:
                Items.RemoveAt(args.OldStartingIndex);
                break;

            case NotifyCollectionChangedAction.Reset:
                Items.Clear();
                foreach (var entry in _logStore.Entries)
                {
                    Items.Add(new LogItemViewModel(entry));
                }

                break;
        }

        OnPropertyChanged(nameof(EmptyVisibility));
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Dvc.Desktop.ViewModels;

namespace Dvc.Desktop.Views;

public partial class MainWindow : Window
{
    // Set once the user has agreed to close despite unfinished work, so the
    // close that follows isn't asked about again.
    private bool _closeConfirmed;

    // Set while the close confirmation is showing, so a second close
    // request doesn't open another.
    private bool _confirmingClose;

    // The settings column's width and smallest width while the panel shows:
    // as the layout starts it, or as the splitter last left it.
    private GridLength _settingsWidth;
    private readonly double _settingsMinWidth;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        var settingsColumn = CompressLayout.ColumnDefinitions[2];
        _settingsWidth = settingsColumn.Width;
        _settingsMinWidth = settingsColumn.MinWidth;
        SettingsPanel.PropertyChanged += OnSettingsPanelPropertyChanged;
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    // A hidden settings panel gives its column's width up to the queue, and
    // gets the width it had back when it shows again.
    private void OnSettingsPanelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty)
        {
            return;
        }

        var settingsColumn = CompressLayout.ColumnDefinitions[2];
        if (SettingsPanel.IsVisible)
        {
            settingsColumn.MinWidth = _settingsMinWidth;
            settingsColumn.Width = _settingsWidth;
        }
        else
        {
            _settingsWidth = settingsColumn.Width;
            settingsColumn.MinWidth = 0;
            settingsColumn.Width = new GridLength(0);
        }
    }

    // Files and folders can be dropped. Whether each file is a video the
    // queue takes, and which videos a folder holds, is decided when it's
    // added.
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is not { IsFfmpegReady: true } viewModel || e.DataTransfer.TryGetFiles() is not { } items)
        {
            return;
        }

        // An item from a remote or virtual location has no local path for
        // ffmpeg to read.
        viewModel.Queue.AddVideos(items.Select(item => item.TryGetLocalPath()).OfType<string>());
    }

    // The licences window reads the licence files installed next to the
    // app's exe each time it opens.
    private async void OnShowLicences(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var window = new LicencesWindow { DataContext = viewModel.CreateLicences(AppContext.BaseDirectory) };
        await window.ShowDialog(this);
    }

    // Installing an update ends the app, so with videos waiting or one being
    // compressed it asks first, as closing does, and stops the compression
    // (killing ffmpeg and deleting the unfinished output) before handing
    // over to the updater.
    private async void OnRestartToUpdate(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (viewModel.Queue.CloseWarning is { } warning)
        {
            var confirmed = await ConfirmDialog.ShowAsync(
                this, "Restart to update?", $"Updating closes the app and starts it again. {warning}",
                confirmText: "Restart anyway", cancelText: "Keep working");
            if (!confirmed)
            {
                return;
            }

            await viewModel.Queue.StopAsync();
        }

        viewModel.InstallUpdateAndRestart();
    }

    // Closing with videos waiting or one being compressed asks first. If the
    // user agrees, the compression is stopped, which kills ffmpeg and
    // deletes the unfinished output, before the window closes; otherwise
    // ffmpeg would keep running after the app exits.
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        if (e.Cancel || _closeConfirmed || ViewModel?.Queue is not { } queue)
        {
            return;
        }

        if (_confirmingClose)
        {
            e.Cancel = true;
            return;
        }

        if (queue.CloseWarning is not { } warning)
        {
            return;
        }

        e.Cancel = true;
        _confirmingClose = true;
        try
        {
            var confirmed = await ConfirmDialog.ShowAsync(
                this, "Close Dynamic Video Compressor?", warning, confirmText: "Close anyway", cancelText: "Keep open");
            if (!confirmed)
            {
                return;
            }

            await queue.StopAsync();
            _closeConfirmed = true;
        }
        finally
        {
            _confirmingClose = false;
        }

        Close();
    }
}

using System.ComponentModel;
using System.Diagnostics;
using ComfyLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ComfyLauncher.Pages;

public sealed partial class WorkflowsPage : Page
{
    private List<WorkflowFile> _files = [];
    private bool _scanning;

    public WorkflowsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        if (_scanning)
            return;

        var root = AppServices.Current.Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            StatusText.Text = "Set the ComfyUI folder in Settings.";
            return;
        }

        _scanning = true;
        RefreshButton.IsEnabled = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        StatusText.Text = "Scanning workflows...";
        try
        {
            _files = await Task.Run(() => Scan(root));
            ApplyFilter();
        }
        catch (IOException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            _scanning = false;
            RefreshButton.IsEnabled = true;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private static List<WorkflowFile> Scan(string root)
    {
        var directory = Path.Combine(root, "user", "default", "workflows");
        if (!Directory.Exists(directory))
            return [];

        var files = new List<WorkflowFile>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (Path.GetExtension(path) is not (".json" or ".txt") ||
                Path.GetFileName(path).StartsWith('.'))
                continue;

            try
            {
                var info = new FileInfo(path);
                files.Add(new WorkflowFile(info.Name, Path.GetRelativePath(directory, path),
                    info.FullName, info.Length, info.LastWriteTime));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return files
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ApplyFilter()
    {
        var query = FilterBox.Text.Trim();
        var visible = query.Length == 0
            ? _files.ToList()
            : _files.Where(file =>
                    file.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    file.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        FileList.ItemsSource = visible;
        EmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = $"{visible.Count} of {_files.Count} workflows";
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WorkflowFile file })
            OpenPath(file.FullPath);
    }

    private void OpenFileFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WorkflowFile file })
            OpenPath(Path.GetDirectoryName(file.FullPath));
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WorkflowFile file })
            return;

        var package = new DataPackage();
        package.SetText(file.FullPath);
        Clipboard.SetContent(package);
        StatusText.Text = "Path copied.";
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WorkflowFile file })
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete workflow?",
            Content = $"Delete \"{file.Name}\"? This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        try
        {
            File.Delete(file.FullPath);
            await ScanAsync();
        }
        catch (IOException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var root = AppServices.Current.Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
            return;
        OpenPath(Path.Combine(root, "user", "default", "workflows"));
    }

    private static void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }
}

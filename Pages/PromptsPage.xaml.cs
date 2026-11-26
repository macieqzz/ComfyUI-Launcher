using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using ComfyLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ComfyLauncher.Pages;

public sealed partial class PromptsPage : Page
{
    private const string AllModels = "All models";

    private readonly ObservableCollection<PromptCard> _visible = [];
    private List<PromptCard> _all = [];
    private bool _loading;

    public PromptsPage()
    {
        InitializeComponent();
        PromptList.ItemsSource = _visible;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Keep focus off the model ComboBox so a digit from a navigation
        // accelerator (Ctrl+8) cannot trigger its type-ahead selection.
        RefreshButton.Focus(FocusState.Programmatic);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loading)
            return;

        var root = AppServices.Current.Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            StatusText.Text = "Set the ComfyUI folder in Settings.";
            return;
        }

        _loading = true;
        RefreshButton.IsEnabled = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
        StatusText.Text = "Scanning prompts...";

        try
        {
            var collections = await Task.Run(() => PromptLibrary.Scan(root));
            _all = collections
                .SelectMany(collection => collection.Examples.Select(
                    (example, index) => new PromptCard(collection, example, index + 1)))
                .ToList();

            var previous = ModelFilter.SelectedItem as string;
            var names = collections
                .Select(collection => collection.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ModelFilter.Items.Clear();
            ModelFilter.Items.Add(AllModels);
            foreach (var name in names)
                ModelFilter.Items.Add(name);
            ModelFilter.SelectedItem = previous is not null && names.Contains(previous, StringComparer.OrdinalIgnoreCase)
                ? previous
                : AllModels;

            ApplyFilter();
        }
        catch (IOException ex)
        {
            StatusText.Text = $"Cannot read prompts: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusText.Text = $"Cannot read prompts: {ex.Message}";
        }
        finally
        {
            _loading = false;
            RefreshButton.IsEnabled = true;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text.Trim();
        var model = ModelFilter.SelectedItem as string;
        var all = model is null or AllModels;

        _visible.Clear();
        foreach (var card in _all)
        {
            if (!all && !string.Equals(card.ModelName, model, StringComparison.OrdinalIgnoreCase))
                continue;
            if (query.Length > 0 &&
                !card.Prompt.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !card.RawNegative.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !card.ModelName.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            _visible.Add(card);
        }

        StatusText.Text = $"{_visible.Count} of {_all.Count} prompts";
        EmptyText.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _all.Count == 0
            ? "No exported prompts found. Use Models › Export metadata to create them."
            : "No prompts match the filter.";
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void CopyPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PromptCard card })
            CopyText(card.RawPrompt);
    }

    private void CopyNegative_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PromptCard card })
            CopyText(card.RawNegative);
    }

    private void OpenMedia_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PromptCard card })
            OpenPath(card.MediaPath);
    }

    private void OpenPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PromptCard card })
            OpenPath(card.PageUrl);
    }

    private void OpenWorkflow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PromptCard card } || !card.HasWorkflow)
            return;

        var root = AppServices.Current.Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
            return;

        try
        {
            var folder = Path.Combine(root, "user", "default", "workflows");
            Directory.CreateDirectory(folder);
            var name = PromptLibrary.WorkflowFileName(card.ModelName, card.ExampleNumber);
            File.WriteAllText(Path.Combine(folder, name), PromptLibrary.NormalizeWorkflow(card.Workflow));
            AppServices.Current.OpenBrowser();
            StatusText.Text = $"Saved {name}. Open it from the Workflows panel.";
        }
        catch (IOException ex)
        {
            StatusText.Text = $"Cannot save workflow: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusText.Text = $"Cannot save workflow: {ex.Message}";
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var root = AppServices.Current.Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
            return;
        OpenPath(Path.Combine(root, "user", "default", "prompts"));
    }

    private static void CopyText(string text)
    {
        if (text.Length == 0)
            return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private static void OpenPath(string path)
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

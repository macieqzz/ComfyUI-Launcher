using System.ComponentModel;
using System.Diagnostics;
using ComfyLauncher.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace ComfyLauncher.Pages;

public sealed partial class ModelsPage : Page
{
    private List<ModelFile> _models = [];
    private List<ModelCategory> _categories = [];
    private List<ModelCategory> _modelCategories = [];
    private ModelCategory? _selectedCategory;
    private bool _scanning;
    private bool _metadataLoading;
    private CancellationTokenSource? _metadataFetch;

    public ModelsPage()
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

        var models = Path.Combine(root, "models");
        if (!Directory.Exists(models))
        {
            StatusText.Text = "Models folder not found.";
            return;
        }

        _scanning = true;
        RefreshButton.IsEnabled = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        StatusText.Text = "Scanning models...";
        try
        {
            var categories = await Task.Run(() => ModelLibrary.Scan(models));
            _modelCategories = categories.Where(category => category.HasFiles).ToList();
            _models = _modelCategories
                .SelectMany(category => category.Files)
                .OrderBy(file => file.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var previous = _selectedCategory?.Path;
            var all = new ModelCategory("All models", string.Empty, _models);
            _categories = [all, .. _modelCategories];
            CategoryList.ItemsSource = _categories;
            _selectedCategory = _categories.FirstOrDefault(category => category.Path == previous) ?? all;
            CategoryList.SelectedItem = _selectedCategory;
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

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async void Organize_Click(object sender, RoutedEventArgs e)
    {
        List<ModelCategory> scope;
        if (_selectedCategory is { Path.Length: > 0 } selected)
        {
            if (!_modelCategories.Contains(selected))
            {
                StatusText.Text = "Select a model category to organize.";
                return;
            }

            scope = [selected];
        }
        else
        {
            scope = _modelCategories;
        }

        if (scope.Count == 0)
        {
            StatusText.Text = "Nothing to organize.";
            return;
        }

        var modes = new RadioButtons
        {
            ItemsSource = new[]
            {
                "Base model — directly in SDXL, Flux, ZImageTurbo, ...",
                "Model name — one folder per model"
            },
            SelectedIndex = 0
        };
        var scopeName = scope.Count == 1 ? scope[0].Name : "all model categories";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Organize models",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Move files in {scopeName} into subfolders. Companion metadata and previews move too.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    modes,
                    new TextBlock
                    {
                        Text = "Base-model modes skip files without Civitai metadata. Workflows that reference " +
                               "old model paths may need the model reselected. Stop ComfyUI first if a move fails.",
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    }
                }
            },
            PrimaryButtonText = "Organize",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        var mode = modes.SelectedIndex == 1 ? ModelOrganizeMode.ModelName : ModelOrganizeMode.BaseModel;
        OrganizeButton.IsEnabled = false;
        try
        {
            var categories = scope.ToList();
            var plan = await Task.Run(() => ModelOrganizer.Plan(categories, mode));
            if (plan.Moves.Count == 0)
            {
                StatusText.Text = plan.WithoutMetadata > 0
                    ? $"Nothing to move. {plan.WithoutMetadata} files have no Civitai metadata."
                    : "Nothing to move; files are already organized.";
                return;
            }

            var result = await Task.Run(() => ModelOrganizer.Apply(plan));
            await ScanAsync();
            StatusText.Text = $"Organized {plan.Models} models ({result.Moved} files) into {result.Folders} folders." +
                              (result.Failed > 0 ? $" {result.Failed} files failed." : string.Empty) +
                              (plan.Conflicts > 0 ? $" {plan.Conflicts} name conflicts skipped." : string.Empty);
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
            OrganizeButton.IsEnabled = true;
        }
    }

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Category_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedCategory = CategoryList.SelectedItem as ModelCategory;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var files = _selectedCategory?.Files ?? _models;
        var query = FilterBox.Text.Trim();
        var visible = query.Length == 0
            ? files.ToList()
            : files.Where(file =>
                    file.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    file.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    file.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        FileList.ItemsSource = visible;
        EmptyText.Text = _models.Count == 0
            ? "No local models found."
            : "No models in this category match the filter.";
        EmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = $"{visible.Count} of {_models.Count} files · " +
                          ModelLibrary.FormatSize(_models.Sum(file => file.Size));
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModelFile file })
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete model?",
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

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ModelFile file })
            OpenFolder(Path.GetDirectoryName(file.FullPath));
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModelFile file })
            return;

        var package = new DataPackage();
        package.SetText(file.FullPath);
        Clipboard.SetContent(package);
        StatusText.Text = "Path copied.";
    }

    private async void Metadata_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModelFile file } || _metadataLoading ||
            _metadataFetch is not null)
            return;

        if (file.Category is "Prompts" or "Workflows")
        {
            StatusText.Text = "Metadata applies to model files.";
            return;
        }

        _metadataLoading = true;
        StatusText.Text = "Reading model metadata...";
        try
        {
            var (info, saved) = await ModelMetadataService.LoadOrFetchAsync(
                file.FullPath,
                AppServices.Current.Settings.CivitaiApiKey,
                message => DispatcherQueue.TryEnqueue(() => StatusText.Text = message),
                CancellationToken.None);

            if (info is null)
            {
                StatusText.Text = "No Civitai metadata found for this model.";
                return;
            }

            StatusText.Text = saved ? "Metadata saved." : "Metadata loaded.";
            await ShowMetadataAsync(info, file.FullPath);
        }
        catch (HttpRequestException ex)
        {
            StatusText.Text = $"Metadata request failed: {ex.Message}";
        }
        catch (IOException ex)
        {
            StatusText.Text = $"Metadata failed: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusText.Text = $"Metadata failed: {ex.Message}";
        }
        finally
        {
            _metadataLoading = false;
        }
    }

    private async void FetchAll_Click(object sender, RoutedEventArgs e)
    {
        if (_metadataFetch is not null)
        {
            _metadataFetch.Cancel();
            StatusText.Text = "Cancelling metadata fetch...";
            return;
        }

        if (_metadataLoading || _models.Count == 0)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Fetch metadata?",
            Content = $"Fetch Civitai metadata for {_models.Count} local models? " +
                      "Models without metadata are hashed first, which can take a while for large files.",
            PrimaryButtonText = "Fetch",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        var cancellation = new CancellationTokenSource();
        _metadataFetch = cancellation;
        FetchAllButton.Content = "Cancel metadata";
        var saved = 0;
        var loaded = 0;
        var failed = 0;
        try
        {
            for (var i = 0; i < _models.Count; i++)
            {
                if (cancellation.IsCancellationRequested)
                    break;

                var file = _models[i];
                StatusText.Text = $"Fetching metadata {i + 1}/{_models.Count}: {file.Name}";
                try
                {
                    var (info, wasSaved) = await ModelMetadataService.LoadOrFetchAsync(
                        file.FullPath,
                        AppServices.Current.Settings.CivitaiApiKey,
                        message => DispatcherQueue.TryEnqueue(() => StatusText.Text = message),
                        cancellation.Token);
                    if (info is null)
                        failed++;
                    else if (wasSaved)
                        saved++;
                    else
                        loaded++;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (HttpRequestException)
                {
                    failed++;
                }
                catch (IOException)
                {
                    failed++;
                }
                catch (UnauthorizedAccessException)
                {
                    failed++;
                }
            }
        }
        finally
        {
            var cancelled = cancellation.IsCancellationRequested;
            _metadataFetch = null;
            cancellation.Dispose();
            FetchAllButton.Content = "Fetch all metadata";
            StatusText.Text = $"Metadata: {saved} saved, {loaded} loaded, {failed} not found" +
                              (cancelled ? " (cancelled)." : ".");
        }
    }

    private async void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        var comfyRoot = AppServices.Current.Settings.ComfyRoot ?? string.Empty;
        var exported = 0;
        var prompts = 0;
        var workflows = 0;
        foreach (var file in _models)
        {
            var info = ModelMetadataService.LoadFromSidecar(file.FullPath);
            if (info is null)
                continue;

            try
            {
                var result = ModelMetadataService.Export(info, file.FullPath, comfyRoot);
                exported++;
                prompts += result.Prompts;
                workflows += result.Workflows;
            }
            catch (IOException ex)
            {
                StatusText.Text = $"Export failed: {ex.Message}";
                return;
            }
            catch (UnauthorizedAccessException ex)
            {
                StatusText.Text = $"Export failed: {ex.Message}";
                return;
            }
        }

        if (exported == 0)
        {
            StatusText.Text = "No fetched metadata to export.";
            return;
        }

        await ScanAsync();
        StatusText.Text = $"Exported {exported} models · {prompts} prompts · {workflows} workflows " +
                          "into ComfyUI folders.";
    }

    private async Task ShowMetadataAsync(ModelMetadataInfo info, string modelPath)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{info.Type} · {info.BaseModel} · {info.VersionName}",
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(info.PageUrl))
        {
            var open = new Button { Content = "Open Civitai page" };
            open.Click += (_, _) => OpenUrl(info.PageUrl);
            actions.Children.Add(open);
        }

        string? promptFolder = null;
        string? workflowFolder = null;
        var exportStatus = new TextBlock
        {
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap
        };
        var export = new Button { Content = "Export prompts & workflows" };
        var openPrompts = new Button { Content = "Open prompts folder", IsEnabled = false };
        var openWorkflows = new Button { Content = "Open workflows folder", IsEnabled = false };
        export.Click += (_, _) =>
        {
            try
            {
                var result = ModelMetadataService.Export(info, modelPath,
                    AppServices.Current.Settings.ComfyRoot ?? string.Empty);
                promptFolder = result.PromptFolder;
                workflowFolder = result.WorkflowFolder;
                exportStatus.Text = $"Exported {result.Prompts} prompts and {result.Workflows} " +
                                    "workflows into ComfyUI folders.";
                openPrompts.IsEnabled = true;
                openWorkflows.IsEnabled = true;
            }
            catch (IOException ex)
            {
                exportStatus.Text = ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                exportStatus.Text = ex.Message;
            }
        };
        openPrompts.Click += (_, _) => OpenFolder(promptFolder);
        openWorkflows.Click += (_, _) => OpenFolder(workflowFolder);
        actions.Children.Add(export);
        actions.Children.Add(openPrompts);
        actions.Children.Add(openWorkflows);
        panel.Children.Add(actions);
        panel.Children.Add(exportStatus);

        if (info.Images.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "No example prompts or workflows found in metadata.",
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
        }

        for (var i = 0; i < info.Images.Count; i++)
        {
            var image = info.Images[i];
            var card = new StackPanel { Spacing = 6 };
            card.Children.Add(new TextBlock { Text = $"Example {i + 1}", FontWeight = FontWeights.SemiBold });

            if (!string.IsNullOrWhiteSpace(image.LocalPath) && File.Exists(image.LocalPath))
            {
                card.Children.Add(new Image
                {
                    Source = new BitmapImage(new Uri(image.LocalPath)),
                    Height = 160,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left
                });
            }

            if (image.Prompt.Length > 0)
            {
                var copyPrompt = new Button { Content = "Copy prompt", HorizontalAlignment = HorizontalAlignment.Left };
                copyPrompt.Click += (_, _) => CopyText(image.Prompt);
                card.Children.Add(copyPrompt);
                card.Children.Add(new TextBlock
                {
                    Text = image.Prompt,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                });
            }

            if (image.NegativePrompt.Length > 0)
            {
                card.Children.Add(new TextBlock
                {
                    Text = "Negative prompt",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                card.Children.Add(new TextBlock
                {
                    Text = image.NegativePrompt,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                });
            }

            if (image.Workflow.Length > 0)
            {
                var workflowBox = new TextBox
                {
                    Text = image.Workflow,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap,
                    Height = 160,
                    FontFamily = new FontFamily("Consolas")
                };
                var copyWorkflow = new Button { Content = "Copy workflow", HorizontalAlignment = HorizontalAlignment.Left };
                copyWorkflow.Click += (_, _) => CopyText(image.Workflow);
                var workflowPanel = new StackPanel { Spacing = 6 };
                workflowPanel.Children.Add(workflowBox);
                workflowPanel.Children.Add(copyWorkflow);
                card.Children.Add(new Expander { Header = "Workflow", Content = workflowPanel });
            }

            panel.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Child = card
            });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = info.Name,
            Content = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 560,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            CloseButtonText = "Close"
        };
        await dialog.ShowAsync();
    }

    private static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private void OpenModelsFolder_Click(object sender, RoutedEventArgs e) =>
        AppServices.Current.OpenFolder("models");

    private static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }
}

using ComfyLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ComfyLauncher.Pages;

public sealed class PromptCard
{
    public PromptCard(PromptCollection collection, PromptExample example, int number)
    {
        ModelName = collection.Name;
        ExampleNumber = number;
        Workflow = example.Workflow;
        HasWorkflow = Workflow.Length > 0;
        Header = $"{collection.Name} · Example {number}";
        Meta = string.Join(" · ",
            new[] { collection.Type, collection.BaseModel, collection.VersionName }
                .Where(value => value.Length > 0));
        Prompt = example.Prompt;
        RawPrompt = example.Prompt;
        RawNegative = example.NegativePrompt;

        NegativeVisibility = example.NegativePrompt.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        HasNegative = example.NegativePrompt.Length > 0;
        Negative = NegativeVisibility == Visibility.Visible
            ? $"Negative: {example.NegativePrompt}"
            : string.Empty;

        PageUrl = collection.PageUrl;
        HasPage = PageUrl.Length > 0;

        MediaPath = !string.IsNullOrWhiteSpace(example.LocalPath) && File.Exists(example.LocalPath)
            ? example.LocalPath
            : example.ImageUrl;
        HasMedia = MediaPath.Length > 0;
        Placeholder = "No preview";

        if (MediaPath.Length > 0 && PromptLibrary.IsVideo(MediaPath))
        {
            Placeholder = "Video";
            PlaceholderVisibility = Visibility.Visible;
            MediaLabel = "Open video";
        }
        else if (MediaPath.Length > 0 && PromptLibrary.IsImage(MediaPath))
        {
            var source = MediaPath == example.LocalPath ? MediaPath : PromptLibrary.Thumbnail(MediaPath);
            var bitmap = new BitmapImage { DecodePixelWidth = 520 };
            bitmap.UriSource = new Uri(source, UriKind.Absolute);
            Image = bitmap;
            PlaceholderVisibility = Visibility.Collapsed;
            MediaLabel = "Open image";
        }
        else
        {
            PlaceholderVisibility = Visibility.Visible;
            MediaLabel = "Open image";
        }
    }

    public string ModelName { get; }
    public int ExampleNumber { get; }
    public string Workflow { get; }
    public bool HasWorkflow { get; }
    public string Header { get; }
    public string Meta { get; }
    public string Prompt { get; }
    public string RawPrompt { get; }
    public string RawNegative { get; }
    public string Negative { get; }
    public Visibility NegativeVisibility { get; }
    public bool HasNegative { get; }
    public string PageUrl { get; }
    public bool HasPage { get; }
    public string MediaPath { get; }
    public bool HasMedia { get; }
    public string MediaLabel { get; }
    public ImageSource? Image { get; }
    public Visibility PlaceholderVisibility { get; }
    public string Placeholder { get; }
}

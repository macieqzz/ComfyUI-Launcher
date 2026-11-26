using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ComfyLauncher.Services;

internal static class OmpFixer
{
    private const int MaxErrorChars = 8000;
    private const int ContextLines = 25;

    private static readonly string[] ErrorMarkers =
    [
        "Traceback (most recent call last)",
        "Exception",
        "Error",
        "FAILED",
        "out of memory"
    ];

    private static readonly Regex AnsiPattern = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))",
        RegexOptions.Compiled);

    public static string? Launch(string comfyRoot, string terminalText)
    {
        var error = ExtractError(terminalText);
        if (error is null)
            return "No error was found in the terminal output.";

        var prompt =
            "ComfyUI failed. Diagnose the error below and fix it in this repository. Keep the change minimal. " +
            "If the problem is environmental (missing model, custom node, or dependency), explain the fix instead of editing unrelated code.\n\n" +
            "Terminal output:\n" + error;

        var info = new ProcessStartInfo("omp")
        {
            WorkingDirectory = comfyRoot,
            UseShellExecute = false
        };
        info.ArgumentList.Add(prompt);

        try
        {
            Process.Start(info);
            return null;
        }
        catch (Win32Exception ex)
        {
            return $"Could not start omp: {ex.Message}";
        }
    }

    private static string? ExtractError(string terminalText)
    {
        var text = AnsiPattern.Replace(terminalText, string.Empty).Replace("\r", string.Empty).TrimEnd();
        if (text.Length == 0)
            return null;

        var lines = text.Split('\n');
        var errorLine = -1;
        for (var i = lines.Length - 1; i >= 0 && errorLine < 0; i--)
        {
            foreach (var marker in ErrorMarkers)
            {
                if (!lines[i].Contains(marker, StringComparison.OrdinalIgnoreCase))
                    continue;
                errorLine = i;
                break;
            }
        }

        if (errorLine < 0)
            return null;

        var start = Math.Max(0, errorLine - ContextLines);
        var excerpt = string.Join('\n', lines, start, lines.Length - start).Trim();
        if (excerpt.Length > MaxErrorChars)
            excerpt = excerpt[^MaxErrorChars..];
        return excerpt;
    }
}

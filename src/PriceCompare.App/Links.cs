using System.Diagnostics;
using System.Windows;

namespace PriceCompare.App;

internal static class Links
{
    /// <summary>Opens a web link in the default browser. Only http(s) is allowed, so scraped data can't launch other programs.</summary>
    public static void Open(Uri? uri)
    {
        if (uri is null || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open the link:\n{ex.Message}", "Price Compare", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public static void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No app associated with .json: fall back to Notepad.
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }
}

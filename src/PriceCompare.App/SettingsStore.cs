using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PriceCompare.Core.Config;

namespace PriceCompare.App;

/// <summary>
/// Persists settings in %AppData%\PriceCompare. The SerpApi key is encrypted with Windows DPAPI
/// (current user), so the settings file can't be read or copied to another account/PC to steal it.
/// </summary>
public sealed class SettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PriceCompare.SerpApiKey.v1");

    public string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PriceCompare");

    public string SettingsPath => Path.Combine(Folder, "settings.json");

    public string ShopsPath => Path.Combine(Folder, "shops.json");

    private sealed class PersistedSettings
    {
        public AppSettings Settings { get; set; } = new();

        public string? SerpApiKeyProtected { get; set; }
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new AppSettings();
            }

            var persisted = JsonSerializer.Deserialize<PersistedSettings>(File.ReadAllText(SettingsPath), ShopCatalog.JsonOptions)
                            ?? new PersistedSettings();
            persisted.Settings.SerpApiKey = Unprotect(persisted.SerpApiKeyProtected);
            return persisted.Settings;
        }
        catch (Exception)
        {
            // Corrupt settings: start with defaults rather than refusing to open.
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Folder);
        var persisted = new PersistedSettings
        {
            Settings = settings,
            SerpApiKeyProtected = Protect(settings.SerpApiKey),
        };

        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(persisted, ShopCatalog.JsonOptions));
        File.Move(temp, SettingsPath, overwrite: true);
    }

    /// <summary>Loads the user's shops.json, creating it from the built-in defaults on first run.</summary>
    public ShopCatalogFile LoadCatalog(out string? warning) => LoadCatalog(out warning, out _);

    /// <param name="info">Set when the user's shops.json was replaced by a newer built-in version.</param>
    public ShopCatalogFile LoadCatalog(out string? warning, out string? info)
    {
        warning = null;
        info = null;
        EnsureShopsFile();

        try
        {
            var catalog = ShopCatalog.Parse(File.ReadAllText(ShopsPath));
            var builtIn = ShopCatalog.LoadDefault();

            if (catalog.CatalogVersion < builtIn.CatalogVersion)
            {
                var backup = Path.Combine(Folder, $"shops.v{catalog.CatalogVersion}.bak.json");
                File.Copy(ShopsPath, backup, overwrite: true);
                File.WriteAllText(ShopsPath, ShopCatalog.DefaultJson());
                info = $"Shop list updated to version {builtIn.CatalogVersion}. Your previous shops.json was saved as {Path.GetFileName(backup)}.";
                return builtIn;
            }

            return catalog;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            warning = $"Your shops.json could not be read, so the built-in shop list is used.\n\n{ex.Message}\n\n{ShopsPath}";
            return ShopCatalog.LoadDefault();
        }
    }

    public void EnsureShopsFile()
    {
        if (!File.Exists(ShopsPath))
        {
            ResetShopsFile();
        }
    }

    public void ResetShopsFile()
    {
        Directory.CreateDirectory(Folder);
        if (File.Exists(ShopsPath))
        {
            File.Copy(ShopsPath, ShopsPath + ".bak", overwrite: true);
        }

        File.WriteAllText(ShopsPath, ShopCatalog.DefaultJson());
    }

    private static string? Protect(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return null;
        }

        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret.Trim()), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    private static string? Unprotect(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}

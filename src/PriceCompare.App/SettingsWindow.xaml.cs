using System.Windows;
using System.Windows.Navigation;
using PriceCompare.Core.Config;
using PriceCompare.Core.Models;
using PriceCompare.Core.Providers;

namespace PriceCompare.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly List<ProviderToggle> _toggles;

    public SettingsWindow(AppSettings settings, IReadOnlyList<IOfferProvider> providers, SettingsStore store)
    {
        InitializeComponent();

        _settings = settings;
        _store = store;
        Result = settings;

        CountryBox.ItemsSource = Countries.All;
        CountryBox.SelectedItem = Countries.Get(settings.Country);
        SerpApiKeyBox.Password = settings.SerpApiKey ?? string.Empty;
        MaxProductsBox.Text = settings.MaxProductsPerShop.ToString();
        TimeoutBox.Text = settings.TimeoutSeconds.ToString();
        HideUnrelatedBox.IsChecked = settings.HideUnrelatedResults;
        HideOutliersBox.IsChecked = settings.HidePriceOutliers;
        HideAccessoriesBox.IsChecked = settings.HideAccessories;

        _toggles = providers.Select(p => new ProviderToggle(p.Id, p.Name, settings.IsProviderEnabled(p.Id))).ToList();
        ProvidersList.ItemsSource = _toggles;
    }

    public AppSettings Result { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MaxProductsBox.Text, out var maxProducts) || maxProducts is < 1 or > 10)
        {
            MessageBox.Show(this, "Products per shop must be a number from 1 to 10.", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            MaxProductsBox.Focus();
            return;
        }

        if (!int.TryParse(TimeoutBox.Text, out var timeout) || timeout is < 5 or > 120)
        {
            MessageBox.Show(this, "Time limit must be a number from 5 to 120 seconds.", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            TimeoutBox.Focus();
            return;
        }

        _settings.Country = (CountryBox.SelectedItem as Country ?? Countries.Default).Code;
        _settings.SerpApiKey = string.IsNullOrWhiteSpace(SerpApiKeyBox.Password) ? null : SerpApiKeyBox.Password.Trim();
        _settings.MaxProductsPerShop = maxProducts;
        _settings.TimeoutSeconds = timeout;
        _settings.HideUnrelatedResults = HideUnrelatedBox.IsChecked == true;
        _settings.HidePriceOutliers = HideOutliersBox.IsChecked == true;
        _settings.HideAccessories = HideAccessoriesBox.IsChecked == true;

        // Keep switched-off ids of sources that aren't in the current shops.json, so they stay off if re-added.
        var known = _toggles.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _settings.DisabledProviders = _settings.DisabledProviders
            .Where(id => !known.Contains(id))
            .Concat(_toggles.Where(t => !t.Enabled).Select(t => t.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Result = _settings;
        DialogResult = true;
    }

    private void OpenShops_Click(object sender, RoutedEventArgs e)
    {
        _store.EnsureShopsFile();
        Links.OpenFile(_store.ShopsPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        _store.EnsureShopsFile();
        Links.OpenFile(_store.Folder);
    }

    private void ResetShops_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Replace your shops.json with the built-in default? Your current file is kept as shops.json.bak.",
            "Restore default shops", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes)
        {
            _store.ResetShopsFile();
        }
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Links.Open(e.Uri);
        e.Handled = true;
    }
}

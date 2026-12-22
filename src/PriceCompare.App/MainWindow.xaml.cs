using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Navigation;
using PriceCompare.Core.Config;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Providers;
using PriceCompare.Core.Search;

namespace PriceCompare.App;

public partial class MainWindow : Window
{
    private readonly SettingsStore _store = new();
    private readonly HttpFetcher _http = new();
    private readonly ObservableCollection<OfferRow> _rows = [];
    private readonly ObservableCollection<ProviderStatusRow> _statuses = [];

    private AppSettings _settings = new();
    private ShopCatalogFile _catalog = new();
    private CancellationTokenSource? _searchCts;
    private bool _loadingCountry;

    public MainWindow()
    {
        InitializeComponent();

        ResultsGrid.ItemsSource = _rows;
        ProviderList.ItemsSource = _statuses;

        var view = CollectionViewSource.GetDefaultView(_rows);
        view.SortDescriptions.Add(new SortDescription(nameof(OfferRow.Total), ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription(nameof(OfferRow.ShippingSort), ListSortDirection.Ascending));
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = _store.Load();
        _catalog = _store.LoadCatalog(out var warning, out var info);
        if (warning is not null)
        {
            MessageBox.Show(this, warning, "Price Compare", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (info is not null)
        {
            StatusText.Text = info;
        }

        _loadingCountry = true;
        CountryBox.ItemsSource = Countries.All;
        CountryBox.SelectedItem = Countries.Get(_settings.Country);
        _loadingCountry = false;

        QueryBox.Focus();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _searchCts?.Cancel();
        _http.Dispose();
    }

    private void QueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = SearchAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _searchCts?.Cancel();
        }
    }

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e) =>
        QueryPlaceholder.Visibility = string.IsNullOrEmpty(QueryBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void SearchButton_Click(object sender, RoutedEventArgs e) => _ = SearchAsync();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _searchCts?.Cancel();

    private void CountryBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingCountry || CountryBox.SelectedItem is not Country country || country.Code == _settings.Country)
        {
            return;
        }

        _settings.Country = country.Code;
        _store.Save(_settings);

        if (!string.IsNullOrWhiteSpace(QueryBox.Text) && _rows.Count > 0)
        {
            _ = SearchAsync();
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var providers = ProviderFactory.CreateAll(_catalog, _http);
        var dialog = new SettingsWindow(_settings.Clone(), providers, _store) { Owner = this };

        if (dialog.ShowDialog() == true)
        {
            _settings = dialog.Result;
            _store.Save(_settings);

            _loadingCountry = true;
            CountryBox.SelectedItem = Countries.Get(_settings.Country);
            _loadingCountry = false;
        }

        // shops.json may have been edited or reset from the dialog.
        _catalog = _store.LoadCatalog(out var warning);
        if (warning is not null)
        {
            MessageBox.Show(this, warning, "Price Compare", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task SearchAsync()
    {
        var query = QueryBox.Text.Trim();
        if (query.Length < 2)
        {
            StatusText.Text = "Type at least 2 characters.";
            return;
        }

        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        var service = new PriceSearchService(ProviderFactory.CreateAll(_catalog, _http));

        _rows.Clear();
        _statuses.Clear();
        foreach (var provider in service.Providers.Where(p => _settings.IsProviderEnabled(p.Id)))
        {
            _statuses.Add(new ProviderStatusRow(provider.Id, provider.Name));
        }

        SetBusy(true);
        var country = Countries.Get(_settings.Country);
        StatusText.Text = $"Searching {_statuses.Count} sources for \"{query}\", delivery to {country.Name}...";

        var finished = false;
        var progress = new Progress<ProviderResult>(result =>
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }

            _statuses.FirstOrDefault(s => s.Id == result.ProviderId)?.Apply(result);

            // Offers stream in as each source finishes; the final merged list replaces them at the end.
            if (!finished)
            {
                foreach (var offer in result.Offers)
                {
                    _rows.Add(new OfferRow(offer));
                }

                MarkBest();
            }
        });

        try
        {
            var outcome = await service.SearchAsync(query, _settings, progress, cts.Token);
            finished = true;

            foreach (var result in outcome.Providers)
            {
                _statuses.FirstOrDefault(s => s.Id == result.ProviderId)?.Apply(result);
            }

            _rows.Clear();
            foreach (var offer in outcome.Offers)
            {
                _rows.Add(new OfferRow(offer));
            }

            MarkBest();
            StatusText.Text = Summary(outcome);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                StatusText.Text = "Search stopped.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Search failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                SetBusy(false);
                _searchCts = null;
            }

            cts.Dispose();
        }
    }

    private static string Summary(SearchOutcome outcome)
    {
        if (outcome.Offers.Count == 0)
        {
            var failed = outcome.Providers.Count(p => p.State is ProviderState.Failed or ProviderState.TimedOut);
            return failed > 0
                ? $"No offers found. {failed} source(s) failed; hover the red chips for details."
                : "No offers found. Try a more general search or the exact model number.";
        }

        var best = outcome.Offers.Where(o => o.ShippingKnown).MinBy(o => o.Total) ?? outcome.Offers[0];
        var row = new OfferRow(best);
        var shops = outcome.Offers.Select(o => o.Shop).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var hidden = outcome.HiddenOutliers > 0
            ? $" {outcome.HiddenOutliers} complete systems/bundles hidden (see Settings)."
            : string.Empty;
        return $"{outcome.Offers.Count} offers from {shops} shops. Cheapest delivered to {outcome.Country.Name}: {row.TotalText} at {best.Shop}.{hidden}";
    }

    private void MarkBest()
    {
        var best = _rows.Where(r => r.Offer.ShippingKnown).MinBy(r => r.Total);
        foreach (var row in _rows)
        {
            row.IsBest = ReferenceEquals(row, best);
        }
    }

    private void SetBusy(bool busy)
    {
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
    }

    private void ResultsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is OfferRow row)
        {
            Links.Open(row.Url);
        }
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Links.Open(e.Uri);
        e.Handled = true;
    }
}

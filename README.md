# Price Compare

A Windows desktop app that searches several online shops at once and lists every offer with **price, shipping cost to your country and total**, cheapest first.

Default delivery country is **Belgium**; switch to the Netherlands, Luxembourg, Germany or France from the toolbar or in Settings.

## Sources

| Source | How it works | Notes |
|---|---|---|
| **bol.com** | Search page, then schema.org JSON-LD on product pages | BE/NL. Free shipping from €25, else €2.99. Partner sellers include shipping in their price. |
| **Coolblue** | Same | BE/NL. Free delivery. |
| **MediaMarkt** | Same | BE only. Marketplace sellers usually state their shipping on the page; otherwise "?". |
| **Alternate** | Same | BE. Shipping fee shown as "?". |
| **Tweakers Pricewatch** | Off by default | Tweakers shows a cookie-consent page (DPG Media) to anything that isn't a full browser, so searches never reach the results. |
| **idealo.de** | German comparison site, reads the lowest price per product from its search results | Product pages are behind a bot check, so the price is "from" and shipping is "?". Prices come from German shops and not all of them ship abroad. |
| **Amazon EU** (Hagglezon-style) | Finds the product (ASIN) on your local Amazon, then checks the same ASIN on amazon.com.be / .nl / .de / .fr / .it / .es | Shipping rules per store to BE/NL, for items sold and shipped by Amazon. Each row links to Hagglezon. |
| **Google Shopping** | Through [SerpApi](https://serpapi.com/google-shopping-api) | Optional. Needs an API key; the free plan has 250 searches/month. Broadest coverage. |

All sources run in parallel, each with its own time limit. Results stream in as each source finishes. A coloured chip per source shows how it went; hover a red chip to see why it failed.

## Using it

1. Download `PriceCompare.exe` from the latest [release](../../releases) or from the artifact of the latest successful [build](../../actions/workflows/build.yml). It's a single self-contained file, so no .NET install is needed.
2. Run it, type a product (model numbers work best) and press **Enter**.
3. Double-click a row, or click **Open**, to go to the shop.

**How to read the results**

- **Total** = price + shipping to the selected country. The cheapest offer with a known shipping cost is highlighted in green.
- **Shipping "?"** means the cost couldn't be determined; the total then shows `+ ?`. Hover the cell for details.
- Results whose title doesn't contain most of your search words (accessories, unrelated items) are hidden. A model number such as `5800X3D` must always match, so a search for it won't show the 9800X3D.
- Complete systems and bundles (priced over 3x the typical price for the search, e.g. gaming PCs that contain the CPU you searched) are hidden. The status line says how many.
- Accessories and spare parts made to fit the product ("HEPA filter geschikt voor Miele HX1", "vhbw Filter für ...") are hidden, unless your search asks for them (e.g. "miele hx1 filter").
- All three filters can be turned off in Settings.

## Settings

Stored in `%AppData%\PriceCompare\`:

- `settings.json`: country, sources on/off, time limit, products per shop. The SerpApi key is encrypted with Windows DPAPI for your user account and is never stored in plain text.
- `shops.json`: the shop catalog (search URLs, product-link patterns, shipping rules). Created from the built-in default on first run.

### Adding or fixing a shop

Shops change their HTML now and then. Most fixes and new shops only need `shops.json` (**Settings > Open shops.json**), with no rebuild:

```jsonc
{
  "id": "krefel",
  "name": "Krëfel",
  "searchUrls": { "BE": "https://www.krefel.be/nl/zoeken?q={query}" },
  "productLinkPattern": "href=\"(/nl/p/[^\"?#]+)\"",
  "shipping": { "BE": { "fee": 4.95, "freeFrom": 50 } }
}
```

- `searchUrls`: per delivery country, or `"*"` for any. `{query}` is replaced by the URL-encoded search text.
- `productLinkPattern`: a regex that finds product links on the search page. Group 1 is the URL (relative is fine).
- `shipping`: per country. A country without a rule means the shop is skipped for that country. `fee: null` = unknown.
- `isAggregator: true` for comparison sites where offers on the page belong to other sellers.
- `searchResultPattern`: instead of opening product pages, read title and price straight from the search page (named groups `url`, `title`, `price`). Used for idealo.
- `matchTextPattern`: extra text from the product page (group 1) used only for relevance, for shops that title products by part number (MediaMarkt: "AMD 100-100000651POF Processor").

The built-in list has a `catalogVersion`. When a new app version ships a newer list, your `shops.json` is replaced automatically and the old one kept as `shops.v<N>.bak.json`.

The shop must publish schema.org `Product` JSON-LD on its product pages. Most large shops do, because Google uses it.

**Restore default shops** in Settings brings back the built-in file (your old one is kept as `shops.json.bak`).

## Limitations

- **Scraping is best effort.** The product-link patterns in the default catalog follow each shop's known URL format, but they were not tested against the live sites during development. If a source keeps saying "nothing found", its pattern probably needs a tweak in `shops.json`.
- **Bot checks.** Amazon and some shops sometimes answer with a CAPTCHA, especially after many searches in a row. The app reports this as a failed source; trying again later usually works. Google Shopping through SerpApi doesn't have this problem.
- **Shipping rules are defaults** (collected December 2026) for standard home delivery of items sold by the shop itself. Prime, Select, bulky items and marketplace sellers can differ.
- **Personal use.** Scraping may be against some shops' terms of service. The app makes a handful of requests per search, like a person browsing; don't turn it into a bulk crawler.

## Development

Requirements: .NET 8 SDK. The WPF app builds on Windows only; the core library and tests build anywhere.

```powershell
dotnet build PriceCompare.sln
dotnet run --project tests/PriceCompare.Core.Tests     # offline tests, exit code 0 = pass
dotnet run --project src/PriceCompare.App
```

Debug a shop from the command line. `--dump` saves every downloaded page plus a request log, `--all` turns the filters off, and `--replay` re-runs a search offline against a saved dump:

```powershell
dotnet run --project src/PriceCompare.Cli -- --query "5800X3D" --dump C:\Temp\pc-dump --all
dotnet run --project src/PriceCompare.Cli -- --query "5800X3D" --replay C:\Temp\pc-dump
```

Publish a single-file exe:

```powershell
dotnet publish src/PriceCompare.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

### Structure

```
src/PriceCompare.Core/          platform-independent logic (net8.0)
  Config/                       settings model, shop catalog + shops.default.json
  Http/                         shared HTTP client (cookies, compression, browser headers)
  Parsing/JsonLdExtractor.cs    schema.org Product/Offer/AggregateOffer reader
  Pricing/                      price parsing ("€ 1.299,-"), shipping text and rules
  Providers/                    shop (JSON-LD), Amazon EU, Google Shopping (SerpApi)
  Search/                       parallel search, relevance filter, merge and sort
src/PriceCompare.App/           WPF UI (net8.0-windows)
src/PriceCompare.Cli/           command-line search: smoke tests, --dump and --replay for debugging
tests/PriceCompare.Core.Tests/  dependency-free test runner with HTML/JSON fixtures
```

The core library has no Windows dependencies, so a web front end (ASP.NET Core) can reuse it later.

### CI

`.github/workflows/build.yml` builds and tests on `windows-latest` and uploads `PriceCompare.exe` as an artifact.

To publish a release: **Actions > build > Run workflow**, fill in a version such as `v0.1.0`, and run it. The workflow tags the commit and creates a GitHub release with the exe attached. Pushing a `v*` tag does the same.

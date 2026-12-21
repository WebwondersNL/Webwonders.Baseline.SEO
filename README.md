# Webwonders.Baseline.SEO

SEO tools for Umbraco 17.

## Install

Requires Umbraco 17 (.NET 10).

```
dotnet add package Webwonders.Baseline.SEO
```

Every feature is off until it is switched on in appsettings.

## IndexNow

Tells search engines straight away when an Umbraco page is published, unpublished or deleted, through [IndexNow](https://www.indexnow.org/). One submission to `api.indexnow.org` is shared with every IndexNow engine (Bing, Yandex, Seznam, Naver, Yep and others). Normal crawling and the sitemap keep working as before. IndexNow only makes changes show up faster.

### Setup

1. Make a key, for example with `uuidgen | tr -d - | tr A-Z a-z`. A key is 8 to 128 characters: letters, digits and dashes.
2. Add the settings, normally in `appsettings.Production.json`:

```json
"Webwonders": {
  "SEO": {
    "IndexNow": {
      "Enabled": true,
      "Key": "your-key"
    }
  }
}
```

Nothing needs setting up in Bing Webmaster Tools. The key file is the verification.

### What it does

- Serves `/{key}.txt` with the key on every host of the site while enabled.
- Publish: sends the URL of each published culture. When the publish changes URLs below the page, those go out too: after a rename (old and new URL), when pages come back with their parent, and when a page is hidden.
- Move: sends the old and new URLs of the page and the pages below it.
- Unpublish (a page or one culture), move to the recycle bin, delete: sends the URLs that stop working, including the pages below.
- Sorting and restoring from the recycle bin send nothing. A restored page comes back unpublished.
- URLs are grouped per host and sent in the background on IndexNow's own queue, so publishing and Umbraco's search indexing never wait.
- **Only sent when the environment is Production.** Elsewhere the URLs are logged instead (`IndexNow: ... not sent because the environment is Development`).

Left out:
- protected pages
- `localhost` and `*.umbraco.io` hosts
- excluded hosts and document types
- pages where a hide property is true on the page or an ancestor

A published URL sent in the last 10 minutes is not sent again. URLs that stop working always go out.

### All settings (`Webwonders:SEO:IndexNow`)

| Setting | Default | |
|---|---|---|
| `Enabled` | `false` | Turns everything on. |
| `Key` | | Required. |
| `Endpoint` | `https://api.indexnow.org/indexnow` | |
| `ExcludedHosts` | `[]` | Matched on the end of the host name. |
| `ExcludedDocumentTypes` | `[]` | Leaves out these document types and everything below them. |
| `HidePropertyAliases` | `["hideFromSearchEngines"]` | Boolean properties that hide a page and everything below it. Configured values are added to the default. |
| `ResubmitWindowMinutes` | `10` | Applies to published URLs only. `0` sends every time. |

### Checking it on Live

- `https://your-site/{key}.txt` shows the key.
- After publishing a page, the log shows `IndexNow: sent 1 URLs for your-site, status 200` (or `202` while the key is still being validated).
- A `403` means the key file could not be read. A `422` means a URL does not belong to the host.

## Development

Repository layout:

- `src/`: the package (`Webwonders.Baseline.SEO.csproj`). C# in `Configuration/`, `NotificationHandlers/` and `Services/`.
- `.github/workflows/build.yml`: builds every push and pull request to `main`.
- `.github/workflows/publish.yml`: publishes to NuGet when a GitHub release is published. The release tag is the version, for example `v17.0.0`.

# YRoute.Invoicing

A .NET library that reads, validates, writes and converts invoices: ZUGFeRD / Factur-X, XRechnung, EDIFACT INVOIC, DSFinV-K, JSON, CSV and Excel, plus PDFs and scans through an AI model of your choice.

**[Documentation and examples](src/YRoute.Invoicing/README.md)**

## Build and test

```
dotnet test YRoute.Invoicing.slnx
dotnet pack YRoute.Invoicing.slnx -c Release -o artifacts
```

Every format is read into one model (`Invoice`) and written from it; there are no direct conversions between two formats. All invoices in the tests are invented. Please do not add real ones.

## Release

Push a tag `v1.2.3` (or `v1.2.3-preview.1`); the `release` workflow tests, packs with that version and pushes to nuget.org. It signs in through nuget.org trusted publishing (policy for `release.yml`), so no API key is stored.

## License

MIT — see [LICENSE](LICENSE). The embedded Noto Sans fonts are licensed under the [SIL Open Font License 1.1](src/YRoute.Invoicing/Fonts/OFL.txt).

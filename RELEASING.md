# Releasing SmartHttpClient

Packages are published by GitHub Actions ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)), never from a local machine.
This guarantees every version on NuGet is built from a commit that exists on GitHub.

## One-time setup

1. On nuget.org: **Account > API Keys > Create**. Scope it to *Push* for the package `SmartHttpClient` only.
2. On GitHub: **Settings > Secrets and variables > Actions > New repository secret**.
   Name: `NUGET_API_KEY`, value: the key from step 1.

## Every release

1. Update `<Version>` and `<PackageReleaseNotes>` in `SmartHttpClient/SmartHttpClient.csproj`,
   and the "What's New" section in `SmartHttpClient/docs/README.md`.
2. Commit and push to `master`. Wait for the **CI** workflow to go green.
3. Tag the commit with the same version and push the tag:

   ```powershell
   git tag v1.1.1
   git push origin v1.1.1
   ```

   The workflow checks that the tag matches `<Version>`, builds, runs all tests on .NET 8, 9, 10 and 11,
   validates the public API, then pushes the `.nupkg` and `.snupkg` to NuGet.
4. After it is live on NuGet, set `<PackageValidationBaselineVersion>` in the `.csproj` to the version
   you just released, so future builds are checked against it. Commit that change.

## What protects users from breaking changes

- **Package validation** (`EnablePackageValidation`) fails the build if any public type or member is
  removed or changed compared with `PackageValidationBaselineVersion`.
- **Tests** run on every supported framework on every push and pull request.
- A breaking change needs a new major version (2.0.0) and a suppression file; see
  [Package validation](https://learn.microsoft.com/dotnet/fundamentals/apicompat/package-validation/overview).

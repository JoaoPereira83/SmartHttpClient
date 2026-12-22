# Releasing SmartHttpClient

Packages are published by GitHub Actions ([`.github/workflows/publish.yml`](.github/workflows/publish.yml)),
never from a local machine. This guarantees every version on NuGet is built from a commit that exists on GitHub.

Publishing uses [NuGet Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing):
no API key is stored anywhere. Each release gets a short-lived key that only works for that run.

## One-time setup (done)

On nuget.org: **your name > Trusted Publishing > Create**, with:

| Field | Value |
|---|---|
| Package owner | `JoaoPereira` |
| Packages | `SmartHttpClient` |
| Repository owner | `JoaoPereira83` |
| Repository | `SmartHttpClient` |
| Workflow file | `publish.yml` |
| Environment | `production` |

If you rename `publish.yml`, the `production` environment, or the repository, update the policy too,
or publishing fails with an authorization error.

## Every release

1. Update `<Version>` and `<PackageReleaseNotes>` in `SmartHttpClient/SmartHttpClient.csproj`,
   and the "What's New" section in `SmartHttpClient/docs/README.md` (the NuGet page).
   Copy that file over `README.md` at the repository root (the GitHub page) so they match.
2. Commit and push to `master`. Wait for the **CI** workflow to go green.
3. Tag the commit with the same version and push the tag:

   ```powershell
   git tag v1.1.2
   git push origin v1.1.2
   ```

   The **Publish** workflow checks that the tag matches `<Version>`, builds, runs all tests on .NET 8, 9,
   10 and 11, validates the public API, runs the Native AOT check, then pushes the `.nupkg` and `.snupkg`
   to NuGet. nuget.org then takes 5-15 minutes to validate and list the new version.
4. After it is live on NuGet, set `<PackageValidationBaselineVersion>` in the `.csproj` to the version
   you just released, so future builds are checked against it. Commit that change.

## What protects users from breaking changes

- **Package validation** (`EnablePackageValidation`) fails the build if any public type or member is
  removed or changed compared with `PackageValidationBaselineVersion`.
- **Tests** run on every supported framework on every push and pull request.
- A breaking change needs a new major version (2.0.0) and a suppression file; see
  [Package validation](https://learn.microsoft.com/dotnet/fundamentals/apicompat/package-validation/overview).

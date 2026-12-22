# Publishing readmd

The release entry point is [release.yml](../.github/workflows/release.yml). Ordinary branches and pull requests only run CI. NuGet.org Trusted Publishing must grant the individual profile `MoaidHathot` (or the GitHub variable `NUGET_USER`) permission to publish `readmd*` from `MoaidHathot/readmd`, workflow filename `release.yml`, environment `nuget`. Restrict the GitHub environment to version tags (`v*`). No stored NuGet key is needed.

1. Ensure the exact Masrah version in `Directory.Build.props` is indexed on NuGet.org. Set `Version` in `src/Readmd.Cli/Readmd.Cli.csproj` and update the install examples. Use a suffix such as `-preview.1` for a prerelease.
2. Run `./pack.ps1` and `./packaging/test-tool.ps1 -Feed artifacts/nupkg`. Merge to `main` and check the three-platform CI run.
3. At the tested commit, create and push only the matching tag:

   ```powershell
   $version = ./packaging/release-version.ps1 -Tag v0.10.0-preview.2
   git tag -a "v$version" -m "readmd $version"
   git push origin "v$version"
   ```

The release validates the tag and ancestry, runs CI on the tag, and builds self-contained binaries for six targets. Only the `nuget` job has an OIDC identity. It publishes the exact `dist-nupkg` archive after those checks. A separate job compares the indexed package with the tested files, excluding NuGet's repository signature, before creating the GitHub release. Versions with suffixes are marked as prereleases.

For a transient failure, re-run failed jobs on the tag. If NuGet declines the token exchange, verify the account and policy (including activation). If a package already exists, its contents must match the tested archive. Never retag a published version; make a new version for corrections.

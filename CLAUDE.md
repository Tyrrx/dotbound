# CLAUDE.md

## Nix-first build

`nix build` (`flake.nix`, `buildDotnetModule`) is the primary build of this tool, not `dotnet build` or `dotnet pack`. Every change must keep it working inside the offline Nix sandbox:

- A new root file that affects the build, such as `Directory.Build.props`, must be added to the flake's source fileset.
- An added or updated NuGet package requires regenerating `deps.json` with the `fetch-deps` script.
- Nothing in the build may need network access, git history, or tools restored at build time.
- The installed binary must stay at `bin/dotnet-architecture-mcp`.

When a change touches the build or packaging, its design must state the impact on Nix, and `nix build` must be verified.

# Tasks

## 1. Shared package details

- [x] 1.1 Create the root `Directory.Build.props` with `Authors`, `PackageLicenseExpression`, `PackageReadmeFile`, `RepositoryUrl` and `PackageProjectUrl` (`https://github.com/Tyrrx/dotbound`), `PackageTags` (`mcp;architecture;ddd;clean-architecture;roslyn`) and the README `None` item. Remove these from `src/Mcp/Mcp.csproj`, keeping `PackageId`, `ToolCommandName` and `Description` there. Add `../Directory.Build.props` to the fileset in `nix/package.nix`. Verify: `nix build .#nupkg`, then the packed metadata of `Dotbound.<version>.nupkg` (`unzip -p … '*.nuspec'`) shows the authors, license, readme, repository URL, project URL and all five tags.

## 2. Attributes package

- [x] 2.1 Add `PackageId` `Dotbound.Attributes` and a `Description` to `src/Dotbound.Attributes/Dotbound.Attributes.csproj`. In the `nupkg` build phase of `nix/package.nix`, also run `dotnet pack src/Dotbound.Attributes/Dotbound.Attributes.csproj` with the same version, flags (without `PackAsTool`) and output folder. Verify: `nix build .#nupkg` contains `Dotbound.Attributes.<version>.nupkg`, built offline with no change to `deps.json`. Its metadata has the shared details and no dependencies, and it contains `lib/netstandard2.0/Dotbound.Attributes.dll` and `README.md`.
- [x] 2.2 Consumer check: in a scratch project, add a local feed with the nupkg and run `dotnet add package Dotbound.Attributes`, add `[assembly: Layer("Domain", 0)]` and build. Verify: the build succeeds, and `result/bin/dotbound validate` on that solution no longer exits 2.

## 3. README

- [x] 3.1 In `README.md`, change `--project Mcp` to `--project src/Mcp` and `--project Tests` to `--project test/Tests` in the Run section and the self-check line under "Where the model lives". Add `dotnet add package Dotbound.Attributes` to Install. Verify: `grep -n -- '--project' README.md` shows only the new paths, and `dotnet run --project src/Mcp -- check dotbound.slnx` runs.

## 4. Integration

- [x] 4.1 Verify `nix build` still produces a working `result/bin/dotbound` (`result/bin/dotbound validate dotbound.slnx`), `dotnet build dotbound.slnx` and `dotnet test --project test/Tests` pass, and both nupkgs carry the updated README.

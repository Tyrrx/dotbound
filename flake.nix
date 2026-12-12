{
  description = "MCP server for DDD and Clean Architecture analysis of C# solutions";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = { self, nixpkgs }:
    let
      forAllSystems = nixpkgs.lib.genAttrs [ "x86_64-linux" "aarch64-linux" ];
      # The only place a version is written. CI tags and releases v<version> from it.
      version = "0.1.0";
    in {
      packages = forAllSystems (system:
        let
          pkgs = nixpkgs.legacyPackages.${system};
          sdk = pkgs.dotnetCorePackages.sdk_11_0;
          common = {
            pname = "dotnet-architecture-mcp";
            inherit version;
            src = pkgs.lib.fileset.toSource {
              root = ./.;
              fileset = pkgs.lib.fileset.unions [ ./Architecture.Attributes ./Core ./Application ./Infrastructure ./Mcp ./global.json ./README.md ];
            };
            projectFile = "Mcp/Mcp.csproj";
            nugetDeps = ./deps.json;
            dotnet-sdk = sdk;
          };
        in {
          default = pkgs.buildDotnetModule (common // {
            # MSBuildLocator needs a full SDK at runtime to load solutions
            dotnet-runtime = sdk;
            makeWrapperArgs = [ "--prefix" "PATH" ":" "${sdk}/bin" ];
            executables = [ "Mcp" ];
            postFixup = "mv $out/bin/Mcp $out/bin/dotnet-architecture-mcp";
            meta.mainProgram = "dotnet-architecture-mcp";
          });

          # Portable (RID-less) .NET tool package for nuget.org. The hook's packNupkg would pack per RID.
          nupkg = pkgs.buildDotnetModule (common // {
            pname = "dotnet-architecture-mcp-nupkg";
            buildPhase = ''
              runHook preBuild
              dotnet pack Mcp/Mcp.csproj -c Release --no-restore \
                -p:PackAsTool=true -p:Version=${version} \
                -p:ContinuousIntegrationBuild=true -p:Deterministic=true \
                -o $out
              runHook postBuild
            '';
            installPhase = "runHook preInstall; runHook postInstall";
            dontFixup = true;
          });
        });
    };
}

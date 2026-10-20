{
  description = "MCP server for DDD and Clean Architecture analysis of C# solutions";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = { self, nixpkgs }:
    let
      forAllSystems = nixpkgs.lib.genAttrs [ "x86_64-linux" "aarch64-linux" ];
    in {
      packages = forAllSystems (system:
        let
          pkgs = nixpkgs.legacyPackages.${system};
          sdk = pkgs.dotnetCorePackages.sdk_11_0;
        in {
          default = pkgs.buildDotnetModule {
            pname = "dotnet-architecture-mcp";
            version = "0.1.0";
            src = pkgs.lib.fileset.toSource {
              root = ./.;
              fileset = pkgs.lib.fileset.unions [ ./Architecture.Attributes ./Core ./Application ./Infrastructure ./Mcp ./global.json ];
            };
            projectFile = "Mcp/Mcp.csproj";
            nugetDeps = ./deps.json;
            dotnet-sdk = sdk;
            # MSBuildLocator needs a full SDK at runtime to load solutions
            dotnet-runtime = sdk;
            makeWrapperArgs = [ "--prefix" "PATH" ":" "${sdk}/bin" ];
            executables = [ "Mcp" ];
            postFixup = "mv $out/bin/Mcp $out/bin/dotnet-architecture-mcp";
            meta.mainProgram = "dotnet-architecture-mcp";
          };
        });
    };
}

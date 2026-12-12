{
  description = "MCP server for DDD and Clean Architecture analysis of C# solutions";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = { self, nixpkgs }:
    let
      forAllSystems = f: nixpkgs.lib.genAttrs [ "x86_64-linux" "aarch64-linux" ]
        (system: f nixpkgs.legacyPackages.${system});
      # The only place a version is written. CI tags and releases v<version> from it.
      version = "0.2.0";
    in {
      packages = forAllSystems (pkgs: {
        default = pkgs.callPackage ./nix/package.nix { inherit version; };
        nupkg = pkgs.callPackage ./nix/package.nix { inherit version; nupkg = true; };
      });

      devShells = forAllSystems (pkgs: {
        default = pkgs.callPackage ./nix/shell.nix { };
      });
    };
}

{ mkShell, dotnetCorePackages }:

let sdk = dotnetCorePackages.sdk_11_0;
in mkShell {
  packages = [ sdk ];
  DOTNET_ROOT = "${sdk}/share/dotnet";
}

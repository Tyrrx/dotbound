{ lib, buildDotnetModule, dotnetCorePackages, version, nupkg ? false }:

let
  sdk = dotnetCorePackages.sdk_11_0;
  common = {
    inherit version;
    src = lib.fileset.toSource {
      root = ../.;
      fileset = lib.fileset.unions [ ../src ../global.json ../README.md ../Directory.Build.props ../assets/icon.png ];
    };
    projectFile = "src/Mcp/Mcp.csproj";
    nugetDeps = ../deps.json;
    dotnet-sdk = sdk;
  };
in
if nupkg then
  # Portable (RID-less) .NET tool package and the attributes package for nuget.org. The hook's packNupkg would pack per RID.
  buildDotnetModule (common // {
    pname = "dotbound-nupkg";
    buildPhase = ''
      runHook preBuild
      dotnet pack src/Mcp/Mcp.csproj -c Release --no-restore \
        -p:PackAsTool=true -p:Version=${version} \
        -p:ContinuousIntegrationBuild=true -p:Deterministic=true \
        -o $out
      dotnet pack src/Dotbound.Attributes/Dotbound.Attributes.csproj -c Release --no-restore \
        -p:Version=${version} \
        -p:ContinuousIntegrationBuild=true -p:Deterministic=true \
        -o $out
      runHook postBuild
    '';
    installPhase = "runHook preInstall; runHook postInstall";
    dontFixup = true;
  })
else
  buildDotnetModule (common // {
    pname = "dotbound";
    # MSBuildLocator needs a full SDK at runtime to load solutions
    dotnet-runtime = sdk;
    makeWrapperArgs = [ "--prefix" "PATH" ":" "${sdk}/bin" ];
    executables = [ "Mcp" ];
    postFixup = "mv $out/bin/Mcp $out/bin/dotbound";
    meta.mainProgram = "dotbound";
  })

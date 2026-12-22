param([string]$Tag)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $version = ([xml](Get-Content Desktop/Desktop.csproj -Raw)).Project.PropertyGroup.Version
    if (!$version -or ($Tag -and $Tag -cne "v$version")) {
        throw "Expected tag v$version, got $Tag"
    }
    dotnet build 'ALMOST COACH.slnx' -c Release -m:1
    if ($LASTEXITCODE) { throw 'Build failed' }
    dotnet Tests/bin/Release/net10.0/Tests.dll
    if ($LASTEXITCODE) { throw 'Tests failed' }

    $out = 'artifacts/win-x64'
    dotnet publish Desktop/Desktop.csproj -c Release -m:1 -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $out
    if ($LASTEXITCODE) { throw 'Publish failed' }

    $file = 'ALMOST-COACH.exe'
    $source = Get-Item "$out/AlmostCoach.Desktop.exe"
    if ($source.VersionInfo.ProductVersion.Split('+')[0] -cne $version) {
        throw 'Packaged executable version mismatch'
    }
    Copy-Item -LiteralPath $source.FullName -Destination "artifacts/$file" -Force
    $hash = (Get-FileHash "artifacts/$file" -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $file" | Set-Content "artifacts/$file.sha256" -Encoding ascii
    Write-Host "Ready v$version ($hash)"
} finally {
    Pop-Location
}

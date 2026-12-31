#Requires -Version 7
param(
    [switch]$Offline,
    [string]$Compiler = "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $version = ([xml](Get-Content -Raw -LiteralPath 'BthBuddy/BthBuddy.csproj')).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part version.' }
    $out = Join-Path $root "release/$version"
    $stage = Join-Path $out 'portable'
    $publish = Join-Path $root "work/publish-$version"
    $prefix = "DeviceBuddy-$version-win-x64"
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    $options = @()
    if ($Offline) { $options += @('--source', "$root/BthBuddy/packages", '-p:NuGetAudit=false') }
    dotnet publish BthBuddy -c Release -r win-x64 --self-contained true -o $publish -p:UseSharedCompilation=false -m:1 @options
    if ($LASTEXITCODE) { throw "Publish failed ($LASTEXITCODE)" }
    $app = Join-Path $publish '设备助手.exe'
    if ((Get-Item -LiteralPath $app).VersionInfo.ProductVersion -ne $version) { throw 'Version mismatch.' }
    Copy-Item -LiteralPath $app, 'packaging/使用说明.txt', 'PRIVACY.md' -Destination $stage

    # Collect notices from the actual dependency versions resolved by the SDK.
    $assets = Get-Content -Raw -LiteralPath BthBuddy/obj/project.assets.json | ConvertFrom-Json -AsHashtable
    $packages = @{}
    foreach ($key in $assets.libraries.Keys) {
        $parts = $key.Split('/')
        $packages[$parts[0]] = $parts[1]
    }
    foreach ($framework in $assets.project.frameworks.Values) {
        foreach ($download in $framework.downloadDependencies) {
            $packages[$download.name] = ($download.version -replace '^\[','').Split(',')[0].TrimEnd(']')
        }
    }
    $notices = Join-Path $stage 'THIRD-PARTY-NOTICES.txt'
    Copy-Item -LiteralPath 'THIRD-PARTY-NOTICES.md' -Destination $notices -Force
    foreach ($name in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64',
            'SkiaSharp.NativeAssets.Win32', 'HarfBuzzSharp.NativeAssets.Win32', 'Avalonia.Angle.Windows.Natives',
            'Microsoft.Web.WebView2')) {
        $pkg = $packages[$name]
        if (!$pkg) { throw "Missing version for $name" }
        $paths = foreach ($cache in $assets.packageFolders.Keys) {
            $folder = Join-Path $cache "$name/$pkg"
            if (Test-Path -LiteralPath $folder) { $folder }
        }
        $folder = $paths | Select-Object -First 1
        if (!$folder) { throw "Cannot find $name $pkg" }
        $licenses = Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(LICENSE(\.txt)?|THIRD-PARTY-NOTICES\.txt)$'
        if (!$licenses) { throw "Missing notices for $name" }
        foreach ($file in $licenses) {
            Add-Content -LiteralPath $notices -Value ("{0}{0}=== {1} {2} — {3} ==={0}" -f [Environment]::NewLine, $name, $pkg, $file.Name)
            Add-Content -LiteralPath $notices -Value (Get-Content -Raw -LiteralPath $file.FullName)
        }
    }
    Add-Content -LiteralPath $notices -Value (Get-Content -Raw -LiteralPath (Join-Path (Split-Path $Compiler) 'license.txt'))
    $files = @('设备助手.exe', '使用说明.txt', 'PRIVACY.md', 'THIRD-PARTY-NOTICES.txt') | ForEach-Object { Join-Path $stage $_ }
    $zip = Join-Path $out "$prefix-portable.zip"
    Compress-Archive -LiteralPath $files -DestinationPath $zip -CompressionLevel Optimal -Force
    & $Compiler --quiet "--define=AppVersion=$version" "$PSScriptRoot\DeviceBuddy.iss"
    if ($LASTEXITCODE) { throw "Installer failed ($LASTEXITCODE)" }
    $setup = Join-Path $out "$prefix-setup.exe"
    $sums = foreach ($file in @($setup, $zip)) {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant(), (Split-Path -Leaf $file)
    }
    $sums | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii
    $sums
}
finally { Pop-Location }

# Builds the files for a GitHub release into artifacts\: the installer and the portable zip.
# Needs the .NET SDK and Inno Setup 6.7 or later (winget install JRSoftware.InnoSetup).
# Run from any folder: powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$output = "$root\artifacts"
$app = "$output\VlanManager-$($version -replace '\.0$')"
$zip = "$output\VlanManager-$version-Portable-win-x64.zip"

$iscc = @((Get-Command iscc -ErrorAction SilentlyContinue).Source) + @("$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles | ForEach-Object { "$_\Inno Setup 6\ISCC.exe" }) |
    Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup was not found. Install it with: winget install JRSoftware.InnoSetup' }

# Files from an earlier build must not end up in the release.
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish "$root\src\VlanManager.App" -c Release -p:Platform=x64 -p:SelfContained=true -o $app
if ($LASTEXITCODE) { throw 'The app could not be built.' }
Copy-Item "$root\LICENSE" "$app\LICENSE.txt"

Compress-Archive -Path $app -DestinationPath $zip -Force
& $iscc /Q "/DVersion=$version" "/DSource=$app" "/DOutput=$output" "$PSScriptRoot\installer.iss"
if ($LASTEXITCODE) { throw 'The installer could not be built.' }

Get-FileHash $zip, "$output\VlanManager-$version-Setup.exe" -Algorithm SHA256 |
    ForEach-Object { '{0}  {1}' -f $_.Hash, (Split-Path $_.Path -Leaf) }

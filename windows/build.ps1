# Builds the Windows release: the installer, and a zip for people who prefer one.
#
#   powershell -ExecutionPolicy Bypass -File windows\build.ps1
#
# Needs the .NET 10 SDK and Inno Setup. Both can be anywhere; say where if they
# aren't on the PATH.
param(
    [string]$Dotnet = 'dotnet',
    [string]$InnoCompiler = 'iscc',
    [string]$Output = "$PSScriptRoot\dist",
    [int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'

[xml]$props = Get-Content "$PSScriptRoot\Directory.Build.props"
$version = ($props.Project.PropertyGroup.Version | Where-Object { $_ }).Trim()
$published = "$Output\Cache"

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory $Output | Out-Null

& $Dotnet publish "$PSScriptRoot\src\Cache.App\Cache.App.csproj" -c Release -r win-x64 -o $published -m:$Jobs -v:q -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'The app did not build.' }
# A crash-dump tool .NET brings along. Cache never runs it.
Remove-Item "$published\createdump.exe" -ErrorAction SilentlyContinue

& $InnoCompiler /Qp "/DAppVersion=$version" "/DPublished=$published" "/O$Output" "$PSScriptRoot\installer\Cache.iss"
if ($LASTEXITCODE -ne 0) { throw 'The installer did not build.' }

Copy-Item "$PSScriptRoot\..\LICENSE" "$published\LICENSE.txt"
Compress-Archive -Path $published -DestinationPath "$Output\Cache-$version-windows-x64.zip" -CompressionLevel Optimal

Get-ChildItem $Output -File | ForEach-Object {
    '{0}  {1}  {2:n1} MB' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name, ($_.Length / 1MB)
}

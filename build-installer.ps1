# Builds dist\SPrimePC-Setup.exe. Needs the .NET 9 SDK and Inno Setup 6.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet publish "$root\src\SPrimePC.App" -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "$root\publish" --nologo -v q
if ($LASTEXITCODE) { throw 'Publish failed' }
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found' }
& $iscc /Q "$root\installer\SPrimePC.iss"
if ($LASTEXITCODE) { throw 'Installer build failed' }
Get-Item "$root\dist\SPrimePC-Setup.exe"

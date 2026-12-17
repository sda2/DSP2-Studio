# Builds the DSP2-Studio release: tests, self-contained programs, MSI, portable ZIP and checksums.
#   powershell -ExecutionPolicy Bypass -File build-release.ps1 [-Version 1.0.0] [-SkipTests]
param([string]$Version = '1.0.0', [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$pub  = Join-Path $root 'artifacts\publish'
$rel  = Join-Path $root "artifacts\release\v$Version"
Set-Location $root

if (-not $SkipTests) { dotnet test DSP2-Studio.slnx -c Release; if ($LASTEXITCODE) { throw 'tests failed' } }

Remove-Item -Recurse -Force $pub, $rel -ErrorAction SilentlyContinue
foreach ($p in 'src\Dsp2.Studio', 'src\Dsp2.Cli') {
    dotnet publish $p -c Release -r win-x64 -o $pub -p:Version=$Version
    if ($LASTEXITCODE) { throw "publish $p failed" }
}
Get-ChildItem $pub -Filter *.pdb | Remove-Item

python tools\md2html.py docs
dotnet build installer\DSP2-Studio.Installer.wixproj -c Release -p:ProductVersion=$Version
if ($LASTEXITCODE) { throw 'installer failed' }

New-Item -ItemType Directory -Force $rel | Out-Null
Copy-Item (Join-Path $root "artifacts\installer\DSP2-Studio-$Version-x64.msi") $rel

# portable ZIP: programs, settings, licence, documentation
$stage = Join-Path $root "artifacts\portable\DSP2-Studio-$Version"
Remove-Item -Recurse -Force (Split-Path $stage) -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$stage\docs" | Out-Null
Copy-Item "$pub\DSP2-Studio.exe", "$pub\dsp2.exe", "$pub\appsettings.json", README.md, CHANGELOG.md $stage
Copy-Item LICENSE "$stage\LICENSE.txt"
Copy-Item docs\*.md, docs\*.html "$stage\docs"
Copy-Item -Recurse docs\img "$stage\docs\img"
Compress-Archive -Path $stage -DestinationPath "$rel\DSP2-Studio-$Version-portable-win-x64.zip" -Force

Push-Location $rel
Get-ChildItem -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object {
    '{0} *{1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content -Encoding ascii SHA256SUMS.txt
Pop-Location
Get-ChildItem $rel | Format-Table Name, Length

# build-publish.ps1
# Publishes UdonMQTT-Bridge and packs the two release files into out\release:
#   UdonMQTT-Bridge-<version>-win-x64.zip    portable, everything in one UdonMQTT-Bridge folder
#   UdonMQTT-Bridge-<version>-Setup.exe      installer (installer\installer.nsi)
# Used by both release workflows and for local builds. The version comes from the project file.

param(
    [string]$Configuration = "Release",
    [string]$Rid           = "win-x64",
    [string]$OutDir        = (Join-Path $PSScriptRoot "out"),
    # makensis.exe to use; empty = download the pinned NSIS below
    [string]$MakeNsis      = ""
)

$ErrorActionPreference = "Stop"
$ProgressPreference    = "SilentlyContinue"

$NsisVersion = "3.11"
$NsisUrl     = "https://github.com/tauri-apps/binary-releases/releases/download/nsis-$NsisVersion/nsis-$NsisVersion.zip"
$NsisSha256  = "C7D27F780DDB6CFFB4730138CD1591E841F4B7EDB155856901CDF5F214394FA1"

$app        = "UdonMQTT-Bridge"
$project    = Join-Path $PSScriptRoot "$app\$app.csproj"
$payload    = Join-Path $OutDir $app
$releaseDir = Join-Path $OutDir "release"

$version = ([xml](Get-Content $project -Raw)).SelectSingleNode("//Version").InnerText.Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version '$version' in $project is not x.y.z" }

foreach ($dir in $payload, $releaseDir) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
}
New-Item -ItemType Directory -Force $releaseDir | Out-Null

dotnet publish $project --configuration $Configuration --runtime $Rid --self-contained false --output $payload
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
Copy-Item (Join-Path $PSScriptRoot "LICENSE") (Join-Path $payload "LICENSE.txt")

# --- ZIP: the tar of Windows writes ZIP files with forward slashes, relative to -C
$zip = Join-Path $releaseDir "$app-$version-$Rid.zip"
& "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $OutDir $app
if ($LASTEXITCODE -ne 0) { throw "creating the ZIP failed ($LASTEXITCODE)" }

# --- installer
if (-not $MakeNsis) {
    $toolDir  = Join-Path $OutDir "tools"
    $MakeNsis = Join-Path $toolDir "nsis-$NsisVersion\makensis.exe"
    if (-not (Test-Path $MakeNsis)) {
        New-Item -ItemType Directory -Force $toolDir | Out-Null
        $nsisZip = Join-Path $toolDir "nsis-$NsisVersion.zip"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing $NsisUrl -OutFile $nsisZip
        $hash = (Get-FileHash $nsisZip -Algorithm SHA256).Hash
        if ($hash -ne $NsisSha256) { throw "NSIS download has SHA-256 $hash, expected $NsisSha256" }
        Expand-Archive $nsisZip $toolDir -Force
    }
}

# The uninstaller deletes exactly the files of this build; anything else in the folder stays.
$root  = (Resolve-Path $payload).Path.TrimEnd('\') + '\'
$lines = @("!macro RemovePayload")
Get-ChildItem $payload -Recurse -File | ForEach-Object {
    $lines += '  Delete "$INSTDIR\' + $_.FullName.Substring($root.Length) + '"'
}
Get-ChildItem $payload -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
    $lines += '  RMDir "$INSTDIR\' + $_.FullName.Substring($root.Length) + '"'
}
$lines += "!macroend"
$fileList = Join-Path $OutDir "files.nsh"
[IO.File]::WriteAllLines($fileList, $lines)

$setup = Join-Path $releaseDir "$app-$version-Setup.exe"
& $MakeNsis /V2 /WX "/DVERSION=$version" "/DPAYLOAD_DIR=$payload" "/DFILE_LIST=$fileList" "/DOUT_FILE=$setup" (Join-Path $PSScriptRoot "installer\installer.nsi")
if ($LASTEXITCODE -ne 0) { throw "makensis failed ($LASTEXITCODE)" }

Get-ChildItem $releaseDir | Select-Object Name, Length | Format-Table -AutoSize

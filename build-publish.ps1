# build-publish.ps1
# Called by the GitHub Actions workflow to publish and zip UdonMQTT-Bridge.
# All parameters fall back to environment variables so CI can drive them.

param(
    [string]$ProjectPath    = $env:PROJECT_PATH,
    [string]$Configuration  = $env:CONFIGURATION,
    [string]$Rid            = $env:RID,
    [string]$SelfContained  = $env:SELFCONTAINED,
    [string]$PublishDir     = $env:PUBLISH_DIR,
    [string]$KeyboardIngress = $env:KEYBOARD_INGRESS   # "true" compiles in keyboard ingress; default: MIDI only
)

$ErrorActionPreference = "Stop"

$selfBool = $SelfContained -eq "true"
$compress = if ($selfBool) { "true" } else { "false" }

$outDir = Join-Path $PublishDir (Join-Path $Rid $Configuration)
$keyboard = if ($KeyboardIngress -eq "true") { "true" } else { "false" }

dotnet publish $ProjectPath `
    -c $Configuration `
    -r $Rid `
    --self-contained $selfBool `
    -o $outDir `
    /p:PublishSingleFile=true `
    /p:IncludeNativeLibrariesForSelfExtract=true `
    /p:EnableCompressionInSingleFile=$compress `
    /p:DebugType=embedded `
    /p:PublishReadyToRun=true `
    /p:InvariantGlobalization=true `
    /p:SignManifests=false `
    /p:GenerateClickOnceManifests=false `
    /p:KeyboardIngress=$keyboard

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Output dir: $outDir"
Get-ChildItem $outDir -File | Select-Object -ExpandProperty Name

$zipName = "UdonMQTT-Bridge-$Configuration-$Rid.zip"
if (Test-Path $zipName) { Remove-Item $zipName -Force }
Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipName -Force

Write-Host "Created zip: $zipName"

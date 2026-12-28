param(
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $projectRoot "MediaIsland.csproj"
$distRoot = Join-Path $projectRoot "dist"
$packageDir = Join-Path $distRoot "MediaIsland"
$zipPath = Join-Path $distRoot "MediaIsland-win-x64.zip"

if (Test-Path $packageDir) { Remove-Item $packageDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path $packageDir -Force | Out-Null

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "Compilando MediaIsland (win-x64, self-contained=$selfContained)..." -ForegroundColor Cyan

dotnet publish $csproj `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $packageDir

if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar MediaIsland."
}

# Copia a micro-extensao junto para o pacote pronto dos usuarios
$extSrc = Join-Path $projectRoot "browser-extension"
$extDst = Join-Path $packageDir "browser-extension"
Copy-Item -Path $extSrc -Destination $extDst -Recurse -Force

# Copia o README junto para referencia rapida
Copy-Item -Path (Join-Path $projectRoot "README.md") -Destination (Join-Path $packageDir "README.md") -Force

# Gera o .zip pronto para subir na aba Releases do GitHub
Compress-Archive -Path "$packageDir\*" -DestinationPath $zipPath -CompressionLevel Optimal

$sizeMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Host ""
Write-Host "Pacote gerado com sucesso!" -ForegroundColor Green
Write-Host "Pasta: $packageDir"
Write-Host "ZIP:   $zipPath ($sizeMb MB)"

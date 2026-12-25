param(
    [string]$OutputDir = ''
)

$ErrorActionPreference = 'Stop'
if (-not $OutputDir) {
    $OutputDir = Join-Path $env:LOCALAPPDATA 'Programs\OpenCodeWidgetTest'
}

$toolsDir = Join-Path $OutputDir 'tools\whisper'
$modelsDir = Join-Path $OutputDir 'models'
New-Item -ItemType Directory -Force -Path $toolsDir, $modelsDir | Out-Null

$whisperUrl = 'https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip'
$modelUrl = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin'
$fastModelUrl = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-tiny-q5_1.bin'

function Download-File([string]$Url, [string]$Path) {
    Write-Host "Скачиваю $Url"
    if (Get-Command curl.exe -ErrorAction SilentlyContinue) {
        & curl.exe -L --fail -sS -o $Path $Url
        if ($LASTEXITCODE -ne 0) { throw "Ошибка скачивания: $Url" }
    } else {
        Invoke-WebRequest -Uri $Url -OutFile $Path -UseBasicParsing
    }
}

$cli = Join-Path $toolsDir 'Release\whisper-cli.exe'
if (-not (Test-Path $cli)) {
    $zip = Join-Path $env:TEMP 'whisper-bin-x64.zip'
    Download-File $whisperUrl $zip
    if (Test-Path $toolsDir) { Remove-Item $toolsDir -Recurse -Force }
    Expand-Archive -Path $zip -DestinationPath $toolsDir -Force
    Remove-Item $zip -Force -ErrorAction SilentlyContinue
    Write-Host "whisper.cpp распакован в $toolsDir"
} else {
    Write-Host "whisper-cli.exe уже на месте"
}

$model = Join-Path $modelsDir 'ggml-small-q5_1.bin'
if (-not (Test-Path $model)) {
    Download-File $modelUrl $model
    Write-Host "Модель сохранена: $model"
} else {
    Write-Host "Модель уже на месте"
}

$fastModel = Join-Path $modelsDir 'ggml-tiny-q5_1.bin'
if (-not (Test-Path $fastModel)) {
    try {
        Download-File $fastModelUrl $fastModel
        Write-Host "Быстрая модель сохранена: $fastModel"
    } catch {
        Write-Warning "Не удалось скачать быструю модель: $($_.Exception.Message). Текст при диктовке будет появляться с задержкой."
    }
} else {
    Write-Host "Быстрая модель уже на месте"
}

Write-Host 'Готово. Сборка: widget\build.ps1 -Variant main (основная) или -Variant test (тестовая)'

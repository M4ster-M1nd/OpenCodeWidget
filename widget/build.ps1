param(
    [ValidateSet('main', 'test')]
    [string]$Variant = 'test',
    [string]$OutputDir = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $root $Variant

if (-not $OutputDir) {
    if ($Variant -eq 'test') {
        $OutputDir = Join-Path $env:LOCALAPPDATA 'Programs\OpenCodeWidgetTest'
    } else {
        $OutputDir = Join-Path $env:LOCALAPPDATA 'Programs\OpenCodeWidget'
    }
}

$exeName = if ($Variant -eq 'test') { 'OpenCodeWidgetTest.exe' } else { 'OpenCodeWidget.exe' }
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

Copy-Item (Join-Path $srcDir 'index.html') (Join-Path $OutputDir 'index.html') -Force
Copy-Item (Join-Path $root 'assets\widget.ico') (Join-Path $OutputDir 'Widget-Violet.ico') -Force
Copy-Item (Join-Path $root 'assets\silk-bg.jpg') (Join-Path $OutputDir 'silk-bg.jpg') -Force

$mainApp = Join-Path $env:LOCALAPPDATA 'Programs\OpenCodeWidget'
$webviewDlls = @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll')
foreach ($dll in $webviewDlls) {
    $target = Join-Path $OutputDir $dll
    if (-not (Test-Path $target)) {
        $source = Join-Path $mainApp $dll
        if (Test-Path $source) {
            Copy-Item $source $target -Force
        } else {
            throw "Не найден $dll. Скопируйте его в $OutputDir или установите WebView2 SDK."
        }
    }
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "Не найден компилятор C#: $csc" }

$refs = @(
    (Join-Path $OutputDir 'Microsoft.Web.WebView2.Core.dll'),
    (Join-Path $OutputDir 'Microsoft.Web.WebView2.WinForms.dll'),
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll'
    (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll')
)

$argsList = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/utf8output', '/codepage:65001', "/out:$(Join-Path $OutputDir $exeName)")
foreach ($ref in $refs) { $argsList += "/r:$ref" }
$argsList += "/win32icon:$(Join-Path $root 'assets\widget.ico')"
$argsList += (Join-Path $srcDir 'Program.cs')

& $csc @argsList
if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась (код $LASTEXITCODE)" }

Write-Host "Готово: $(Join-Path $OutputDir $exeName)"

if (-not (Test-Path (Join-Path $OutputDir 'tools\whisper\Release\whisper-cli.exe'))) {
    Write-Warning 'Нет tools\whisper\Release\whisper-cli.exe — запустите widget\setup-voice.ps1'
}
if (-not (Test-Path (Join-Path $OutputDir 'models\ggml-small-q5_1.bin'))) {
    Write-Warning 'Нет models\ggml-small-q5_1.bin — запустите widget\setup-voice.ps1'
}
if (-not (Test-Path (Join-Path $OutputDir 'models\ggml-tiny-q5_1.bin'))) {
    Write-Warning 'Нет models\ggml-tiny-q5_1.bin — текст при диктовке будет появляться с задержкой; запустите widget\setup-voice.ps1'
}

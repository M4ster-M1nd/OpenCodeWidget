param(
    [string]$Compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [string]$VoiceDir = "$env:LOCALAPPDATA\Programs\OpenCodeWidget",
    [string]$Cache = "$env:TEMP\opencode\widget-setup-cache",
    [string]$OutputDir = "$PSScriptRoot\dist"
)
$ErrorActionPreference = 'Stop'
if (!(Test-Path $Compiler)) { throw 'Specify Inno Setup 6.7 ISCC.exe with -Compiler' }
$stage = Join-Path $Cache ('stage-' + [guid]::NewGuid())
$tools = Join-Path $stage 'tools\whisper\Release'
$licenses = Join-Path $stage 'licenses'
New-Item -ItemType Directory -Force -Path $tools,$licenses,"$stage\models",$OutputDir | Out-Null
function Fetch($name, $url) {
    $file = Join-Path $Cache $name
    if (!(Test-Path $file)) {
        & curl.exe --fail --silent --show-error --location --proto '=https' --retry 2 --output "$file.part" $url
        if ($LASTEXITCODE) { throw "Download failed: $name" }
        Move-Item "$file.part" $file -Force
    }
    return $file
}
function MicrosoftRuntime($name,$url) {
    $file = Fetch $name $url
    $signature = Get-AuthenticodeSignature $file
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,') { throw "Invalid Microsoft signature: $name" }
    Copy-Item $file $stage
}
try {
    $sdk = Fetch 'widget-webview.zip' 'https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/1.0.2903.40'
    if ((Get-FileHash $sdk).Hash -ne 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74') { throw 'Unexpected WebView2 SDK checksum' }
    Expand-Archive $sdk "$stage\sdk"
    Copy-Item "$stage\sdk\lib\net462\Microsoft.Web.WebView2.Core.dll","$stage\sdk\lib\net462\Microsoft.Web.WebView2.WinForms.dll","$stage\sdk\runtimes\win-x64\native\WebView2Loader.dll" $stage
    Copy-Item "$stage\sdk\LICENSE.txt" "$licenses\WebView2-LICENSE.txt"
    Copy-Item "$stage\sdk\NOTICE.txt" "$licenses\WebView2-NOTICE.txt"
    Copy-Item "$PSScriptRoot\licenses\*.txt" $licenses
    MicrosoftRuntime 'MicrosoftEdgeWebview2Setup.exe' 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'
    MicrosoftRuntime 'vc_redist.x64.exe' 'https://aka.ms/vs/17/release/vc_redist.x64.exe'
    $models = @{
        'ggml-small-q5_1.bin' = 'AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB'
        'ggml-tiny-q5_1.bin' = '818710568DA3CA15689E31A743197B520007872FF9576237BDA97BD1B469C3D7'
    }
    foreach ($model in $models.Keys) {
        $file = Join-Path $VoiceDir "models\$model"
        if ((Get-FileHash $file).Hash -ne $models[$model]) { throw "Invalid model: $model" }
        Copy-Item $file "$stage\models"
    }
    $bin = Join-Path $VoiceDir 'tools\whisper\Release'
    Copy-Item "$bin\whisper-cli.exe","$bin\whisper.dll","$bin\ggml*.dll" $tools
    & "$PSScriptRoot\..\build.ps1" -Variant main -OutputDir $stage
    & $Compiler '/Qp' "/DStage=$stage" "/O$OutputDir" "$PSScriptRoot\setup.iss"
    if ($LASTEXITCODE) { throw 'Setup compilation failed' }
    $setup = Join-Path $OutputDir 'OpenCodeWidget-Setup-x64.exe'
    (Get-FileHash $setup).Hash.ToLowerInvariant() + '  OpenCodeWidget-Setup-x64.exe' | Set-Content "$setup.sha256" -Encoding Ascii
    Get-Item $setup | Select-Object FullName,Length
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}

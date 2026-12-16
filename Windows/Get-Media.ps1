param([switch]$Whisper, [switch]$Movie)
$ErrorActionPreference = 'Stop'
if (!$Whisper -and !$Movie) { throw 'Specify -Whisper or -Movie or both.' }
$runtime = Join-Path $PSScriptRoot 'runtime'
$stage = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
New-Item -ItemType Directory -Path $stage, $runtime -Force | Out-Null

function Download($url, $name, $sha) {
    $file = Join-Path $stage $name
    curl.exe -fsSL --retry 2 --output $file $url
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash $file -Algorithm SHA256).Hash -ne $sha) {
        throw "Could not verify $name"
    }
    return $file
}

try {
    if ($Whisper) {
        $archive = Download 'https://github.com/ggml-org/whisper.cpp/releases/download/v1.7.6/whisper-bin-x64.zip' 'whisper.zip' '0d2eca299c248f965bd0341bcb219db4b433c7f0c0ce2200d4df85765e8156a9'
        $model = Download 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin' 'ggml-base.en.bin' 'a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002'
        Expand-Archive $archive -DestinationPath $stage
        Copy-Item "$stage\Release\whisper-cli.exe", "$stage\Release\ggml*.dll", "$stage\Release\whisper.dll", $model $runtime -Force
    }
    if ($Movie) {
        $archive = Download 'https://github.com/GyanD/codexffmpeg/releases/download/7.1.1/ffmpeg-7.1.1-essentials_build.zip' 'ffmpeg.zip' '04861d3339c5ebe38b56c19a15cf2c0cc97f5de4fa8910e4d47e5e6404e4a2d4'
        Expand-Archive $archive -DestinationPath $stage
        Copy-Item "$stage\ffmpeg-7.1.1-essentials_build\bin\*.exe" $runtime -Force
    }
    Write-Host "Installed in $runtime"
} finally {
    Remove-Item $stage -Recurse -Force
}

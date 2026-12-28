# Downloads the offline speech engine into .\engine (about 500 MB to download, 650 MB on disk).
# Versions and SHA-256 hashes are pinned. src\Neural.cs matches sherpa-onnx 2.0.4's C API, so update them together.
# The MT build is used because it runs without the Visual C++ runtime being installed.
param([string]$Target = (Join-Path $PSScriptRoot 'engine'))
$ErrorActionPreference = 'Stop'
$base = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'
$parts = @(
  @{ Url = "$base/v2.0.4/sherpa-onnx-v2.0.4-win-x64-shared-MT-Release-no-tts.tar.bz2"; Hash = '156c0bc9d11c2e487988af145b1884e52b407930e4fbe5f0ff16fb65c7a639a8'; Files = 'sherpa-onnx-c-api.dll', 'onnxruntime.dll' }
  @{ Url = "$base/asr-models/sherpa-onnx-nemo-parakeet-unified-en-0.6b-int8-non-streaming.tar.bz2"; Hash = '99f63605b3a85a54c250c0869670a687b7d6598a47bf2421515e1f839a76e150'; Files = 'encoder.int8.onnx', 'decoder.int8.onnx', 'joiner.int8.onnx', 'tokens.txt' }
  @{ Url = "$base/asr-models/silero_vad.onnx"; Hash = '9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6'; Files = @('silero_vad.onnx') }
)

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('macvoice-engine-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tmp, $Target | Out-Null
try {
  $n = 0
  foreach ($p in $parts) {
    $n++; $dir = Join-Path $tmp $n; New-Item -ItemType Directory $dir | Out-Null
    $file = Join-Path $dir ([IO.Path]::GetFileName($p.Url))
    "Downloading $([IO.Path]::GetFileName($p.Url))"
    & "$env:WINDIR\System32\curl.exe" -sSL --fail --retry 3 -o $file $p.Url
    if ($LASTEXITCODE) { throw "Download failed: $($p.Url)" }
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $p.Hash) { throw "Hash mismatch, not using: $file" }
    if ($file -like '*.tar.bz2') {
      & "$env:WINDIR\System32\tar.exe" -xjf $file -C $dir
      if ($LASTEXITCODE) { throw "Could not unpack $file" }
    }
    foreach ($f in $p.Files) {
      $src = Get-ChildItem $dir -Recurse -File -Filter $f | Select-Object -First 1
      if (-not $src) { throw "$f was not in the download" }
      Copy-Item $src.FullName (Join-Path $Target $f) -Force
    }
  }
  "Engine ready in $Target"
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }

# Builds MacVoice.zip, the download attached to each GitHub release: app, speech engine, guide and licences.
# Needs .\engine (run get-engine.ps1 first) and the gh command line tool, which turns GUIDE.md into HTML.
param([string]$Engine = (Join-Path $PSScriptRoot 'engine'), [string]$Out = (Join-Path $PSScriptRoot 'MacVoice.zip'))
$ErrorActionPreference = 'Stop'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('macvoice-package-' + [guid]::NewGuid().ToString('N')); $dir = Join-Path $tmp 'MacVoice'
New-Item -ItemType Directory -Force "$dir\engine" | Out-Null
try {
  & "$PSScriptRoot\build.ps1" -Out "$dir\MacVoice.exe"
  foreach ($f in 'sherpa-onnx-c-api.dll', 'onnxruntime.dll', 'encoder.int8.onnx', 'decoder.int8.onnx', 'joiner.int8.onnx', 'tokens.txt', 'silero_vad.onnx') { Copy-Item (Join-Path $Engine $f) "$dir\engine" }
  foreach ($f in Get-ChildItem "$dir\engine\*.dll") {
    if ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($f.FullName)) -match 'VCRUNTIME140') { throw "$($f.Name) needs the Visual C++ runtime. Run get-engine.ps1 again for the build that does not." }
  }
  Copy-Item "$PSScriptRoot\licenses" $dir -Recurse
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  $body = (& gh api -X POST /markdown -F "text=@$PSScriptRoot\GUIDE.md" -f mode=markdown) -join "`n"
  if ($LASTEXITCODE -or -not $body) { throw 'Could not convert GUIDE.md' }
  $css = 'body{font:16px/1.55 "Segoe UI",sans-serif;max-width:860px;margin:32px auto;padding:0 20px;color:#1d1d1f}table{border-collapse:collapse;width:100%;display:table}th,td{border:1px solid #ddd;padding:7px 11px;text-align:left}td:first-child{width:45%}th{background:#f4f4f6}code,pre{background:#f4f4f6;padding:2px 5px;border-radius:4px}h2{margin-top:36px}@media(prefers-color-scheme:dark){body{background:#1e1e20;color:#eee}th,code,pre{background:#2c2c2e}th,td{border-color:#444}a{color:#64b4ff}}'
  [IO.File]::WriteAllText("$dir\Guide.html", "<!doctype html><html lang=`"en`"><meta charset=`"utf-8`"><title>MacVoice guide</title><style>$css</style><body>$body</body></html>", (New-Object Text.UTF8Encoding $false))
  if (Test-Path $Out) { Remove-Item $Out }
  & "$env:WINDIR\System32\tar.exe" -a -c -f $Out -C $tmp MacVoice
  if ($LASTEXITCODE) { throw 'Could not create the zip' }
  "Created $Out ($([math]::Round((Get-Item $Out).Length/1MB)) MB)"
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }

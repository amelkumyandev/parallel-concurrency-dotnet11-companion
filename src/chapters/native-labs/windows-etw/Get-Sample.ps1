$ErrorActionPreference = 'Stop'
$asset = '2015-09-25_20-56-25 VS F8 short hang'
$rev = 'cfd689d627aee0b9b75a3447eae20443f1ace30d'
$base = "https://raw.githubusercontent.com/randomascii/bigfiles/$rev/ETWTraces"
$url = "$base/$([uri]::EscapeDataString($asset)).zip"
$work = Join-Path $env:TEMP ('book-etw-replay-' + [guid]::NewGuid())
New-Item -ItemType Directory $work | Out-Null
$zip = Join-Path $work 'sample.zip'
Invoke-WebRequest $url -OutFile $zip
$expected = '90AF557DDBBB9BAED712E5A83FFA283C1146C54F21EBC4863771A6298AB06A79'
if ((Get-FileHash $zip).Hash -ne $expected) { throw 'Unexpected sample ZIP hash.' }
Expand-Archive $zip $work
$sample = Join-Path $work "$asset.etl"
if ((Get-FileHash -LiteralPath $sample).Hash -ne '0B3BFAC0089A8D6A8D4C66BB7496088C23808DFB0FD26A429D1A330175D29969') { throw 'Unexpected trace hash.' }
$sample

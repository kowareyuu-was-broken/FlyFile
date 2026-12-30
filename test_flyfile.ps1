$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot "FlyFileServer.exe"   # сервер должен быть собран рядом со скриптом
$work = "$env:TEMP\FlyFileTests"

function Reset-Dir($d) {
    Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $d -Force | Out-Null
}
function Wait-Server($url) {
    for ($i = 0; $i -lt 30; $i++) {
        $r = curl.exe -s $url
        if ($LASTEXITCODE -eq 0 -and $r) { return $true }
        Start-Sleep -Milliseconds 200
    }
    return $false
}

Write-Host "===== TEST 1: no-pin, race + cleanup ====="
$d = "$work\nopin"
Reset-Dir $d
Set-Content "$d\old.part" 'junk'          # should be removed at startup
Set-Content "$env:TEMP\fa.txt" ('A' * 3000)
Set-Content "$env:TEMP\fb.txt" ('B' * 3000)
Set-Content "$env:TEMP\fc.txt" ('C' * 100)

$srv = Start-Process $exe -ArgumentList '-port','8811','-dest',$d -PassThru -WindowStyle Hidden
if (-not (Wait-Server 'http://127.0.0.1:8811/info')) { Write-Host "server did not start"; exit 1 }
Write-Host ("old.part cleaned at start: " + (-not (Test-Path "$d\old.part")))

# race: two same-named uploads at once
$j1 = Start-Job { curl.exe -s -F "file=@$env:TEMP\fa.txt;filename=dup.txt" http://127.0.0.1:8811/upload }
$j2 = Start-Job { curl.exe -s -F "file=@$env:TEMP\fb.txt;filename=dup.txt" http://127.0.0.1:8811/upload }
Wait-Job $j1,$j2 | Out-Null
$r1 = Receive-Job $j1; $r2 = Receive-Job $j2
Remove-Job $j1,$j2
Write-Host "upload1: $r1"
Write-Host "upload2: $r2"

# verify the two dup files did NOT mix (one is all A, other all B)
$files = Get-ChildItem $d -File | Where-Object { $_.Name -like 'dup*' }
foreach ($f in $files) {
    $c = Get-Content $f.FullName -Raw
    $first = $c.Substring(0,1)
    Write-Host ("  {0}: first='{1}' len={2}" -f $f.Name, $first, $c.Length)
}
# also upload a unicode-named file and a cyrillic long name
curl.exe -s -F "file=@$env:TEMP\fc.txt;filename=привет_мир.jpg" http://127.0.0.1:8811/upload | Out-Null
$long = ('ж' * 200) + '.txt'
Set-Content "$env:TEMP\fl.txt" ('L' * 50)
curl.exe -s -F "file=@$env:TEMP\fl.txt;filename=$long" http://127.0.0.1:8811/upload | Out-Null
Write-Host "saved files:"; Get-ChildItem $d -File | Select-Object -ExpandProperty Name

Stop-Process $srv.Id -Force -ErrorAction SilentlyContinue
Start-Sleep 1

Write-Host ""
Write-Host "===== TEST 2: with pin ====="
$d2 = "$work\pin"
Reset-Dir $d2
Set-Content "$d2\existing.txt" 'hello'    # for download test
$srv2 = Start-Process $exe -ArgumentList '-port','8812','-dest',$d2,'-pin','4821' -PassThru -WindowStyle Hidden
if (-not (Wait-Server 'http://127.0.0.1:8812/info')) { Write-Host "server did not start"; exit 1 }
Write-Host "info:"; curl.exe -s http://127.0.0.1:8812/info
Write-Host ""
Write-Host "upload WITHOUT pin (expect 401):"
$code = curl.exe -s -o NUL -w "%{http_code}" -F "file=@$env:TEMP\fa.txt" http://127.0.0.1:8812/upload
Write-Host "  http=$code"
Write-Host "files WITHOUT pin (expect 401):"
$code = curl.exe -s -o NUL -w "%{http_code}" http://127.0.0.1:8812/files
Write-Host "  http=$code"
Write-Host "upload WITH pin header (expect ok):"
curl.exe -s -H "X-Pin: 4821" -F "file=@$env:TEMP\fa.txt;filename=pin.txt" http://127.0.0.1:8812/upload
Write-Host ""
Write-Host "files WITH pin query (expect list):"
curl.exe -s "http://127.0.0.1:8812/files?pin=4821"
Write-Host ""
Write-Host "download existing.txt WITH pin (expect content 'hello'):"
curl.exe -s "http://127.0.0.1:8812/download?name=existing.txt&pin=4821"
Write-Host ""
Write-Host "download path-traversal attempt (expect 404):"
$code = curl.exe -s -o NUL -w "%{http_code}" "http://127.0.0.1:8812/download?name=../../windows/win.ini&pin=4821"
Write-Host "  http=$code"
Write-Host "QR without pin (expect 401):"
$code = curl.exe -s -o NUL -w "%{http_code}" http://127.0.0.1:8812/qr
Write-Host "  http=$code"
Write-Host "QR with pin (expect PNG, check it's image):"
$qr = curl.exe -s -H "X-Pin: 4821" -o "$env:TEMP\q.png" -w "%{http_code}" http://127.0.0.1:8812/qr
Write-Host "  http=$qr size=$((Get-Item "$env:TEMP\q.png").Length)"

Stop-Process $srv2.Id -Force -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "===== DONE ====="
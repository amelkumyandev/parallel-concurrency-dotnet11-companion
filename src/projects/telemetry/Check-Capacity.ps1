param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$events = Import-Csv -LiteralPath (Join-Path $Directory events.csv)
$windows = Import-Csv -LiteralPath (Join-Path $Directory summary.csv)
if ($events.Count -ne 5940 -or $windows.Count -ne 9) { throw 'Expected nine 660-event windows.' }
$culture = [Globalization.CultureInfo]::InvariantCulture
$seen = @{}
foreach ($w in $windows) {
    $key = "$($w.round)/$($w.capacity)"
    if ($seen.ContainsKey($key) -or $w.round -notin '1','2','3' -or $w.capacity -notin '16','64','128') {
        throw "Invalid or duplicate window $key."
    }
    $seen[$key] = $true
    $rows = @($events | Where-Object { $_.round -eq $w.round -and $_.capacity -eq $w.capacity })
    $hz = [long]$w.clock_hz
    if ($rows.Count -ne 660 -or $hz -le 0) { throw "Missing offers or invalid clock in $key." }
    $rejected = $stored = $failed = $onTime = 0
    $lastOffer = $lastFinish = 0L
    $ages = [Collections.Generic.List[long]]::new()
    for ($i = 0; $i -lt $rows.Count; $i++) {
        $r = $rows[$i]
        $offer = [long]$r.offer_ticks
        $dequeue = [long]$r.dequeue_ticks
        $finish = [long]$r.finish_ticks
        if ($r.id -ne "$i" -or $offer -lt $lastOffer) { throw "ID or time violation in $key at $i." }
        $lastOffer = $offer
        if ($r.outcome -eq 'Rejected') {
            if ($dequeue -ne 0 -or $finish -ne 0) { throw "Rejected work reached sink in $key." }
            $rejected++
            continue
        }
        if ($dequeue -lt $offer -or $dequeue -lt $lastFinish -or $finish -lt $dequeue -or $finish -eq 0) {
            throw "Broken FIFO or timestamp order in $key at $i."
        }
        $lastFinish = $finish
        $ages.Add($dequeue - $offer)
        if ($r.outcome -eq 'Failed' -and $i -eq 11) { $failed++ }
        elseif ($r.outcome -eq 'Stored' -and $i -ne 11) {
            $stored++
            if ($finish - $offer -le $hz) { $onTime++ }
        } else { throw "Unexpected outcome in $key at $i." }
    }
    $ages.Sort()
    $p95 = 1000.0 * $ages[[int][math]::Ceiling(0.95 * $ages.Count) - 1] / $hz
    if ($failed -ne 1 -or $w.offered -ne '660' -or [int]$w.rejected -ne $rejected -or
        [int]$w.accepted -ne $ages.Count -or [int]$w.stored -ne $stored -or [int]$w.failed -ne $failed -or
        [int]$w.on_time -ne $onTime -or [int]$w.late -ne ($stored - $onTime) -or
        [math]::Abs([double]::Parse($w.p95_queue_ms, $culture) - $p95) -gt 0.00051 -or
        [int]$w.peak_payload_bytes -gt ((1 + [int]$w.capacity) * 1024)) {
        throw "Summary mismatch in $key."
    }
    "round/capacity=$key rejected=$rejected stored=$stored on_time=$onTime late=$($stored - $onTime)"
}
'Verified 9 windows and 5940 offers.'

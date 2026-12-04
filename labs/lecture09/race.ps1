# Run in Windows PowerShell or PowerShell 7. This resets the disposable lab database.
param(
    [string]$Psql,
    [ValidateSet('all', 'unsafe', 'last-seat', 'duplicate')]
    [string]$Scenario = 'all'
)

$ErrorActionPreference = 'Stop'
$executable = if ($Psql) { (Get-Command $Psql).Source } else { (Get-Command docker).Source }
$prefix = if ($Psql) { @() } else { @('compose', 'exec', '-T', 'postgres', 'psql') }
$psqlArgs = @('-X', '-qAt', '-U', 'mobility', '-d', 'mobility_l09', '-w',
    '-v', 'ON_ERROR_STOP=1', '-v', 'VERBOSITY=terse')

function Open-Session {
    $info = [System.Diagnostics.ProcessStartInfo]::new($executable)
    $info.WorkingDirectory = $PSScriptRoot
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    # These are fixed arguments without spaces. The executable path is separate.
    $info.Arguments = ($prefix + $psqlArgs) -join ' '
    [System.Diagnostics.Process]::Start($info)
}

function Send-Sql($Session, [string]$Sql) {
    $Session.StandardInput.WriteLine($Sql)
    $Session.StandardInput.Flush()
}

function Read-Result($Session) {
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $line = $Session.StandardOutput.ReadLineAsync()
        $remaining = 20000 - [int]$timer.ElapsedMilliseconds
        if ($remaining -le 0 -or -not $line.Wait($remaining)) {
            throw 'Timed out waiting for psql output'
        }
        if ($null -eq $line.Result) { throw 'psql exited before returning its result' }
        if ($line.Result -eq 'W45_END') { break }
        $line.Result
    }
}

function Invoke-Sql($Session, [string]$Sql) {
    Send-Sql $Session ($Sql + "`n" + '\echo W45_END')
    Read-Result $Session
}

function Expect($Actual, [string]$Expected) {
    if (($Actual -join ' ') -cne $Expected) {
        throw "Expected [$Expected], got [$($Actual -join ' ')]"
    }
}

function Show-Final($Observer, [string]$Expected) {
    $final = Invoke-Sql $Observer @'
SELECT concat_ws('|', t.capacity, t.reserved_seats, count(b.id), string_agg(b.request_id, ',' ORDER BY b.id))
FROM lab09.trips t LEFT JOIN lab09.bookings b ON b.trip_id = t.id
WHERE t.id = 'T-LAST'
GROUP BY t.id;
'@
    Expect $final $Expected
    Write-Host "Final capacity|reserved|bookings|request IDs = $final"
}

function Run-Scenario([string]$Name) {
    $sessions = @()
    try {
        $observer = Open-Session
        $sessions += $observer
        $a = Open-Session
        $sessions += $a
        $b = Open-Session
        $sessions += $b
        $setup = if ($Psql) { 'database/setup.sql' } else { '/lab/database/setup.sql' }
        $aPid = Invoke-Sql $a "SET statement_timeout = '15s'; SELECT pg_backend_pid();"
        $bPid = Invoke-Sql $b "SET statement_timeout = '15s'; SELECT pg_backend_pid();"
        if ($aPid -notmatch '^\d+$' -or $bPid -notmatch '^\d+$' -or $aPid -eq $bPid) {
            throw 'Expected two distinct PostgreSQL backends'
        }
        $null = Invoke-Sql $observer "\i $setup"
        Write-Host "[$Name] A backend=$aPid, B backend=$bPid"

        if ($Name -eq 'unsafe') {
            # Both sessions save the original counter before either session writes.
            $read = "BEGIN ISOLATION LEVEL READ COMMITTED;`n\set trip_id T-LAST`n" +
                (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'sql/unsafe-read.sql'))
            $write = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'sql/unsafe-write.sql')
            $seenA = Invoke-Sql $a $read
            $seenB = Invoke-Sql $b $read
            foreach ($seen in @($seenA, $seenB)) {
                if ($seen -notmatch 'Observed reserved_seats=0; can_book=(t|true)$') {
                    throw "Expected an available seat in both reads, got [$seen]"
                }
            }
            Write-Host "A $seenA"
            Write-Host "B $seenB"
            $idA = Invoke-Sql $a ("\set request_id unsafe-a`n\set passenger_id passenger-A`n" + $write + "`nCOMMIT;")
            $idB = Invoke-Sql $b ("\set request_id unsafe-b`n\set passenger_id passenger-B`n" + $write + "`nCOMMIT;")
            Expect $idA '1'
            Expect $idB '2'
            Write-Host "A and B both committed bookings $idA and $idB"
            Show-Final $observer '1|1|2|unsafe-a,unsafe-b'
            return
        }

        $idA = Invoke-Sql $a @'
BEGIN ISOLATION LEVEL READ COMMITTED;
SELECT lab09.book('safe-a', 'passenger-A', 'T-LAST');
'@
        Expect $idA '1'
        Write-Host "A holds booking $idA in an open Read Committed transaction"
        $arguments = if ($Name -eq 'duplicate') {
            "'safe-a', 'passenger-A', 'T-LAST'"
        } else {
            "'safe-b', 'passenger-B', 'T-LAST'"
        }
        $compete = @'
BEGIN ISOLATION LEVEL READ COMMITTED;
\set ON_ERROR_STOP off
SELECT lab09.book({0});
\echo B_SQLSTATE=:SQLSTATE
\if :ERROR
ROLLBACK;
\else
COMMIT;
\endif
\echo W45_END
'@
        Send-Sql $b ($compete -f $arguments)
        # Observe B waiting on A in PostgreSQL before letting A commit.
        $timer = [System.Diagnostics.Stopwatch]::StartNew()
        do {
            $blocked = Invoke-Sql $observer "SELECT $aPid = ANY(pg_blocking_pids($bPid));"
            if ($blocked -eq 't') { break }
            Start-Sleep -Milliseconds 50
        } while ($timer.ElapsedMilliseconds -lt 8000)
        Expect $blocked 't'
        Write-Host "pg_blocking_pids confirmed B was waiting on A before A committed"
        $null = Invoke-Sql $a 'COMMIT;'
        $resultB = Read-Result $b
        if ($Name -eq 'duplicate') {
            Expect $resultB "$idA B_SQLSTATE=00000"
        } else {
            Expect $resultB 'B_SQLSTATE=P4501'
        }
        Write-Host "B returned [$($resultB -join ' ')]"
        Show-Final $observer '1|1|1|safe-a'
    } finally {
        foreach ($session in $sessions) {
            try {
                if (-not $session.HasExited) {
                    $session.StandardInput.Close()
                    if (-not $session.WaitForExit(2000)) { $session.Kill() }
                }
            } finally { $session.Dispose() }
        }
    }
}

if ($Scenario -eq 'all') {
    foreach ($name in @('unsafe', 'last-seat', 'duplicate')) { Run-Scenario $name }
} else {
    Run-Scenario $Scenario
}
Write-Host 'PASS requested concurrency scenarios'

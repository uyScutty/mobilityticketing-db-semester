# Run in Windows PowerShell or PowerShell 7 with Docker Desktop.
param([string]$OutputPath)

$ErrorActionPreference = 'Stop'
if ($OutputPath) {
    $OutputPath = [IO.Path]::GetFullPath($OutputPath)
    if (Test-Path -LiteralPath $OutputPath) { throw "Output already exists: $OutputPath" }
}
$compose = Join-Path $PSScriptRoot 'compose.verify.yaml'

function Write-Result([string]$Line) {
    Write-Host $Line
    if ($OutputPath) {
        [IO.File]::AppendAllText($OutputPath, $Line + [Environment]::NewLine,
            [Text.UTF8Encoding]::new($false))
    }
}

function Invoke-Compose([string[]]$Arguments) {
    Write-Result "> docker compose -p mobility-w40-verify $($Arguments -join ' ')"
    $ErrorActionPreference = 'Continue'
    & docker compose -f $compose -p mobility-w40-verify --ansi never @Arguments 2>&1 |
        ForEach-Object { Write-Result "$_" }
    if ($LASTEXITCODE -ne 0) { throw "Docker Compose exited $LASTEXITCODE" }
}

function Invoke-MongoScript([string]$Name) {
    Invoke-Compose @('exec','-T','mongo','mongosh','--quiet','--file',"/scripts/lecture05/$Name")
}

function Confirm-Stage([string]$Stage) {
    Invoke-Compose @('exec','-T','-e',"LAB05_STAGE=$Stage",'mongo','mongosh','--quiet',
        '--file','/scripts/lecture05/verify.js')
}

Write-Result ("W40 verification started at " + [DateTimeOffset]::Now.ToString('O'))
try {
    Invoke-Compose @('up','-d','--wait','mongo')
    Invoke-MongoScript 'reset.js'
    Confirm-Stage 'baseline'

    Invoke-MongoScript 'alternative.js'
    Confirm-Stage 'compare'
    Invoke-MongoScript 'cancel_by_trip.js'
    Confirm-Stage 'flat-cancelled'
    Invoke-MongoScript 'update.js'
    Confirm-Stage 'cancelled'

    Invoke-MongoScript 'reset.js'
    Invoke-MongoScript 'move_departures.js'
    Confirm-Stage 'moved'

    Invoke-MongoScript 'reset.js'
    Invoke-MongoScript 'price_update.js'
    Confirm-Stage 'priced'

    Invoke-MongoScript 'growth.js'
    Confirm-Stage 'growth'
    Invoke-MongoScript 'reset.js'
    Confirm-Stage 'reset'
    Write-Result 'PASS all W40 verification stages'
} catch {
    Write-Result "FAIL $($_.Exception.Message)"
    throw
} finally {
    Invoke-Compose @('stop','mongo')
}

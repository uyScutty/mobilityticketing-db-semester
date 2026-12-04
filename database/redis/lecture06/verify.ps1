# Run from Windows PowerShell or PowerShell 7 with Docker Desktop and .NET 9.
param([string]$OutputPath)

$ErrorActionPreference = 'Stop'
if ($OutputPath) {
    $OutputPath = [IO.Path]::GetFullPath($OutputPath)
    if (Test-Path -LiteralPath $OutputPath) { throw "Output already exists: $OutputPath" }
}
$project = Join-Path $PSScriptRoot 'CacheLab/CacheLab.csproj'
$dll = Join-Path $PSScriptRoot 'CacheLab/bin/Release/net9.0/CacheLab.dll'
$compose = Join-Path $PSScriptRoot 'compose.verify.yaml'
$oldMongo = $env:LAB06_MONGO_URL
$oldRedis = $env:LAB06_REDIS_ENDPOINT
$env:LAB06_MONGO_URL = 'mongodb://127.0.0.1:37041'
$env:LAB06_REDIS_ENDPOINT = '127.0.0.1:36441'
$started = $false

function Write-Result([string]$Line) {
    Write-Host $Line
    if ($OutputPath) {
        [IO.File]::AppendAllText($OutputPath, $Line + [Environment]::NewLine,
            [Text.UTF8Encoding]::new($false))
    }
}

function Invoke-Step([string]$Tool, [string[]]$Arguments) {
    Write-Result "> $Tool $($Arguments -join ' ')"
    # Windows PowerShell treats redirected native stderr as ErrorRecord objects.
    $ErrorActionPreference = 'Continue'
    & $Tool @Arguments 2>&1 | ForEach-Object { Write-Result "$_" }
    if ($LASTEXITCODE -ne 0) { throw "$Tool exited $LASTEXITCODE" }
}

function Invoke-Compose([string[]]$Arguments) {
    Invoke-Step 'docker' (@('compose','-f',$compose,'-p','mobility-w41-verify','--ansi','never') + $Arguments)
}

try {
    Write-Result ("W41 verification started at " + [DateTimeOffset]::Now.ToString('O'))
    Invoke-Step 'dotnet' @('--version')
    Invoke-Step 'dotnet' @('build',$project,'--configuration','Release','--nologo')
    $started = $true
    Invoke-Compose @('up','-d','--wait','mongo','redis')
    Invoke-Compose @('exec','-T','mongo','mongod','--version')
    Invoke-Compose @('exec','-T','redis','redis-server','--version')
    Invoke-Compose @('exec','-T','redis','redis-cli','PING')
    Invoke-Compose @('exec','-T','mongo','mongosh','--quiet','--file','/scripts/lecture05/reset.js')
    Invoke-Step 'dotnet' @($dll,'--verify')

    Invoke-Compose @('stop','redis')
    Invoke-Step 'dotnet' @($dll,'--verify-redis-down')

    Invoke-Compose @('up','-d','--wait','redis')
    Invoke-Step 'dotnet' @($dll,'--prime')
    Invoke-Compose @('stop','-t','5','mongo')
    Invoke-Step 'dotnet' @($dll,'--verify-mongo-down')
    Write-Result 'PASS all W41 verification scenarios'
} catch {
    Write-Result "FAIL $($_.Exception.Message)"
    throw
} finally {
    $env:LAB06_MONGO_URL = $oldMongo
    $env:LAB06_REDIS_ENDPOINT = $oldRedis
    if ($started) { Invoke-Compose @('stop','redis','mongo') }
}

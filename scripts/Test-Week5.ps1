param([switch]$Preview)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
$testName = 'bepnha_week5_' + [Guid]::NewGuid().ToString('N')
$apiProcess = $null; $webProcess = $null; $workerProcess = $null; $databaseCreated = $false
$logs = Join-Path $repoRoot '.artifacts/week5'
$apiUrl = 'http://localhost:5195'; $webUrl = 'http://localhost:5196'
$keys = @('URLS','ASPNETCORE_URLS','ConnectionStrings__RestaurantDb','RabbitMq__Queue','Services__OrderApiUrl','Cors__AllowedOrigins__0')
$oldEnvironment = @{}
foreach ($key in $keys) { $oldEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process') }
function Assert([bool]$ok, [string]$message) { if (-not $ok) { throw $message } }
function Sql([string]$query, [string]$database = $testName) {
    $result = $query | docker compose exec -T postgres psql -U $env:POSTGRES_USER -d $database -v ON_ERROR_STOP=1 -At
    Assert ($LASTEXITCODE -eq 0) 'PostgreSQL check failed.'
    return $result
}
function Start-App([string]$name, [string]$url, [string]$logName) {
    $env:URLS = $url
    return Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList "bin/Debug/net10.0/$name.dll" -WorkingDirectory (Join-Path $repoRoot "src/$name") -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs "$logName.stdout.log") -RedirectStandardError (Join-Path $logs "$logName.stderr.log")
}
function Wait-App([string]$url, $process) {
    for ($i = 0; $i -lt 40; $i++) {
        Assert (-not $process.HasExited) "App exited: $url"
        try { if ((Invoke-RestMethod "$url/health" -TimeoutSec 1).status -eq 'ok') { return } } catch {}
        Start-Sleep -Milliseconds 250
    }
    throw "App not ready: $url"
}
function Stop-App($process) { if ($null -ne $process -and -not $process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() } }
try {
    & "$PSScriptRoot/Import-LocalEnvironment.ps1"
    docker compose up -d --wait postgres rabbitmq
    Assert ($LASTEXITCODE -eq 0) 'Compose failed.'
    Sql ('CREATE DATABASE "' + $testName + '";') 'postgres' | Out-Null
    $databaseCreated = $true
    $env:ConnectionStrings__RestaurantDb += ";Database=$testName"
    $env:RabbitMq__Queue = $testName
    $env:Services__OrderApiUrl = $apiUrl
    $env:Cors__AllowedOrigins__0 = $webUrl
    $env:ASPNETCORE_URLS = $null
    New-Item -ItemType Directory -Force -Path $logs | Out-Null
    dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate *> (Join-Path $logs 'migration.log')
    Assert ($LASTEXITCODE -eq 0) 'Migration failed.'
    $apiProcess = Start-App 'Order.Api' $apiUrl 'api'
    $webProcess = Start-App 'Restaurant.Web' $webUrl 'web'
    Wait-App $apiUrl $apiProcess; Wait-App $webUrl $webProcess
    $configuration = Invoke-RestMethod "$webUrl/config"
    Assert ($configuration.orderApiUrl -eq $apiUrl -and $configuration.tableCount -eq 5) 'Wrong Web configuration.'
    $preflight = Invoke-WebRequest "$apiUrl/orders" -Method Options -UseBasicParsing -Headers @{ Origin=$webUrl; 'Access-Control-Request-Method'='POST'; 'Access-Control-Request-Headers'='content-type' }
    Assert ($preflight.Headers['Access-Control-Allow-Origin'] -eq $webUrl) 'Configured Web origin failed CORS.'
    $otherOrigin = Invoke-WebRequest "$apiUrl/orders" -Method Options -UseBasicParsing -Headers @{ Origin='http://unrelated.invalid'; 'Access-Control-Request-Method'='POST' }
    Assert (-not $otherOrigin.Headers['Access-Control-Allow-Origin']) 'Unexpected wildcard CORS.'
    $credits = Invoke-RestMethod "$webUrl/images/menu/credits.json"
    Assert ($credits.Count -eq 10) 'Missing photo credits.'
    foreach ($credit in $credits) {
        Assert ($credit.author -and $credit.license -and $credit.sourceUrl) 'Incomplete credits.'
        $image = Invoke-WebRequest "$webUrl$($credit.imageUrl)" -UseBasicParsing
        Assert ($image.StatusCode -eq 200 -and $image.Headers['Content-Type'] -match 'image/jpeg') 'Missing local photo.'
    }
    $sessions = @([Guid]::NewGuid().ToString(), [Guid]::NewGuid().ToString())
    foreach ($number in @(1,2)) {
        $body = @{ tableNumber=$number; tableSessionId=$sessions[$number-1]; customerCode='WEEK5-HTTP'; items=@(@{menuItemId=1;quantity=2},@{menuItemId=9;quantity=1}) } | ConvertTo-Json -Depth 5
        $created = Invoke-RestMethod "$apiUrl/orders" -Method Post -ContentType 'application/json' -Body $body
        Assert ($created.total -eq 115000 -and $created.processingQueued) 'Wrong server total or broker publish.'
        $detail = Invoke-RestMethod "$apiUrl$($created.lookupUrl)"
        Assert ($detail.tableNumber -eq $number -and $detail.tableSessionId -eq $sessions[$number-1] -and $detail.total -eq 115000) 'Wrong table/session/total.'
        $list = Invoke-RestMethod "$apiUrl/orders?tableNumber=$number&tableSessionId=$($sessions[$number-1])"
        Assert ($list.id -eq $created.id) 'Wrong session filter.'
    }
    $cross = Invoke-RestMethod "$apiUrl/orders?tableNumber=1&tableSessionId=$($sessions[1])"
    Assert (($cross | Measure-Object).Count -eq 0) 'Cross-table orders leaked.'
    Write-Output 'PASS: CORS allowlist, Web configuration, 10 local credited photos, two tables and server totals 115000.'

    if ($Preview) {
        foreach ($flag in @('stop','pause-api','run-worker')) {
            $flagPath = Join-Path $logs $flag
            if (Test-Path -LiteralPath $flagPath) { Remove-Item -LiteralPath $flagPath }
        }
        @{ database=$testName; queue=$testName; apiUrl=$apiUrl; webUrl=$webUrl; apiPid=$apiProcess.Id; webPid=$webProcess.Id } | ConvertTo-Json | Set-Content (Join-Path $logs 'preview.json') -Encoding UTF8
        Write-Output "PREVIEW: $webUrl/?table=1 and $webUrl/?table=2; isolated database $testName"
        Write-Output 'Control flags in .artifacts/week5: pause-api, run-worker, stop. Ctrl+C also cleans up.'
        while (-not (Test-Path -LiteralPath (Join-Path $logs 'stop'))) {
            if (Test-Path -LiteralPath (Join-Path $logs 'pause-api')) { Stop-App $apiProcess }
            elseif ($apiProcess.HasExited) { $apiProcess = Start-App 'Order.Api' $apiUrl 'api'; Wait-App $apiUrl $apiProcess }
            if ((Test-Path -LiteralPath (Join-Path $logs 'run-worker')) -and $null -eq $workerProcess) { $workerProcess = Start-App 'Kitchen.Worker' '' 'worker' }
            Start-Sleep -Milliseconds 500
        }
    }
} finally {
    Stop-App $apiProcess; Stop-App $webProcess; Stop-App $workerProcess
    if ($databaseCreated) {
        try {
            $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("$($env:RabbitMq__UserName):$($env:RabbitMq__Password)"))
            Invoke-RestMethod "http://localhost:$env:RABBITMQ_MANAGEMENT_PORT/api/queues/%2F/$testName" -Method Delete -Headers @{Authorization="Basic $basic"} | Out-Null
        } catch { Write-Warning 'Could not remove test queue.' }
        Sql ('DROP DATABASE "' + $testName + '" WITH (FORCE);') 'postgres' | Out-Null
    }
    foreach ($key in $keys) { [Environment]::SetEnvironmentVariable($key, $oldEnvironment[$key], 'Process') }
    Pop-Location
}

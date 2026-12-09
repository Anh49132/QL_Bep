param([switch]$StopBroker)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
$testName = 'bepnha_week4_' + [Guid]::NewGuid().ToString('N')
$apiProcess = $null
$workerProcess = $null
$databaseCreated = $false
$brokerStopped = $false
$oldConnection = $env:ConnectionStrings__RestaurantDb
$oldQueue = $env:RabbitMq__Queue
$oldUrls = $env:URLS
$apiUrl = 'http://localhost:5194'
$logs = Join-Path $repoRoot '.artifacts/week4'
$workerRun = 0

function Assert([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }
function Invoke-Sql([string]$sql, [string]$database = $testName) {
    $result = $sql | docker compose exec -T postgres psql -U $env:POSTGRES_USER -d $database -v ON_ERROR_STOP=1 -At
    Assert ($LASTEXITCODE -eq 0) 'SQL failed.'
    return $result
}
function Invoke-Broker([string]$method, [string]$path, $body = $null) {
    $parameters = @{ Method = $method; Uri = "$brokerUrl/api/$path"; Headers = $brokerHeaders; TimeoutSec = 10 }
    if ($null -ne $body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $body -Depth 10 -Compress))
    }
    return Invoke-RestMethod @parameters
}
function New-Order {
    $body = @{ tableNumber = 1; tableSessionId = [Guid]::NewGuid().ToString(); customerCode = 'WEEK4';
        items = @(@{menuItemId = 1; quantity = 2}, @{menuItemId = 9; quantity = 1}) } | ConvertTo-Json -Depth 5
    return Invoke-RestMethod "$apiUrl/orders" -Method Post -ContentType 'application/json' -Body $body
}
function Wait-Status($order, [string]$status) {
    for ($i = 0; $i -lt 60; $i++) {
        $current = Invoke-RestMethod "$apiUrl$($order.lookupUrl)"
        if ($current.status -eq $status) { return $current }
        Start-Sleep -Milliseconds 250
    }
    throw "Order $($order.id) did not reach $status"
}
function Wait-QueueEmpty {
    # Management counters can lag delivery/ack briefly.
    for ($i = 0; $i -lt 60; $i++) {
        $queue = Invoke-Broker GET "queues/%2F/$testName"
        if ($queue.messages -eq 0 -and $queue.messages_unacknowledged -eq 0) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'Queue did not drain.'
}
function Wait-Log([string]$file, [string]$pattern) {
    for ($i = 0; $i -lt 60; $i++) {
        $text = Get-Content (Join-Path $logs $file) -Raw -ErrorAction SilentlyContinue
        if ($text -match $pattern) { return }
        Start-Sleep -Milliseconds 250
    }
    throw "Expected Worker log not found: $pattern"
}
function Start-ServiceProcess([string]$name, [string]$logName) {
    return Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList "bin/Debug/net10.0/$name.dll" -WorkingDirectory (Join-Path $repoRoot "src/$name") -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs "$logName.stdout.log") -RedirectStandardError (Join-Path $logs "$logName.stderr.log")
}
function Publish-Copy($message) {
    $result = Invoke-Broker POST 'exchanges/%2F/amq.default/publish' @{
        routing_key = $testName; payload_encoding = 'string'; payload = $message.payload
        properties = @{ delivery_mode = 2; content_type = 'application/json'; message_id = $message.properties.message_id }
    }
    Assert $result.routed 'Replay message did not route.'
}

try {
    & "$PSScriptRoot/Import-LocalEnvironment.ps1"
    $brokerUrl = "http://localhost:$env:RABBITMQ_MANAGEMENT_PORT"
    $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("$($env:RabbitMq__UserName):$($env:RabbitMq__Password)"))
    $brokerHeaders = @{ Authorization = "Basic $basic" }
    docker compose up -d --wait postgres rabbitmq
    Assert ($LASTEXITCODE -eq 0) 'Services did not start.'
    Invoke-Sql ('CREATE DATABASE "' + $testName + '";') 'postgres' | Out-Null
    $databaseCreated = $true
    $env:ConnectionStrings__RestaurantDb += ";Database=$testName"
    $env:RabbitMq__Queue = $testName
    $env:URLS = $apiUrl
    New-Item -ItemType Directory -Force -Path $logs | Out-Null
    dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate *> (Join-Path $logs 'migration.log')
    Assert ($LASTEXITCODE -eq 0) 'Migration failed; see .artifacts/week4/migration.log.'
    $apiProcess = Start-ServiceProcess 'Order.Api' 'api'
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        Assert (-not $apiProcess.HasExited) 'API exited.'
        try { $ready = (Invoke-RestMethod "$apiUrl/health" -TimeoutSec 1).status -eq 'ok' } catch {}
        if ($ready) { break }; Start-Sleep -Milliseconds 250
    }
    Assert $ready 'API did not become ready.'

    # A: Worker off, messages wait in a durable queue.
    $first = New-Order
    $second = New-Order
    Assert ($first.processingQueued -and $second.processingQueued -and $first.total -eq 115000) 'Publisher did not confirm.'
    Wait-Status $first 'Pending' | Out-Null
    $queue = Invoke-Broker GET "queues/%2F/$testName"
    Assert ($queue.durable -and $queue.arguments.'x-single-active-consumer') 'Queue is not durable/single-active.'
    $messages = Invoke-Broker POST "queues/%2F/$testName/get" @{ count = 2; ackmode = 'ack_requeue_true'; encoding = 'auto'; truncate = 10000 }
    Assert ($messages.Count -eq 2) 'Expected two queued messages with Worker stopped.'
    $firstMessage = $messages[0]
    $payload = ConvertFrom-Json -InputObject $firstMessage.payload
    Assert ($payload.OrderId -eq $first.id -and $payload.MessageId -eq $first.id -and $payload.OccurredAt) 'Wrong message contract or queue order.'
    Assert ($firstMessage.properties.delivery_mode -eq 2) 'Message is not persistent.'
    Write-Output 'PASS A: API confirms persistent messages, durable queue, Worker off leaves orders Pending.'

    $workerProcess = Start-ServiceProcess 'Kitchen.Worker' 'worker1'
    Wait-Status $first 'Preparing' | Out-Null
    Wait-Status $second 'Preparing' | Out-Null
    Wait-QueueEmpty
    $workerLog = Get-Content (Join-Path $logs 'worker1.stdout.log') -Raw
    Assert ($workerLog -match 'redelivered True') 'Requeued delivery was not observed.'
    Assert ($workerLog.IndexOf("Order $($first.id),") -lt $workerLog.IndexOf("Order $($second.id),")) 'Sequential demo order changed.'
    Publish-Copy $firstMessage
    Wait-Log 'worker1.stdout.log' 'skipped, current status Preparing'
    Wait-QueueEmpty
    Wait-Status $first 'Preparing' | Out-Null
    $workerLog = Get-Content (Join-Path $logs 'worker1.stdout.log') -Raw
    Assert ($workerLog -match 'skipped, current status Preparing') 'Duplicate was not skipped.'
    Assert ([regex]::Matches($workerLog, "Order $($first.id), message [^\r\n]+: Pending -> Preparing").Count -eq 1) 'Order was accepted more than once.'
    Write-Output 'PASS B: Worker accepts sequentially, acknowledges, and safely skips redelivery/duplicate.'

    Stop-Process -Id $workerProcess.Id; $workerProcess.WaitForExit(); $workerProcess = $null
    $third = New-Order
    Wait-Status $third 'Pending' | Out-Null
    $workerProcess = Start-ServiceProcess 'Kitchen.Worker' 'worker2'
    Wait-Status $third 'Preparing' | Out-Null
    Wait-QueueEmpty
    Write-Output 'PASS: stopping Worker, creating order and restarting Worker continues processing.'

    Invoke-Sql @'
CREATE FUNCTION week4_block_update() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'Intentional temporary DB error for week4 check'; END $$;
CREATE TRIGGER week4_block_update BEFORE UPDATE ON "Orders" FOR EACH ROW EXECUTE FUNCTION week4_block_update();
'@ | Out-Null
    $retryOrder = New-Order
    Wait-Log 'worker2.stdout.log' 'processing/ack failed; retry'
    Wait-Status $retryOrder 'Pending' | Out-Null
    Invoke-Sql 'DROP TRIGGER week4_block_update ON "Orders"; DROP FUNCTION week4_block_update();' | Out-Null
    Wait-Status $retryOrder 'Preparing' | Out-Null
    Wait-Log 'worker2.stdout.log' "order $($retryOrder.id), redelivered True"
    Write-Output 'PASS: database error is not acknowledged as success; message is retried after DB recovers.'

    # Conditional UPDATE must never revive terminal orders.
    Invoke-Sql ('UPDATE "Orders" SET "Status" = ''Cancelled'' WHERE "Id" = ''' + $first.id + ''';') | Out-Null
    Publish-Copy $firstMessage
    Wait-Log 'worker2.stdout.log' 'skipped, current status Cancelled'
    Wait-QueueEmpty
    Wait-Status $first 'Cancelled' | Out-Null
    Write-Output 'PASS: replay cannot move Cancelled back to Preparing.'

    Publish-Copy @{ payload = '{'; properties = @{ message_id = [Guid]::NewGuid().ToString() } }
    Wait-Log 'worker2.stdout.log' 'Reject invalid message'
    Wait-QueueEmpty
    Write-Output 'PASS: malformed JSON is rejected without blocking the queue.'

    if ($StopBroker) {
        docker compose stop rabbitmq
        Assert ($LASTEXITCODE -eq 0) 'Could not stop broker.'
        $brokerStopped = $true
        $failed = New-Order
        Assert (-not $failed.processingQueued -and $failed.warning -and $failed.id) 'Saved order must report unconfirmed publish.'
        Wait-Status $failed 'Pending' | Out-Null
        docker compose up -d --wait rabbitmq
        Assert ($LASTEXITCODE -eq 0) 'Could not restore broker.'
        $brokerStopped = $false
        dotnet run --project src/Order.Api --no-build --no-launch-profile -- --republish-pending *> (Join-Path $logs 'replay.log')
        Assert ($LASTEXITCODE -eq 0) 'Manual replay failed.'
        Assert (-not $workerProcess.HasExited) 'Worker exited during broker outage.'
        Wait-Status $failed 'Preparing' | Out-Null
        Wait-QueueEmpty
        $afterRecovery = New-Order
        Assert $afterRecovery.processingQueued 'API publisher did not reconnect after broker restore.'
        Wait-Status $afterRecovery 'Preparing' | Out-Null
        Write-Output 'PASS: broker outage returns saved order + warning; manual replay and later API publish recover.'
    }
} finally {
    foreach ($process in @($apiProcess, $workerProcess)) {
        if ($null -ne $process -and -not $process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
    }
    if ($brokerStopped) { docker compose up -d --wait rabbitmq }
    if ($databaseCreated) {
        try { Invoke-Broker DELETE "queues/%2F/$testName" | Out-Null } catch { Write-Warning 'Could not remove test queue.' }
        Invoke-Sql ('DROP DATABASE "' + $testName + '" WITH (FORCE);') 'postgres' | Out-Null
    }
    $env:ConnectionStrings__RestaurantDb = $oldConnection
    $env:RabbitMq__Queue = $oldQueue
    $env:URLS = $oldUrls
    Pop-Location
}

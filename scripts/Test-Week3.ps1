# Integration checks use a disposable PostgreSQL database, never the demo orders.
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
$apiProcess = $null
$databaseCreated = $false
$testDatabase = 'bepnha_week3_' + [Guid]::NewGuid().ToString('N')
$originalUrls = $env:URLS
$originalAspUrls = $env:ASPNETCORE_URLS
$originalConnection = $env:ConnectionStrings__RestaurantDb
$originalBrokerPort = $env:RabbitMq__Port
$apiUrl = 'http://localhost:5193'

function Assert([bool]$condition, [string]$message) {
    if (-not $condition) { throw $message }
}

function Invoke-Sql([string]$sql, [string]$database = $testDatabase) {
    $result = $sql | docker compose exec -T postgres psql -U $env:POSTGRES_USER -d $database -v ON_ERROR_STOP=1 -At
    if ($LASTEXITCODE -ne 0) { throw 'SQL check failed.' }
    return $result
}

function Invoke-Api([string]$method, [string]$path, $payload = $null, [string]$rawBody = '') {
    $parameters = @{ Method = $method; Uri = "$apiUrl$path"; UseBasicParsing = $true; TimeoutSec = 15 }
    if ($method -eq 'POST') {
        if (-not $rawBody) { $rawBody = ConvertTo-Json -InputObject $payload -Depth 10 -Compress }
        $parameters.ContentType = 'application/json; charset=utf-8'
        $parameters.Body = [System.Text.Encoding]::UTF8.GetBytes($rawBody)
    }
    try {
        $response = Invoke-WebRequest @parameters
        $status = [int]$response.StatusCode
        $body = [System.Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray())
        $headers = $response.Headers
    } catch [System.Net.WebException] {
        $response = $_.Exception.Response
        if ($null -eq $response) { throw }
        $status = [int]$response.StatusCode
        $headers = $response.Headers
        $body = $_.ErrorDetails.Message
        if (-not $body) {
            $reader = [System.IO.StreamReader]::new($response.GetResponseStream(), [System.Text.Encoding]::UTF8)
            try { $body = $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
    }
    $json = if ($body) { ConvertFrom-Json -InputObject $body }
    return [pscustomobject]@{ Status = $status; Json = $json; Body = $body; Headers = $headers }
}

function New-Request([Guid]$sessionId = [Guid]::NewGuid(), [int]$tableNumber = 1) {
    return @{
        tableNumber = $tableNumber; tableSessionId = $sessionId.ToString(); customerCode = 'WEEK3-CUSTOMER'
        notes = 'Order note'; items = @(
            @{ menuItemId = 1; quantity = 2; notes = 'Item note' }
            @{ menuItemId = 9; quantity = 1 }
        )
    }
}

function Expect-BadOrder($request) {
    $result = Invoke-Api POST '/orders' $request
    Assert ($result.Status -eq 400 -and $null -ne $result.Json.errors) "Expected validation 400, got $($result.Status): $($result.Body)"
}

try {
    & "$PSScriptRoot/Import-LocalEnvironment.ps1"
    # Test tuần 3 chỉ kiểm tra DB/HTTP; không gửi thông điệp test vào queue demo.
    $env:RabbitMq__Port = '1'
    docker compose up -d --wait postgres
    Assert ($LASTEXITCODE -eq 0) 'PostgreSQL did not start.'
    Invoke-Sql ('CREATE DATABASE "' + $testDatabase + '";') 'postgres' | Out-Null
    $databaseCreated = $true
    # Npgsql connection strings use the last occurrence of a duplicate key.
    $env:ConnectionStrings__RestaurantDb += ";Database=$testDatabase"
    $env:URLS = $apiUrl
    $env:ASPNETCORE_URLS = $null
    dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate
    Assert ($LASTEXITCODE -eq 0) 'Test database migration failed.'

    $logs = Join-Path $repoRoot '.artifacts/week3'
    New-Item -ItemType Directory -Force -Path $logs | Out-Null
    $apiProcess = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList 'bin/Debug/net10.0/Order.Api.dll' -WorkingDirectory (Join-Path $repoRoot 'src/Order.Api') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs 'api.stdout.log') -RedirectStandardError (Join-Path $logs 'api.stderr.log')
    $ready = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        Assert (-not $apiProcess.HasExited) 'API exited; see .artifacts/week3.'
        try { $ready = (Invoke-RestMethod "$apiUrl/health" -TimeoutSec 1).service -eq 'Order.Api' } catch {}
        if ($ready) { break }
        Start-Sleep -Milliseconds 250
    }
    Assert $ready 'API did not become ready.'

    $sessionId = [Guid]::NewGuid()
    $request = New-Request $sessionId
    # Ignore caller-supplied price, total and status: the server owns those values.
    $request.total = 1; $request.status = 'Ready'; $request.items[0].unitPrice = 1
    $created = Invoke-Api POST '/orders' $request
    Assert ($created.Status -eq 201) "Create failed: $($created.Body)"
    Assert ($created.Json.total -eq 115000 -and $created.Json.status -eq 'Pending') 'Wrong seed total or initial status.'
    Assert ($created.Json.code -and $created.Headers['Location'] -eq $created.Json.lookupUrl) 'Missing code or Location.'
    $lookup = $created.Json.lookupUrl
    $detail = Invoke-Api GET $lookup
    Assert ($detail.Status -eq 200 -and $detail.Json.total -eq 115000 -and $detail.Json.items.Count -eq 2) 'Read-back differs.'
    Assert ($detail.Json.tableSessionId -eq $sessionId.ToString() -and $detail.Json.tableNumber -eq 1 -and $detail.Json.customerCode -eq 'WEEK3-CUSTOMER') 'Table/session/customer not preserved.'
    Assert ($detail.Json.items[0].quantity -eq 2 -and $detail.Json.items[0].unitPrice -eq 45000 -and $detail.Json.items[0].subtotal -eq 90000) 'Wrong chicken rice detail.'
    Assert ($detail.Json.notes -eq 'Order note' -and $detail.Json.items[0].notes -eq 'Item note' -and $detail.Json.createdAt) 'Notes/time not preserved.'
    $originalName = $detail.Json.items[0].name
    $second = Invoke-Api POST '/orders' (New-Request $sessionId)
    Assert ($second.Status -eq 201 -and $second.Json.id -ne $created.Json.id) 'Each submission must create a new order.'
    $third = Invoke-Api POST '/orders' (New-Request ([Guid]::NewGuid()) 2)
    Assert ($third.Status -eq 201) 'Second table failed.'
    Write-Output 'PASS A: 2 chicken rice + 1 peach tea = 115000; Pending, Location, read-back and independent submissions.'

    $list = Invoke-Api GET "/orders?tableNumber=1&tableSessionId=$sessionId&status=pending&customerCode=WEEK3-CUSTOMER"
    Assert ($list.Status -eq 200 -and $list.Json.Count -eq 2 -and $list.Json[0].id -eq $second.Json.id) 'Combined filters or newest-first order failed.'
    $page = Invoke-Api GET "/orders?tableSessionId=$sessionId&skip=1&take=1"
    Assert ($page.Status -eq 200 -and $page.Json.id -eq $created.Json.id) 'Pagination failed.'
    $all = Invoke-Api GET '/orders'
    Assert ($all.Status -eq 200 -and $all.Json.Count -eq 3) 'List without filters failed.'
    $empty = Invoke-Api GET '/orders?status=Ready'
    Assert ($empty.Status -eq 200 -and $empty.Body -eq '[]') 'Expected empty filtered array.'
    foreach ($path in @('/orders?status=0', '/orders?status=Other', '/orders?take=0', '/orders?skip=-1', '/orders?tableNumber=0', '/orders?tableNumber=no', '/orders?tableSessionId=invalid', '/orders/not-a-guid')) {
        $bad = Invoke-Api GET $path
        Assert ($bad.Status -eq 400 -and $bad.Json.status -eq 400) "Expected Problem Details 400 for $path"
    }
    $missing = Invoke-Api GET ('/orders/' + [Guid]::NewGuid())
    Assert ($missing.Status -eq 404 -and $missing.Json.title) 'Missing order must return a clear 404.'
    Write-Output 'PASS B: list/detail, combined filters, empty results, pagination, ordering, invalid filters and missing order.'

    $bad = New-Request; $bad.items[0].quantity = 0; Expect-BadOrder $bad
    $bad = New-Request; $bad.items[0].quantity = -1; Expect-BadOrder $bad
    $bad = New-Request; $bad.items[0].quantity = 1001; Expect-BadOrder $bad
    $bad = New-Request; $bad.items[0].menuItemId = 999999; Expect-BadOrder $bad
    $bad = New-Request; $bad.tableNumber = 999; Expect-BadOrder $bad
    $bad = New-Request; $bad.items = @(); Expect-BadOrder $bad
    $bad = New-Request; $bad.items = $null; Expect-BadOrder $bad
    $bad = New-Request; $bad.items = @($null); Expect-BadOrder $bad
    $bad = New-Request; $bad.items += @{ menuItemId = 1; quantity = 1 }; Expect-BadOrder $bad
    $bad = New-Request; $bad.customerCode = ' '; Expect-BadOrder $bad
    $bad = New-Request; $bad.tableSessionId = [Guid]::Empty.ToString(); Expect-BadOrder $bad
    $bad = New-Request; $bad.notes = 'a' * 1001; Expect-BadOrder $bad
    $bad = New-Request; $bad.items[0].notes = 'a' * 1001; Expect-BadOrder $bad
    $bad = New-Request; $bad.customerCode = 'a' * 81; Expect-BadOrder $bad
    $malformed = Invoke-Api POST '/orders' $null '{'
    Assert ($malformed.Status -eq 400) 'Malformed JSON accepted.'
    Invoke-Sql 'UPDATE "MenuItems" SET "IsAvailable" = false WHERE "Id" = 9;' | Out-Null
    Expect-BadOrder (New-Request)
    Invoke-Sql 'UPDATE "MenuItems" SET "IsAvailable" = true WHERE "Id" = 9;' | Out-Null
    Invoke-Sql 'UPDATE "MenuItems" SET "Price" = 9999999999999999.99 WHERE "Id" = 1;' | Out-Null
    Expect-BadOrder (New-Request)
    Invoke-Sql 'UPDATE "MenuItems" SET "Price" = 45000 WHERE "Id" = 1;' | Out-Null
    Assert ([int](Invoke-Sql 'SELECT count(*) FROM "Orders";') -eq 3) 'Invalid orders were persisted.'
    Assert ([int](Invoke-Sql 'SELECT count(*) FROM "TableSessions";') -eq 2) 'Invalid requests left orphan sessions.'
    $mismatch = New-Request $sessionId 2
    Assert ((Invoke-Api POST '/orders' $mismatch).Status -eq 409) 'Mismatched session/table accepted.'
    $mismatch = New-Request $sessionId; $mismatch.customerCode = 'OTHER'
    Assert ((Invoke-Api POST '/orders' $mismatch).Status -eq 409) 'Mismatched customer accepted.'
    Invoke-Sql ('UPDATE "TableSessions" SET "EndedAt" = now() WHERE "Id" = ''' + $sessionId + ''';') | Out-Null
    Assert ((Invoke-Api POST '/orders' (New-Request $sessionId)).Status -eq 409) 'Closed session accepted.'
    Write-Output 'PASS: zero/negative quantity, wrong/unavailable dish, empty/null cart, duplicate lines, bad table/customer/notes and closed/mismatched session.'

    Invoke-Sql 'UPDATE "MenuItems" SET "Name" = ''Changed menu'', "Price" = 123.45 WHERE "Id" = 1;' | Out-Null
    $history = Invoke-Api GET $lookup
    Assert ($history.Json.items[0].name -eq $originalName -and $history.Json.items[0].unitPrice -eq 45000 -and $history.Json.total -eq 115000) 'Historical snapshot changed with menu.'
    $newPrice = Invoke-Api POST '/orders' (New-Request)
    Assert ($newPrice.Status -eq 201 -and $newPrice.Json.total -eq 25246.90) 'New order did not use database prices.'
    Write-Output 'PASS: historical name/price preserved; new order uses changed decimal price.'

    # Fail an actual item insert after the session/order statements have started.
    Invoke-Sql @'
CREATE FUNCTION week3_reject_item() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW."Notes" = 'WEEK3-FORCE-FAILURE' THEN RAISE EXCEPTION 'Intentional week3 transaction check'; END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER week3_reject_item BEFORE INSERT ON "OrderItems" FOR EACH ROW EXECUTE FUNCTION week3_reject_item();
'@ | Out-Null
    $beforeOrders = [int](Invoke-Sql 'SELECT count(*) FROM "Orders";')
    $beforeItems = [int](Invoke-Sql 'SELECT count(*) FROM "OrderItems";')
    $beforeSessions = [int](Invoke-Sql 'SELECT count(*) FROM "TableSessions";')
    $failedRequest = New-Request
    $failedRequest.items[1].notes = 'WEEK3-FORCE-FAILURE'
    Assert ((Invoke-Api POST '/orders' $failedRequest).Status -eq 500) 'Forced database failure was not reached.'
    Assert ([int](Invoke-Sql 'SELECT count(*) FROM "Orders";') -eq $beforeOrders) 'Partial order survived rollback.'
    Assert ([int](Invoke-Sql 'SELECT count(*) FROM "OrderItems";') -eq $beforeItems) 'Partial item survived rollback.'
    Assert ([int](Invoke-Sql 'SELECT count(*) FROM "TableSessions";') -eq $beforeSessions) 'Partial session survived rollback.'
    Write-Output 'PASS: forced detail-insert failure rolls back session, order and all items.'

    Add-Type -AssemblyName System.Net.Http
    $client = [System.Net.Http.HttpClient]::new()
    $parallelSession = [Guid]::NewGuid()
    $parallelJson = ConvertTo-Json -InputObject (New-Request $parallelSession) -Depth 10
    $content1 = [System.Net.Http.StringContent]::new($parallelJson, [System.Text.Encoding]::UTF8, 'application/json')
    $content2 = [System.Net.Http.StringContent]::new($parallelJson, [System.Text.Encoding]::UTF8, 'application/json')
    try {
        $task1 = $client.PostAsync("$apiUrl/orders", $content1)
        $task2 = $client.PostAsync("$apiUrl/orders", $content2)
        $response1 = $task1.GetAwaiter().GetResult()
        $response2 = $task2.GetAwaiter().GetResult()
        try {
            Assert ([int]$response1.StatusCode -eq 201 -and [int]$response2.StatusCode -eq 201) 'Concurrent first submissions failed.'
        } finally { $response1.Dispose(); $response2.Dispose() }
        Assert ([int](Invoke-Sql ('SELECT count(*) FROM "TableSessions" WHERE "Id" = ''' + $parallelSession + ''';')) -eq 1) 'Concurrent session duplicated.'
        Assert ([int](Invoke-Sql ('SELECT count(*) FROM "Orders" WHERE "TableSessionId" = ''' + $parallelSession + ''';')) -eq 2) 'Concurrent submissions did not create two complete orders.'
        Write-Output 'PASS: two concurrent first submissions share one session and create two orders.'
    } finally { $content1.Dispose(); $content2.Dispose(); $client.Dispose() }
} finally {
    if ($null -ne $apiProcess -and -not $apiProcess.HasExited) { Stop-Process -Id $apiProcess.Id; $apiProcess.WaitForExit() }
    if ($databaseCreated) { Invoke-Sql ('DROP DATABASE "' + $testDatabase + '" WITH (FORCE);') 'postgres' | Out-Null }
    $env:URLS = $originalUrls
    $env:ASPNETCORE_URLS = $originalAspUrls
    $env:ConnectionStrings__RestaurantDb = $originalConnection
    $env:RabbitMq__Port = $originalBrokerPort
    Pop-Location
}

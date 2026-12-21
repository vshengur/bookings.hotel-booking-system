#Requires -Version 7.4
param([Parameter(Mandatory)][ValidatePattern('^[\w.-]+$')][string]$Tag,
    [ValidatePattern('^[\w.-]+$')][string]$RoomTag = $Tag,
    [ValidatePattern('^[\w.-]+$')][string]$AuthTag = $Tag, [switch]$Preview)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$network = 'catalogue-' + [guid]::NewGuid().ToString('N')
$containers = [Collections.Generic.List[string]]::new()
$pw = [guid]::NewGuid().ToString('N')
$secret = [guid]::NewGuid().ToString('N')
function Start-CatalogueFixture([string]$AliasName, [string[]]$Options) {
    $id = docker run --pull never -d --network $network --network-alias $AliasName @Options
    $containers.Add($id)
    return $id
}
function Invoke-CatalogueSql([string]$Database, [string]$Query) {
    $Query | docker exec -i $pg psql -XqAt -U postgres -v ON_ERROR_STOP=1 -d $Database
}
function Wait-Catalogue([string]$Name, [scriptblock]$Test) {
    $deadline = [datetime]::UtcNow.AddSeconds(70)
    do {
        try { if (& $Test) { return } } catch { }
        Start-Sleep -Milliseconds 600
    } until ([datetime]::UtcNow -gt $deadline)
    throw "Timeout waiting for $Name"
}
function ConvertTo-CatalogueBase64([byte[]]$Bytes) {
    [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
}
function New-CatalogueSession([string]$Role) {
    $owner = [guid]::NewGuid()
    Invoke-CatalogueSql auth_test "INSERT INTO users(user_id,email,role) VALUES ('$owner','$Role@example.invalid','$Role')"
    $claims = @{sub="$owner";email="$Role@example.invalid";role=$Role;name="Test $Role";exp=[DateTimeOffset]::UtcNow.AddMinutes(20).ToUnixTimeSeconds()} | ConvertTo-Json -Compress
    $header = ConvertTo-CatalogueBase64 ([Text.Encoding]::UTF8.GetBytes('{"alg":"HS256","typ":"JWT"}'))
    $unsigned = $header + '.' + (ConvertTo-CatalogueBase64 ([Text.Encoding]::UTF8.GetBytes($claims)))
    $signature = [Security.Cryptography.HMACSHA256]::HashData([Text.Encoding]::UTF8.GetBytes($secret),[Text.Encoding]::UTF8.GetBytes($unsigned))
    return $unsigned + '.' + (ConvertTo-CatalogueBase64 $signature)
}
function Invoke-CatalogueCheck([string]$Method,[string]$Path,[int]$Expected,[object]$Body=$null,[string]$Token=$admin,[switch]$Inventory) {
    $params = @{Uri="$base$Path"; Method=$Method; NoProxy=$true; SkipHttpErrorCheck=$true; TimeoutSec=10}
    if ($Token) { $params.Headers=@{Authorization="Bearer $Token"} }
    if ($Inventory) { $params.Headers=@{'X-Service-Key'=$secret} }
    if ($Body) { $params.Body=($Body | ConvertTo-Json -Compress -Depth 7); $params.ContentType='application/json' }
    $res=Invoke-WebRequest @params
    if ($res.StatusCode -ne $Expected) { throw "$Method $Path expected $Expected, got $($res.StatusCode)" }
    Write-Host "PASS $Method $Path $Expected"
    if ($res.Content) { return $res.Content | ConvertFrom-Json }
}
$networkId = docker network create $network
try {
    $pg=Start-CatalogueFixture postgres @('-e',"POSTGRES_PASSWORD=$pw",'postgres:16-alpine')
    Wait-Catalogue postgres { docker exec $pg pg_isready -q -h 127.0.0.1 -U postgres; return $true }
    foreach ($db in 'auth_test','room_service_db','pricing_db') { Invoke-CatalogueSql postgres "CREATE DATABASE $db" }
    $files=Get-ChildItem "$PSScriptRoot/../../services/room-service/migrations/*.sql" | Sort-Object Name
    Invoke-CatalogueSql room_service_db (($files | Get-Content -Raw) -join [Environment]::NewLine)
    $null=Start-CatalogueFixture auth-service @('-e','DB_HOST=postgres','-e','DB_NAME=auth_test','-e','DB_USER=postgres','-e','DB_PORT=5432',
        '-e',"DB_PASSWORD=$pw",'-e',"JWT_SECRET=$secret","hotel-booking/auth-service:$AuthTag")
    $null=Start-CatalogueFixture room-service @('-e','DB_HOST=postgres','-e',"DB_PASSWORD=$pw",
        '-e',"BOOKING_SERVICE_KEY=$secret","hotel-booking/room-service:$RoomTag")
    $null=Start-CatalogueFixture pricing-service @('-e','Database__AutoMigrate=true','-e','ASPNETCORE_URLS=http://+:5003',
        '-e',"ConnectionStrings__DefaultConnection=Host=postgres;Database=pricing_db;Username=postgres;Password=$pw","hotel-booking/pricing-service:$Tag")
    Wait-Catalogue auth { docker exec $pg wget -qO- http://auth-service:8080/health *> $null; return $true }
    $admin=New-CatalogueSession admin
    $guest=New-CatalogueSession guest
    $options=@('-p','127.0.0.1::80')
    $start=''
    if ($Preview) {
        $dist=(Resolve-Path "$PSScriptRoot/../../frontend/booking-frontend/dist").Path
        $options+=@('-v',"${dist}:/usr/share/nginx/html:ro")
        $start="location = /start { return 302 /manage?token=$admin; }"
    }
    $proxy=Start-CatalogueFixture proxy ($options+@('nginx:1.27-alpine'))
    @"
server {
    listen 80;
    absolute_redirect off;
    access_log off;
    root /usr/share/nginx/html;
    $start
    location /api/rooms { proxy_pass http://room-service:8083; }
    location /api/hotels { proxy_pass http://room-service:8083; }
    location /api/pricing { proxy_pass http://pricing-service:5003; }
    location /api/ { return 404; }
    location / { try_files `$uri /index.html; }
}
"@ | docker exec -i $proxy sh -ec 'cat > /etc/nginx/conf.d/default.conf && nginx -s reload'
    $base="http://127.0.0.1:$((docker port $proxy 80/tcp).Split(':')[-1])"
    Wait-Catalogue pricing { (Invoke-WebRequest -NoProxy "$base/api/pricing/active" -TimeoutSec 3).Content.StartsWith('[') }
    $null=Invoke-CatalogueCheck GET /api/rooms/catalogue 403 -Token $guest
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 403 @{} $guest
    $null=Invoke-CatalogueCheck POST /api/pricing/room-price 403 @{} $guest
    $null=Invoke-CatalogueCheck POST /api/rooms/1/publish 403 -Token $guest
    $null=Invoke-CatalogueCheck GET /api/rooms/catalogue 403 -Token ''
    $draft=@{property=@{name='Birch House';city='Bath';country='UK';address='11 Park Road';property_type='guesthouse'};
        room=@{room_number='A1';room_type='Double';floor=0;capacity=2;size=25;accommodation_type='room';bed_type='King'}}
    $room=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $draft
    $id=$room.id
    $inventory=Invoke-CatalogueCheck GET /api/rooms/catalogue 200
    if (!($inventory.rooms | Where-Object { $_.id -eq $id -and !$_.is_active })) { throw 'Missing draft' }
    $before=Invoke-CatalogueCheck GET /api/hotels 200 -Token ''
    if ($before.hotels.id -contains $room.hotel_id) { throw 'Unpublished property leaked' }
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 409 $draft
    $null=Invoke-CatalogueCheck GET "/api/rooms/$id" 404 -Token ''
    $null=Invoke-CatalogueCheck POST "/api/rooms/$id/publish" 409
    $rate=@{roomId=$id;roomType='Double';basePrice=0;currency='EUR';validFrom='2026-01-01T00:00:00Z'}
    $null=Invoke-CatalogueCheck POST /api/pricing/room-price 400 $rate
    $rate.basePrice=127.50
    $created=Invoke-CatalogueCheck POST /api/pricing/room-price 201 $rate
    $null=Invoke-CatalogueCheck POST /api/pricing/room-price 409 $rate
    $null=Invoke-CatalogueCheck POST "/api/rooms/$id/publish" 204
    $published=Invoke-CatalogueCheck GET "/api/rooms/$id" 200 -Token ''
    if (!$published.is_active -or $published.hotel.name -ne 'Birch House') { throw 'Invalid published accommodation' }
    $result=Invoke-CatalogueCheck GET "/api/rooms/search?hotelId=$($room.hotel_id)" 200 -Token ''
    if ($result.rooms.id -notcontains $id) { throw 'Published room absent from search' }
    $draft.room.accommodation_type='entire_accommodation'
    $draft.room.room_number='Whole house'
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 409 @{hotel_id=$room.hotel_id;room=$draft.room}
    $null=Invoke-CatalogueCheck PUT "/api/pricing/room-price/$($created.id)" 200 @{basePrice=132.75;validFrom=$rate.validFrom;isActive=$true}
    $rates=Invoke-CatalogueCheck GET /api/pricing/active 200 -Token ''
    if (($rates | Where-Object roomId -eq $id).basePrice -ne 132.75) { throw 'Public rate mismatch' }
    $propertyPath="/api/rooms/catalogue/properties/$($room.hotel_id)"
    $unitPath="/api/rooms/catalogue/units/$id"
    $hotelEdit=@{name='Birch Lodge';city='Bath';country='UK';address='15 Park Road';property_type='hotel';
        updated_at=$published.hotel.updated_at; photos=@(@{url='https://example.invalid/house';title='House'})}
    $unitEdit=@{room_number='A2';room_type='Twin';floor=1;capacity=3;bed_type='Twin beds';size=31.25;
        updated_at=$published.updated_at; description='Light and quiet'; photos=@(
            @{url='https://example.invalid/twin';title='Twin'},@{url='https://example.invalid/garden';title='Garden'})}
    $null=Invoke-CatalogueCheck PUT $propertyPath 403 $hotelEdit $guest
    $null=Invoke-CatalogueCheck PUT $unitPath 403 $unitEdit $guest
    $null=Invoke-CatalogueCheck PUT $unitPath 400 ($unitEdit+@{is_active=$false})
    $invalid=$unitEdit.Clone()
    $invalid.photos=@(@{url='http://example.invalid/photo'})
    $null=Invoke-CatalogueCheck PUT $unitPath 400 $invalid
    $invalid.photos=@($unitEdit.photos[0],$unitEdit.photos[0])
    $null=Invoke-CatalogueCheck PUT $unitPath 400 $invalid
    $null=Invoke-CatalogueCheck PUT $propertyPath 204 $hotelEdit
    $null=Invoke-CatalogueCheck PUT $unitPath 204 $unitEdit
    $null=Invoke-CatalogueCheck PUT $propertyPath 412 $hotelEdit
    $null=Invoke-CatalogueCheck PUT $unitPath 412 $unitEdit
    $edited=Invoke-CatalogueCheck GET "/api/rooms/$id" 200 -Token ''
    if ($edited.hotel.name -ne 'Birch Lodge' -or $edited.hotel.images[0].title -ne 'House' -or
        $edited.room_number -ne 'A2' -or $edited.size -ne 31.25 -or $edited.images.Count -ne 2 -or
        !$edited.images[0].is_primary -or $edited.images[0].title -ne 'Twin') { throw 'Guest gallery mismatch' }
    $unitEdit.updated_at=$edited.updated_at
    $unitEdit.photos=@()
    $null=Invoke-CatalogueCheck PUT $unitPath 204 $unitEdit
    $updated=Invoke-CatalogueCheck GET "/api/rooms/search?hotelId=$($room.hotel_id)" 200 -Token ''
    $price=Invoke-CatalogueCheck GET "/api/pricing/room/$id" 200 -Token ''
    if ($updated.rooms[0].images -or $updated.rooms[0].hotel.images.Count -ne 1 -or
        $updated.rooms[0].capacity -ne 3 -or $price.basePrice -ne 132.75) { throw 'Unexpected edit side effects' }
    $startDay=[datetime]::UtcNow.Date.AddDays(7)
    $dates=@{start=$startDay.ToString('yyyy-MM-dd');end=$startDay.AddDays(3).ToString('yyyy-MM-dd')}
    $reservation=@{check_in=$dates.start+'T00:00:00Z';check_out=$dates.end+'T00:00:00Z';booking_reference='fixture-only'}
    $query="checkIn=$($reservation.check_in)&checkOut=$($reservation.check_out)"
    $availability="/api/rooms/$id/availability?$query"
    $search="/api/rooms/search?hotelId=$($room.hotel_id)&$query"
    $null=Invoke-CatalogueCheck GET "$unitPath/calendar" 403 -Token $guest
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 403 $dates $guest
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 400 @{start=$dates.start;end=$dates.start}
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 400 @{start='2000-01-01';end=$dates.end}
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 204 $dates
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 409 $dates
    $block=Invoke-CatalogueCheck GET "$unitPath/calendar" 200
    if (!$block.block_id -or $block.status -ne 'blocked' -or $block.start -ne $dates.start -or $block.end -ne $dates.end) { throw 'Missing calendar block' }
    if ((Invoke-CatalogueCheck GET $availability 200 -Token '').is_available -or
        (Invoke-CatalogueCheck GET $search 200 -Token '').rooms.Count) { throw 'Closed dates available to guests' }
    $null=Invoke-CatalogueCheck POST "/api/rooms/$id/reserve" 409 $reservation -Inventory
    $reopen="$unitPath/blocks/$($block.block_id)"
    $null=Invoke-CatalogueCheck DELETE $reopen 403 -Token $guest
    $null=Invoke-CatalogueCheck DELETE $reopen 204
    $null=Invoke-CatalogueCheck DELETE $reopen 404
    if (!(Invoke-CatalogueCheck GET $availability 200 -Token '').is_available -or
        (Invoke-CatalogueCheck GET $search 200 -Token '').rooms.Count -ne 1) { throw 'Reopened dates unavailable' }
    $hold=Invoke-CatalogueCheck POST "/api/rooms/$id/reserve" 201 $reservation -Inventory
    foreach($state in 'held','booked') {
        if ($state -eq 'booked') { $null=Invoke-CatalogueCheck POST "/api/rooms/$id/confirm" 200 $reservation -Inventory }
        $period=Invoke-CatalogueCheck GET "$unitPath/calendar" 200
        if ($period.status -ne $state -or (Compare-Object @('end','start','status') @($period.PSObject.Properties.Name))) { throw 'Unexpected calendar disclosure or status' }
        $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 409 $dates
        $null=Invoke-CatalogueCheck DELETE "$unitPath/blocks/$($hold.reservation_id)" 404
    }
    $null=Invoke-CatalogueCheck POST "/api/rooms/$id/release" 200 $reservation -Inventory
    if (Invoke-CatalogueCheck GET "$unitPath/calendar" 200) { throw 'Calendar was not cleared' }
    if ($Preview) {
        $marker=New-TemporaryFile
        Write-Host "Test catalogue $base/start . Stop by removing $marker"
        $deadline=[datetime]::UtcNow.AddMinutes(15)
        while ((Test-Path -LiteralPath $marker.FullName) -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Seconds 1 }
    }
} finally {
    if ($marker -and (Test-Path -LiteralPath $marker.FullName)) { Remove-Item -LiteralPath $marker.FullName }
    foreach ($container in $containers) { docker rm -fv $container | Out-Null }
    docker network rm $networkId | Out-Null
}

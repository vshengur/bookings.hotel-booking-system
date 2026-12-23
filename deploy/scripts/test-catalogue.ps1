#Requires -Version 7.4
param([Parameter(Mandatory)][ValidatePattern('^[\w.-]+$')][string]$Tag,
    [ValidatePattern('^[\w.-]+$')][string]$RoomTag = $Tag,
    [ValidatePattern('^[\w.-]+$')][string]$AuthTag = $Tag,
    [ValidatePattern('^[\w.-]+$')][string]$BookingTag = $Tag,
    [ValidatePattern('^[\w.-]+$')][string]$PaymentTag = $BookingTag, [switch]$Preview, [switch]$CheckBooking)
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
function New-CatalogueSession([string]$Role,[string]$AliasName=$Role) {
    $owner = [guid]::NewGuid()
    Invoke-CatalogueSql auth_test "INSERT INTO users(user_id,email,role) VALUES ('$owner','$AliasName@example.invalid','$Role')"
    $claims = @{sub="$owner";email="$AliasName@example.invalid";role=$Role;name="Test $AliasName";exp=[DateTimeOffset]::UtcNow.AddMinutes(20).ToUnixTimeSeconds()} | ConvertTo-Json -Compress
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
    $auth=Start-CatalogueFixture auth-service @('-e','DB_HOST=postgres','-e','DB_NAME=auth_test','-e','DB_USER=postgres','-e','DB_PORT=5432',
        '-e',"DB_PASSWORD=$pw",'-e',"JWT_SECRET=$secret","hotel-booking/auth-service:$AuthTag")
    $null=Start-CatalogueFixture room-service @('-e','DB_HOST=postgres','-e',"DB_PASSWORD=$pw",
        '-e',"BOOKING_SERVICE_KEY=$secret","hotel-booking/room-service:$RoomTag")
    $null=Start-CatalogueFixture pricing-service @('-e','Database__AutoMigrate=true','-e','ASPNETCORE_URLS=http://+:5003',
        '-e',"ConnectionStrings__DefaultConnection=Host=postgres;Database=pricing_db;Username=postgres;Password=$pw","hotel-booking/pricing-service:$Tag")
    Wait-Catalogue auth { docker exec $pg wget -qO- http://auth-service:8080/health *> $null; return $true }
    $admin=New-CatalogueSession admin
    $guest=New-CatalogueSession guest
    $first=New-CatalogueSession manager ava
    $second=New-CatalogueSession manager leo
    $bookingProxy=''
    if ($CheckBooking) {
        Invoke-CatalogueSql postgres 'CREATE DATABASE payment'
        $null=Start-CatalogueFixture mongodb @('mongo:6','--networkMessageCompressors','snappy,zlib')
        $broker=Start-CatalogueFixture rabbitmq @('--hostname','catalogue-broker',
            '--health-cmd','rabbitmq-diagnostics -q check_running','--health-interval','5s',
            '-e','RABBITMQ_DEFAULT_USER=booking','-e',"RABBITMQ_DEFAULT_PASS=$pw",'rabbitmq:4.1-management')
        Wait-Catalogue broker { (docker inspect --format '{{.State.Health.Status}}' $broker) -eq 'healthy' }
        $connection="Host=postgres;Username=postgres;Password=$pw;Database="
        $common=@('-e','RabbitMq__Host=rabbitmq','-e','RabbitMq__Username=booking','-e',"RabbitMq__Password=$pw",
            '-e',"BOOKING_SERVICE_KEY=$secret",'-e','ASPNETCORE_URLS=http://+:80')
        $null=Start-CatalogueFixture payment-service ($common+@('-e',"ConnectionStrings__Db=${connection}payment",
            '-e','ASPNETCORE_ENVIRONMENT=Development','-e','Payment__EnablePspSimulation=true',"hotel-booking/payment-service:$PaymentTag"))
        $null=Start-CatalogueFixture bookings-service ($common+@('-e',"ConnectionStrings__Postgres=${connection}postgres",
            '-e','ConnectionStrings__Mongo=mongodb://mongodb','-e','PaymentService__Url=http://payment-service:80',
            '-e','RoomService__Url=http://room-service:8083','-e','PricingService__Url=http://pricing-service:5003',
            "hotel-booking/bookings-service:$BookingTag"))
        $bookingProxy='location /api/booking { proxy_pass http://bookings-service; }
            location = /payment/intent { proxy_pass http://payment-service; }
            location /payment/simulate/ { proxy_pass http://payment-service; }'
    }
    $options=@('-p','127.0.0.1::80')
    $start=''
    if ($Preview) {
        $dist=(Resolve-Path "$PSScriptRoot/../../frontend/booking-frontend/dist").Path
        $options+=@('-v',"${dist}:/usr/share/nginx/html:ro")
        $start="location = /start { return 302 /manage?token=$admin; }"
        $start+=" location = /ava { return 302 /manage?token=$first; } location = /leo { return 302 /manage?token=$second; }"
        if ($CheckBooking) { $start+=" location = /guest { return 302 /?token=$guest; }" }
    }
    $proxy=Start-CatalogueFixture proxy ($options+@('nginx:1.27-alpine'))
    @"
server {
    listen 80;
    absolute_redirect off;
    access_log off;
    root /usr/share/nginx/html;
    $start
    $bookingProxy
    location = /api/auth/staff/login { proxy_pass http://auth-service:8080/staff/login; }
    location /api/auth/property-roles { proxy_pass http://auth-service:8080/property-roles; }
    location = /api/auth/managers { proxy_pass http://auth-service:8080/managers; }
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
    $wifi=@{name='WiFi';amenity_type='basic';description='Free connection';icon_url='https://example.invalid/wifi.svg'}
    $terrace=@{name='Terrace';amenity_type='view'}
    $draft.room.amenities=@($wifi,@{name=' wifi ';amenity_type='basic'})
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 400 $draft
    $draft.room.amenities=@($wifi)
    $room=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $draft
    if ($room.amenities[0].name -ne 'WiFi') { throw 'Draft amenity missing' }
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
    $unitEdit.amenities=@($wifi,$terrace)
    $badAmenity=$unitEdit.Clone()
    $badAmenity.amenities=@(@{name=' ';amenity_type='basic'})
    $null=Invoke-CatalogueCheck PUT $unitPath 400 $badAmenity
    $null=Invoke-CatalogueCheck PUT $unitPath 403 $unitEdit $guest
    $null=Invoke-CatalogueCheck PUT $unitPath 400 ($unitEdit+@{is_active=$false})
    $invalid=$unitEdit.Clone()
    $invalid.photos=@(@{url='http://example.invalid/photo'})
    $null=Invoke-CatalogueCheck PUT $unitPath 400 $invalid
    $invalid.photos=@($unitEdit.photos[0],$unitEdit.photos[0])
    $null=Invoke-CatalogueCheck PUT $unitPath 400 $invalid
    $directory=Invoke-CatalogueCheck GET /api/auth/managers 200
    $ava=($directory | Where-Object email -eq 'ava@example.invalid').id
    $leo=($directory | Where-Object email -eq 'leo@example.invalid').id
    if (!$ava -or !$leo -or $directory.Count -ne 2) { throw 'Invalid manager directory' }
    $access="$propertyPath/managers"
    $null=Invoke-CatalogueCheck GET /api/auth/managers 403 -Token $first
    $null=Invoke-CatalogueCheck GET $access 403 -Token $first
    $null=Invoke-CatalogueCheck PUT "$access/$ava" 403 -Token $first
    $guestId=Invoke-CatalogueSql auth_test "SELECT user_id FROM users WHERE email='guest@example.invalid'"
    $null=Invoke-CatalogueCheck PUT "$access/$guestId" 404
    $null=Invoke-CatalogueCheck PUT "$access/$ava" 204
    $null=Invoke-CatalogueCheck PUT "$access/$ava" 204
    if (@(Invoke-CatalogueCheck GET $access 200).Count -ne 1) { throw 'Duplicate assignment' }
    $roles='/api/auth/property-roles'
    $assignments="/api/rooms/catalogue/managers/$ava/properties"
    $adminId=Invoke-CatalogueSql auth_test "SELECT user_id FROM users WHERE email='admin@example.invalid'"
    $demote=@{role='guest';version=''}
    $null=Invoke-CatalogueCheck GET $roles 403 -Token $guest
    $null=Invoke-CatalogueCheck GET $assignments 403 -Token $first
    $null=Invoke-CatalogueCheck PUT "$roles/$ava" 403 $demote $second
    $null=Invoke-CatalogueCheck PUT "$roles/$adminId" 403 $demote
    $null=Invoke-CatalogueCheck PUT "$roles/$guestId" 400 @{role='admin';version=''}
    $null=Invoke-CatalogueCheck PUT "$roles/$ava" 400 @{role='guest'}
    $blocked=Invoke-CatalogueCheck PUT "$roles/$ava" 409 $demote
    if ($blocked.code -ne 'properties_assigned' -or (Invoke-CatalogueCheck GET $assignments 200) -ne $room.hotel_id) { throw 'Missing assignment guard' }
    $null=Invoke-CatalogueCheck DELETE "$access/$ava" 403 -Token $first
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 403 $draft $first
    $null=Invoke-CatalogueCheck PUT $propertyPath 404 $hotelEdit $second
    $null=Invoke-CatalogueCheck PUT $unitPath 404 $unitEdit $second
    $null=Invoke-CatalogueCheck PUT $propertyPath 204 $hotelEdit $first
    $null=Invoke-CatalogueCheck PUT $unitPath 204 $unitEdit $first
    $null=Invoke-CatalogueCheck PUT $propertyPath 412 $hotelEdit
    $null=Invoke-CatalogueCheck PUT $unitPath 412 $unitEdit
    $edited=Invoke-CatalogueCheck GET "/api/rooms/$id" 200 -Token ''
    if ($edited.hotel.name -ne 'Birch Lodge' -or $edited.hotel.images[0].title -ne 'House' -or
        $edited.room_number -ne 'A2' -or $edited.size -ne 31.25 -or $edited.images.Count -ne 2 -or
        !$edited.images[0].is_primary -or $edited.images[0].title -ne 'Twin') { throw 'Guest gallery mismatch' }
    if ($edited.amenities.Count -ne 2) {throw 'Room amenities not updated'}
    $unitEdit.Remove('amenities')
    $unitEdit.updated_at=$edited.updated_at
    $unitEdit.photos=@()
    $null=Invoke-CatalogueCheck PUT $unitPath 204 $unitEdit
    $updated=Invoke-CatalogueCheck GET "/api/rooms/search?hotelId=$($room.hotel_id)" 200 -Token ''
    $price=Invoke-CatalogueCheck GET "/api/pricing/room/$id" 200 -Token ''
    if ($updated.rooms[0].images -or $updated.rooms[0].hotel.images.Count -ne 1 -or
        $updated.rooms[0].capacity -ne 3 -or $price.basePrice -ne 132.75) { throw 'Unexpected edit side effects' }
    $byAmenity="/api/rooms/search?hotelId=$($room.hotel_id)&amenities=WiFi&amenities=Terrace"
    $amenityResults=Invoke-CatalogueCheck GET $byAmenity 200 -Token ''
    if ($amenityResults.rooms.Count -ne 1 -or $amenityResults.rooms[0].amenities.Count -ne 2 -or
        ($amenityResults.rooms[0].amenities | Where-Object name -eq 'WiFi').icon_url -ne $wifi.icon_url) {throw 'Amenity metadata lost'}
    if ((Invoke-CatalogueCheck GET "$byAmenity&amenities=TV" 200 -Token '').rooms.Count) {throw 'Partial amenities matched'}
    $unitEdit.updated_at=$updated.rooms[0].updated_at
    $startDay=[datetime]::UtcNow.Date.AddDays(7)
    $calendarPath="/api/pricing/room-price/$($created.id)/calendar"
    $override=@{start=$startDay.AddDays(1).ToString('yyyy-MM-dd');end=$startDay.AddDays(2).ToString('yyyy-MM-dd');amount=150.01;revision=$price.revision}
    $null=Invoke-CatalogueCheck PUT $calendarPath 403 $override $guest
    $bad=$override.Clone()
    $bad.amount=0.001
    $null=Invoke-CatalogueCheck PUT $calendarPath 400 $bad
    $null=Invoke-CatalogueCheck PUT $calendarPath 404 $override $second
    $changed=Invoke-CatalogueCheck PUT $calendarPath 200 $override $first
    $null=Invoke-CatalogueCheck PUT $calendarPath 409 $override
    $quoteRequest=@{roomId=$id;checkIn=$startDay.ToString('yyyy-MM-dd');checkOut=$startDay.AddDays(3).ToString('yyyy-MM-dd')}
    $quote=Invoke-CatalogueCheck POST /api/pricing/calculate 200 $quoteRequest -Token ''
    if ($quote.totalPrice -ne 415.51 -or ($quote.nightlyAmounts -join ',') -ne '132.75,150.01,132.75' -or
        $changed.periods[0].amount -ne 150.01) { throw 'Published nightly prices mismatch' }
    $override.revision=$changed.revision
    $override.amount=$null
    $null=Invoke-CatalogueCheck PUT $calendarPath 200 $override
    $restored=Invoke-CatalogueCheck POST /api/pricing/calculate 200 $quoteRequest -Token ''
    if ($restored.totalPrice -ne 398.25) { throw 'Base rate not restored' }
    $dates=@{start=$startDay.ToString('yyyy-MM-dd');end=$startDay.AddDays(3).ToString('yyyy-MM-dd')}
    $board="$propertyPath/occupancy?start=$($dates.start)&end=$($dates.end)"
    $null=Invoke-CatalogueCheck GET $board 403 -Token $guest
    $null=Invoke-CatalogueCheck GET $board 404 -Token $second
    $null=Invoke-CatalogueCheck GET "$propertyPath/occupancy?start=$($dates.end)&end=$($dates.start)" 400
    $null=Invoke-CatalogueCheck GET "$propertyPath/occupancy?start=$($dates.start)&end=$($startDay.AddDays(32).ToString('yyyy-MM-dd'))" 400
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
    $grid=Invoke-CatalogueCheck GET $board 200 -Token $first
    if ($grid.room_id -ne $id -or $grid.periods.Count -ne 1 -or $grid.periods[0].status -ne 'blocked' -or
        (Compare-Object @('end','start','status') @($grid.periods[0].PSObject.Properties.Name))) { throw 'Board closure mismatch' }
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
        $null=Invoke-CatalogueCheck PUT $unitPath 409 ($unitEdit+@{amenities=@()}) $first
        $period=Invoke-CatalogueCheck GET "$unitPath/calendar" 200
        $grid=Invoke-CatalogueCheck GET $board 200
        if ($grid.periods.Count -ne 1 -or $grid.periods[0].status -ne $state -or
            (Compare-Object @('end','start','status') @($grid.periods[0].PSObject.Properties.Name))) { throw 'Board stay mismatch' }
        if ($period.status -ne $state -or (Compare-Object @('end','start','status') @($period.PSObject.Properties.Name))) { throw 'Unexpected calendar disclosure or status' }
        $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 409 $dates
        $null=Invoke-CatalogueCheck DELETE "$unitPath/blocks/$($hold.reservation_id)" 404
    }
    $null=Invoke-CatalogueCheck POST "/api/rooms/$id/release" 200 $reservation -Inventory
    if (Invoke-CatalogueCheck GET "$unitPath/calendar" 200) { throw 'Calendar was not cleared' }
    $other=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 @{
        property=@{name='Cedar Court';city='York';country='UK';address='7 Orchard Lane';property_type='hotel'}
        room=@{room_number='C1';room_type='Garden';floor=0;capacity=2;size=24;accommodation_type='room';bed_type='Double'}}
    $otherAccess="/api/rooms/catalogue/properties/$($other.hotel_id)/managers"
    $null=Invoke-CatalogueCheck PUT "$otherAccess/$leo" 204
    $extra=@{hotel_id=$other.hotel_id;room=@{room_number='C2';room_type='Loft';floor=1;capacity=2;size=27;accommodation_type='room';bed_type='King'}}
    $extra.room.amenities=@($terrace)
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 404 $extra $first
    $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $extra $second
    $viewA=Invoke-CatalogueCheck GET /api/rooms/catalogue 200 -Token $first
    $viewB=Invoke-CatalogueCheck GET /api/rooms/catalogue 200 -Token $second
    if ($viewA.hotels.Count -ne 1 -or $viewA.hotels[0].id -ne $room.hotel_id -or $viewA.rooms.Count -ne 1 -or $viewA.rooms[0].id -ne $id -or
        $viewB.hotels.Count -ne 1 -or $viewB.hotels[0].id -ne $other.hotel_id -or $viewB.rooms.Count -ne 2 -or
        ($viewB.rooms | Where-Object hotel_id -ne $other.hotel_id)) { throw 'Unassigned inventory in manager view' }
    $c2Draft=$viewB.rooms | Where-Object room_number -eq 'C2'
    if ($c2Draft.amenities[0].name -ne 'Terrace') {throw 'Manager cannot read draft amenities'}
    $clear=@{room_number='C2';room_type='Loft';floor=1;capacity=2;size=27;bed_type='King';updated_at=$c2Draft.updated_at;description='';photos=@();amenities=@()}
    $null=Invoke-CatalogueCheck PUT "/api/rooms/catalogue/units/$($c2Draft.id)" 204 $clear $second
    $afterClear=Invoke-CatalogueCheck GET /api/rooms/catalogue 200 -Token $second
    if (($afterClear.rooms | Where-Object room_number -eq 'C2').amenities) { throw 'Amenities not removed' }
    $rate.roomId=$other.id
    $null=Invoke-CatalogueCheck POST /api/pricing/room-price 404 $rate $first
    $newRate=Invoke-CatalogueCheck POST /api/pricing/room-price 201 $rate $second
    $ratePath="/api/pricing/room-price/$($newRate.id)"
    $update=@{basePrice=149.50;validFrom=$rate.validFrom;isActive=$true;roomId=$id}
    $null=Invoke-CatalogueCheck PUT $ratePath 404 $update $first
    $null=Invoke-CatalogueCheck PUT $ratePath 200 $update $second
    $update.isActive=$false
    $null=Invoke-CatalogueCheck PUT $ratePath 403 $update $second
    $null=Invoke-CatalogueCheck DELETE $ratePath 403 -Token $second
    $null=Invoke-CatalogueCheck GET /api/pricingrules/active 403 -Token $second
    $null=Invoke-CatalogueCheck POST "/api/rooms/$($other.id)/publish" 404 -Token $first
    $null=Invoke-CatalogueCheck POST "/api/rooms/$($other.id)/publish" 204 -Token $second
    $null=Invoke-CatalogueCheck GET "$unitPath/calendar" 404 -Token $second
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 404 $dates $second
    $null=Invoke-CatalogueCheck POST "$unitPath/blocks" 204 $dates $first
    $closed=Invoke-CatalogueCheck GET "$unitPath/calendar" 200 -Token $first
    $null=Invoke-CatalogueCheck DELETE "$unitPath/blocks/$($closed.block_id)" 404 -Token $second
    $null=Invoke-CatalogueCheck DELETE "$unitPath/blocks/$($closed.block_id)" 204 -Token $first
    $null=Invoke-CatalogueCheck DELETE "$access/$ava" 204
    $empty=Invoke-CatalogueCheck GET /api/rooms/catalogue 200 -Token $first
    if ($empty.hotels.Count -or $empty.rooms.Count) { throw 'Access retained after revocation' }
    $null=Invoke-CatalogueCheck GET "$unitPath/calendar" 404 -Token $first
    $null=Invoke-CatalogueCheck GET $board 404 -Token $first
    $null=Invoke-CatalogueCheck PUT $calendarPath 404 $override $first
    $null=Invoke-CatalogueCheck PUT "$access/$ava" 204
    $old=New-CatalogueSession manager maya
    $people=Invoke-CatalogueCheck GET $roles 200
    $maya=($people | Where-Object email -eq 'maya@example.invalid').id
    if (!$maya -or $people.id -contains $adminId) { throw 'Invalid role directory' }
    $null=Invoke-CatalogueCheck PUT "$roles/$maya" 204 $demote
    $null=Invoke-CatalogueCheck GET /api/rooms/catalogue 403 -Token $old
    $null=Invoke-CatalogueCheck PUT "$roles/$maya" 409 @{role='manager';version=''}
    $version=((Invoke-CatalogueCheck GET $roles 200) | Where-Object id -eq $maya).version
    if (!$version) { throw 'Missing role version' }
    $null=Invoke-CatalogueCheck PUT "$roles/$maya" 204 @{role='manager';version=$version}
    $null=Invoke-CatalogueCheck GET /api/rooms/catalogue 403 -Token $old
    $null=Invoke-CatalogueCheck PUT $calendarPath 403 $override $old

    $batchPath='/api/pricing/room-price/batch'
    $c2=($viewB.rooms | Where-Object room_number -eq 'C2').id
    $extra.room.room_number='C3'
    $c3=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $extra $second
    $batch=@{roomIds=@($c2,$c3.id);basePrice=111.25}
    $null=Invoke-CatalogueCheck POST $batchPath 403 $batch $guest
    $null=Invoke-CatalogueCheck POST $batchPath 404 @{roomIds=@($id,$c2);basePrice=110} $second
    $null=Invoke-CatalogueCheck POST $batchPath 400 @{roomIds=@($c2,$c2);basePrice=110}
    $null=Invoke-CatalogueCheck POST $batchPath 400 @{roomIds=@($c2);basePrice=110.001}
    $null=Invoke-CatalogueCheck POST $batchPath 409 @{roomIds=@($c2,$other.id);basePrice=110} $second
    $null=Invoke-CatalogueCheck POST $batchPath 204 $batch $second
    $null=Invoke-CatalogueCheck POST $batchPath 409 $batch
    foreach ($unit in $batch.roomIds) {
        $saved=Invoke-CatalogueCheck GET "/api/pricing/room/$unit" 200
        if ($saved.roomType -ne 'Loft' -or $saved.basePrice -ne 111.25 -or $saved.currency -ne 'EUR') { throw 'Batch rate mismatch' }
    }
    if ($Preview) {
        foreach ($number in 'C4','C5') {
            $extra.room.room_number=$number
            $null=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $extra $second
        }
    }
    $extra.room.room_number='R1'
    $r1=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $extra $second
    $extra.room.room_number='R2'
    $r2=Invoke-CatalogueCheck POST /api/rooms/catalogue 201 $extra $second
    $rates=@{rates=@(@{roomId=$r2.id;basePrice=97.36},@{roomId=$r1.id;basePrice=69})}
    $null=Invoke-CatalogueCheck POST $batchPath 400 ($rates+$batch) $second
    $null=Invoke-CatalogueCheck POST $batchPath 400 @{rates=@($rates.rates[0],$rates.rates[0])} $second
    $null=Invoke-CatalogueCheck POST $batchPath 400 @{rates=@($rates.rates[0],@{roomId=$r1.id;basePrice=0.001})} $second
    $null=Invoke-CatalogueCheck POST $batchPath 404 @{rates=@($rates.rates[0],@{roomId=$id;basePrice=50})} $second
    $null=Invoke-CatalogueCheck POST $batchPath 409 @{rates=@($rates.rates[1],@{roomId=$c2;basePrice=50})} $second
    $null=Invoke-CatalogueCheck POST $batchPath 204 $rates $second
    $null=Invoke-CatalogueCheck POST $batchPath 409 $rates $second
    foreach ($item in $rates.rates) {
        $saved=Invoke-CatalogueCheck GET "/api/pricing/room/$($item.roomId)" 200
        if ($saved.basePrice -ne $item.basePrice) { throw 'Imported rate mismatch' }
        $null=Invoke-CatalogueCheck GET "/api/rooms/$($item.roomId)" 404
    }
    $otherGrid=Invoke-CatalogueCheck GET "/api/rooms/catalogue/properties/$($other.hotel_id)/occupancy?start=$($dates.start)&end=$($dates.end)" 200 -Token $second
    if (@($otherGrid).Count -ne 1 -or $otherGrid.room_id -ne $other.id) { throw 'Draft or unrelated room on occupancy board' }
    Write-Host 'PASS room-specific rates, atomic validation, conflict, ownership and drafts'
    $staff=@{email='local@example.invalid';password=[guid]::NewGuid().ToString('N')}
    ($staff+@{name='Local';role='manager'}) | ConvertTo-Json -Compress | docker exec -i $auth ./bookings-auth-service provision-staff | Out-Null
    $session=(Invoke-CatalogueCheck POST /api/auth/staff/login 200 $staff '').token
    $localId=((Invoke-CatalogueCheck GET /api/auth/managers 200) | Where-Object email -eq $staff.email).id
    $null=Invoke-CatalogueCheck GET /api/auth/managers 403 -Token $session
    $null=Invoke-CatalogueCheck PUT "$otherAccess/$localId" 204
    $scope=Invoke-CatalogueCheck GET /api/rooms/catalogue 200 -Token $session
    if ($scope.hotels.Count -ne 1 -or $scope.hotels[0].id -ne $other.hotel_id) { throw 'Staff scope mismatch' }
    $null=Invoke-CatalogueCheck DELETE "$otherAccess/$localId" 204
    if ((Invoke-CatalogueCheck GET /api/rooms/catalogue 200 -Token $session).hotels.Count) { throw 'Staff still assigned' }
    Write-Host 'PASS atomic batch rates and stale manager session after re-grant'
    Write-Host 'PASS manager isolation, room and price ownership, assignment and role revocation'
    if ($CheckBooking) {
        $owner=Invoke-CatalogueSql auth_test "SELECT user_id FROM users WHERE email='guest@example.invalid'"
        $bookingId=[guid]::NewGuid()
        Wait-Catalogue booking {
            (Invoke-WebRequest -NoProxy "$base/api/booking/$bookingId" -SkipHttpErrorCheck -TimeoutSec 3).StatusCode -eq 401
        }
        $current=Invoke-CatalogueCheck GET "/api/pricing/room/$id" 200
        $override.revision=$current.revision
        $override.amount=150.01
        $changed=Invoke-CatalogueCheck PUT $calendarPath 200 $override
        $item=@{roomId=$id;adults=2;children=0;nights=3;pricePerNight=@{amount=132.75;currency='EUR'}}
        $body=@{guestId=$owner;bookingId=$bookingId;checkIn=$dates.start;checkOut=$dates.end;items=@($item)}
        $null=Invoke-CatalogueCheck POST /api/booking 409 $body $guest
        $item.nightlyAmounts=@(132.75,150.00,132.75)
        $null=Invoke-CatalogueCheck POST /api/booking 409 $body $guest
        if (Invoke-CatalogueCheck GET "$unitPath/calendar" 200) { throw 'Invalid quote acquired a hold' }
        $item.nightlyAmounts=$quote.nightlyAmounts
        $null=Invoke-CatalogueCheck POST /api/booking 202 $body $guest
        $override.revision=$changed.revision
        $override.amount=$null
        $null=Invoke-CatalogueCheck PUT $calendarPath 200 $override
        $booked=Invoke-CatalogueCheck GET "/api/booking/$bookingId" 200 -Token $guest
        # Назначенный управляющий видит занятость, но не получает прав владельца брони.
        $null=Invoke-CatalogueCheck GET "/api/bookings?guestId=$owner" 403 -Token $first
        $null=Invoke-CatalogueCheck GET "/api/bookings/history?guestId=$owner" 403 -Token $first
        $null=Invoke-CatalogueCheck GET "/api/booking/$bookingId" 404 -Token $first
        $null=Invoke-CatalogueCheck POST "/api/booking/$bookingId/cancel" 404 @{reason='Unauthorized'} $first
        $null=Invoke-CatalogueCheck POST "/api/booking/$bookingId/confirm" 403 -Token $first
        $support=Invoke-CatalogueCheck GET "/api/booking/$bookingId" 200 -Token $admin
        if ($support.guestId -ne $owner -or $support.totalPrice -ne $booked.totalPrice) { throw 'Admin booking mismatch' }
        $currentGrid=Invoke-CatalogueCheck GET $board 200 -Token $first
        if ($currentGrid.periods[0].status -ne 'held') { throw 'Missing guest hold on manager board' }
        $desk="/api/bookings/properties/$($room.hotel_id)/stays"
        $list="${desk}?start=$($dates.start)&end=$($dates.end)"
        $null=Invoke-CatalogueCheck GET $list 403 -Token $guest
        $null=Invoke-CatalogueCheck GET $list 404 -Token $second
        $null=Invoke-CatalogueCheck GET "$list&page=0" 400 -Token $first
        $null=Invoke-CatalogueCheck POST "$desk/$bookingId/check-in" 409 -Token $first
        $null=Invoke-CatalogueCheck POST "$desk/$bookingId/check-in" 404 -Token $second
        $null=Invoke-CatalogueCheck POST "$desk/$bookingId/check-out" 403 -Token $guest
        $initial=Invoke-CatalogueCheck GET $list 200 -Token $first
        if ($initial.total -ne 1 -or $initial.stays[0].id -ne $bookingId -or
            ($initial|ConvertTo-Json -Depth 8) -match 'guestId|guestContact|email|checkedInBy|checkedOutBy') { throw 'Unexpected desk data' }
        Write-Host 'PASS scoped stays without guest information'
        if ($booked.totalPrice -ne '415.51 EUR') { throw 'Booking snapshot changed after repricing' }
        Wait-Catalogue 'payment of 415.51 EUR' {
            (Invoke-CatalogueSql payment "SELECT amount FROM payment_intents WHERE booking_id='$bookingId' AND status='created'") -eq '41551'
        }
        $intent=Invoke-CatalogueCheck POST /payment/intent 200 @{bookingId=$bookingId} $guest
        if ($intent.status -ne 'created' -or $intent.amount -ne 41551 -or $intent.currency -ne 'EUR') { throw 'Unexpected guest payment amount or status' }
        if ($Preview) { Write-Host "Test payment $base/guest then $base/payment/$bookingId" }
        else {
            $null=Invoke-CatalogueCheck POST "/payment/simulate/${bookingId}?scenario=success" 200 -Token $guest
            Wait-Catalogue confirmation {
                $confirmed=Invoke-CatalogueCheck GET "/api/booking/$bookingId" 200 -Token $guest
                $confirmed.status -eq 'Confirmed' -and $confirmed.totalPrice -eq '415.51 EUR'
            }
            Wait-Catalogue 'confirmed occupancy' {
                $afterPayment=Invoke-CatalogueCheck GET $board 200 -Token $first
                $afterPayment.periods[0].status -eq 'booked'
            }
        }
        if (!$Preview) {
            $paid=Invoke-CatalogueCheck GET $list 200 -Token $admin
            if ($paid.payments[0].net -ne 415.51 -or $paid.payments[0].refunded -ne 0) { throw 'Incorrect receipt totals' }
            $null=Invoke-CatalogueCheck POST "$desk/$bookingId/check-in" 409 -Token $first
        }
        # Отдельный заезд сегодня, чтобы не менять дату брони, уже проверенной на шахматке.
        $today=[datetime]::UtcNow.Date
        $arrivalId=[guid]::NewGuid()
        $arrival=@{guestId=$owner;bookingId=$arrivalId;checkIn=$today.ToString('yyyy-MM-dd');checkOut=$today.AddDays(1).ToString('yyyy-MM-dd');
            items=@(@{roomId=$id;adults=1;children=0;nights=1;pricePerNight=@{amount=132.75;currency='EUR'}})}
        $null=Invoke-CatalogueCheck POST /api/booking 202 $arrival $guest
        Wait-Catalogue 'arrival payment' {
            (Invoke-CatalogueSql payment "SELECT amount FROM payment_intents WHERE booking_id='$arrivalId' AND status='created'") -eq '13275'
        }
        $null=Invoke-CatalogueCheck POST "/payment/simulate/${arrivalId}?scenario=success" 200 -Token $guest
        Wait-Catalogue 'arrival confirmation' {
            (Invoke-CatalogueCheck GET "/api/booking/$arrivalId" 200 -Token $guest).status -eq 'Confirmed'
        }
        # Проживание с выездом сегодня существует только в одноразовой БД.
        $departureId=[guid]::NewGuid()
        Invoke-CatalogueSql postgres @"
INSERT INTO bookings(id,guest_id,check_in_date,check_out_date,status,created_at_utc,confirmed_at_utc,hold_minutes,checked_in_at_utc,checked_in_by)
SELECT '$departureId',guest_id,check_in_date-1,check_in_date,status,created_at_utc-interval '1 day',confirmed_at_utc-interval '1 day',hold_minutes,now()-interval '1 day','$ava'
FROM bookings WHERE id='$arrivalId';
INSERT INTO booking_line_items(id,booking_id,room_id,adults,children,nights,ppn_amount,ppn_currency)
SELECT gen_random_uuid(),'$departureId',room_id,adults,children,nights,ppn_amount,ppn_currency FROM booking_line_items WHERE booking_id='$arrivalId';
"@
        $todayList="${desk}?start=$($arrival.checkIn)&end=$($arrival.checkOut)"
        $arrivals=Invoke-CatalogueCheck GET $todayList 200 -Token $first
        if ($arrivals.total -ne 2 -or !$arrivals.stays[0].canCheckOut -or !$arrivals.stays[1].canCheckIn -or $arrivals.payments[0].net -ne 132.75) { throw 'Arrival missing' }
        $null=Invoke-CatalogueCheck DELETE "$access/$ava" 204
        $null=Invoke-CatalogueCheck GET $todayList 404 -Token $first
        $null=Invoke-CatalogueCheck POST "$desk/$arrivalId/check-in" 404 -Token $first
        $null=Invoke-CatalogueCheck PUT "$access/$ava" 204
        if (!$Preview) {
            $null=Invoke-CatalogueCheck POST "$desk/$departureId/check-out" 204 -Token $first
            $null=Invoke-CatalogueCheck POST "$desk/$departureId/check-out" 409 -Token $first
            $null=Invoke-CatalogueCheck POST "$desk/$arrivalId/check-in" 204 -Token $first
            $null=Invoke-CatalogueCheck POST "$desk/$arrivalId/check-in" 409 -Token $admin
            $null=Invoke-CatalogueCheck POST "$desk/$arrivalId/check-out" 409 -Token $first
            $null=Invoke-CatalogueCheck POST "/api/booking/$arrivalId/cancel" 409 @{reason='After arrival'} $guest
            $null=Invoke-CatalogueCheck POST "/api/booking/$bookingId/cancel" 204 @{reason='Refund test'} $guest
            Wait-Catalogue 'refund totals' {
                $refund=(Invoke-CatalogueCheck GET $list 200 -Token $first).payments[0]
                $refund.gross -eq 415.51 -and $refund.net -eq 0 -and $refund.refunded -eq 415.51
            }
        }
        Write-Host 'PASS frozen booking and payment total after rate reset'
    }
    if ($Preview) {
        $marker=New-TemporaryFile
        Write-Host "Managers $base/ava and $base/leo"
        Write-Host "Test catalogue $base/start . Stop by removing $marker"
        $deadline=[datetime]::UtcNow.AddMinutes(15)
        while ((Test-Path -LiteralPath $marker.FullName) -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Seconds 1 }
    }
} finally {
    if ($marker -and (Test-Path -LiteralPath $marker.FullName)) { Remove-Item -LiteralPath $marker.FullName }
    foreach ($container in $containers) { docker rm -fv $container | Out-Null }
    docker network rm $networkId | Out-Null
}

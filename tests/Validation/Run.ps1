# Requires PowerShell 7, .NET SDK 10+ and Docker running Linux AMD64.
# Provide a directory with four authorized snapshots. No upstream database requests.
param(
    [Parameter(Mandatory)][string]$Files,
    [ValidateRange(1, 3600)][int]$CaseSeconds = 6,
    [ValidateRange(1, 86400)][int]$SoakSeconds = 300,
    [ValidateRange(1, 64)][int]$Workers = 8
)
$ErrorActionPreference = 'Stop'
# The readiness and fault tests intentionally exercise nonzero process exits.
$PSNativeCommandUseErrorActionPreference = $false
$Files = (Resolve-Path -LiteralPath $Files).Path
foreach ($file in 'city.mmdb.gz','asn.mmdb.gz','4.xdb','6.xdb') {
    if (!(Test-Path -LiteralPath (Join-Path $Files $file) -PathType Leaf)) { throw "Missing $file" }
}
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$name = "ipinfo-lab-$([guid]::NewGuid().ToString('N').Substring(0,12))"
$mirror = "$name-mirror"
$runtime = 'mcr.microsoft.com/dotnet/aspnet:10.0'
$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) $name)).FullName
Write-Host "Results in $work"

function Assert-Exit([int]$Code, [string]$Step) {
    if ($Code -ne 0) { throw "$Step failed with exit $Code" }
}

dotnet publish "$PSScriptRoot/Probe.cs" -c Release -o "$work/probe"
Assert-Exit $LASTEXITCODE 'Publish driver'
docker build --platform linux/amd64 -f "$root/src/Dockerfile" -t $name "$root/src"
Assert-Exit $LASTEXITCODE 'Build API'
$driver = @('--user','1654','--mount',"type=bind,src=$work/probe,dst=/probe,readonly")
$client = @('--network',"container:$mirror") + $driver + @($runtime,'dotnet','/probe/Probe.dll')
$volume = docker volume create
Assert-Exit $LASTEXITCODE 'Create disposable volume'

function Start-Api([string]$Phase) {
    $automatic = ($Phase -eq 'cold').ToString().ToLowerInvariant()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    docker run -d --name $name --network "container:$mirror" --cpus 2 --memory 2g --memory-swap 2g `
        --mount "type=volume,src=$volume,dst=/data" --mount "type=bind,src=$work/probe,dst=/probe,readonly" `
        -e DOTNET_STARTUP_HOOKS=/probe/Probe.dll -e RateLimiting__Enabled=false -e QueryLogging__Enabled=false `
        -e DatabaseUpdate__Automatic=$automatic `
        -e IpDatabases__Providers__DbIpCityLite__DownloadUrl=http://127.0.0.1:9191/city.mmdb.gz `
        -e IpDatabases__Providers__DbIpAsnLite__DownloadUrl=http://127.0.0.1:9191/asn.mmdb.gz `
        -e IpDatabases__Providers__Ip2Region__IPv4DownloadUrl=http://127.0.0.1:9191/4.xdb `
        -e IpDatabases__Providers__Ip2Region__IPv6DownloadUrl=http://127.0.0.1:9191/6.xdb $name
    Assert-Exit $LASTEXITCODE 'Start API'
    do {
        if ($timer.Elapsed.TotalSeconds -gt 90) { throw 'Readiness timed out' }
        docker exec $name dotnet IPInfo.dll healthcheck
    } while ($LASTEXITCODE -ne 0)
    $ready = $timer.Elapsed.TotalSeconds
    do {
        if ($timer.Elapsed.TotalSeconds -gt 120) { throw 'Not all databases loaded' }
        $state = docker exec $name dotnet IPInfo.dll status | ConvertFrom-Json
        Assert-Exit $LASTEXITCODE 'Status'
    } while ($state.databases.Count -ne 4 -or $state.databases.available -contains $false)
    "$Phase ready=$ready all=$($timer.Elapsed.TotalSeconds)" | Tee-Object -FilePath "$work/startup.txt" -Append
    $state | ConvertTo-Json -Depth 5 > "$work/$Phase.json"
}

function Stop-Api([string]$Phase) {
    docker stop -t 5 $name | Out-Null
    docker logs $name > "$work/$Phase.log"
    docker rm $name | Out-Null
}

try {
    docker run -d --name $mirror --network none @driver --mount "type=bind,src=$Files,dst=/files,readonly" `
        $runtime dotnet /probe/Probe.dll mirror /files
    Assert-Exit $LASTEXITCODE 'Start mirror'
    for ($i = 0; $i -lt 120; $i++) {
        if ((docker logs $mirror) -contains 'Mirror ready') { break }
        Start-Sleep -Milliseconds 500
    }
    if ($i -eq 120) { throw 'Mirror failed to load snapshots' }
    Start-Api cold
    docker run --rm @client check | Tee-Object "$work/check.txt"
    Assert-Exit $LASTEXITCODE 'Real data validation'
    Stop-Api cold
    Start-Api steady
    docker run --rm @client matrix $CaseSeconds $Workers | Tee-Object "$work/matrix.txt"
    Assert-Exit $LASTEXITCODE 'Matrix'
    docker run --rm @client mixed $SoakSeconds $Workers | Tee-Object "$work/soak.txt"
    Assert-Exit $LASTEXITCODE 'Soak'
    docker exec $name grep -A 6 '\.mmdb$' /proc/1/smaps > "$work/maps.txt"
    Assert-Exit $LASTEXITCODE 'Read mapped memory'
    Stop-Api steady
    Start-Api activation
    & "$PSScriptRoot/Activation.ps1" -Name $name -Mirror $mirror -Work $work -Workers $Workers
    Stop-Api activation
    docker logs $mirror > "$work/mirror.log"
}
finally {
    foreach ($container in "$name-load","$name-watch",$name,$mirror) {
        if ((docker ps -a --format '{{.Names}}') -contains $container) {
            docker rm -f $container | Out-Null
        }
    }
    docker volume rm $volume | Out-Null
    docker image rm $name | Out-Null
}

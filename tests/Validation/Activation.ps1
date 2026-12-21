# Called by Run.ps1 against its own isolated mirror and disposable data volume.
param(
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$Mirror,
    [Parameter(Mandatory)][string]$Work,
    [Parameter(Mandatory)][int]$Workers
)
$ErrorActionPreference = 'Stop'
# The readiness and fault tests intentionally exercise nonzero process exits.
$PSNativeCommandUseErrorActionPreference = $false
$client = @('--network',"container:$Mirror",'--user','1654','--mount',
    "type=bind,src=$Work/probe,dst=/probe,readonly",'mcr.microsoft.com/dotnet/aspnet:10.0','dotnet','/probe/Probe.dll')

function Invoke-Refresh([string]$Expected) {
    $result = docker exec $Name dotnet IPInfo.dll update --provider ip2region --force 2>> "$Work/update-errors.txt"
    $code = $LASTEXITCODE
    $response = $result | ConvertFrom-Json
    $result | Add-Content "$Work/updates.jsonl"
    if ($code -ne [int]($Expected -eq 'Failed') -or $response.databases.Count -ne 2 -or
        ($response.databases | Where-Object { !$_.available -or $_.result -ne $Expected })) {
        throw "Unexpected refresh result for $Expected"
    }
    return ($response.databases.sha256 -join ',')
}

docker run -d --name "$Name-load" @client mixed 30 $Workers
if ($LASTEXITCODE) { throw 'Load generator failed' }
Start-Sleep -Seconds 11
docker run -d --name "$Name-watch" @client watch 30
if ($LASTEXITCODE) { throw 'Response checker failed' }
for ($i = 0; $i -lt 20; $i++) {
    if (docker logs "$Name-watch" | Select-String '^Watching ') { break }
    Start-Sleep -Milliseconds 250
}
if ($i -eq 20) { throw 'Checker did not establish a baseline' }

$original = Invoke-Refresh Unchanged
foreach ($round in 1..3) {
    docker exec $Mirror touch /tmp/alternate
    $alternate = Invoke-Refresh Downloaded
    if ($alternate -eq $original) { throw 'Expected different checksums' }
    docker exec $Mirror touch /tmp/truncated
    if ((Invoke-Refresh Failed) -ne $alternate) { throw 'Rejected content changed the active version' }
    docker exec $Mirror unlink /tmp/truncated
    docker exec $Mirror unlink /tmp/alternate
    if ((Invoke-Refresh Downloaded) -ne $original) { throw 'Original content was not restored' }
}
foreach ($task in 'load','watch') {
    if ((docker inspect "$Name-$task" --format '{{.State.Running}}') -ne 'true') {
        throw "Update attempts did not fit inside the $task interval"
    }
}
foreach ($task in 'load','watch') {
    $code = docker wait "$Name-$task"
    docker logs "$Name-$task" | Tee-Object "$Work/$task.txt"
    if ($code -ne '0') { throw "$task failed" }
}

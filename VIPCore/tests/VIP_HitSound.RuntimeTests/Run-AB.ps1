param(
    [Parameter(Mandatory = $true)][string]$BaselineSource,
    [int]$Iterations = 50000,
    [ValidateRange(0, 60000)][int]$WarmupMilliseconds = 1000,
    [ValidateRange(2, 20)][int]$Pairs = 4,
    [string]$OutputDirectory = "$PSScriptRoot/artifacts"
)
$ErrorActionPreference = 'Stop'
$project = "$PSScriptRoot/VIP_HitSound.RuntimeTests.csproj"
$candidate = (Resolve-Path "$PSScriptRoot/../../modules/VIP_HitSound/VIP_HitSound.cs").Path
$baseline = (Resolve-Path $BaselineSource).Path
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$output = (Resolve-Path $OutputDirectory).Path
[pscustomobject]@{
    StartedAtUtc = [datetime]::UtcNow.ToString('O')
    SDK = (& dotnet --version)
    BaselineSource = $baseline; CandidateSource = $candidate
    BaselineSha256 = (Get-FileHash -Algorithm SHA256 $baseline).Hash
    CandidateSha256 = (Get-FileHash -Algorithm SHA256 $candidate).Hash
    Iterations = $Iterations; Pairs = $Pairs; WarmupMilliseconds = $WarmupMilliseconds
    TieredCompilation = $env:DOTNET_TieredCompilation; TieredPGO = $env:DOTNET_TieredPGO
} | ConvertTo-Json | Out-File -Encoding utf8 "$output/manifest.json"
$comparison = for ($pair = 1; $pair -le $Pairs; $pair++) {
    $entries = if ($pair % 2 -eq 1) { @(@('baseline', $baseline), @('candidate', $candidate)) } else { @(@('candidate', $candidate), @('baseline', $baseline)) }
    foreach ($entry in $entries) {
        $label = $entry[0]; $source = $entry[1]
        Write-Host "Pair $pair/$Pairs : $label"
        $sourceHash = (Get-FileHash -Algorithm SHA256 $source).Hash
        dotnet run --project $project -c Release "-p:HitSoundSource=$source" -- --benchmark --iterations $Iterations --warmup-ms $WarmupMilliseconds --label "$label-$pair" --output "$output/$label-$pair.json" 2>&1 |
            Out-File -Encoding utf8 "$output/$label-$pair-benchmark.log"
        if ($LASTEXITCODE -ne 0) { throw "$label benchmark failed ($LASTEXITCODE); see $output/$label-$pair-benchmark.log" }
        if ((Get-FileHash -Algorithm SHA256 $source).Hash -ne $sourceHash) { throw "$label source changed during measurement; discard this run" }
    }
    $a = Get-Content -Raw "$output/baseline-$pair.json" | ConvertFrom-Json
    $b = Get-Content -Raw "$output/candidate-$pair.json" | ConvertFrom-Json
    foreach ($row in $a.Results) {
        $next = $b.Results | Where-Object { $_.Api -eq $row.Api -and $_.Scenario -eq $row.Scenario }
        [pscustomobject]@{
            Pair = $pair; Api = $row.Api; Scenario = $row.Scenario
            BaselineNs = [math]::Round($row.NsPerOp, 1); CandidateNs = [math]::Round($next.NsPerOp, 1)
            BaselineBytes = $row.BytesPerOp; CandidateBytes = $next.BytesPerOp
            BaselineP50Ns = $row.P50Ns; CandidateP50Ns = $next.P50Ns
            BaselineP95Ns = $row.P95Ns; CandidateP95Ns = $next.P95Ns
            BaselineP99Ns = $row.P99Ns; CandidateP99Ns = $next.P99Ns
            BaselineJson = $row.Deserializations; CandidateJson = $next.Deserializations
            BaselineScans = $row.PlayerScans; CandidateScans = $next.PlayerScans
            BaselineSlotLookups = $row.SlotLookups; CandidateSlotLookups = $next.SlotLookups
        }
    }
}
$comparison | Export-Csv -NoTypeInformation -Encoding utf8 "$output/comparison.csv"
$comparison | Format-Table Pair, Api, Scenario, BaselineNs, CandidateNs, BaselineBytes, CandidateBytes -AutoSize
Write-Output "Full p50/p95/p99/counters: $output/comparison.csv; raw metadata/counters: per-run JSON"

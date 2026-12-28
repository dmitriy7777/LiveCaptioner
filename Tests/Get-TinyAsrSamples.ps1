[CmdletBinding()]
param([ValidateRange(1, 10)][int]$Count = 3)
$ErrorActionPreference = 'Stop'
$destination = Join-Path $PSScriptRoot 'Artifacts/fleurs'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$samples = @()
foreach ($language in @('en', 'ru', 'uk')) {
    $config = @{en = 'en_us'; ru = 'ru_ru'; uk = 'uk_ua'}[$language]
    $url = "https://datasets-server.huggingface.co/rows?dataset=google%2Ffleurs&config=$config&split=validation&offset=0&length=$Count"
    $rows = Invoke-RestMethod $url
    foreach ($entry in $rows.rows) {
        $row = $entry.row
        $name = "$language-$($row.id).wav"
        Invoke-WebRequest -Uri $row.audio[0].src -OutFile (Join-Path $destination $name)
        $samples += [ordered]@{
            language = $language; file = $name; reference = $row.raw_transcription
            source = 'google/fleurs'; config = $config; split = 'validation'; id = $row.id
        }
        Write-Output "$language / $($row.id): downloaded"
    }
}
$samples | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $destination 'samples.json') -Encoding utf8
Write-Output "Saved $($samples.Count) reference speech clips to $destination"

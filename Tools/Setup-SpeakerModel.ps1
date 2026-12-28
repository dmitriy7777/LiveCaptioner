[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$folder = Join-Path $projectRoot 'Models/Speakers'
$name = '3dspeaker_speech_campplus_sv_en_voxceleb_16k.onnx'
$hash = '98DAF9BCF1C8ABF3DB374FEC4C27A5EDA7C58705BB3F180D057B085A72A88BB5'
$destination = Join-Path $folder $name
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$license = Join-Path $folder '3D-Speaker-LICENSE.txt'
$licenseHash = 'C71D239DF91726FC519C6EB72D318EC65820627232B2F796219E87DCF35D0AB4'
if (-not (Test-Path -LiteralPath $license) -or (Get-FileHash -LiteralPath $license -Algorithm SHA256).Hash -ne $licenseHash) {
    Invoke-WebRequest 'https://raw.githubusercontent.com/modelscope/3D-Speaker/065629c313eaf1a01c65c640c46d77e61e9607b4/LICENSE' -OutFile "$license.partial"
    if ((Get-FileHash -LiteralPath "$license.partial" -Algorithm SHA256).Hash -ne $licenseHash) { throw 'Speaker license checksum mismatch.' }
    Move-Item -LiteralPath "$license.partial" -Destination $license -Force
}
if ((Test-Path -LiteralPath $destination) -and (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -eq $hash) {
    Write-Output 'Speaker model is already installed and verified.'
    return
}
$temporary = "$destination.partial"
Invoke-WebRequest "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/$name" -OutFile $temporary
if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $hash) {
    throw 'Speaker model checksum mismatch; the existing model was not replaced.'
}
Move-Item -LiteralPath $temporary -Destination $destination -Force
Write-Output "Speaker model installed: $destination"

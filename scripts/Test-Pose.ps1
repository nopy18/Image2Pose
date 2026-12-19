[CmdletBinding()]
param([string]$TestDirectory = (Join-Path ([IO.Path]::GetTempPath()) 'Image2Pose-smoke'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
New-Item -ItemType Directory -Force -Path $TestDirectory | Out-Null

function Get-VerifiedFixture($Url, $Name, $Sha256) {
    $path = Join-Path $TestDirectory $Name
    if (!(Test-Path $path) -or (Get-FileHash $path -Algorithm SHA256).Hash -ne $Sha256) {
        Invoke-WebRequest -Uri $Url -OutFile $path
    }
    if ((Get-FileHash $path -Algorithm SHA256).Hash -ne $Sha256) { throw "Unexpected SHA-256 for $Name" }
    return $path
}

$full = Get-VerifiedFixture 'https://storage.googleapis.com/mediapipe-assets/pose.jpg' 'full-body.jpg' 'c8a830ed683c0276d713dd5aeda28f415f10cd6291972084a40d0d8b934ed62b'
$hand = Get-VerifiedFixture 'https://raw.githubusercontent.com/IDEA-Research/DWPose/3dca5db79d9f9ffdd378753ddf6ec66535aace88/ControlNet-v1-1-nightly/test_imgs/demo.jpg' 'open-hand.jpg' 'e2828652900a08e268b7dea0063beba6660d73c15efb7fbd85ce80dde7975045'
$brio = Get-VerifiedFixture 'https://raw.githubusercontent.com/Etheirys/Brio/15e15fda5cd67a267aa33a9b3d4d2c53d80ea1a9/Brio/Resources/Embedded/Data/BrioTPose.pose' 'brio-template.pose' '3222b8ba7b6bf9d81bf52b2d33fd61b8e2d9a6e9f74872c9eaab3bac6a55d7d2'
$project = Join-Path $root 'tests/PoseSmoke/PoseSmoke.csproj'
dotnet run --project $project -c Release -- $full $TestDirectory $brio --known-reference
if ($LASTEXITCODE -ne 0) { throw 'Full-body and Brio retarget smoke test failed.' }
dotnet run --project $project -c Release --no-build -- $hand $TestDirectory $brio --hand-only
if ($LASTEXITCODE -ne 0) { throw 'Hand smoke test failed.' }
Write-Host 'Image2Pose smoke checks passed.' -ForegroundColor Green

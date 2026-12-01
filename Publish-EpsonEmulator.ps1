param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$RuntimeVersion = "3.1.8",
    [string]$ArtifactsRoot = ".\artifacts\release"
)

$ErrorActionPreference = "Stop"

$project = ".\src\EpsonEmulator.App\EpsonEmulator.App.csproj"
$tests = ".\tests\EpsonEmulator.Tests\EpsonEmulator.Tests.csproj"
$publishDir = Join-Path $ArtifactsRoot "EpsonEmulator-$Runtime"
$zipPath = Join-Path $ArtifactsRoot "EpsonEmulator-$Runtime.zip"
$dotnetRoot = Split-Path (Get-Command dotnet).Source
$coreRuntime = Join-Path $dotnetRoot "shared\Microsoft.NETCore.App\$RuntimeVersion"
$desktopRuntime = Join-Path $dotnetRoot "shared\Microsoft.WindowsDesktop.App\$RuntimeVersion"
$hostFxr = Join-Path $dotnetRoot "host\fxr\$RuntimeVersion\hostfxr.dll"

function Invoke-Step {
    param(
        [Parameter(Mandatory = $true)]
        [scriptblock]$Command
    )

    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE."
    }
}

New-Item -ItemType Directory -Force -Path $ArtifactsRoot | Out-Null
foreach ($requiredPath in @($coreRuntime, $desktopRuntime, $hostFxr)) {
    if (-not (Test-Path -LiteralPath $requiredPath)) {
        throw "Required .NET Windows Desktop runtime $RuntimeVersion was not found at $requiredPath."
    }
}

if (Test-Path $publishDir) {
    Remove-Item -Recurse -Force $publishDir
}
if (Test-Path $zipPath) {
    Remove-Item -Force $zipPath
}

Invoke-Step { dotnet restore $project }
Invoke-Step { dotnet build $project --configuration $Configuration --no-restore }
Invoke-Step { dotnet run --project $tests --configuration $Configuration --no-restore }

Invoke-Step { dotnet publish $project `
    --configuration $Configuration `
    --no-restore `
    -o $publishDir }

# A root-level hostfxr makes the apphost use these private framework folders.
Copy-Item -LiteralPath $hostFxr -Destination $publishDir
New-Item -ItemType Directory -Force -Path (Join-Path $publishDir "shared\Microsoft.NETCore.App") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishDir "shared\Microsoft.WindowsDesktop.App") | Out-Null
Copy-Item -LiteralPath $coreRuntime -Destination (Join-Path $publishDir "shared\Microsoft.NETCore.App") -Recurse
Copy-Item -LiteralPath $desktopRuntime -Destination (Join-Path $publishDir "shared\Microsoft.WindowsDesktop.App") -Recurse
Copy-Item -LiteralPath (Join-Path $dotnetRoot "LICENSE.txt") -Destination $publishDir
Copy-Item -LiteralPath (Join-Path $dotnetRoot "ThirdPartyNotices.txt") -Destination $publishDir
Copy-Item -LiteralPath ".\RELEASE-README.md" -Destination (Join-Path $publishDir "README.md")

Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -Force

Write-Host "Published Epson Emulator release:"
Write-Host "  Folder: $((Resolve-Path $publishDir).Path)"
Write-Host "  Zip:    $((Resolve-Path $zipPath).Path)"
Write-Host "Launch:"
Write-Host "  EpsonEmulator.exe"

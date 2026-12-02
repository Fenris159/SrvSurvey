[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PackageDirectory,

    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?(-rc\.[1-9]\d*(\.(0|[1-9]\d*))?)?$')]
    [string] $Version,

    [Parameter(Mandatory)]
    [string] $OutputPath,

    [switch] $RequireDistributionPackages
)

$ErrorActionPreference = 'Stop'
$packageRoot = (Resolve-Path -LiteralPath $PackageDirectory).Path
$contract = & (Join-Path $PSScriptRoot 'Resolve-CrossPlatformReleaseContract.ps1') -Version $Version |
    ConvertFrom-Json
$definitions = [Collections.Generic.List[object]]@(
    [ordered]@{
        runtimeIdentifier = 'win-x64'
        archive = "SrvSurvey-XP-$Version-win-x64.zip"
        archiveType = 'zip'
    },
    [ordered]@{
        runtimeIdentifier = 'linux-x64'
        archive = "SrvSurvey-XP-$Version-linux-x64.tar.gz"
        archiveType = 'tar.gz'
    }
)
if ($contract.indexSchemaVersion -eq 2) {
    $definitions.Add(
        [ordered]@{
            runtimeIdentifier = 'linux-x64-appimage'
            archive = "SrvSurvey-XP-$Version-x86_64.AppImage"
            archiveType = 'appimage'
        })
}

$packages = @(
    foreach ($definition in $definitions) {
        $path = Join-Path $packageRoot $definition.archive
        $file = Get-Item -LiteralPath $path -ErrorAction Stop
        if (-not $file.PSIsContainer -and $file.Length -gt 0) {
            [ordered]@{
                runtimeIdentifier = $definition.runtimeIdentifier
                archive = $definition.archive
                archiveType = $definition.archiveType
                size = $file.Length
                sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).
                    Hash.ToLowerInvariant()
            }
        } else {
            throw "Release package '$path' is empty or is not a file."
        }
    }
)

$distributionPackages = [Collections.Generic.List[object]]::new()
if ($contract.indexSchemaVersion -eq 2) {
    $debArchive = "SrvSurvey-XP-$Version-amd64.deb"
    $debPath = Join-Path $packageRoot $debArchive
    if (Test-Path -LiteralPath $debPath -PathType Leaf) {
        $debFile = Get-Item -LiteralPath $debPath -ErrorAction Stop
        if ($debFile.Length -le 0) {
            throw "Release package '$debPath' is empty."
        }
        $distributionPackages.Add(
            [ordered]@{
                runtimeIdentifier = 'linux-x64-deb'
                archive = $debArchive
                archiveType = 'deb'
                size = $debFile.Length
                sha256 = (Get-FileHash -LiteralPath $debFile.FullName -Algorithm SHA256).
                    Hash.ToLowerInvariant()
            })
    } elseif ($RequireDistributionPackages) {
        throw "Required distribution package '$debPath' was not found."
    }
}

$index = [ordered]@{
    schemaVersion = $contract.indexSchemaVersion
    product = 'SrvSurvey.XP'
    version = $Version
    packages = $packages
}
if ($distributionPackages.Count -gt 0) {
    $index['distributionPackages'] = $distributionPackages.ToArray()
}

$outputFile = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = [IO.Path]::GetDirectoryName($outputFile)
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$json = $index | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText(
    $outputFile,
    $json + [Environment]::NewLine,
    $utf8NoBom)

Write-Host "Created $outputFile with $($packages.Count) packages."

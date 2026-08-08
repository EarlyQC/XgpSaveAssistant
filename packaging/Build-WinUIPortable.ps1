[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DestinationPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot 'XgpSaveAssistant.App\XgpSaveAssistant.App.csproj'
$artifactsRoot = Join-Path $repoRoot 'artifacts'
$stagingRoot = Join-Path $artifactsRoot 'winui-portable-staging'
$appRoot = Join-Path $stagingRoot 'App'
$destination = [IO.Path]::GetFullPath($DestinationPath)
$localDotnet = Join-Path $repoRoot '.dotnet\dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }

if (Test-Path -LiteralPath $destination) {
    throw "Destination already exists: $destination"
}

$resolvedArtifacts = [IO.Path]::GetFullPath($artifactsRoot).TrimEnd('\') + '\'
$resolvedStaging = [IO.Path]::GetFullPath($stagingRoot)
if (-not $resolvedStaging.StartsWith($resolvedArtifacts, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Unsafe staging path: $resolvedStaging"
}

if (Test-Path -LiteralPath $stagingRoot) {
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force
}

try {
    New-Item -ItemType Directory -Path $appRoot -Force | Out-Null

    & $dotnet publish $projectPath `
        --configuration Release `
        --runtime win-x64 `
        --self-contained true `
        --output $appRoot `
        /p:DebugSymbols=false `
        /p:DebugType=None
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    $requiredFiles = @(
        'XgpSaveAssistant.exe',
        'XgpSaveAssistant.pri',
        'App.xbf',
        'MainWindow.xbf',
        'app.ico',
        'games.json'
    )
    foreach ($name in $requiredFiles) {
        $requiredPath = Join-Path $appRoot $name
        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            throw "Required publish file is missing: $requiredPath"
        }
    }

    Get-ChildItem -LiteralPath $appRoot -Filter '*.pdb' -File -Recurse |
        Remove-Item -Force

    Get-ChildItem -LiteralPath $appRoot -Filter 'games.json.bak' -File -Recurse |
        Remove-Item -Force

    $compilerCandidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    )
    $compiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $compiler) {
        throw 'The Windows .NET Framework C# compiler was not found.'
    }

    $launcherPath = Join-Path $stagingRoot 'XgpSaveAssistant.exe'
    & $compiler `
        /nologo `
        /target:winexe `
        /platform:anycpu `
        /optimize+ `
        "/win32icon:$repoRoot\XgpSaveAssistant.App\app.ico" `
        "/win32manifest:$repoRoot\XgpSaveAssistant.App\app.manifest" `
        "/out:$launcherPath" `
        "$PSScriptRoot\PortableLauncher.cs"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $launcherPath)) {
        throw "Launcher compilation failed with exit code $LASTEXITCODE"
    }

    $instructions = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.txt' -File |
        Select-Object -First 1
    if (-not $instructions) {
        throw 'Portable instructions file was not found.'
    }
    Copy-Item -LiteralPath $instructions.FullName -Destination $stagingRoot
    Copy-Item -LiteralPath (Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') -Destination $stagingRoot
    New-Item -ItemType Directory -Path (Join-Path $stagingRoot 'Backups') | Out-Null

    $destinationParent = Split-Path -Parent $destination
    New-Item -ItemType Directory -Path $destinationParent -Force | Out-Null
    Move-Item -LiteralPath $stagingRoot -Destination $destination
}
finally {
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}

Write-Host "Portable package created: $destination"

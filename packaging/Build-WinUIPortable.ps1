[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DestinationPath,
    [string]$ApplicationVersion = '0.2.2'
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
        "/p:VersionOverride=$ApplicationVersion" `
        /p:DebugSymbols=false `
        /p:DebugType=None
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    Copy-Item -LiteralPath "$repoRoot\THIRD_PARTY_NOTICES.md" -Destination $appRoot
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

    $launcherSource = Join-Path $stagingRoot 'PortableLauncher.generated.cs'
    $manifestSource = Join-Path $stagingRoot 'app.generated.manifest'
    $launcherText = Get-Content -LiteralPath "$PSScriptRoot\PortableLauncher.cs" -Raw
    $launcherText = [regex]::Replace($launcherText, 'AssemblyVersion\("[^"]+"\)', ('AssemblyVersion("' + $ApplicationVersion + '.0")'))
    $launcherText = [regex]::Replace($launcherText, 'AssemblyFileVersion\("[^"]+"\)', ('AssemblyFileVersion("' + $ApplicationVersion + '.0")'))
    $launcherText = [regex]::Replace($launcherText, 'AssemblyInformationalVersion\("[^"]+"\)', ('AssemblyInformationalVersion("' + $ApplicationVersion + '")'))
    [IO.File]::WriteAllText($launcherSource, $launcherText, [Text.UTF8Encoding]::new($true))
    $manifestText = Get-Content -LiteralPath "$repoRoot\XgpSaveAssistant.App\app.manifest" -Raw
    $manifestText = [regex]::Replace($manifestText, 'assemblyIdentity version="[^"]+"', ('assemblyIdentity version="' + $ApplicationVersion + '.0"'))
    [IO.File]::WriteAllText($manifestSource, $manifestText, [Text.UTF8Encoding]::new($true))
    $launcherPath = Join-Path $stagingRoot 'XgpSaveAssistant.exe'
    & $compiler `
        /nologo `
        /target:winexe `
        /platform:anycpu `
        /optimize+ `
        "/win32icon:$repoRoot\XgpSaveAssistant.App\app.ico" `
        "/win32manifest:$manifestSource" `
        "/out:$launcherPath" `
        $launcherSource
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $launcherPath)) {
        throw "Launcher compilation failed with exit code $LASTEXITCODE"
    }

    foreach ($exe in @($launcherPath, (Join-Path $appRoot 'XgpSaveAssistant.exe'))) {
        $info = (Get-Item -LiteralPath $exe).VersionInfo
        if ($info.ProductVersion -ne $ApplicationVersion -or $info.FileVersion -ne "$ApplicationVersion.0") {
            throw "Unexpected product or file version: $exe"
        }
    }

    $updaterPath = Join-Path $appRoot 'XgpSaveAssistant.Updater.exe'
    & $compiler `
        /nologo `
        /target:winexe `
        /platform:anycpu `
        /optimize+ `
        "/win32icon:$repoRoot\XgpSaveAssistant.App\app.ico" `
        "/out:$updaterPath" `
        "$PSScriptRoot\XgpSaveAssistant.Updater.cs"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $updaterPath)) {
        throw "Updater compilation failed with exit code $LASTEXITCODE"
    }

    $instructions = @('使用说明.txt', 'Instructions.txt') |
        ForEach-Object { Join-Path $PSScriptRoot $_ } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    if ($instructions.Count -lt 2) {
        throw 'Both localized portable instruction files are required.'
    }
    foreach ($instruction in $instructions) {
        $instructionName = Split-Path -Leaf $instruction
        $instructionText = Get-Content -LiteralPath $instruction -Raw
        $instructionText = [regex]::Replace(
            $instructionText,
            '^(XGP 存档助手|XGP Save Assistant) v[0-9]+\.[0-9]+\.[0-9]+',
            ('$1 v' + $ApplicationVersion),
            [Text.RegularExpressions.RegexOptions]::Multiline)
        $instructionDestination = if ($instructionName -eq '使用说明.txt') {
            Join-Path $stagingRoot $instructionName
        } else {
            Join-Path $appRoot $instructionName
        }
        [IO.File]::WriteAllText(
            $instructionDestination,
            $instructionText,
            [Text.UTF8Encoding]::new($true))
    }

    Get-ChildItem -LiteralPath $stagingRoot -File -Include '*.cs', '*.manifest' |
        Remove-Item -Force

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

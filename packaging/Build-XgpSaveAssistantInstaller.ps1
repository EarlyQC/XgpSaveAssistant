[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PortableDirectory,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [Parameter(Mandatory = $true)][string]$ApplicationVersion,
    [string]$UpdateFeedPath,
    [string]$CompilerPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$portable = [IO.Path]::GetFullPath($PortableDirectory)
$output = [IO.Path]::GetFullPath($OutputPath)
$isccCandidates = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
)
$iscc = if ($CompilerPath) {
    (Resolve-Path -LiteralPath $CompilerPath -ErrorAction Stop).Path
} else {
    $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup ISCC.exe was not found.' }
foreach ($file in @('XgpSaveAssistant.exe','App\XgpSaveAssistant.exe','App\XgpSaveAssistant.Updater.exe',
        'App\app.ico','App\games.json','App\XgpSaveAssistant.dll','App\MainWindow.xbf','App\App.xbf')) {
    $path = Join-Path $portable $file
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Incomplete portable package: $file" }
    if ((Split-Path -Leaf $file) -eq 'XgpSaveAssistant.exe') {
        $version = (Get-Item -LiteralPath $path).VersionInfo
        if ($version.ProductVersion -ne $ApplicationVersion -or $version.FileVersion -ne "$ApplicationVersion.0") {
            throw "Version mismatch: $file"
        }
    }
}
if (Get-ChildItem -LiteralPath $portable -Recurse -File -Force | Where-Object {
    $_.FullName.Substring($portable.Length) -match '\\Backups\\|\\(games\.local\.json|operation-history\.json)(\.bak)?$|\.(sav|bak|log)$' -or
    (-not $UpdateFeedPath -and $_.Name -eq 'update-feed.json')
}) { throw 'Use a clean portable build without backups, user data or a test feed.' }
$chineseLanguage = Join-Path $PSScriptRoot 'ChineseSimplified.isl'
if (-not (Test-Path -LiteralPath $chineseLanguage)) { throw 'Chinese Simplified Inno Setup language file is missing.' }

if ($UpdateFeedPath) {
    Copy-Item -LiteralPath $UpdateFeedPath -Destination (Join-Path $portable 'App\update-feed.json') -Force
}

$staging = Join-Path $repoRoot 'artifacts\installer-staging'
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Path $staging -Force | Out-Null
$issPath = Join-Path $staging 'XgpSaveAssistant.iss'
$languagePath = Join-Path $staging 'ChineseSimplified.isl'
Copy-Item -LiteralPath $chineseLanguage -Destination $languagePath -Force
$wizardImagePath = Join-Path $staging 'XgpSaveAssistant-Wizard.bmp'
Add-Type -AssemblyName System.Drawing
$wizardBitmap = [System.Drawing.Bitmap]::new(164, 314)
$wizardGraphics = [System.Drawing.Graphics]::FromImage($wizardBitmap)
$wizardGraphics.Clear([System.Drawing.Color]::FromArgb(232, 246, 251))
$iconSize = 128
$wizardIcon = [System.Drawing.Icon]::new((Join-Path $portable 'App\app.ico'), $iconSize, $iconSize)
$wizardGraphics.DrawIcon($wizardIcon, [System.Drawing.Rectangle]::new(18, 93, $iconSize, $iconSize))
$wizardGraphics.Dispose()
$wizardIcon.Dispose()
$wizardBitmap.Save($wizardImagePath, [System.Drawing.Imaging.ImageFormat]::Bmp)
$wizardBitmap.Dispose()
$outputDir = Split-Path -Parent $output
$outputBase = [IO.Path]::GetFileNameWithoutExtension($output)
$portableForIss = $portable.Replace('\', '\\').Replace('"', '""')
$iconForIss = (Join-Path $portable 'App\app.ico').Replace('\', '\\').Replace('"', '""')
$iss = @"
#define AppVersion "$ApplicationVersion"
#define PortableDir "$portableForIss"
#define XsaIcon "$iconForIss"
#define WizardImage "$($wizardImagePath.Replace('\', '\\').Replace('"', '""'))"

[Setup]
AppId={{B8C2D2B1-0D25-48E0-9D7C-3E69E8C0D3AF}
AppName=XGP 存档助手
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductTextVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
UninstallDisplayName=XGP 存档助手
AppPublisher=XGP 存档助手
DefaultDirName={localappdata}\Programs\XgpSaveAssistant
DefaultGroupName=XGP 存档助手
UninstallFilesDir={app}\App
DisableProgramGroupPage=yes
DisableDirPage=no
PrivilegesRequired=lowest
OutputDir=$($outputDir.Replace('\', '\\'))
OutputBaseFilename=$outputBase
SetupIconFile={#XsaIcon}
WizardImageFile={#WizardImage}
WizardImageStretch=no
UninstallDisplayIcon={app}\XgpSaveAssistant.exe
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
Uninstallable=yes
ChangesAssociations=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinese"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:ShortcutGroup}"; Flags: unchecked
Name: "startmenuicon"; Description: "{cm:CreateStartMenuIcon}"; GroupDescription: "{cm:ShortcutGroup}"; Flags: unchecked

[Files]
Source: "{#PortableDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.cs,*.manifest"

[Icons]
; Use the launcher's embedded icon so Explorer does not reuse the old app.ico cache entry.
Name: "{autodesktop}\XGP 存档助手"; Filename: "{app}\XgpSaveAssistant.exe"; WorkingDir: "{app}"; IconFilename: "{app}\XgpSaveAssistant.exe"; IconIndex: 0; Tasks: desktopicon
Name: "{userprograms}\XGP 存档助手"; Filename: "{app}\XgpSaveAssistant.exe"; WorkingDir: "{app}"; IconFilename: "{app}\XgpSaveAssistant.exe"; IconIndex: 0; Tasks: startmenuicon

[Run]
Filename: "{app}\XgpSaveAssistant.exe"; Description: "{cm:LaunchProgram}"; Flags: nowait postinstall skipifsilent

[CustomMessages]
english.CreateDesktopIcon=Create a desktop shortcut
english.CreateStartMenuIcon=Create a Start menu shortcut
english.ShortcutGroup=Shortcuts:
chinese.CreateDesktopIcon=创建桌面快捷方式
chinese.CreateStartMenuIcon=创建开始菜单快捷方式
chinese.ShortcutGroup=快捷方式：
english.LaunchProgram=Launch XGP Save Assistant
chinese.LaunchProgram=启动 XGP 存档助手

[Messages]
english.FinishedHeadingLabel=Installation complete
english.FinishedLabel=XGP Save Assistant is ready.
chinese.FinishedHeadingLabel=安装完成
chinese.FinishedLabel=XGP 存档助手已准备就绪。
"@
[IO.File]::WriteAllText($issPath, $iss, [Text.UTF8Encoding]::new($true))

& $iscc $issPath
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed: $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $output)) { throw "Installer was not created: $output" }
Remove-Item -LiteralPath $staging -Recurse -Force
Write-Host "Installer created: $output (application $ApplicationVersion)"

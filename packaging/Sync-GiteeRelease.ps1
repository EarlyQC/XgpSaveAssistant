#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Tag,
    [switch]$Publish,
    [string]$VerifyLocalDirectory
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$stage = 'check the workflow configuration'
trap {
    # Public annotations must not contain response bodies, credentials or redirect URLs.
    $status = [int]$_.Exception.Response.StatusCode
    $detail = if ($status) { "HTTP $status" } else { $_.Exception.GetType().Name }
    if ($env:GITHUB_ACTIONS -eq 'true') {
        Write-Host "::error::Could not $stage ($detail, line $($_.InvocationInfo.ScriptLineNumber))."
    }
    throw "Could not $stage ($detail)."
}
$root = Split-Path -Parent $PSScriptRoot
$project = [xml](Get-Content -LiteralPath (Join-Path $root 'XgpSaveAssistant.App/XgpSaveAssistant.App.csproj') -Raw)
$mirror = $project.Project.PropertyGroup.GiteeRepository
if ($mirror -cne 'qc0109/XgpSaveAssistant') { throw 'Unapproved Gitee destination.' }
$api = "https://gitee.com/api/v5/repos/$mirror"
$github = 'EarlyQC/XgpSaveAssistant'
if ($Publish -and ($VerifyLocalDirectory -or $env:GITHUB_REPOSITORY -cne $github -or $env:GITHUB_ACTIONS -ne 'true')) {
    throw 'Publish only from the official GitHub Actions workflow with GITEE_TOKEN configured.'
}
if ($Publish -and [string]::IsNullOrWhiteSpace($env:GITEE_TOKEN)) {
    $stage = 'read the GITEE_TOKEN repository secret'
    throw 'GITEE_TOKEN is not configured.'
}

function Get-PublicRelease {
    $reply = Invoke-WebRequest -Uri "$api/releases/tags/$Tag" -SkipHttpErrorCheck -TimeoutSec 25
    if ($reply.StatusCode -eq 404) { return $null }
    if ($reply.StatusCode -ne 200) {
        $script:stage = "read the Gitee release (HTTP $([int]$reply.StatusCode))"
        throw 'Gitee lookup failed.'
    }
    $release = $reply.Content | ConvertFrom-Json
    if ($null -ne $release -and ($release.tag_name -cne $Tag -or [long]$release.id -le 0)) {
        throw 'Unexpected Gitee release.'
    }
    return $release
}

function Confirm-File($File, $Asset) {
    if ((Get-Item -LiteralPath $File).Length -ne $Asset.size -or
        "sha256:$((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash)" -ne $Asset.digest) {
        throw "Incorrect size or SHA-256: $($Asset.name)"
    }
}

function Sync-Tag {
    $ref = "refs/tags/$Tag"
    $existing = git ls-remote --refs "https://gitee.com/$mirror.git" $ref
    if ($LASTEXITCODE) { throw 'Failed to read Gitee tags.' }
    if ($existing) {
        $object = git -C $root rev-parse --verify $ref
        if ($LASTEXITCODE -or ($existing -split '\s+')[0] -cne $object) { throw 'Conflicting Gitee tag.' }
        return
    }
    # Only push this public tag. No branch overwrite, no force, no credentials in the URL.
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:XSA_AUTH_HEADER = 'Authorization: Basic ' + [Convert]::ToBase64String(
        [Text.Encoding]::UTF8.GetBytes("qc0109:$env:GITEE_TOKEN"))
    try {
        git -C $root --config-env=http.https://gitee.com/.extraheader=XSA_AUTH_HEADER -c http.followRedirects=false push "https://gitee.com/$mirror.git" "${ref}:${ref}"
        if ($LASTEXITCODE) { throw 'Gitee tag push failed. Check permissions and conflicting tags.' }
    } finally {
        Remove-Item Env:XSA_AUTH_HEADER
    }
}

function Set-Release([long]$Id, [bool]$Preview) {
    $body = @{
        access_token = $env:GITEE_TOKEN
        tag_name = $Tag
        name = $source.name
        body = $source.body
        prerelease = $Preview
    }
    $url = "$api/releases"
    $method = 'Post'
    if ($Id) {
        $method = 'Patch'
        $url += "/$Id"
    } else {
        $body.target_commitish = $commit
    }
    Invoke-RestMethod -Uri $url -Method $method -Body ($body | ConvertTo-Json -Compress) -ContentType 'application/json; charset=utf-8' -MaximumRedirection 0 -TimeoutSec 45
}

$stage = 'read the GitHub release'
$source = Invoke-RestMethod -Uri "https://api.github.com/repos/$github/releases/tags/$Tag" -TimeoutSec 25
if ($source.draft -or $source.prerelease -or $source.tag_name -cne $Tag -or !$source.name) {
    throw 'Expected a published stable GitHub release.'
}
$stage = 'resolve the published Git tag'
$commit = git -C $root rev-parse --verify "refs/tags/$Tag^{commit}"
if ($LASTEXITCODE -or $commit -notmatch '^[a-f0-9]{40}$') { throw 'Fetch the published tag first.' }
$version = $Tag.Substring(1)
$files = @("XgpSaveAssistant-$version-Setup.exe", "XgpSaveAssistant-$version-win-x64.zip")
$assets = @{}
$paths = @{}
$folder = Join-Path ([IO.Path]::GetTempPath()) ("xgp-release-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
try {
    foreach ($file in $files) {
        $stage = "check GitHub metadata for $file"
        $matchesForFile = @($source.assets | Where-Object { $_.name -ceq $file })
        if ($matchesForFile.Count -ne 1) { throw "Missing or ambiguous GitHub asset: $file" }
        $asset = $matchesForFile[0]
        if ($asset.size -le 4096 -or $asset.size -gt 100000000 -or $asset.digest -notmatch '^sha256:[0-9a-f]{64}$') {
            throw "Missing digest or invalid size for $file."
        }
        $hash = $asset.digest.Substring(7)
        if ($source.body -notmatch "(?im)^[ \t]*$hash[ \t]+\*?$([regex]::Escape($file))[ \t]*\r?$") {
            throw "GitHub release notes must contain the SHA-256 and exact filename for $file."
        }

        $stage = "download and verify $file from GitHub"
        if ($VerifyLocalDirectory) {
            $path = Join-Path $VerifyLocalDirectory $file
        } else {
            $path = Join-Path $folder $file
            Invoke-WebRequest -Uri "https://github.com/$github/releases/download/$Tag/$file" -OutFile $path -TimeoutSec 240 -MaximumRetryCount 2
        }
        Confirm-File $path $asset
        $assets[$file] = $asset
        $paths[$file] = $path
        Write-Host "Verified GitHub: $file ($($asset.size) bytes)"
    }

    $stage = 'read the Gitee release'
    $release = Get-PublicRelease
    if (!$Publish) {
        Write-Host "Read-only check: $mirror $Tag, release exists: $($null -ne $release). No uploads."
        return
    }

    if ($null -ne $release -and $release.body.TrimEnd().ReplaceLineEndings() -cne $source.body.TrimEnd().ReplaceLineEndings()) {
        throw 'Existing Gitee release notes differ; refusing to overwrite.'
    }
    $stage = 'sync the Gitee tag'
    Sync-Tag
    $stage = 'create a Gitee prerelease'
    if ($null -eq $release) { $release = Set-Release 0 $true }
    $id = [long]$release.id
    if ($id -le 0 -or $release.tag_name -cne $Tag) { throw 'Unexpected release ID or tag.' }
    foreach ($file in $files) {
        if ($release.assets.name -cnotcontains $file) {
            if (!$release.prerelease) { throw "Incomplete stable release: $file. Inspect manually." }
            $form = [ordered]@{ access_token = $env:GITEE_TOKEN; file = Get-Item -LiteralPath $paths[$file] }
            $stage = "upload $file to Gitee"
            try {
                Invoke-RestMethod -Uri "$api/releases/$id/attach_files" -Method Post -Form $form -TimeoutSec 900 -MaximumRedirection 0 | Out-Null
            } catch {
                # A lost response does not mean the upload failed. Never duplicate a named asset.
                $remote = Get-PublicRelease
                if ($remote.id -ne $id -or $remote.assets.name -cnotcontains $file) { throw }
            }
        }
        $stage = "confirm the public Gitee download for $file"
        $download = Join-Path $folder "check-$file"
        Invoke-WebRequest -Uri "https://gitee.com/$mirror/releases/download/$Tag/$file" -OutFile $download -TimeoutSec 480 -MaximumRetryCount 1
        Confirm-File $download $assets[$file]
        Write-Host "Verified anonymous Gitee download: $file"
    }
    $stage = 'publish and verify the Gitee release'
    if ($release.prerelease) { Set-Release $id $false | Out-Null }
    $published = Get-PublicRelease
    if ($published.id -ne $id -or $published.prerelease -or ($files | Where-Object { $published.assets.name -cnotcontains $_ })) {
        throw 'Could not confirm a complete stable release.'
    }
    Write-Host "Published and verified: https://gitee.com/$mirror/releases/tag/$Tag"
} finally {
    # Remove only files created in this run's private staging folder.
    foreach ($file in $files) {
        foreach ($name in @($file, "check-$file")) {
            $temp = Join-Path $folder $name
            if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp }
        }
    }
    Remove-Item -LiteralPath $folder
}

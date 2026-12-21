[CmdletBinding()]
param(
    [string]$Repository = "https://github.com/skdijdxn/Granny-Citlali-by-hauowo01---Mod-menu.git",
    [string]$CommitMessage = "Add Granny_Data game files"
)

$ErrorActionPreference = "Stop"

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments)

    & git @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Git command failed: git $($Arguments -join ' ')"
    }
}

$source = $PSScriptRoot
$repoName = [IO.Path]::GetFileNameWithoutExtension($Repository.TrimEnd('/'))
$stagingRoot = Join-Path ([IO.Path]::GetTempPath()) ("github-upload-" + [guid]::NewGuid().ToString('N'))
$clonePath = Join-Path $stagingRoot $repoName
$destination = Join-Path $clonePath "Granny_Data"

try {
    New-Item -ItemType Directory -Path $stagingRoot | Out-Null
    Write-Host "Cloning repository..." -ForegroundColor Cyan
    Invoke-Git clone $Repository $clonePath

    Push-Location $clonePath
    try {
        Invoke-Git lfs install --local

        Write-Host "Copying Granny_Data into the repository..." -ForegroundColor Cyan
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        robocopy $source $destination /E /COPY:DAT /DCOPY:T /R:2 /W:2 /XD .git | Out-Host
        if ($LASTEXITCODE -gt 7) {
            throw "Copy failed (robocopy exit code $LASTEXITCODE)."
        }

        # GitHub rejects normal Git objects over 100 MB. Track a little below
        # that limit so every oversized asset is uploaded through Git LFS.
        $largeFiles = Get-ChildItem -LiteralPath $destination -File -Recurse |
            Where-Object { $_.Length -gt 90MB }
        foreach ($file in $largeFiles) {
            $relativePath = $file.FullName.Substring($clonePath.Length + 1).Replace('\', '/')
            Write-Host "Tracking with Git LFS: $relativePath" -ForegroundColor Yellow
            Invoke-Git lfs track -- $relativePath
        }

        Invoke-Git add --all
        $pending = git status --porcelain
        if (-not $pending) {
            Write-Host "Nothing new to upload." -ForegroundColor Green
            return
        }

        Invoke-Git commit -m $CommitMessage
        Write-Host "Pushing files (large files may take a while)..." -ForegroundColor Cyan
        Invoke-Git push
        Write-Host "Upload complete." -ForegroundColor Green
    }
    finally {
        Pop-Location
    }
}
finally {
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}

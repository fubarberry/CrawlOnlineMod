param(
    [string]$GameDir = $env:CRAWL_GAME_DIR,
    [string]$Branch = $(if ($env:CRAWL_BRANCH) { $env:CRAWL_BRANCH } else { "main" }),
    [switch]$ForceBepInEx,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

# Ensure TLS 1.2 on older Windows PowerShell 5.1 hosts
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Repo = "fubarberry/CrawlOnlineMod"
$BepInExVersion = "5.4.23.2"
$BepInExWinUrl = "https://github.com/BepInEx/BepInEx/releases/download/v$BepInExVersion/BepInEx_win_x86_$BepInExVersion.zip"

function Test-CrawlDir {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Path "Crawl.exe") -PathType Leaf)
}

function Find-CrawlDir {
    $cwd = (Get-Location).ProviderPath
    if (Test-CrawlDir $cwd) { return $cwd }

    $steamRoots = New-Object System.Collections.Generic.List[string]

    $regLookups = @(
        @{ Key = "HKCU:\Software\Valve\Steam"; Name = "SteamPath" },
        @{ Key = "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam"; Name = "InstallPath" },
        @{ Key = "HKLM:\SOFTWARE\Valve\Steam"; Name = "InstallPath" }
    )
    foreach ($entry in $regLookups) {
        try {
            $props = Get-ItemProperty -LiteralPath $entry.Key -Name $entry.Name -ErrorAction SilentlyContinue
            if ($props -and $props.($entry.Name)) {
                $p = ($props.($entry.Name) -replace '/', '\')
                if (-not $steamRoots.Contains($p)) { $steamRoots.Add($p) }
            }
        } catch {
            # Ignore inaccessible registry keys
        }
    }

    foreach ($defaultRoot in @("C:\Program Files (x86)\Steam", "C:\Program Files\Steam")) {
        if (-not $steamRoots.Contains($defaultRoot)) { $steamRoots.Add($defaultRoot) }
    }

    foreach ($root in $steamRoots) {
        $candidate = Join-Path $root "steamapps\common\Crawl"
        if (Test-CrawlDir $candidate) { return $candidate }

        $vdf = Join-Path $root "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf -PathType Leaf) {
            try {
                $content = Get-Content -LiteralPath $vdf -Raw -ErrorAction Stop
                $matches = [regex]::Matches($content, '"path"\s+"([^"]+)"')
                foreach ($m in $matches) {
                    $libPath = $m.Groups[1].Value -replace '\\\\', '\'
                    $libCandidate = Join-Path $libPath "steamapps\common\Crawl"
                    if (Test-CrawlDir $libCandidate) { return $libCandidate }
                }
            } catch {
                # Skip unreadable VDF files
            }
        }
    }

    return $null
}

function Download-FileSafe {
    param(
        [string]$Url,
        [string]$Destination
    )
    $tmpDest = "$Destination.tmp"
    if (Test-Path -LiteralPath $tmpDest) {
        Remove-Item -LiteralPath $tmpDest -Force -ErrorAction SilentlyContinue
    }
    Invoke-WebRequest -Uri $Url -OutFile $tmpDest -UseBasicParsing -Headers @{ "User-Agent" = "CrawlOnlineInstaller" }
    $info = Get-Item -LiteralPath $tmpDest -ErrorAction Stop
    if ($info.Length -le 0) {
        Remove-Item -LiteralPath $tmpDest -Force -ErrorAction SilentlyContinue
        throw "Downloaded file was empty: $Url"
    }
    try {
        Move-Item -LiteralPath $tmpDest -Destination $Destination -Force
    } catch {
        Remove-Item -LiteralPath $tmpDest -Force -ErrorAction SilentlyContinue
        throw "Could not write '$Destination'. If Crawl is currently running, please close the game and try again. Details: $($_.Exception.Message)"
    }
}

# Locate Crawl directory
if ($GameDir) {
    $GameDir = $GameDir.Trim().Trim('"').Trim("'")
    if (-not (Test-CrawlDir $GameDir)) {
        throw "The specified path '$GameDir' does not appear to be a valid Crawl installation (missing Crawl.exe)."
    }
    $GameDir = (Resolve-Path -LiteralPath $GameDir).ProviderPath
} else {
    $detected = Find-CrawlDir
    if ($detected) {
        $GameDir = $detected
        Write-Host "Detected Crawl installation: $GameDir" -ForegroundColor Cyan
    } else {
        Write-Host "Could not automatically locate your Crawl installation." -ForegroundColor Yellow
        $entered = Read-Host "Enter path to your Crawl folder (containing Crawl.exe)"
        $entered = $entered.Trim().Trim('"').Trim("'")
        if (-not (Test-CrawlDir $entered)) {
            throw "The path '$entered' does not appear to be a valid Crawl installation (missing Crawl.exe)."
        }
        $GameDir = (Resolve-Path -LiteralPath $entered).ProviderPath
    }
}

$PluginDir = Join-Path $GameDir "BepInEx\plugins\CrawlOnline"

if ($Uninstall) {
    if (Test-Path -LiteralPath $PluginDir) {
        Remove-Item -LiteralPath $PluginDir -Recurse -Force
        Write-Host "Removed $PluginDir" -ForegroundColor Green
    } else {
        Write-Host "CrawlOnline plugin is not installed at $PluginDir"
    }
    Write-Host "To completely remove BepInEx as well, delete:"
    Write-Host "  winhttp.dll, doorstop_config.ini, .doorstop_version, and the BepInEx folder."
    exit 0
}

# Resolve latest commit SHA via GitHub API to avoid raw CDN cache staleness
$CommitSha = $null
try {
    # Primary: compact JSON ref endpoint (~285 bytes) works identically on PowerShell 5.1 and 7+
    $refUrl = "https://api.github.com/repos/$Repo/git/ref/heads/$Branch"
    $refResp = Invoke-RestMethod -Uri $refUrl -Headers @{ "User-Agent" = "CrawlOnlineInstaller"; "Accept" = "application/vnd.github.v3+json" } -ErrorAction Stop
    if ($refResp -and $refResp.object -and $refResp.object.sha) {
        $candidateSha = ([string]$refResp.object.sha).Trim()
        if ($candidateSha -match '^[0-9a-f]{40}$') {
            $CommitSha = $candidateSha
        }
    }
} catch {
    $CommitSha = $null
}

if (-not $CommitSha) {
    try {
        # Fallback for non-branch refs (e.g. tags): decode byte[] returned by PS 5.1 for application/vnd.github.sha
        $apiUrl = "https://api.github.com/repos/$Repo/commits/$Branch"
        $resp = Invoke-WebRequest -Uri $apiUrl -UseBasicParsing -Headers @{ "User-Agent" = "CrawlOnlineInstaller"; "Accept" = "application/vnd.github.sha" } -ErrorAction Stop
        $rawContent = $resp.Content
        if ($rawContent -is [byte[]]) {
            $candidateSha = [System.Text.Encoding]::UTF8.GetString($rawContent).Trim()
        } else {
            $candidateSha = ([string]$rawContent).Trim()
        }
        if ($candidateSha -match '^[0-9a-f]{40}$') {
            $CommitSha = $candidateSha
        }
    } catch {
        $CommitSha = $null
    }
}

if ($CommitSha) {
    $shortSha = $CommitSha.Substring(0, [Math]::Min(7, $CommitSha.Length))
    $RawBase = "https://raw.githubusercontent.com/$Repo/$CommitSha"
    $CacheQs = ""
    $VersionTag = $CommitSha
    Write-Host "Installing from $Repo@$Branch (commit $shortSha)..." -ForegroundColor Cyan
} else {
    $ticks = [DateTime]::UtcNow.Ticks
    $RawBase = "https://raw.githubusercontent.com/$Repo/$Branch"
    $CacheQs = "?t=$ticks"
    $VersionTag = $Branch
    Write-Host "Warning: Could not resolve latest commit SHA via GitHub API; falling back to branch '$Branch'." -ForegroundColor Yellow
}

# 1. Install BepInEx Windows x86 (32-bit, matching Crawl.exe) if missing or forced
$BepInExDll = Join-Path $GameDir "BepInEx\core\BepInEx.dll"
$WinHttpDll = Join-Path $GameDir "winhttp.dll"
if ($ForceBepInEx -or (-not (Test-Path -LiteralPath $BepInExDll)) -or (-not (Test-Path -LiteralPath $WinHttpDll))) {
    Write-Host "Downloading BepInEx $BepInExVersion (Windows x86)..."
    $tempZip = Join-Path $env:TEMP ("bepinex_win_x86_" + [Guid]::NewGuid().ToString("N") + ".zip")
    try {
        Invoke-WebRequest -Uri $BepInExWinUrl -OutFile $tempZip -UseBasicParsing -Headers @{ "User-Agent" = "CrawlOnlineInstaller" }
        Write-Host "Extracting BepInEx into $GameDir..."
        Expand-Archive -LiteralPath $tempZip -DestinationPath $GameDir -Force
    } finally {
        if (Test-Path -LiteralPath $tempZip) {
            Remove-Item -LiteralPath $tempZip -Force -ErrorAction SilentlyContinue
        }
    }
} else {
    Write-Host "BepInEx is already installed (use -ForceBepInEx to reinstall)."
}

# 2. Ensure BepInEx.cfg exists with HideManagerGameObject = true
$CfgDir = Join-Path $GameDir "BepInEx\config"
$CfgFile = Join-Path $CfgDir "BepInEx.cfg"
if (-not (Test-Path -LiteralPath $CfgDir)) {
    New-Item -ItemType Directory -Path $CfgDir -Force | Out-Null
}
if (-not (Test-Path -LiteralPath $CfgFile)) {
    Write-Host "Installing default BepInEx.cfg..."
    Download-FileSafe -Url "$RawBase/prebuilt/BepInEx.cfg$CacheQs" -Destination $CfgFile
} else {
    $cfgText = Get-Content -LiteralPath $CfgFile -Raw
    if ($cfgText -match 'HideManagerGameObject\s*=\s*false') {
        Write-Host "Updating HideManagerGameObject = true in existing BepInEx.cfg..."
        $updated = [regex]::Replace($cfgText, '(HideManagerGameObject\s*=\s*)false', '${1}true')
        Set-Content -LiteralPath $CfgFile -Value $updated -NoNewline -Encoding ASCII
    }
}

# 3. Always download latest CrawlOnline.dll
if (-not (Test-Path -LiteralPath $PluginDir)) {
    New-Item -ItemType Directory -Path $PluginDir -Force | Out-Null
}
$PluginDll = Join-Path $PluginDir "CrawlOnline.dll"
Write-Host "Updating CrawlOnline.dll..."
Download-FileSafe -Url "$RawBase/prebuilt/CrawlOnline.dll$CacheQs" -Destination $PluginDll

$VersionFile = Join-Path $PluginDir ".version"
Set-Content -LiteralPath $VersionFile -Value $VersionTag -Encoding ASCII

Write-Host ""
Write-Host "================================================================" -ForegroundColor Green
Write-Host " Crawl Online Mod installed successfully!" -ForegroundColor Green
Write-Host " Location : $PluginDll"
Write-Host " Version  : $VersionTag"
Write-Host "================================================================" -ForegroundColor Green
Write-Host ""
Write-Host "Just click Play in Steam - no launch options needed on Windows!"
Write-Host "In-game: press F9 to open/hide the Crawl Online lobby window."
Write-Host "To update later, simply re-run this installer!"

param(
    [string]$Runtime = "win-x64",
    [switch]$SelfContained,
    [switch]$SkipBuild,
    [string]$OutputRoot = "",
    [string]$PackageName = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot "artifacts\distribution"
}

function Get-FullPath([string]$Path) {
    return [System.IO.Path]::GetFullPath($Path)
}

function Remove-DirectorySafely([string]$TargetPath, [string]$AllowedRoot) {
    $targetFull = (Get-FullPath $TargetPath).TrimEnd('\')
    $rootFull = (Get-FullPath $AllowedRoot).TrimEnd('\') + '\'
    if (-not $targetFull.StartsWith($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to delete outside output root: $targetFull"
    }
    if (Test-Path -LiteralPath $targetFull) {
        Remove-Item -LiteralPath $targetFull -Recurse -Force
    }
}

function Resolve-MSBuild {
    $candidates = @(
        "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\18\Enterprise\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }
    $fromPath = Get-Command msbuild.exe -ErrorAction SilentlyContinue
    if ($fromPath) {
        return $fromPath.Source
    }
    throw "MSBuild.exe not found."
}

function Get-PluginMatrixHashes([string]$Root) {
    $hashes = [ordered]@{}
    foreach ($year in 2024,2025,2026,2027) {
        foreach ($file in @('NavisHelper.dll','NavisHelper.Contracts.dll','ru/NavisHelper.resources.dll')) {
            $relative = "NavisHelper.bundle/Contents/$year/$file"
            $hashes[$relative] = (Get-FileHash -LiteralPath (Join-Path $Root $relative) -Algorithm SHA256).Hash
        }
    }
    return $hashes
}

function Assert-PluginMatrixReceipt($Receipt, [string]$Commit, $Hashes) {
    if ($Receipt.source_commit -ne $Commit) { throw 'Plugin matrix receipt belongs to another source commit. Run a full package build first.' }
    foreach ($path in $Hashes.Keys) {
        if ($Receipt.files.$path -ne $Hashes[$path]) { throw "Plugin matrix hash mismatch: $path" }
    }
}

function Copy-Directory([string]$Source, [string]$Destination) {
    if (-not (Test-Path -LiteralPath $Source)) {
        throw "Source directory not found: $Source"
    }
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Get-ChildItem -LiteralPath $Source -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $Destination -Recurse -Force
    }
}

function Remove-DebugSymbols([string]$Directory) {
    if (-not (Test-Path -LiteralPath $Directory)) {
        return 0
    }

    $files = @(Get-ChildItem -LiteralPath $Directory -Recurse -File -Filter "*.pdb" -ErrorAction SilentlyContinue)
    foreach ($file in $files) {
        Remove-Item -LiteralPath $file.FullName -Force
    }

    return $files.Count
}

function Invoke-NativeCommand([string]$FilePath, [string[]]$Arguments) {
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $FilePath $($Arguments -join ' ')"
    }
}

$modeName = if ($SelfContained) { "self-contained" } else { "framework-dependent" }
if ([string]::IsNullOrWhiteSpace($PackageName)) {
    $timestamp = (Get-Date).ToUniversalTime().ToString("yyyyMMdd-HHmmss")
    $PackageName = "NavisHelper-full-$Runtime-$modeName-$timestamp"
}

$packageDir = Join-Path $OutputRoot $PackageName
$mcpOutputRoot = Join-Path $OutputRoot "_mcp-publish"
$bundleSource = Join-Path $repoRoot "NavisHelper.bundle"
$aiWorkerProject = Join-Path $repoRoot "NavisHelper.AiWorker\NavisHelper.AiWorker.csproj"
$aiWorkerBundleDir = Join-Path $bundleSource "Contents\AiWorker"
$bundleDest = Join-Path $packageDir "NavisHelper.bundle"
$mcpDest = Join-Path $packageDir "McpServer"
$configuratorDest = Join-Path $packageDir "McpConfigurator"
$docsDest = Join-Path $packageDir "docs"
$toolsDest = Join-Path $packageDir "tools"
$licensesSource = Join-Path $repoRoot "licenses"
$licensesDest = Join-Path $packageDir "licenses"
$projectLicense = Join-Path $repoRoot "LICENSE"
$thirdPartyNotices = Join-Path $repoRoot "THIRD-PARTY-NOTICES.md"

$sourceCommit = & git -C $repoRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the package source commit.' }
$sourceTree = & git -C $repoRoot rev-parse 'HEAD^{tree}'
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the package source tree.' }
$sourceChanges = & git -C $repoRoot status --porcelain --untracked-files=normal
if ($LASTEXITCODE -ne 0 -or $sourceChanges) { throw 'Commit source changes, including untracked files, before packaging a release candidate.' }

New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null
Remove-DirectorySafely $packageDir $OutputRoot
Remove-DirectorySafely $mcpOutputRoot $OutputRoot
New-Item -ItemType Directory -Force -Path $packageDir | Out-Null

if (-not $SkipBuild) {
    $msbuild = Resolve-MSBuild
    $solution = Join-Path $repoRoot "NavisHelper.sln"
    Invoke-NativeCommand $msbuild @($solution, "/t:Restore", "/p:Configuration=Release2024", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/t:Restore", "/p:Configuration=Release2025", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/t:Restore", "/p:Configuration=Release2026", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/t:Restore", "/p:Configuration=Release2027", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/p:Configuration=Release2024", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/p:Configuration=Release2025", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/p:Configuration=Release2026", "/p:Platform=x64", "/m", "/v:m")
    Invoke-NativeCommand $msbuild @($solution, "/p:Configuration=Release2027", "/p:Platform=x64", "/m", "/v:m")

}

# SkipBuild reuses only the plugin matrix; every standalone process is republished.
$matrixReceiptPath = Join-Path $repoRoot 'artifacts/plugin-matrix.json'
$matrixHashes = Get-PluginMatrixHashes $repoRoot
if ($SkipBuild) {
    $matrixReceipt = Get-Content -LiteralPath $matrixReceiptPath -Raw -ErrorAction Stop | ConvertFrom-Json
    Assert-PluginMatrixReceipt $matrixReceipt $sourceCommit $matrixHashes
    if ($matrixReceipt.fixture -and ($env:GITHUB_ACTIONS -ne 'true' -or $PackageName -ne 'ci-package-smoke')) {
        throw 'Fixture plugin binaries cannot be used in a release package.'
    }
} else {
    $matrixReceipt = [ordered]@{ source_commit = $sourceCommit; files = $matrixHashes; fixture = $false }
    New-Item -ItemType Directory -Force -Path (Split-Path $matrixReceiptPath -Parent) | Out-Null
    $matrixReceipt | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $matrixReceiptPath -Encoding UTF8
}
Remove-DirectorySafely $aiWorkerBundleDir (Join-Path $bundleSource "Contents")
$workerPublishArguments = @(
    "publish", $aiWorkerProject,
    "--configuration", "Release",
    "--runtime", $Runtime,
    "--self-contained", ([bool]$SelfContained).ToString().ToLowerInvariant(),
    "--output", $aiWorkerBundleDir,
    "/p:DebugType=None", "/p:DebugSymbols=false"
)
Invoke-NativeCommand "dotnet" $workerPublishArguments

$bundle2024 = Join-Path $bundleSource "Contents\2024\NavisHelper.dll"
$bundle2025 = Join-Path $bundleSource "Contents\2025\NavisHelper.dll"
$bundle2026 = Join-Path $bundleSource "Contents\2026\NavisHelper.dll"
$bundle2027 = Join-Path $bundleSource "Contents\2027\NavisHelper.dll"
$bundleContracts2024 = Join-Path $bundleSource "Contents\2024\NavisHelper.Contracts.dll"
$bundleContracts2025 = Join-Path $bundleSource "Contents\2025\NavisHelper.Contracts.dll"
$bundleContracts2026 = Join-Path $bundleSource "Contents\2026\NavisHelper.Contracts.dll"
$bundleContracts2027 = Join-Path $bundleSource "Contents\2027\NavisHelper.Contracts.dll"
$bundleRussian2024 = Join-Path $bundleSource "Contents\2024\ru\NavisHelper.resources.dll"
$bundleRussian2025 = Join-Path $bundleSource "Contents\2025\ru\NavisHelper.resources.dll"
$bundleRussian2026 = Join-Path $bundleSource "Contents\2026\ru\NavisHelper.resources.dll"
$bundleRussian2027 = Join-Path $bundleSource "Contents\2027\ru\NavisHelper.resources.dll"
$packageContents = Join-Path $bundleSource "PackageContents.xml"
$aiWorkerExe = Join-Path $aiWorkerBundleDir "NavisHelper.AiWorker.exe"
$aiWorkerDll = Join-Path $aiWorkerBundleDir "NavisHelper.AiWorker.dll"
$aiWorkerDeps = Join-Path $aiWorkerBundleDir "NavisHelper.AiWorker.deps.json"
$aiWorkerRuntimeConfig = Join-Path $aiWorkerBundleDir "NavisHelper.AiWorker.runtimeconfig.json"
$aiWorkerJson = Join-Path $aiWorkerBundleDir "Newtonsoft.Json.dll"
foreach ($required in @(
    $bundle2024,
    $bundle2025,
    $bundle2026,
    $bundle2027,
    $bundleContracts2024,
    $bundleContracts2025,
    $bundleContracts2026,
    $bundleContracts2027,
    $bundleRussian2024,
    $bundleRussian2025,
    $bundleRussian2026,
    $bundleRussian2027,
    $packageContents,
    $aiWorkerExe,
    $aiWorkerDll,
    $aiWorkerDeps,
    $aiWorkerRuntimeConfig,
    $aiWorkerJson
)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Required bundle artifact is missing: $required. Run the full NavisHelper build matrix (Release2024, Release2025, Release2026, Release2027 with Platform=x64) before packaging, or rerun this script without -SkipBuild."
    }
}

$packageXml = Get-Content -LiteralPath $packageContents -Raw
if ($packageXml -notmatch "Contents/2024/NavisHelper.dll" -or $packageXml -notmatch "Contents/2025/NavisHelper.dll" -or $packageXml -notmatch "Contents/2026/NavisHelper.dll" -or $packageXml -notmatch "Contents/2027/NavisHelper.dll") {
    throw "PackageContents.xml must reference Contents/2024/NavisHelper.dll, Contents/2025/NavisHelper.dll, Contents/2026/NavisHelper.dll, and Contents/2027/NavisHelper.dll."
}

$publishScript = Join-Path $repoRoot "tools\publish_mcp_server.ps1"
$publishParams = @{
    Runtime = $Runtime
    OutputRoot = $mcpOutputRoot
    CreateZip = $false
}
if ($SelfContained) {
    $publishParams.SelfContained = $true
}
& $publishScript @publishParams

$mcpPublishName = if ($SelfContained) {
    "NavisHelper.McpServer-$Runtime-self-contained"
} else {
    "NavisHelper.McpServer-$Runtime-framework-dependent"
}
$mcpPublishDir = Join-Path $mcpOutputRoot $mcpPublishName
if (-not (Test-Path -LiteralPath (Join-Path $mcpPublishDir "NavisHelper.McpServer.exe"))) {
    throw "Published MCP server executable not found."
}

Copy-Directory $bundleSource $bundleDest
# Autodesk API assemblies are supplied by the matching Navisworks installation.
# Remove stale ignored Copy Local output so it cannot leak into a public package.
Get-ChildItem -LiteralPath $bundleDest -Recurse -File -Filter "Autodesk.Navisworks.Interop.ComApi.dll" |
    Remove-Item -Force
$leakedAutodeskInterop = @(Get-ChildItem -LiteralPath $bundleDest -Recurse -File -Filter "Autodesk.Navisworks.Interop.ComApi.dll")
if ($leakedAutodeskInterop.Count -gt 0) {
    throw "Autodesk.Navisworks.Interop.ComApi.dll must not be included in the public distribution bundle."
}
# NavisHelper.Dev is a local script-development assembly and is not referenced
# by PackageContents.xml. Never let a stale ignored build artifact leak into a
# public bundle merely because it happens to exist under Contents/<year>.
Get-ChildItem -LiteralPath $bundleDest -Recurse -File -Filter "NavisHelper.Dev.*" |
    Remove-Item -Force
$leakedDevArtifacts = @(Get-ChildItem -LiteralPath $bundleDest -Recurse -File -Filter "NavisHelper.Dev.*")
if ($leakedDevArtifacts.Count -gt 0) {
    throw "NavisHelper.Dev artifacts must not be included in the public distribution bundle."
}
Copy-Directory $mcpPublishDir $mcpDest

$configuratorProject = Join-Path $repoRoot "NavisHelper.McpConfigurator\NavisHelper.McpConfigurator.csproj"
$configuratorPublishArgs = @(
    "publish",
    $configuratorProject,
    # Update together with licenses/dotnet-runtime-* and THIRD-PARTY-NOTICES.md.
    "-p:RuntimeFrameworkVersion=10.0.15",
    "-c", "Release",
    "-r", $Runtime,
    "-o", $configuratorDest,
    "--self-contained", "true"
)
Invoke-NativeCommand "dotnet" $configuratorPublishArgs
if (-not (Test-Path -LiteralPath (Join-Path $configuratorDest "NavisHelper.McpConfigurator.exe"))) {
    throw "Published MCP configurator executable not found."
}

foreach ($requiredLicenseSource in @($projectLicense, $thirdPartyNotices)) {
    if (-not (Test-Path -LiteralPath $requiredLicenseSource -PathType Leaf)) {
        throw "Required release license file was not found: $requiredLicenseSource"
    }
}
if (-not (Test-Path -LiteralPath $licensesSource -PathType Container)) {
    throw "Third-party license directory was not found: $licensesSource"
}
Copy-Item -LiteralPath $projectLicense -Destination (Join-Path $packageDir "LICENSE") -Force
Copy-Item -LiteralPath $thirdPartyNotices -Destination (Join-Path $packageDir "THIRD-PARTY-NOTICES.md") -Force
Copy-Directory $licensesSource $licensesDest

New-Item -ItemType Directory -Force -Path $docsDest | Out-Null
foreach ($doc in @(
    "CLASH_CLUSTERING_PLAN.md",
    "MCP_AGENT_SETUP.md",
    "MCP_CLIENT_GUIDE.md",
    "MCP_COMMAND_OWNERSHIP.md",
    "MCP_TOOL_CONTRACTS.md",
    "MCP_DISTRIBUTION_PLAN.md",
    "MCP_ARCHITECTURE.md",
    "REDESIGN_PROPOSAL.md",
    "NAVISWORKS_MCP_COMMAND_CATALOG.md",
    "NAVISWORKS_MCP_QUICKSTART.md",
    "NAVISWORKS_MCP_PLAN.md"
)) {
    $source = Join-Path $repoRoot ("docs\" + $doc)
    if (Test-Path -LiteralPath $source) {
        Copy-Item -LiteralPath $source -Destination $docsDest -Force
    }
}

$projectReadme = Join-Path $repoRoot "README.md"
if (Test-Path -LiteralPath $projectReadme) {
    Copy-Item -LiteralPath $projectReadme -Destination (Join-Path $docsDest "PROJECT_README.md") -Force
}

New-Item -ItemType Directory -Force -Path $toolsDest | Out-Null
Copy-Item -LiteralPath (Join-Path $repoRoot "tools\mcp_smoke_test.py") -Destination $toolsDest -Force
Copy-Item -LiteralPath (Join-Path $repoRoot "tools\remove_machinewide_bundle.ps1") -Destination $toolsDest -Force

foreach ($rootDoc in @("SETUP_PROMPT.md", "UPDATE_PROMPT.md")) {
    $source = Join-Path $repoRoot ("docs\prompts\" + $rootDoc)
    if (Test-Path -LiteralPath $source) {
        Copy-Item -LiteralPath $source -Destination $packageDir -Force
    }
}

$installScript = @'
param(
    [switch]$SkipMcp,
    [switch]$ConfigureMcp,
    [string]$Clients = "all"
)

$ErrorActionPreference = "Stop"

function Assert-CopyDestinationSafe([string]$Source, [string]$Destination) {
    $sourceFull = [System.IO.Path]::GetFullPath($Source).TrimEnd('\')
    $destinationFull = [System.IO.Path]::GetFullPath($Destination).TrimEnd('\')
    if ($sourceFull.Equals($destinationFull, [System.StringComparison]::OrdinalIgnoreCase) -or
        $sourceFull.StartsWith($destinationFull + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
        $destinationFull.StartsWith($sourceFull + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Destination '$Destination' must not be the source directory, its parent, or its child."
    }
}

function Copy-DirectoryFresh([string]$Source, [string]$Destination, [scriptblock]$Validate, [switch]$KeepBackup) {
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "Source directory was not found: $Source"
    }
    Assert-CopyDestinationSafe $Source $Destination
    # Build the new tree beside the old one and swap only when the copy finished, so a failed
    # copy never leaves the user without a working plugin (#827).
    $suffix = [Guid]::NewGuid().ToString("N").Substring(0, 12)
    $staging = "$Destination.new-$suffix"
    $previous = "$Destination.old-$suffix"
    $keepPrevious = $false
    try {
        New-Item -ItemType Directory -Force -Path $staging | Out-Null
        Get-ChildItem -LiteralPath $Source -Force | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $staging -Recurse -Force -ErrorAction Stop
        }
        if ($Validate) { & $Validate $staging }
        if (Test-Path -LiteralPath $Destination) {
            Move-Item -LiteralPath $Destination -Destination $previous -ErrorAction Stop
        }
        # Move-Item into an existing folder would nest the tree inside it and still succeed.
        if (Test-Path -LiteralPath $Destination) {
            $keepPrevious = Test-Path -LiteralPath $previous
            throw "Another NavisHelper installation created '$Destination' during this one; run the installer again. The previous bundle is kept in '$previous'."
        }
        try {
            Move-Item -LiteralPath $staging -Destination $Destination -ErrorAction Stop
        }
        catch {
            if ((Test-Path -LiteralPath $previous) -and -not (Test-Path -LiteralPath $Destination)) {
                Move-Item -LiteralPath $previous -Destination $Destination -ErrorAction SilentlyContinue
            }
            if (Test-Path -LiteralPath $previous) {
                # The working bundle could not be put back: keep it and say where it is.
                $keepPrevious = $true
                throw "Installing the new bundle failed and the previous bundle could not be restored; it is kept in '$previous'. $_"
            }
            throw
        }
        if ($KeepBackup) {
            $keepPrevious = $true
            return $previous
        }
    }
    finally {
        $leftovers = @($staging)
        if (-not $keepPrevious) { $leftovers += $previous }
        foreach ($leftover in $leftovers) {
            if (Test-Path -LiteralPath $leftover) {
                $full = [System.IO.Path]::GetFullPath($leftover)
                if (-not $full.StartsWith([System.IO.Path]::GetFullPath($Destination) + '.',
                        [System.StringComparison]::OrdinalIgnoreCase)) { throw "Unsafe cleanup path: $full" }
                Remove-Item -LiteralPath $leftover -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
}

function Assert-InstalledFile([string]$Path, [string]$Description) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Description was not found after installation: $Path"
    }
}

function Assert-BundleTree([string]$Tree) {
    Assert-InstalledFile (Join-Path $Tree "PackageContents.xml") "NavisHelper bundle manifest"
    foreach ($file in "NavisHelper.AiWorker.exe", "NavisHelper.AiWorker.dll", "NavisHelper.AiWorker.deps.json", "NavisHelper.AiWorker.runtimeconfig.json", "Newtonsoft.Json.dll") {
        Assert-InstalledFile (Join-Path $Tree "Contents\AiWorker\$file") "OpenRouter AI worker artifact"
    }
    foreach ($year in 2024, 2025, 2026, 2027) {
        foreach ($file in "NavisHelper.dll", "NavisHelper.Contracts.dll", "ru\NavisHelper.resources.dll") {
            Assert-InstalledFile (Join-Path $Tree "Contents\$year\$file") "NavisHelper $year artifact"
        }
    }
}

function Get-ServerStateStamp([string]$Path) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        return (Get-FileHash -LiteralPath $Path -Algorithm SHA256 -ErrorAction Stop).Hash
    }
    return ''
}

function Remove-InstallBackup([string]$Path, [string]$Destination) {
    $full = [System.IO.Path]::GetFullPath($Path)
    $destinationFull = [System.IO.Path]::GetFullPath($Destination)
    if (-not $full.StartsWith($destinationFull + '.', [System.StringComparison]::OrdinalIgnoreCase) -or
        [System.IO.Path]::GetDirectoryName($full) -ne [System.IO.Path]::GetDirectoryName($destinationFull)) {
        throw "Unsafe cleanup path: $full"
    }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop }
}

function Assert-NavisworksClosed {
    $processes = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.ProcessName -in @("Roamer", "Navisworks")
    })

    if ($processes.Count -eq 0) {
        return
    }

    $details = ($processes | ForEach-Object { "$($_.ProcessName)($($_.Id))" }) -join ", "
    throw "Close Autodesk Navisworks before installing the bundle. Running process(es): $details"
}

function Assert-NoLegacyMachineWideInstall {
    $legacyBundle = Join-Path $env:ProgramData "Autodesk\ApplicationPlugins\NavisHelper.bundle"
    $legacyInstallRoot = Join-Path $env:ProgramFiles "NavisHelper"
    if ((Test-Path -LiteralPath $legacyBundle) -or (Test-Path -LiteralPath $legacyInstallRoot)) {
        throw "A legacy machine-wide NavisHelper installation was found in Program Files or ProgramData. NavisHelper supports per-user installation only. Run tools\\remove_machinewide_bundle.ps1 as Administrator from this unpacked package, then run this installer again."
    }
}

function Test-PackageRequiresDotNet10 {
    $manifestPath = Join-Path $PSScriptRoot "manifest.json"
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        return $true
    }

    try {
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        return [bool]$manifest.mcp_server.framework_dependent -or
               [bool]$manifest.ai_worker.framework_dependent
    } catch {
        return $true
    }
}

function Test-DotNet10RuntimeInstalled {
    $dotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if (-not $dotnet) {
        return $false
    }

    $runtimes = & $dotnet.Source --list-runtimes 2>$null
    if ($LASTEXITCODE -ne 0) {
        return $false
    }

    return @($runtimes | Where-Object { $_ -match '^Microsoft\.NETCore\.App\s+10\.\d+\.\d+\s' }).Count -gt 0
}

function Assert-DotNet10Runtime {
    if (-not (Test-PackageRequiresDotNet10)) {
        return
    }

    if (Test-DotNet10RuntimeInstalled) {
        return
    }

    throw ".NET 10 Runtime is required for this framework-dependent NavisHelper package. Install it from https://dotnet.microsoft.com/download/dotnet/10.0/runtime, then run this script again; or use a self-contained NavisHelper package."
}

function Get-PackageVersion {
    $manifestPath = Join-Path $PSScriptRoot "NavisHelper.bundle\PackageContents.xml"
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        throw "Package version manifest was not found: $manifestPath"
    }

    $content = Get-Content -LiteralPath $manifestPath -Raw
    $match = [regex]::Match($content, 'AppVersion\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)"')
    if (-not $match.Success) {
        throw "Could not read a four-part AppVersion from $manifestPath"
    }

    return $match.Groups[1].Value
}

$InstallRoot = Join-Path $env:LOCALAPPDATA "NavisHelper"

$sourceBundle = Join-Path $PSScriptRoot "NavisHelper.bundle"
$destinationRoot = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins"
$destinationBundle = Join-Path $destinationRoot "NavisHelper.bundle"
$packageVersion = Get-PackageVersion

if (-not $SkipMcp) {
    $sourceMcpServer = Join-Path $PSScriptRoot "McpServer"
    $sourceMcpConfigurator = Join-Path $PSScriptRoot "McpConfigurator"
    $destinationMcpConfigurator = Join-Path $InstallRoot "McpConfigurator"
    Assert-CopyDestinationSafe $sourceMcpConfigurator $destinationMcpConfigurator
}

Assert-DotNet10Runtime

Assert-NoLegacyMachineWideInstall
Assert-NavisworksClosed
Assert-BundleTree $sourceBundle
if (-not $SkipMcp) {
    Assert-InstalledFile (Join-Path $sourceMcpConfigurator "NavisHelper.McpConfigurator.exe") "MCP configurator executable"
    Assert-InstalledFile (Join-Path $sourceMcpServer "NavisHelper.McpServer.exe") "MCP server executable"
}

New-Item -ItemType Directory -Force -Path $destinationRoot | Out-Null
$lockPath = Join-Path $destinationRoot ".navishelper-zip-install.lock"
$installLock = [System.IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $pendingInstall = $lockPath + '.pending'
    if (Test-Path -LiteralPath $pendingInstall) {
        throw "An earlier ZIP installation was interrupted. Inspect the bundle, MCP installation and .old-* backups before clearing '$pendingInstall'."
    }
    $statePath = Join-Path $InstallRoot "versions\state.json"
    $legacyIntentPath = Join-Path $InstallRoot "versions\legacy-migration.json"
    $previousState = if ($SkipMcp) { '' } else { Get-ServerStateStamp $statePath }
    $activationStarted = $false
    $replacements = [System.Collections.Generic.List[object]]::new()
    [System.IO.File]::WriteAllText($pendingInstall, "NavisHelper ZIP installation in progress.")
    try {
        $backup = Copy-DirectoryFresh $sourceBundle $destinationBundle -Validate { param($tree) Assert-BundleTree $tree } -KeepBackup
        $replacements.Add(@{ Destination = $destinationBundle; Backup = $backup })

        if (-not $SkipMcp) {
            $backup = Copy-DirectoryFresh $sourceMcpConfigurator $destinationMcpConfigurator -Validate {
                param($tree)
                Assert-InstalledFile (Join-Path $tree "NavisHelper.McpConfigurator.exe") "MCP configurator executable"
            } -KeepBackup
            $replacements.Add(@{ Destination = $destinationMcpConfigurator; Backup = $backup })
            $configurator = Join-Path $destinationMcpConfigurator "NavisHelper.McpConfigurator.exe"
            Assert-InstalledFile $configurator "MCP configurator executable"
            $activationStarted = $true
            & $configurator --install-server $sourceMcpServer --install-root $InstallRoot
            if ($LASTEXITCODE -ne 0) {
                throw "MCP server installation failed with exit code $LASTEXITCODE."
            }
            $server = Join-Path $InstallRoot "McpServer\NavisHelper.McpServer.exe"
            Assert-InstalledFile $server "Active MCP server executable"
        }
    }
    catch {
        $failure = $_
        $activationUncertain = $false
        if ($activationStarted) {
            try {
                $activationUncertain = (Test-Path -LiteralPath $legacyIntentPath) -or
                    (Test-Path -LiteralPath ($statePath + '.next')) -or
                    ((Get-ServerStateStamp $statePath) -ne $previousState)
            }
            catch { $activationUncertain = $true }
        }
        if ($activationUncertain) {
            $backups = @($replacements | ForEach-Object { $_.Backup }) -join ', '
            throw "The server may have switched before installation stopped. Retained backups: $backups. Marker: $pendingInstall. $failure"
        }
        $recoveryErrors = @()
        for ($index = $replacements.Count - 1; $index -ge 0; $index--) {
            $entry = $replacements[$index]
            $failed = $entry.Destination + '.failed-' + [Guid]::NewGuid().ToString('N')
            try {
                Move-Item -LiteralPath $entry.Destination -Destination $failed -ErrorAction Stop
                if (Test-Path -LiteralPath $entry.Backup) {
                    Move-Item -LiteralPath $entry.Backup -Destination $entry.Destination -ErrorAction Stop
                }
                Remove-InstallBackup $failed $entry.Destination
            }
            catch { $recoveryErrors += "Recovery failed; inspect '$($entry.Backup)' and '$failed': $_" }
        }
        if ($recoveryErrors.Count) { throw "$failure $($recoveryErrors -join ' ')" }
        Remove-Item -LiteralPath $pendingInstall -Force
        throw $failure
    }
    Remove-Item -LiteralPath $pendingInstall -Force
    foreach ($entry in $replacements) {
        try { Remove-InstallBackup $entry.Backup $entry.Destination }
        catch { Write-Warning "Installation succeeded; backup retained at '$($entry.Backup)': $_" }
    }
    Write-Host "Installed bundle to $destinationBundle"
    if (-not $SkipMcp) {
        Write-Host "MCP client path: $server"
        Write-Host "Installed MCP configurator to $destinationMcpConfigurator"
        # Client configuration runs after the server and bundle have been committed.
        if ($ConfigureMcp) {
            # "all" updates only clients that already have a config; named clients may get a new one.
            $configureArgs = @("--configure", "--clients", $Clients, "--mcp-server", $server)
            if ($Clients -ne "all") {
                $configureArgs += "--create-missing"
            }
            & $configurator @configureArgs
            if ($LASTEXITCODE -ne 0) {
                throw "MCP configurator failed with exit code $LASTEXITCODE."
            }
            & $configurator --detect --clients $Clients --mcp-server $server
            if ($LASTEXITCODE -ne 0) {
                throw "MCP configurator detection failed with exit code $LASTEXITCODE."
            }
        }
        Write-Host "Existing MCP stdio sessions are not stopped. Restart or reload each MCP client to use '$server'."
    }
}
finally { $installLock.Dispose() }
'@
Set-Content -LiteralPath (Join-Path $packageDir "Install-NavisHelperBundle.ps1") -Value $installScript -Encoding UTF8

$mcpConfig = [ordered]@{
    mcpServers = [ordered]@{
        navishelper = [ordered]@{
            command = "<UNPACKED_PACKAGE_DIR>\McpServer\NavisHelper.McpServer.exe"
            args = @()
        }
    }
}
$mcpConfigJson = $mcpConfig | ConvertTo-Json -Depth 8
$mcpConfigJson = $mcpConfigJson.Replace('\u003c', '<').Replace('\u003e', '>')
$mcpConfigJson | Set-Content -LiteralPath (Join-Path $packageDir "mcp-client-config.example.json") -Encoding UTF8

$readme = @'
# NavisHelper Full Distribution

This package contains:

- `NavisHelper.bundle` for Autodesk Navisworks Manage 2024, 2025, 2026, and 2027.
- `McpServer\NavisHelper.McpServer.exe` for MCP-capable agents.
- `McpConfigurator\NavisHelper.McpConfigurator.exe` for automatic MCP client configuration.
- `mcp-client-config.example.json`.
- `SETUP_PROMPT.md` and `UPDATE_PROMPT.md`.
- `tools\mcp_smoke_test.py` and `tools\remove_machinewide_bundle.ps1`.
- documentation in `docs`, including `MCP_TOOL_CONTRACTS.md`, `MCP_CLIENT_GUIDE.md`, `NAVISWORKS_MCP_COMMAND_CATALOG.md`, `NAVISWORKS_MCP_QUICKSTART.md`, and `PROJECT_README.md`.

Framework-dependent packages require .NET 10 runtime for `McpServer\NavisHelper.McpServer.exe`. Self-contained packages include the runtime.

## Update from a machine-wide installation

NavisHelper supports per-user installation only. If a legacy installation remains in `Program Files` or `ProgramData`, run `tools\remove_machinewide_bundle.ps1 -Force` from an elevated PowerShell, then run the per-user installer again.

## Install for the current user

Close Navisworks first, then run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-NavisHelperBundle.ps1 -ConfigureMcp
```

This installs:

- `NavisHelper.bundle` to `%APPDATA%\Autodesk\ApplicationPlugins\NavisHelper.bundle`.
- `McpServer` through `McpConfigurator --install-server` to `%LOCALAPPDATA%\NavisHelper\versions\<version>-<treehash8>`, with the `McpServer` junction pointing to the active version.
- `McpConfigurator` to `%LOCALAPPDATA%\NavisHelper\McpConfigurator`.
- MCP client config when `-ConfigureMcp` is passed: by default only clients that already have a config file are updated; `-Clients <id>` names one client and creates its config if missing.

MCP clients use `%LOCALAPPDATA%\NavisHelper\McpServer\NavisHelper.McpServer.exe`, the junction path printed as `MCP client path:`. Identical versions are reused; old `McpServer-<version>` directories are kept, and a legacy real `McpServer` directory is migrated into the version store with its files preserved. If a running legacy server blocks migration, installation fails; close that MCP client and retry. Restart or reload MCP clients after updating.

## Agent install from this ZIP

If an AI agent receives this package as a ZIP file, it should use the ZIP directly:

1. Unpack the ZIP to a normal folder.
2. Close Autodesk Navisworks if it is running.
3. Run PowerShell from the unpacked package folder. Administrator rights are not required.
4. Execute, naming only the MCP client the agent runs in. The example names Codex; replace `codex` with the agent's client id (claude-code, codex, cursor, opencode, kimi, zcode, antigravity, deepseek or qwen):

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-NavisHelperBundle.ps1 -ConfigureMcp -Clients codex
```

The agent should not clone the repository or download GitHub Release assets when this ZIP is already available.

## Configure MCP client

Copy `mcp-client-config.example.json` into your MCP client configuration and set `command` to the installed junction executable `%LOCALAPPDATA%\NavisHelper\McpServer\NavisHelper.McpServer.exe`, expanding `%LOCALAPPDATA%` to its actual path. The example's `<UNPACKED_PACKAGE_DIR>` path is for running directly from the unpacked package.
Use escaped backslashes in JSON paths, for example `C:\\Tools\\NavisHelper`, not `C:\Tools\NavisHelper`.

Or run the configurator:

```powershell
& "$env:LOCALAPPDATA\NavisHelper\McpConfigurator\NavisHelper.McpConfigurator.exe" --configure --clients all
```

The configurator supports __CLIENT_IDS__.

## Optional smoke test

Python is not required for normal installation or MCP usage. It is only needed if you want to run this optional local validation script.

Start Navisworks, open a model, then run:

```powershell
python .\tools\mcp_smoke_test.py --version 2027
```

Or launch with the latest `.nwd` from a folder:

```powershell
python .\tools\mcp_smoke_test.py --version 2027 --launch --nwd-dir "D:\Path\To\NWD"
```

## MCP tool contracts

For exact Clash Detective MCP input/output fields, read:

```text
docs\MCP_TOOL_CONTRACTS.md
```
'@
$clientIds = @(& (Join-Path $configuratorDest "NavisHelper.McpConfigurator.exe") --list-client-ids)
if ($LASTEXITCODE -ne 0 -or $clientIds.Count -eq 0 -or ($clientIds | Where-Object { $_ -notmatch '^[a-z0-9-]+$' })) {
    throw "Unable to read supported client IDs from the packaged configurator."
}
$readme = $readme.Replace("__CLIENT_IDS__", (($clientIds | ForEach-Object { '`' + $_ + '`' }) -join ", "))
Set-Content -LiteralPath (Join-Path $packageDir "README.md") -Value $readme -Encoding UTF8
Invoke-NativeCommand "python" @((Join-Path $repoRoot "scripts\package_doc_links.py"), $packageDir, $sourceCommit)

$manifest = [ordered]@{
    package_name = $PackageName
    source = [ordered]@{
        commit = $sourceCommit
        tree = $sourceTree
        worktree_clean = $true
        plugin_matrix_reused = [bool]$SkipBuild
    }
    plugin_matrix = $matrixReceipt
    created_utc = (Get-Date).ToUniversalTime().ToString("o")
    runtime = $Runtime
    self_contained = [bool]$SelfContained
    bundle = [ordered]@{
        dll_2024 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2024\NavisHelper.dll"
            size = (Get-Item -LiteralPath $bundle2024).Length
            last_write_time = (Get-Item -LiteralPath $bundle2024).LastWriteTimeUtc.ToString("o")
        }
        dll_2025 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2025\NavisHelper.dll"
            size = (Get-Item -LiteralPath $bundle2025).Length
            last_write_time = (Get-Item -LiteralPath $bundle2025).LastWriteTimeUtc.ToString("o")
        }
        dll_2026 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2026\NavisHelper.dll"
            size = (Get-Item -LiteralPath $bundle2026).Length
            last_write_time = (Get-Item -LiteralPath $bundle2026).LastWriteTimeUtc.ToString("o")
        }
        dll_2027 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2027\NavisHelper.dll"
            size = (Get-Item -LiteralPath $bundle2027).Length
            last_write_time = (Get-Item -LiteralPath $bundle2027).LastWriteTimeUtc.ToString("o")
        }
        russian_satellite_2024 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2024\ru\NavisHelper.resources.dll"
            size = (Get-Item -LiteralPath $bundleRussian2024).Length
            last_write_time = (Get-Item -LiteralPath $bundleRussian2024).LastWriteTimeUtc.ToString("o")
        }
        russian_satellite_2025 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2025\ru\NavisHelper.resources.dll"
            size = (Get-Item -LiteralPath $bundleRussian2025).Length
            last_write_time = (Get-Item -LiteralPath $bundleRussian2025).LastWriteTimeUtc.ToString("o")
        }
        russian_satellite_2026 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2026\ru\NavisHelper.resources.dll"
            size = (Get-Item -LiteralPath $bundleRussian2026).Length
            last_write_time = (Get-Item -LiteralPath $bundleRussian2026).LastWriteTimeUtc.ToString("o")
        }
        russian_satellite_2027 = [ordered]@{
            path = "NavisHelper.bundle\Contents\2027\ru\NavisHelper.resources.dll"
            size = (Get-Item -LiteralPath $bundleRussian2027).Length
            last_write_time = (Get-Item -LiteralPath $bundleRussian2027).LastWriteTimeUtc.ToString("o")
        }
    }
    mcp_server = [ordered]@{
        path = "McpServer\NavisHelper.McpServer.exe"
        framework_dependent = -not [bool]$SelfContained
    }
    ai_worker = [ordered]@{
        path = "NavisHelper.bundle\Contents\AiWorker\NavisHelper.AiWorker.exe"
        framework_dependent = -not [bool]$SelfContained
        protocol_version = 3
    }
    mcp_configurator = [ordered]@{
        path = "McpConfigurator\NavisHelper.McpConfigurator.exe"
        self_contained = $true
        supported_clients = $clientIds
    }
}

$removedDebugSymbolCount = Remove-DebugSymbols $packageDir
$manifest["debug_symbols_excluded"] = $true
$manifest["debug_symbol_file_count_removed"] = $removedDebugSymbolCount

($manifest | ConvertTo-Json -Depth 10) | Set-Content -LiteralPath (Join-Path $packageDir "manifest.json") -Encoding UTF8

$checksumPath = Join-Path $packageDir "checksums.sha256"
$packageRootWithSeparator = (Get-FullPath $packageDir).TrimEnd('\') + '\'
$checksums = Get-ChildItem -LiteralPath $packageDir -Recurse -File |
    Where-Object { $_.FullName -ne $checksumPath } |
    ForEach-Object {
        $relativePath = $_.FullName.Substring($packageRootWithSeparator.Length).Replace('\', '/')
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToUpperInvariant()
        "$hash *$relativePath"
    } |
    Sort-Object
$checksums | Set-Content -LiteralPath $checksumPath -Encoding ASCII

$zipPath = Join-Path $OutputRoot ($PackageName + ".zip")
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}
Compress-Archive -Path (Join-Path $packageDir "*") -DestinationPath $zipPath -Force

$validationScript = Join-Path $repoRoot "tools\validate_distribution.ps1"
& $validationScript -PackagePath $packageDir -ZipPath $zipPath

$packageSmokeTest = Join-Path $repoRoot "scripts\test_package_install.ps1"
if (-not (Test-Path -LiteralPath $packageSmokeTest -PathType Leaf)) {
    throw "Package installation smoke test was not found: $packageSmokeTest"
}
& $packageSmokeTest -ZipPath $zipPath

Write-Host "Package: $packageDir"
Write-Host "ZIP: $zipPath"

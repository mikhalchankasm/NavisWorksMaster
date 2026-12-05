param(
    [string]$LicenseCheckPackageRoot = "",
    [switch]$LicenseCheckSelfTest
)

$ErrorActionPreference = "Stop"

# Every self-contained .NET app in the package carries the runtime it was published with.
# The runtime version comes from the SDK that ran the publish, not from any file in this
# repository, so a newer SDK patch silently bundles a newer runtime. This check ties the
# licenses/dotnet-runtime-<version>-* files and THIRD-PARTY-NOTICES.md to the versions the
# packaged .deps.json files actually record. To refresh after an SDK update, copy LICENSE.TXT
# and THIRD-PARTY-NOTICES.TXT from
# %USERPROFILE%\.nuget\packages\microsoft.netcore.app.runtime.win-x64\<version>\
# into licenses\dotnet-runtime-<version>-*.TXT and update the runtime row in
# THIRD-PARTY-NOTICES.md.

$script:RuntimeDepsFiles = @(
    "McpConfigurator/NavisHelper.McpConfigurator.deps.json",
    "McpServer/NavisHelper.McpServer.deps.json",
    "NavisHelper.bundle/Contents/AiWorker/NavisHelper.AiWorker.deps.json"
)

function Get-BundledRuntimeVersions([string]$Root) {
    $versions = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($depsRel in $script:RuntimeDepsFiles) {
        $depsFull = Join-Path $Root $depsRel
        if (-not (Test-Path -LiteralPath $depsFull -PathType Leaf)) {
            continue
        }
        $depsJson = Get-Content -LiteralPath $depsFull -Raw | ConvertFrom-Json
        if ($null -eq $depsJson.libraries) {
            continue
        }
        foreach ($prop in $depsJson.libraries.PSObject.Properties) {
            $match = [regex]::Match(
                $prop.Name,
                '^runtimepack\.Microsoft\.NETCore\.App\.Runtime\.[^/]+/(.+)$',
                [System.Text.RegularExpressions.RegexOptions]::IgnoreCase
            )
            if ($match.Success) {
                [void]$versions.Add($match.Groups[1].Value)
            }
        }
    }
    return @($versions | Sort-Object)
}

function Get-LicenseFileVersions([string]$LicensesDir, [string]$Suffix) {
    $pattern = '^dotnet-runtime-(.+)-' + [regex]::Escape($Suffix) + '$'
    return @(
        Get-ChildItem -LiteralPath $LicensesDir -File -Filter ("dotnet-runtime-*-" + $Suffix) |
            ForEach-Object { if ($_.Name -match $pattern) { $Matches[1] } } |
            Sort-Object -Unique
    )
}

function Assert-RuntimeLicensesMatch([string]$Root) {
    $expected = @(Get-BundledRuntimeVersions $Root)
    if ($expected.Count -eq 0) {
        throw "Could not determine bundled .NET runtime version from packaged .deps.json files."
    }

    $licensesDir = Join-Path $Root "licenses"
    $licenseVersions = @(Get-LicenseFileVersions $licensesDir "LICENSE.TXT")
    $noticeVersions = @(Get-LicenseFileVersions $licensesDir "THIRD-PARTY-NOTICES.TXT")
    if (($licenseVersions -join ',') -ne ($expected -join ',') -or
        ($noticeVersions -join ',') -ne ($expected -join ',')) {
        throw ("Bundled .NET runtime version(s) [$($expected -join ', ')] do not match " +
            "licenses/ files (LICENSE=[$($licenseVersions -join ', ')], NOTICES=[$($noticeVersions -join ', ')]). " +
            "See tools/runtime_license_check.ps1 for how to refresh them after an SDK update.")
    }

    $noticesText = Get-Content -LiteralPath (Join-Path $Root "THIRD-PARTY-NOTICES.md") -Raw
    foreach ($version in $expected) {
        if ($noticesText -notmatch [regex]::Escape("licenses/dotnet-runtime-$version-LICENSE.TXT") -or
            $noticesText -notmatch [regex]::Escape("licenses/dotnet-runtime-$version-THIRD-PARTY-NOTICES.TXT")) {
            throw "THIRD-PARTY-NOTICES.md does not reference licenses/dotnet-runtime-$version-* files."
        }
    }
}

function Invoke-RuntimeLicenseSelfTest {
    $root = Join-Path ([System.IO.Path]::GetTempPath()) ("nh-runtime-license-" + [guid]::NewGuid().ToString("N"))
    $failures = @()
    try {
        $configuratorDir = Join-Path $root "McpConfigurator"
        $licensesDir = Join-Path $root "licenses"
        New-Item -ItemType Directory -Force -Path $configuratorDir, $licensesDir | Out-Null

        function Set-Fixture([string]$DepsVersion, [string[]]$LicenseVersions, [string]$NoticeVersion) {
            Get-ChildItem -LiteralPath $licensesDir -File | Remove-Item -Force
            $deps = '{"libraries":{"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/' + $DepsVersion +
                '":{"type":"runtimepack"},"Tomlyn/2.10.1":{"type":"package"}}}'
            Set-Content -LiteralPath (Join-Path $configuratorDir "NavisHelper.McpConfigurator.deps.json") -Value $deps
            foreach ($version in $LicenseVersions) {
                Set-Content -LiteralPath (Join-Path $licensesDir "dotnet-runtime-$version-LICENSE.TXT") -Value "license"
                Set-Content -LiteralPath (Join-Path $licensesDir "dotnet-runtime-$version-THIRD-PARTY-NOTICES.TXT") -Value "notices"
            }
            $row = "| runtime | licenses/dotnet-runtime-$NoticeVersion-LICENSE.TXT, " +
                "licenses/dotnet-runtime-$NoticeVersion-THIRD-PARTY-NOTICES.TXT |"
            Set-Content -LiteralPath (Join-Path $root "THIRD-PARTY-NOTICES.md") -Value $row
        }

        $cases = @(
            @{ Name = "matching runtime passes"; Deps = "10.0.15"; Licenses = @("10.0.15"); Notice = "10.0.15"; Fails = $false },
            @{ Name = "newer bundled runtime fails"; Deps = "10.0.16"; Licenses = @("10.0.15"); Notice = "10.0.15"; Fails = $true },
            @{ Name = "stale extra license fails"; Deps = "10.0.15"; Licenses = @("10.0.15", "9.0.18"); Notice = "10.0.15"; Fails = $true },
            @{ Name = "notice row naming another version fails"; Deps = "10.0.15"; Licenses = @("10.0.15"); Notice = "10.0.14"; Fails = $true }
        )
        foreach ($case in $cases) {
            Set-Fixture $case.Deps $case.Licenses $case.Notice
            $threw = $false
            try { Assert-RuntimeLicensesMatch $root } catch { $threw = $true }
            if ($threw -ne $case.Fails) {
                $failures += $case.Name
            }
        }

        # Every deps.json path is read: a self-contained server or worker on another patch must fail too.
        foreach ($mixed in @(
            @{ Name = "server on a newer runtime fails"; Rel = $script:RuntimeDepsFiles[1] },
            @{ Name = "AI worker on a newer runtime fails"; Rel = $script:RuntimeDepsFiles[2] }
        )) {
            Set-Fixture "10.0.15" @("10.0.15") "10.0.15"
            $mixedPath = Join-Path $root $mixed.Rel
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $mixedPath) | Out-Null
            $mixedDeps = '{"libraries":{"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.16":{"type":"runtimepack"}}}'
            Set-Content -LiteralPath $mixedPath -Value $mixedDeps
            $threw = $false
            try { Assert-RuntimeLicensesMatch $root } catch { $threw = $true }
            if (-not $threw) {
                $failures += $mixed.Name
            }
            Remove-Item -LiteralPath $mixedPath -Force
        }

        Get-ChildItem -LiteralPath $configuratorDir -File | Remove-Item -Force
        $threw = $false
        try { Assert-RuntimeLicensesMatch $root } catch { $threw = $true }
        if (-not $threw) {
            $failures += "missing deps.json fails"
        }
    } finally {
        if (Test-Path -LiteralPath $root) {
            Remove-Item -LiteralPath $root -Recurse -Force
        }
    }

    if ($failures.Count -gt 0) {
        throw "Runtime license self-test failed: $($failures -join '; ')"
    }
    Write-Host "Runtime license self-test passed: 7 of 7 cases."
}

if ($LicenseCheckSelfTest) {
    Invoke-RuntimeLicenseSelfTest
} elseif (-not [string]::IsNullOrWhiteSpace($LicenseCheckPackageRoot)) {
    Assert-RuntimeLicensesMatch $LicenseCheckPackageRoot
}

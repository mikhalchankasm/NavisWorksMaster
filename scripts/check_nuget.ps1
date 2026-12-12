# Run under PowerShell 7. Legacy projects without PackageReference have no graph to audit.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$projects = @(git -C $root -c core.quotepath=false ls-files -- '*.csproj')
if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate tracked .NET projects.' }
$checked = 0
foreach ($relative in $projects) {
    $project = Join-Path $root $relative
    $plugin = $relative -eq 'NavisHelper/NavisHelper.csproj'
    $configurations = if ($plugin) { 2024..2027 | ForEach-Object { "Release$_" } } else { 'Release' }
    foreach ($configuration in $configurations) {
        $properties = @("-p:Configuration=$configuration")
        if ($plugin) { $properties += '-p:Platform=x64' }
        $items = dotnet msbuild $project -nologo @properties -getItem:PackageReference
        if ($LASTEXITCODE -ne 0) { throw "Cannot evaluate $relative ($configuration)." }
        if (-not (($items -join "`n" | ConvertFrom-Json).Items.PackageReference)) { continue }
        Write-Host "Auditing $relative ($configuration)"
        dotnet restore $project @properties -p:NuGetAudit=true -p:NuGetAuditMode=all --force-evaluate `
            '-warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904,NU1905' -v:q
        if ($LASTEXITCODE -ne 0) { throw "NuGet audit or restore failed for $relative" }
        $checked++
    }
}
if (-not $checked) { throw 'No NuGet projects audited.' }
Write-Host "NuGet audit passed for $checked project configurations."

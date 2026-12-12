# Check version resources without loading assemblies or running the binaries.
function Assert-NavisHelperProductMetadata($Info, [string]$ExpectedVersion) {
    $name = ([string]$Info.ProductName).Trim()
    $product = ([string]$Info.ProductVersion).Trim()
    $file = ([string]$Info.FileVersion).Trim()
    $numericProduct = ($Info.ProductMajorPart, $Info.ProductMinorPart, $Info.ProductBuildPart, $Info.ProductPrivatePart) -join '.'
    $numericFile = ($Info.FileMajorPart, $Info.FileMinorPart, $Info.FileBuildPart, $Info.FilePrivatePart) -join '.'
    if ($name -cne 'NavisHelper' -or $product -cne $ExpectedVersion -or $file -cne $ExpectedVersion -or
        $numericProduct -cne $ExpectedVersion -or $numericFile -cne $ExpectedVersion) {
        throw ("Product metadata mismatch in $($Info.FileName). Expected NavisHelper $ExpectedVersion, " +
            "found '$name' product '$product' ($numericProduct) file '$file' ($numericFile).")
    }
}

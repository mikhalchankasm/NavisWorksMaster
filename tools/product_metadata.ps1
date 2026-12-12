# Check version resources without loading assemblies or running the binaries.
function Assert-NavisHelperProductMetadata($Info, [string]$ExpectedVersion) {
    $name = ([string]$Info.ProductName).Trim()
    $product = ([string]$Info.ProductVersion).Trim()
    $file = ([string]$Info.FileVersion).Trim()
    if ($name -cne 'NavisHelper' -or $product -cne $ExpectedVersion -or $file -cne $ExpectedVersion) {
        throw "Product metadata mismatch in $($Info.FileName). Expected NavisHelper $ExpectedVersion, found '$name' product '$product' file '$file'."
    }
}
